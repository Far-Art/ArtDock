using System.Globalization;

namespace ArtDock.Services;

/// <summary>What the sky is doing, as the dock draws it itself when it has none of Windows' icons.</summary>
public enum WeatherKind
{
    Clear,
    PartlyCloudy,
    Cloudy,
    Fog,
    Drizzle,
    Rain,
    Sleet,
    Snow,
    Thunder
}

/// <summary>
/// The weather now, as the taskbar's Widgets button shows it and the weather item shows it again:
/// the temperature, whole degrees, Windows' words for the sky, and which of Windows' icons it shows.
/// </summary>
/// <param name="Caption">Windows' words for it, in the language the Widgets use; null where it shows none.</param>
/// <param name="Icon">Which of Windows' icons (<see cref="WeatherIcons"/>) it shows; null when that could not be told.</param>
public sealed record WeatherReading(int Temperature, bool Fahrenheit, string? Caption, string? Icon = null)
{
    /// <summary>The temperature: <c>14°</c>.</summary>
    public string Degrees => Temperature.ToString(CultureInfo.CurrentCulture) + "°";

    /// <summary>With its unit, as the icon and the name show it: <c>14°C</c>.</summary>
    public string DegreesWithUnit => Degrees + (Fahrenheit ? "F" : "C");
}

/// <summary>What the weather item shows: a reading, or none — and, with none, whether it says the weather is not to be had.</summary>
public readonly record struct WeatherShown(WeatherReading? Reading, bool Unavailable);
