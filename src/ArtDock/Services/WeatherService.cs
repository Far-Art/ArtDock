using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ArtDock.Services;

/// <summary>
/// The weather the weather item (<see cref="DockCommands.WeatherTarget"/>) shows: Microsoft's weather
/// (<see cref="MsnWeather"/>), the one Windows shows, asked every twenty minutes while such an
/// item is on the dock, and again on a wake — the temperature, the conditions in the dock's language,
/// and Windows' icon for them.
/// </summary>
/// <remarks>
/// <para>
/// It needs nothing of the taskbar, which the dock may come to stand in for. It asks for where
/// Windows' location puts the machine, when desktop apps may have it, as the Widgets do. Windows'
/// icon files are fetched once (<see cref="WeatherIcons.EnsureAllAsync"/>) and kept.
/// </para>
/// <para>
/// A reading is kept through a failed ask — asked again sooner, after <see cref="RetryAfter"/> — for
/// <see cref="StaleAfter"/>, and after that the item says the weather is not available
/// (<see cref="Unavailable"/>). <see cref="Changed"/> is raised on the thread that first wanted the
/// weather — the dock's.
/// </para>
/// </remarks>
public static class WeatherService
{
    /// <summary>
    /// How often the weather is asked for. The service's readings change every half hour or so, and
    /// a key shared by every dock is best asked no more than it needs to be (2026-12-02).
    /// </summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(20);

    /// <summary>How soon to ask again after an ask brought nothing.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);

    /// <summary>How long a reading is shown with nothing newer, before the item says the weather is not available.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(3);

    /// <summary>How soon the icons are fetched again after they could not all be had.</summary>
    public static readonly TimeSpan IconsRetryAfter = TimeSpan.FromHours(1);

    /// <summary>How long the old picture takes to give way to the new.</summary>
    public const double FadeMs = 160;

    private static readonly HttpClient Http = MakeClient();

    private static Dispatcher? _dispatcher;
    private static CancellationTokenSource? _running;
    private static CancellationTokenSource? _waiting;
    private static bool _resumeHooked;

    /// <summary>When the weather was last had.</summary>
    private static DateTime _readAt;

    /// <summary>The weather now, or null before any has been had, and once it is stale.</summary>
    public static WeatherReading? Current { get; private set; }

    /// <summary>Whether the item says the weather is not available: none has been had for a while.</summary>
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

    /// <summary>Whether temperatures are in Fahrenheit: as Windows' region measures.</summary>
    public static bool Fahrenheit => !RegionInfo.CurrentRegion.IsMetric;

    /// <summary>
    /// Starts asking, for a dock with a weather item on it, or stops, for one without. Asking
    /// again when already asking changes nothing.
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
                    AskNow();
                }
            };
        }

        _running = new CancellationTokenSource();
        _ = RunAsync(_running.Token);
    }

    /// <summary>Asks at once rather than at the next time due.</summary>
    public static void AskNow()
    {
        try
        {
            _waiting?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The wait ended as it was woken; the next ask is on its way regardless.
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

            var fahrenheit = Fahrenheit;
            var locale = Localization.Localizer.Culture.Name is { Length: > 0 } name ? name : "en-US";
            var place = await WindowsLocationAsync(stop).ConfigureAwait(false);
            var json = await GetAsync(MsnWeather.UriFor(fahrenheit, locale, place), stop).ConfigureAwait(false);
            var reading = json is null ? null : MsnWeather.Parse(json, fahrenheit);
            if (stop.IsCancellationRequested)
            {
                return;
            }

            Post(() => Take(reading));

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _waiting = waiting;
            try
            {
                await Task.Delay(reading is null ? RetryAfter : Every, waiting.Token).ConfigureAwait(false);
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

    /// <summary>Takes what an ask brought, on the dock's thread.</summary>
    private static void Take(WeatherReading? reading)
    {
        var now = DateTime.UtcNow;
        if (reading is not null)
        {
            _readAt = now;
        }

        Show(Next(Shown, reading, _readAt, now));
    }

    /// <summary>
    /// What the item shows after an ask: the weather it brought; with none, what it showed, until
    /// that is <see cref="StaleAfter"/> old, and then that the weather is not available.
    /// </summary>
    /// <param name="shown">What the item shows now.</param>
    /// <param name="reading">What the ask brought; null for nothing.</param>
    /// <param name="readAt">When the weather was last had.</param>
    public static WeatherShown Next(WeatherShown shown, WeatherReading? reading, DateTime readAt, DateTime now)
    {
        if (reading is not null)
        {
            return new WeatherShown(reading, Unavailable: false);
        }

        return shown.Reading is not null && now - readAt < StaleAfter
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

    /// <summary>
    /// Where Windows says the machine is, when the user lets desktop apps have their location — a
    /// position up to an hour old will do — or null, and the service finds the machine by its address.
    /// Windows asks nothing of the user for this.
    /// </summary>
    private static async Task<(double, double)?> WindowsLocationAsync(CancellationToken stop)
    {
        try
        {
            var access = await global::Windows.Devices.Geolocation.Geolocator.RequestAccessAsync().AsTask(stop).ConfigureAwait(false);
            if (access != global::Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed)
            {
                return null;
            }

            var position = await new global::Windows.Devices.Geolocation.Geolocator()
                .GetGeopositionAsync(TimeSpan.FromHours(1), TimeSpan.FromSeconds(10))
                .AsTask(stop).ConfigureAwait(false);
            var point = position.Coordinate.Point.Position;
            return (point.Latitude, point.Longitude);
        }
        catch (Exception e) when (e is OperationCanceledException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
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
