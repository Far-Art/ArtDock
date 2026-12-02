using System.Text.Json;

namespace ArtDock.Services;

/// <summary>
/// Microsoft's weather service — the one Windows' own weather reads, on the taskbar's Widgets
/// button and the Widgets board — asked for the weather now: the request, and reading the answer.
/// Pure and tested; the asking is <see cref="WeatherService"/>'s.
/// </summary>
/// <remarks>
/// <para>
/// It is not a published service: it answers to the key Microsoft's own weather pages send, and
/// could change or stop without notice. Every answer says it may not be used without Microsoft's
/// written permission. Chosen for all that (2026-12-02) because it is the same weather Windows
/// shows, and needs no taskbar, which the dock may come to replace. It is given the machine's place
/// from Windows' location where desktop apps may have it, as the Widgets use it — the service's own
/// guess from the machine's address was measured a degree and a sky apart from them (2026-12-02) —
/// and finds the machine by its address otherwise.
/// </para>
/// <para>
/// The answer gives a condition code, which names the icon Windows draws for it by the same table
/// the Widgets keep (<see cref="IconFor"/>), so the icon is Windows' own, not a guess at it.
/// </para>
/// </remarks>
public static class MsnWeather
{
    /// <summary>The key Microsoft's own weather pages send.</summary>
    private const string Key = "j5i4gDqHL6nGYwx5wi5kRhXjtf2c5qgFX9fzfk0TOo";

    /// <summary>
    /// The weather now and today, in <paramref name="locale"/>'s words: for the place given, or else
    /// for wherever the service finds the machine by its address.
    /// </summary>
    public static Uri UriFor(bool fahrenheit, string locale, (double Latitude, double Longitude)? place = null) => new(
        "https://api.msn.com/weatherfalcon/weather/overview"
        + $"?apikey={Key}&units={(fahrenheit ? "F" : "C")}&locale={Uri.EscapeDataString(locale)}"
        + (place is var (latitude, longitude)
            ? $"&lat={latitude.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}"
              + $"&lon={longitude.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}"
            : string.Empty)
        + "&days=1&ocid=msftweather");

    /// <summary>
    /// The condition codes and the icons Windows draws for them (<see cref="WeatherIcons"/>), as the
    /// Widgets' own script has them.
    /// </summary>
    private static readonly Dictionary<int, string> ByCode = new()
    {
        [1] = "SunnyDayV3", [2] = "MostlySunnyDay", [3] = "PartlyCloudyDayV3", [4] = "MostlyCloudyDayV2",
        [5] = "CloudyV3", [6] = "BlowingHailV2", [7] = "BlowingSnowV2", [8] = "LightRainV2", [9] = "FogV2",
        [10] = "FreezingRainV2", [12] = "HazySmokeV2", [14] = "ModerateRainV2", [15] = "HeavySnowV2",
        [16] = "HailDayV2", [17] = "LightRainShowerDay", [19] = "LightRainV3", [20] = "LightSnowV2",
        [23] = "RainShowersDayV2", [24] = "RainSnowV2", [26] = "SnowShowersDayV2", [27] = "ThunderstormsV2",
        [28] = "ClearNightV3", [29] = "MostlyClearNight", [30] = "PartlyCloudyNightV2", [31] = "MostlyCloudyNightV2",
        [39] = "HazeSmokeNightV2_106", [43] = "HailNightV2", [44] = "LightRainShowerNight", [50] = "RainShowersNightV2",
        [77] = "RainSnowV2", [78] = "RainSnowShowersNightV2", [82] = "SnowShowersNightV2", [91] = "WindyV2"
    };

    /// <summary>Windows' icon for a condition code, or null for one the Widgets do not draw.</summary>
    public static string? IconFor(int code) => ByCode.TryGetValue(code, out var name) ? name : null;

    /// <summary>The weather now from an answer, or null for one that does not hold it.</summary>
    public static WeatherReading? Parse(string json, bool fahrenheit)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var current = document.RootElement
                .GetProperty("value")[0]
                .GetProperty("responses")[0]
                .GetProperty("weather")[0]
                .GetProperty("current");
            if (!current.TryGetProperty("temp", out var temp) || temp.ValueKind != JsonValueKind.Number)
            {
                return null;
            }

            var caption = current.TryGetProperty("cap", out var cap) && cap.ValueKind == JsonValueKind.String
                ? cap.GetString()?.Trim()
                : null;
            var icon = current.TryGetProperty("icon", out var code) && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt32(out var number)
                    ? IconFor(number)
                    : null;

            return new WeatherReading(
                (int)Math.Round(temp.GetDouble(), MidpointRounding.AwayFromZero),
                fahrenheit,
                string.IsNullOrEmpty(caption) ? null : caption,
                icon);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
