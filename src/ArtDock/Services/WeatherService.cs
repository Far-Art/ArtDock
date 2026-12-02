using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Windows.Threading;
using ArtDock.Interop;
using Microsoft.Win32;

namespace ArtDock.Services;

/// <summary>
/// The weather the weather item (<see cref="DockCommands.WeatherTarget"/>) shows: what the
/// taskbar's Widgets button shows (<see cref="TaskbarWeather"/>), read every minute while such an
/// item is on the dock, and again on a wake — its temperature and words, and which of Windows' icons
/// its picture is (<see cref="WeatherIcons.Match"/>).
/// </summary>
/// <remarks>
/// <para>
/// The dock asks no weather service. The only thing it fetches is Windows' icon files, once
/// (<see cref="WeatherIcons.EnsureAllAsync"/>).
/// </para>
/// <para>
/// When the taskbar shows no weather, the reading is kept for <see cref="UnavailableAfter"/> —
/// through the button showing news for a while, or Explorer restarting — and after that the item
/// says the weather is not available (<see cref="Unavailable"/>). The icon told is kept while the
/// taskbar's picture cannot be seen, and a reading with no icon told yet is drawn with the plain
/// sky. <see cref="Changed"/> is raised on the thread that first wanted the weather — the dock's.
/// </para>
/// </remarks>
public static class WeatherService
{
    /// <summary>How often the taskbar is looked at.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    /// <summary>How long a reading is kept with the taskbar showing no weather, before the item says so.</summary>
    public static readonly TimeSpan UnavailableAfter = TimeSpan.FromMinutes(3);

    /// <summary>How soon the icons are fetched again after they could not all be had.</summary>
    public static readonly TimeSpan IconsRetryAfter = TimeSpan.FromHours(1);

    /// <summary>How long the old picture takes to give way to the new.</summary>
    public const double FadeMs = 160;

    private static readonly HttpClient Http = MakeClient();

    private static Dispatcher? _dispatcher;
    private static CancellationTokenSource? _running;
    private static CancellationTokenSource? _waiting;
    private static bool _resumeHooked;

    /// <summary>When the taskbar last showed the weather.</summary>
    private static DateTime _seenAt;

    /// <summary>The weather now, or null before the taskbar has shown any, and once it has stopped.</summary>
    public static WeatherReading? Current { get; private set; }

    /// <summary>Whether the item says the weather is not available: the taskbar has shown none for a while.</summary>
    public static bool Unavailable { get; private set; }

    /// <summary>What the item shows now.</summary>
    public static WeatherShown Shown => new(Current, Unavailable);

    /// <summary>What it showed before the last change, which the current one fades in over.</summary>
    public static WeatherShown Previous { get; private set; }

    /// <summary>Raised when <see cref="Shown"/> changes.</summary>
    public static event EventHandler? Changed;

    /// <summary>When the last change set out, by <see cref="Stopwatch"/>; 0 for at rest.</summary>
    private static long _changedAt;

    /// <summary>Whether the picture is still fading from the old reading to the new.</summary>
    public static bool IsFading => _changedAt != 0 && Stopwatch.GetElapsedTime(_changedAt).TotalMilliseconds < FadeMs;

    /// <summary>How far the new picture has come in, 0 to 1, smoothstepped; 1 at once when <paramref name="instant"/>.</summary>
    public static double Fade(bool instant = false)
    {
        if (instant || _changedAt == 0)
        {
            return 1;
        }

        var x = Math.Clamp(Stopwatch.GetElapsedTime(_changedAt).TotalMilliseconds / FadeMs, 0, 1);
        return x * x * (3 - (2 * x));
    }

    /// <summary>The unit to show when the taskbar gives none: as Windows' region measures.</summary>
    public static bool Fahrenheit => !RegionInfo.CurrentRegion.IsMetric;

    /// <summary>
    /// Starts looking, for a dock with a weather item on it, or stops, for one without. Asking
    /// again when already looking changes nothing.
    /// </summary>
    public static void Want(bool wanted)
    {
        if (!wanted)
        {
            _running?.Cancel();
            _running = null;
            return;
        }

        if (_running is not null)
        {
            return;
        }

        _dispatcher ??= Dispatcher.CurrentDispatcher;
        if (!_resumeHooked)
        {
            _resumeHooked = true;
            SystemEvents.PowerModeChanged += (_, e) =>
            {
                if (e.Mode == PowerModes.Resume)
                {
                    LookNow();
                }
            };
        }

        _running = new CancellationTokenSource();
        _ = RunAsync(_running.Token);
    }

    /// <summary>Looks at once rather than at the next minute.</summary>
    public static void LookNow()
    {
        try
        {
            _waiting?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The wait ended as it was woken; the next look is on its way regardless.
        }
    }

    private static async Task RunAsync(CancellationToken stop)
    {
        var iconsAt = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            // Windows' icons, until every one is had; the dock draws its own sky meanwhile.
            if (!WeatherIcons.AllRead && DateTime.UtcNow >= iconsAt)
            {
                await WeatherIcons.EnsureAllAsync(GetAsync, stop).ConfigureAwait(false);
                iconsAt = DateTime.UtcNow + IconsRetryAfter;
            }

            // Off the dock's thread: it asks Explorer.
            var snapshot = await Task.Run(TaskbarWeather.Read, stop).ConfigureAwait(false);
            if (stop.IsCancellationRequested)
            {
                return;
            }

            Post(() => Take(snapshot));

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _waiting = waiting;
            try
            {
                await Task.Delay(Every, waiting.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Woken early: a wake from sleep, or the dock no longer wanting it.
            }
            finally
            {
                _waiting = null;
            }
        }
    }

    /// <summary>Takes one look at the taskbar, on the dock's thread — which can draw the icons to match against.</summary>
    private static void Take(TaskbarSnapshot snapshot)
    {
        var now = DateTime.UtcNow;
        var icon = snapshot.Picture is { } picture ? WeatherIcons.Match(picture) : null;
        if (snapshot.Text is not null)
        {
            _seenAt = now;
        }

        Show(Next(Shown, snapshot.Text, icon, _seenAt, now, Fahrenheit));
    }

    /// <summary>
    /// What the item shows after a look at the taskbar: its weather, with the icon told from its
    /// picture or else the one told before; with no weather there, what it showed, until that is
    /// <see cref="UnavailableAfter"/> old, and then that the weather is not available.
    /// </summary>
    /// <param name="shown">What the item shows now.</param>
    /// <param name="text">What the taskbar writes; null for no weather.</param>
    /// <param name="icon">The icon its picture was told to be; null when it could not be seen or told.</param>
    /// <param name="seenAt">When the taskbar last showed the weather.</param>
    /// <param name="fahrenheit">The unit to take when the taskbar gives none.</param>
    public static WeatherShown Next(
        WeatherShown shown, TaskbarReading? text, string? icon, DateTime seenAt, DateTime now, bool fahrenheit)
    {
        if (text is { } taskbar)
        {
            return new WeatherShown(
                new WeatherReading(
                    taskbar.Temperature,
                    taskbar.Fahrenheit ?? shown.Reading?.Fahrenheit ?? fahrenheit,
                    taskbar.Caption,
                    icon ?? shown.Reading?.Icon),
                Unavailable: false);
        }

        return shown.Reading is not null && now - seenAt < UnavailableAfter
            ? shown
            : new WeatherShown(null, Unavailable: true);
    }

    private static void Show(WeatherShown shown)
    {
        if (shown == Shown)
        {
            return;
        }

        Previous = Shown;
        Current = shown.Reading;
        Unavailable = shown.Unavailable;
        _changedAt = Stopwatch.GetTimestamp();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void Post(Action action)
    {
        if (_dispatcher is { HasShutdownStarted: false } dispatcher)
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private static async Task<string?> GetAsync(Uri uri, CancellationToken stop)
    {
        try
        {
            using var response = await Http.GetAsync(uri, stop).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync(stop).ConfigureAwait(false)
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }

    private static HttpClient MakeClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return client;
    }
}
