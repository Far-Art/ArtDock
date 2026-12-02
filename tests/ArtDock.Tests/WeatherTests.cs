using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The weather item: a command pin, its picture and name kept up by the dock from Microsoft's
/// weather (<see cref="MsnWeather"/>, <see cref="WeatherService"/>), drawn with Windows' own icons
/// (<see cref="WeatherIcons"/>, <see cref="WeatherArt"/>).
/// </summary>
/// <remarks>
/// Nothing here asks the service or fetches anything: its answer is written out below in its shape,
/// and the icons are pictures drawn for the test in the shape of Windows' own, not Windows' own.
/// </remarks>
public sealed class WeatherTests
{
    [Fact]
    public void TheWeather_IsPinnedAsACommand_AndOfferedByTheAddMenu()
    {
        const string key = "weather";
        var pin = DockPresets.Create(key);

        Assert.NotNull(pin);
        Assert.True(DockCommands.IsCommand(pin.TargetPath));
        Assert.Single(DockPresets.Menu().SelectMany(group => group), entry => entry.Key == key);
        Assert.NotNull(DockCommands.IconFor(pin.TargetPath));
        Assert.Null(PinnedAppsService.ToDockItem(pin).RunningTarget);
    }

    [Fact]
    public void TheWeather_CannotBeEdited()
    {
        Assert.False(new Views.ItemRow(DockPresets.Create("weather")!).IsEditable);
        Assert.False(DockCommands.IsWeather(DockCommands.StartTarget));
    }

    [Fact]
    public void TheWeathersName_IsTheWeather_WhateverWasStored()
    {
        var pin = DockPresets.Create("weather")!;
        pin.Label = "Renamed";

        Assert.Equal(DockCommands.WeatherLabel, pin.Label);
        Assert.Equal(DockCommands.WeatherLabel, PinnedAppsService.ToDockItem(pin).Label);
    }

    [Fact]
    public void TheWeathersPicture_IsNotKept_SoANewReadingShows()
    {
        var item = PinnedAppsService.ToDockItem(DockPresets.Create("weather")!);
        var icon = PinnedAppsService.LoadIcon(item);

        Assert.True(WeatherArt.Draws(icon));
        Assert.Same(WeatherArt.For(WeatherService.Shown), icon);
    }

    // ---- Microsoft's weather ------------------------------------------------------

    /// <summary>The service's answer, cut to what is read, as it came for Beersheba on 2026-12-02.</summary>
    private const string Msn = """
        {"value":[{"responses":[{"weather":[{"current":{"cap":"Cloudy","daytime":"d","icon":5,
        "symbol":"d4000","temp":15.6}}],"source":{"coordinates":{"lat":31.25,"lon":34.79}}}]}]}
        """;

    [Fact]
    public void TheAnswer_IsRead_WithWindowsIconForItsCode()
    {
        var reading = MsnWeather.Parse(Msn, fahrenheit: false);

        Assert.Equal(new WeatherReading(16, false, "Cloudy", "CloudyV3"), reading);
        Assert.Equal("16°C", reading?.DegreesWithUnit);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"value":[]}""")]
    [InlineData("""{"value":[{"responses":[{"weather":[{"current":{"cap":"Sunny"}}]}]}]}""")]
    public void AnAnswerWithoutTheWeather_IsNoReading(string json)
    {
        Assert.Null(MsnWeather.Parse(json, fahrenheit: false));
    }

    [Fact]
    public void AnUnknownCode_HasNoIcon_AndTheReadingStands()
    {
        var reading = MsnWeather.Parse(Msn.Replace("\"icon\":5", "\"icon\":999"), fahrenheit: true);

        Assert.Equal(new WeatherReading(16, true, "Cloudy", null), reading);
    }

    [Fact]
    public void EveryCode_NamesOneOfWindowsIcons()
    {
        foreach (var code in Enumerable.Range(0, 120))
        {
            if (MsnWeather.IconFor(code) is { } icon)
            {
                Assert.Contains(icon, WeatherIcons.Names);
            }
        }

        Assert.Equal("SunnyDayV3", MsnWeather.IconFor(1));
        Assert.Equal("ClearNightV3", MsnWeather.IconFor(28));
        Assert.Null(MsnWeather.IconFor(0));
    }

    [Fact]
    public void TheRequest_AsksInTheUnitAndTheLanguage_ForWhereverTheMachineIs()
    {
        var uri = MsnWeather.UriFor(fahrenheit: true, "he-IL").ToString();

        Assert.StartsWith("https://api.msn.com/weatherfalcon/weather/overview?", uri);
        Assert.Contains("units=F", uri);
        Assert.Contains("locale=he-IL", uri);
        Assert.DoesNotContain("lat=", uri);

        var placed = MsnWeather.UriFor(fahrenheit: false, "en-US", (31.2309, 34.8201)).ToString();
        Assert.Contains("&lat=31.231&lon=34.82&", placed);
    }

    // ---- what the item shows ---------------------------------------------------------

    private static readonly DateTime Noon = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ANewReading_IsShown()
    {
        var reading = new WeatherReading(16, false, "Cloudy", "CloudyV3");

        Assert.Equal(new WeatherShown(reading, false), WeatherService.Next(default, reading, Noon, Noon));
    }

    [Fact]
    public void AfterAFailedAsk_TheLastReadingStaysAWhile_ThenTheItemSaysSo()
    {
        var before = new WeatherShown(new WeatherReading(16, false, "Cloudy", "CloudyV3"), false);
        var stale = Noon + WeatherService.StaleAfter;

        Assert.Equal(before, WeatherService.Next(before, null, Noon, stale - TimeSpan.FromMinutes(1)));
        Assert.Equal(new WeatherShown(null, true), WeatherService.Next(before, null, Noon, stale));
    }

    [Fact]
    public void WithNoWeatherEverHad_TheItemSaysItIsNotAvailable()
    {
        Assert.Equal(new WeatherShown(null, true), WeatherService.Next(default, null, DateTime.MinValue, Noon));
    }

    // ---- the pictures --------------------------------------------------------------

    [Fact]
    public void EveryPicture_FillsTheSameBox_AndIsKept()
    {
        foreach (var degrees in new[] { -12, 0, 16, 104 })
        {
            var reading = new WeatherReading(degrees, degrees > 99, "Cloudy");
            var picture = WeatherArt.For(reading);
            Assert.Equal(256, picture.Width, 3);
            Assert.Equal(256, picture.Height, 3);
            Assert.Same(picture, WeatherArt.For(reading with { Caption = "Other words" }));
            Assert.True(WeatherArt.Draws(picture));
        }

        Assert.Equal(256, WeatherArt.Plain.Width, 3);
    }

    [Fact]
    public void AFade_GoesFromTheOldPictureToTheNew()
    {
        var from = new WeatherReading(14, false, "Cloudy");
        var to = new WeatherReading(15, false, "Rain");

        WeatherShown was = new(from, false), now = new(to, false);
        Assert.Same(WeatherArt.For(from), WeatherArt.Between(was, now, 0));
        Assert.Same(WeatherArt.For(to), WeatherArt.Between(was, now, 1));
        var middle = WeatherArt.Between(was, now, 0.5);
        Assert.Same(middle, WeatherArt.Between(was, now, 0.5));
        Assert.True(WeatherArt.Draws(middle));
        Assert.Equal(256, middle.Width, 3);
    }

    [Fact]
    public void TheTemperature_ReadsOnTheLightBarAndTheDark()
    {
        // The tab under the temperature is dark and nearly opaque, wherever the dock is drawn.
        var tab = Pixel(WeatherArt.For(new WeatherReading(14, false, null)), 250, 200);

        Assert.True(tab.A > 200, $"tab {tab}");
        Assert.True(tab.R < 80 && tab.G < 80 && tab.B < 80, $"tab {tab}");
    }

    [Fact]
    public void WithTheWeatherNotAvailable_TheRedMarkIsShown_WithNoTemperature()
    {
        var mark = WeatherArt.For(new WeatherShown(null, Unavailable: true));

        Assert.Same(WeatherArt.NotAvailable, mark);
        Assert.NotSame(WeatherArt.Plain, mark);
        Assert.True(WeatherArt.Draws(mark));
        Assert.Same(WeatherArt.Plain, WeatherArt.For(new WeatherShown(null, Unavailable: false)));

        // Red where the temperature's tab would be.
        var red = Pixel(mark, 175, 195);
        Assert.True(red.R > 180 && red.G < 110 && red.B < 110, $"mark {red}");
    }

    // ---- Windows' icons ---------------------------------------------------------

    /// <summary>
    /// A picture in the shape of Windows' weather icons — a 72-unit box, a gradient, a radial
    /// gradient placed by its transform, an even-odd path, an opacity — drawn here for the test.
    /// </summary>
    private const string Sun = """
        <svg width="72" height="72" viewBox="0 0 72 72" fill="none" xmlns="http://www.w3.org/2000/svg">
        <circle cx="36" cy="36" r="24" fill="url(#paint0_linear)"/>
        <circle cx="36" cy="36" r="24" fill="url(#paint1_radial)"/>
        <path fill-rule="evenodd" clip-rule="evenodd" d="M4 4H16V16H4ZM8 8H12V12H8Z" fill="#FFB800" opacity="0.9"/>
        <defs>
        <linearGradient id="paint0_linear" x1="12" y1="12" x2="60" y2="60" gradientUnits="userSpaceOnUse">
        <stop stop-color="#FFE501"/>
        <stop offset="1" stop-color="#FF9900"/>
        </linearGradient>
        <radialGradient id="paint1_radial" cx="0" cy="0" r="1" gradientUnits="userSpaceOnUse" gradientTransform="translate(36 36) rotate(-90) scale(24)">
        <stop offset="0.6" stop-color="#FFE501" stop-opacity="0"/>
        <stop offset="1" stop-color="#FF7A00"/>
        </radialGradient>
        </defs>
        </svg>
        """;

    /// <summary>A second, a green square, for the test that draws an icon on the item.</summary>
    private const string Square = """
        <svg width="72" height="72" viewBox="0 0 72 72" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M12 12H60V60H12Z" fill="#20C040"/>
        </svg>
        """;

    [Fact]
    public void APictureInWindowsShape_IsRead_IntoItsBox()
    {
        var icon = WeatherIcons.Parse(Sun);

        Assert.NotNull(icon);
        Assert.Equal(new Rect(0, 0, 72, 72), icon.Box);
        Assert.True(icon.Drawing.IsFrozen);
    }

    [Theory]
    [InlineData("not svg")]
    [InlineData("""<svg viewBox="0 0 40 40"><text>14°</text></svg>""")]
    [InlineData("""<svg viewBox="0 0 40 40"><path d="M0 0L1 1" fill="url(#missing)"/></svg>""")]
    [InlineData("""<svg width="40" height="40"><path d="M0 0L1 1"/></svg>""")]
    public void APictureWithMoreThanWindowsUses_IsNotRead(string svg)
    {
        // The dock draws its own sky instead.
        Assert.Null(WeatherIcons.Parse(svg));
    }

    [Fact]
    public void ATransformList_IsAppliedLastFirst_AsSvgDoes()
    {
        var matrix = WeatherIcons.TransformOf("translate(10 20) scale(2)");

        Assert.Equal(new Point(12, 22), matrix.Transform(new Point(1, 1)));
    }

    [Fact]
    public void OnceAnIconIsRead_TheItemDrawsIt_AndBeforeThat_ItsOwnSky()
    {
        // A name of the test's own, which nothing else reads.
        var windy = new WeatherReading(12, false, "Windy", "TestSquare");

        var own = WeatherArt.For(windy);
        Assert.NotNull(WeatherIcons.Use("TestSquare", Square));
        var windows = WeatherArt.For(windy);

        Assert.NotSame(own, windows);
        Assert.Same(windows, WeatherArt.For(windy));
        Assert.True(WeatherArt.Draws(windows));
        Assert.Equal(256, windows.Width, 3);

        // The test's green square, in the middle of the smaller sky.
        var square = Pixel(windows, 92, 82);
        Assert.True(square.G > 150 && square.R < 80 && square.B < 100, $"square {square}");
    }

    [Fact]
    public void TheIcons_AreTheTaskbarsSet_ThirtyTwoOfThem()
    {
        Assert.Equal(32, WeatherIcons.Names.Distinct().Count());
        Assert.Contains(WeatherIcons.PlainName, WeatherIcons.Names);
        Assert.Equal(
            "https://assets.msn.com/weathermapdata/1/static/weather/Icons/taskbar_v10/Condition_Card/SunnyDayV3.svg",
            WeatherIcons.UriFor("SunnyDayV3").ToString());
    }

    private static Color Pixel(ImageSource picture, int x, int y)
    {
        Color read = default;
        var thread = new Thread(() =>
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(picture, new Rect(0, 0, 256, 256));
            }

            var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            read = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return read;
    }
}
