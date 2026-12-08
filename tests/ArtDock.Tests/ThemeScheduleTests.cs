using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Light and dark by the clock: sunrise and sunset worked out from a place and a day
/// (<see cref="SunTimes"/>), and which mode a schedule has due at a moment (<see cref="ThemeSchedule"/>).
/// </summary>
/// <remarks>
/// Nothing here switches the mode: that writes the user's own registry. The almanac's times are
/// timeanddate.com's, to the minute; the sunrise equation is held to within three of them.
/// </remarks>
public sealed class ThemeScheduleTests
{
    private static readonly TimeSpan Within = TimeSpan.FromMinutes(3);

    [Theory]
    [InlineData(51.5074, -0.1278, "GMT Standard Time", 2024, 6, 21, "04:43", "21:21")]
    [InlineData(40.7128, -74.0060, "Eastern Standard Time", 2024, 12, 21, "07:16", "16:32")]
    [InlineData(-33.8688, 151.2093, "AUS Eastern Standard Time", 2024, 12, 21, "05:41", "20:05")]
    public void SunriseAndSunset_AreTheAlmanacs(
        double latitude, double longitude, string zone, int year, int month, int day, string rise, string set)
    {
        var date = new DateOnly(year, month, day);
        var sun = SunTimes.For(date, latitude, longitude, TimeZoneInfo.FindSystemTimeZoneById(zone));

        Assert.Equal(SunPath.RisesAndSets, sun.Path);
        Near(date.ToDateTime(TimeOnly.Parse(rise)), sun.Sunrise!.Value);
        Near(date.ToDateTime(TimeOnly.Parse(set)), sun.Sunset!.Value);
    }

    [Fact]
    public void FarNorth_TheSunStaysDownInWinter_AndUpInSummer()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

        Assert.Equal(SunPath.AlwaysDown, SunTimes.For(new DateOnly(2024, 12, 21), 69.6492, 18.9553, zone).Path);
        Assert.Equal(SunPath.AlwaysUp, SunTimes.For(new DateOnly(2024, 6, 21), 69.6492, 18.9553, zone).Path);
    }

    [Theory]
    [InlineData("06:59", true)]
    [InlineData("07:00", false)]
    [InlineData("12:00", false)]
    [InlineData("18:59", false)]
    [InlineData("19:00", true)]
    [InlineData("23:59", true)]
    public void AtSetTimes_DarkFromTheDarkTime_UntilTheLightTime(string time, bool dark)
    {
        var schedule = new ThemeSchedule(ThemeScheduleKind.Times, 7 * 60, 19 * 60, 0, 0);

        Assert.Equal(dark, schedule.DarkDue(At(time), sun: null));
    }

    [Theory]
    [InlineData("01:59", false)]
    [InlineData("02:00", true)]
    [InlineData("08:59", true)]
    [InlineData("09:00", false)]
    public void AtSetTimes_LightCanBeTheOneThatWrapsMidnight(string time, bool dark)
    {
        var schedule = new ThemeSchedule(ThemeScheduleKind.Times, LightFrom: 9 * 60, DarkFrom: 2 * 60, 0, 0);

        Assert.Equal(dark, schedule.DarkDue(At(time), sun: null));
    }

    [Fact]
    public void NothingIsDue_WhenOff_OrBothTimesAreTheSame_OrTheSunIsNotKnown()
    {
        Assert.Null(new ThemeSchedule(ThemeScheduleKind.Off, 7 * 60, 19 * 60, 0, 0).DarkDue(At("20:00"), Day("07:00", "17:00")));
        Assert.Null(new ThemeSchedule(ThemeScheduleKind.Times, 8 * 60, 8 * 60, 0, 0).DarkDue(At("20:00"), sun: null));
        Assert.Null(new ThemeSchedule(ThemeScheduleKind.Sun, 7 * 60, 19 * 60, 0, 0).DarkDue(At("20:00"), sun: null));
    }

    [Theory]
    [InlineData("07:29", true)]
    [InlineData("07:30", false)]
    [InlineData("16:29", false)]
    [InlineData("16:30", true)]
    public void BySun_EachSwitchIsMovedByItsOffset(string time, bool dark)
    {
        // Light half an hour after sunrise, dark half an hour before sunset.
        var schedule = new ThemeSchedule(ThemeScheduleKind.Sun, 0, 0, SunriseOffset: 30, SunsetOffset: -30);

        Assert.Equal(dark, schedule.DarkDue(At(time), Day("07:00", "17:00")));
    }

    [Fact]
    public void BySun_OffsetsThatMeet_LeaveTheDayDark_AndThePolesStayAsTheSun()
    {
        var overlapping = new ThemeSchedule(ThemeScheduleKind.Sun, 0, 0, SunriseOffset: 180, SunsetOffset: -180);
        Assert.True(overlapping.DarkDue(At("12:00"), Day("09:00", "15:00")));

        var plain = new ThemeSchedule(ThemeScheduleKind.Sun, 0, 0, 0, 0);
        Assert.False(plain.DarkDue(At("00:00"), new SunDay(SunPath.AlwaysUp, null, null)));
        Assert.True(plain.DarkDue(At("12:00"), new SunDay(SunPath.AlwaysDown, null, null)));
    }

    [Fact]
    public void TheSettings_AreReadSafely()
    {
        var settings = new DockSettings
        {
            ThemeSchedule = "sun",
            LightFromMinutes = -60,
            DarkFromMinutes = (24 * 60) + 30,
            SunriseOffsetMinutes = 999,
            SunsetOffsetMinutes = -999
        };

        Assert.Equal(new ThemeSchedule(ThemeScheduleKind.Sun, 23 * 60, 30, 180, -180), ThemeSchedule.Of(settings));
        Assert.Equal(ThemeScheduleKind.Off, new DockSettings { ThemeSchedule = "Sometimes" }.ThemeScheduleKind);
        Assert.Equal(ThemeScheduleKind.Off, new DockSettings().ThemeScheduleKind);
    }

    [Fact]
    public void TheSchedule_SurvivesACopy()
    {
        var settings = new DockSettings
        {
            ThemeSchedule = nameof(ThemeScheduleKind.Times),
            LightFromMinutes = 6 * 60,
            DarkFromMinutes = 20 * 60,
            SunriseOffsetMinutes = 15,
            SunsetOffsetMinutes = -45
        };

        Assert.Equal(ThemeSchedule.Of(settings), ThemeSchedule.Of(settings.Clone()));
    }

    private static DateTime At(string time) => new DateOnly(2024, 3, 1).ToDateTime(TimeOnly.Parse(time));

    private static SunDay Day(string rise, string set) => new(SunPath.RisesAndSets, At(rise), At(set));

    private static void Near(DateTime expected, DateTime actual) =>
        Assert.True((actual - expected).Duration() <= Within, $"Expected about {expected:HH:mm}, worked out {actual:HH:mm}.");
}
