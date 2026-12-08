namespace ArtDock.Services;

/// <summary>Whether the sun rises and sets on a day, or stays up or down all of it.</summary>
public enum SunPath
{
    RisesAndSets,

    /// <summary>The midnight sun: up all day.</summary>
    AlwaysUp,

    /// <summary>The polar night: down all day.</summary>
    AlwaysDown
}

/// <summary>
/// One day's sunrise and sunset at a place, in the time zone asked for — both null unless the
/// sun <see cref="SunPath.RisesAndSets"/>.
/// </summary>
public readonly record struct SunDay(SunPath Path, DateTime? Sunrise, DateTime? Sunset);

/// <summary>
/// Sunrise and sunset, worked out from where and when rather than asked of anything: the sunrise
/// equation, with the corrections for the Earth's orbit and the sun's disc and the air's bending
/// of its light that bring it within a minute or two of the almanacs away from the poles. Pure and
/// tested.
/// </summary>
public static class SunTimes
{
    /// <summary>The Julian date of noon on 1 January 2000, UTC, from which the equation counts.</summary>
    private const double J2000 = 2451545.0;

    /// <summary>
    /// How far below the horizon the sun's centre is at sunrise and sunset: half its disc, and the
    /// air lifting the light, as the almanacs reckon them.
    /// </summary>
    private const double HorizonDegrees = -0.833;

    private static readonly DateTime J2000Utc = new(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The sunrise and sunset of <paramref name="date"/> at a place, in <paramref name="zone"/>'s time.</summary>
    /// <param name="latitude">Degrees north; south is negative.</param>
    /// <param name="longitude">Degrees east; west is negative.</param>
    public static SunDay For(DateOnly date, double latitude, double longitude, TimeZoneInfo zone)
    {
        // The day's count from 2000, at the place's own noon rather than Greenwich's.
        var days = date.DayNumber - new DateOnly(2000, 1, 1).DayNumber + 0.0008 - (longitude / 360);

        var anomaly = Normalize(357.5291 + (0.98560028 * days));
        var m = Radians(anomaly);
        var centre = (1.9148 * Math.Sin(m)) + (0.0200 * Math.Sin(2 * m)) + (0.0003 * Math.Sin(3 * m));
        var eclipticLongitude = Radians(Normalize(anomaly + centre + 180 + 102.9372));
        var transit = J2000 + days + (0.0053 * Math.Sin(m)) - (0.0069 * Math.Sin(2 * eclipticLongitude));

        var declination = Math.Asin(Math.Sin(eclipticLongitude) * Math.Sin(Radians(23.4397)));
        var phi = Radians(latitude);
        var cosHour = (Math.Sin(Radians(HorizonDegrees)) - (Math.Sin(phi) * Math.Sin(declination)))
            / (Math.Cos(phi) * Math.Cos(declination));

        if (cosHour > 1)
        {
            return new SunDay(SunPath.AlwaysDown, null, null);
        }

        if (cosHour < -1)
        {
            return new SunDay(SunPath.AlwaysUp, null, null);
        }

        var halfDay = Degrees(Math.Acos(cosHour)) / 360;
        return new SunDay(
            SunPath.RisesAndSets,
            ToZone(transit - halfDay, zone),
            ToZone(transit + halfDay, zone));
    }

    private static DateTime ToZone(double julian, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(J2000Utc.AddDays(julian - J2000), zone);

    private static double Normalize(double degrees) => ((degrees % 360) + 360) % 360;

    private static double Radians(double degrees) => degrees * Math.PI / 180;

    private static double Degrees(double radians) => radians * 180 / Math.PI;
}
