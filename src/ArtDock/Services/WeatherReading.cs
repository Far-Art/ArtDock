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
/// The weather now, as Microsoft's weather service gives it (<see cref="MsnWeather"/>) and the
/// weather item shows it: the temperature, whole degrees, the words for the sky, and Windows' icon.
/// </summary>
/// <param name="Caption">The words for the sky, in the dock's language; null where none were given.</param>
/// <param name="Icon">Which of Windows' icons (<see cref="WeatherIcons"/>) it is; null for a condition Windows draws none for.</param>
public sealed record WeatherReading(int Temperature, bool Fahrenheit, string? Caption, string? Icon = null)
{
    /// <summary>The temperature: <c>14°</c>.</summary>
    public string Degrees => Temperature.ToString(CultureInfo.CurrentCulture) + "°";

    /// <summary>With its unit, as the icon and the name show it: <c>14°C</c>.</summary>
    public string DegreesWithUnit => Degrees + (Fahrenheit ? "F" : "C");
}

/// <summary>What the weather item shows: a reading, or none — and, with none, whether it says the weather is not to be had.</summary>
public readonly record struct WeatherShown(WeatherReading? Reading, bool Unavailable);
