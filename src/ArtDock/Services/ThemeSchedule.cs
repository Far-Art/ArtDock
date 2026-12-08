namespace ArtDock.Services;

/// <summary>How Windows' light and dark mode is switched by the clock (<see cref="DockSettings.ThemeSchedule"/>).</summary>
public enum ThemeScheduleKind
{
    /// <summary>Not at all: only by hand.</summary>
    Off,

    /// <summary>At two times of day the user sets.</summary>
    Times,

    /// <summary>At sunrise and sunset where the machine is, each moved by an offset.</summary>
    Sun
}

/// <summary>
/// When Windows' light and dark mode is due to change: the settings' part of
/// <see cref="ThemeScheduler"/>, and which mode is due at a given moment. Pure and tested.
/// </summary>
/// <param name="Kind">How the mode is switched.</param>
/// <param name="LightFrom">For <see cref="ThemeScheduleKind.Times"/>: when light mode starts, in minutes after midnight.</param>
/// <param name="DarkFrom">For <see cref="ThemeScheduleKind.Times"/>: when dark mode starts, in minutes after midnight.</param>
/// <param name="SunriseOffset">For <see cref="ThemeScheduleKind.Sun"/>: light mode starts this many minutes after sunrise; before it when negative.</param>
/// <param name="SunsetOffset">For <see cref="ThemeScheduleKind.Sun"/>: dark mode starts this many minutes after sunset; before it when negative.</param>
public readonly record struct ThemeSchedule(
    ThemeScheduleKind Kind,
    int LightFrom,
    int DarkFrom,
    int SunriseOffset,
    int SunsetOffset)
{
    /// <summary>Minutes in a day: what <see cref="LightFrom"/> and <see cref="DarkFrom"/> are kept under.</summary>
    public const int Day = 24 * 60;

    /// <summary>How far an offset from sunrise or sunset may go either way, in minutes.</summary>
    public const int MaxOffset = 180;

    /// <summary>The schedule a settings object describes.</summary>
    public static ThemeSchedule Of(DockSettings settings) => new(
        settings.ThemeScheduleKind,
        Wrap(settings.LightFromMinutes),
        Wrap(settings.DarkFromMinutes),
        Math.Clamp(settings.SunriseOffsetMinutes, -MaxOffset, MaxOffset),
        Math.Clamp(settings.SunsetOffsetMinutes, -MaxOffset, MaxOffset));

    /// <summary>
    /// Whether dark mode is due at <paramref name="now"/> (local time), or null when the schedule
    /// says nothing: it is off, the two times are the same, or it goes by the sun and
    /// <paramref name="sun"/>, today's sun where the machine is, is not known.
    /// </summary>
    public bool? DarkDue(DateTime now, SunDay? sun)
    {
        switch (Kind)
        {
            case ThemeScheduleKind.Times:
            {
                if (LightFrom == DarkFrom)
                {
                    return null;
                }

                var minute = (int)now.TimeOfDay.TotalMinutes;
                return LightFrom < DarkFrom
                    ? minute < LightFrom || minute >= DarkFrom
                    : minute >= DarkFrom && minute < LightFrom;
            }

            case ThemeScheduleKind.Sun when sun is { } day:
                return day.Path switch
                {
                    SunPath.AlwaysUp => false,
                    SunPath.AlwaysDown => true,

                    // A short day with long offsets can leave light mode no time at all: dark it is.
                    _ => now < day.Sunrise!.Value.AddMinutes(SunriseOffset)
                         || now >= day.Sunset!.Value.AddMinutes(SunsetOffset)
                };

            default:
                return null;
        }
    }

    private static int Wrap(int minutes) => ((minutes % Day) + Day) % Day;
}
