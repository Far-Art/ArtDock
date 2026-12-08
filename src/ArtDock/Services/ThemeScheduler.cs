using System.Windows.Threading;
using Microsoft.Win32;

namespace ArtDock.Services;

/// <summary>
/// Switches Windows' light and dark mode by the clock, as <see cref="DockSettings.ThemeSchedule"/>
/// says: at two times of day, or at sunrise and sunset where Windows' location puts the machine.
/// </summary>
/// <remarks>
/// <para>
/// The mode due is looked at twice a minute, and Windows is switched when it changes — at the
/// times set, or the first look after them when the machine was asleep. In between, the mode is
/// left as it is, so one switched by hand (the dock's switch, Windows' Settings) stays until the
/// next time. A schedule newly saved, and the dock starting, put Windows in the mode due at once.
/// </para>
/// <para>
/// The sun is worked out here (<see cref="SunTimes"/>), from the place asked of Windows every few
/// hours and on a wake; with no place — desktop apps may not have the location — nothing is
/// switched, and the settings dialog says why (<see cref="LocationDenied"/>).
/// </para>
/// </remarks>
public static class ThemeScheduler
{
    /// <summary>How often the mode due is looked at.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    /// <summary>How often the machine's place is asked for again, for a computer carried about.</summary>
    private static readonly TimeSpan PlaceEvery = TimeSpan.FromHours(3);

    /// <summary>How soon to ask again after an ask brought no place.</summary>
    private static readonly TimeSpan PlaceRetry = TimeSpan.FromMinutes(5);

    private static Dispatcher? _dispatcher;
    private static DispatcherTimer? _timer;
    private static bool _applied;
    private static ThemeSchedule _schedule;

    /// <summary>The mode last found due, or null for none yet — in which case the next one found is put in place.</summary>
    private static bool? _lastDue;

    private static (double Latitude, double Longitude)? _place;
    private static DateTime _placeAskedAt = DateTime.MinValue;
    private static bool _placeHad;
    private static bool _asking;

    /// <summary>Whether the last ask for the machine's place was refused: desktop apps may not have the location.</summary>
    public static bool LocationDenied { get; private set; }

    /// <summary>Raised, on the dock's thread, when the place is had or refused — and with it <see cref="Today"/>.</summary>
    public static event EventHandler? SunChanged;

    /// <summary>Today's sunrise and sunset where the machine is, or null before its place is known.</summary>
    public static SunDay? Today => SunOn(DateTime.Now);

    /// <summary>
    /// Follows the schedule in <paramref name="settings"/>: starts, stops, or puts Windows in the
    /// mode due now when the schedule has changed. Settings saved with the schedule as it was
    /// change nothing, so a mode switched by hand is not undone by the dock saving a reorder.
    /// </summary>
    public static void Apply(DockSettings settings)
    {
        var schedule = ThemeSchedule.Of(settings);
        if (_applied && schedule == _schedule)
        {
            return;
        }

        _applied = true;
        _schedule = schedule;
        _lastDue = null;
        if (schedule.Kind == ThemeScheduleKind.Off)
        {
            _timer?.Stop();
            return;
        }

        Start();
        Tick();
    }

    /// <summary>
    /// Asks Windows where the machine is, unless an ask is on its way already — for the settings
    /// dialog, which shows today's sunrise and sunset while the sun is chosen.
    /// </summary>
    public static void FindPlace()
    {
        _dispatcher ??= Dispatcher.CurrentDispatcher;
        if (_asking)
        {
            return;
        }

        _asking = true;
        _placeAskedAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            var answer = await WindowsLocation.AskAsync(PlaceEvery, CancellationToken.None).ConfigureAwait(false);
            _ = _dispatcher.BeginInvoke(() => TakePlace(answer));
        });
    }

    private static void TakePlace(LocationAnswer answer)
    {
        _asking = false;
        _placeHad = answer.Place is not null;
        LocationDenied = answer.Denied;

        // A place had before is kept through a failed ask: the sun moves little with a few minutes'
        // lost signal. One refused is not: the user has taken it back.
        if (answer.Place is not null || answer.Denied)
        {
            _place = answer.Place;
        }

        SunChanged?.Invoke(null, EventArgs.Empty);
        if (_timer is { IsEnabled: true })
        {
            Tick();
        }
    }

    private static void Start()
    {
        _dispatcher ??= Dispatcher.CurrentDispatcher;
        if (_timer is null)
        {
            // Normal rather than Background, which the dock's frame loop can starve for seconds;
            // a minute's slip would not matter, but nothing here needs to run behind the frames.
            _timer = new DispatcherTimer(Every, DispatcherPriority.Normal, (_, _) => Tick(), _dispatcher);

            // A new time zone moves the times with it; a wake may find the machine somewhere else.
            SystemEvents.TimeChanged += (_, _) => _dispatcher.BeginInvoke(() =>
            {
                TimeZoneInfo.ClearCachedData();
                Tick();
            });
            SystemEvents.PowerModeChanged += (_, e) =>
            {
                if (e.Mode == PowerModes.Resume)
                {
                    _dispatcher.BeginInvoke(() =>
                    {
                        _placeAskedAt = DateTime.MinValue;
                        Tick();
                    });
                }
            };
        }

        _timer.Start();
    }

    private static void Tick()
    {
        if (_schedule.Kind == ThemeScheduleKind.Off)
        {
            return;
        }

        if (_schedule.Kind == ThemeScheduleKind.Sun
            && DateTime.UtcNow - _placeAskedAt >= (_placeHad ? PlaceEvery : PlaceRetry))
        {
            FindPlace();
        }

        var now = DateTime.Now;
        if (_schedule.DarkDue(now, SunOn(now)) is not { } dark || dark == _lastDue)
        {
            return;
        }

        _lastDue = dark;
        ThemeSwitch.Set(dark);
    }

    private static SunDay? SunOn(DateTime now) =>
        _place is var (latitude, longitude)
            ? SunTimes.For(DateOnly.FromDateTime(now), latitude, longitude, TimeZoneInfo.Local)
            : null;
}
