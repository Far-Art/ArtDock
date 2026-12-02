using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Interop;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The weather item: a command pin, its picture and name kept up by the
/// dock from what the taskbar's Widgets button shows (<see cref="TaskbarWeather"/>,
/// <see cref="WeatherIcons"/>, <see cref="WeatherArt"/>).
/// </summary>
/// <remarks>
/// Nothing here reads the real taskbar or fetches anything: the button's lines are written out
/// below as UI Automation gave them, and the icons are pictures drawn for the test in the shape of
/// Windows' own, not Windows' own.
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

    // ---- the taskbar's words -----------------------------------------------------

    [Fact]
    public void TheTaskbarsLines_AreRead_InTheLanguageTheWidgetsUse()
    {
        // As UI Automation gave them on 2026-12-02: the button's group twice over, its lines in
        // each, the conditions in Hebrew.
        var reading = TaskbarWeather.Parse(["16°C", "מעונן", "16°C", "מעונן"]);

        Assert.Equal(new TaskbarReading(16, false, "מעונן"), reading);
    }

    [Theory]
    [InlineData("‎-3°C‎", -3, false)]
    [InlineData("−3°", -3, null)]
    [InlineData("72 °F", 72, true)]
    public void ATemperature_IsReadThroughDirectionMarksAndMinusSigns(string line, int degrees, bool? fahrenheit)
    {
        var reading = TaskbarWeather.Parse([line, "Sunny"]);

        Assert.Equal(degrees, reading?.Temperature);
        Assert.Equal(fahrenheit, reading?.Fahrenheit);
        Assert.Equal("Sunny", reading?.Caption);
    }

    [Fact]
    public void ATaskbarShowingNoWeather_IsNoReading()
    {
        // Widgets showing a headline or a stock in its place.
        Assert.Null(TaskbarWeather.Parse(["Markets up 2%", "S&P 500"]));
        Assert.Null(TaskbarWeather.Parse([]));
        Assert.Equal(new TaskbarReading(9, false, null), TaskbarWeather.Parse(["9°C"]));
    }

    // ---- what the item shows ---------------------------------------------------------

    private static readonly DateTime Noon = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheTaskbarsWeather_IsShown_WithTheIconItsPictureIs()
    {
        var shown = WeatherService.Next(default, new TaskbarReading(16, false, "מעונן"), "CloudyV3", Noon, Noon, fahrenheit: true);

        Assert.Equal(new WeatherShown(new WeatherReading(16, false, "מעונן", "CloudyV3"), false), shown);
    }

    [Fact]
    public void WhileThePictureCannotBeSeen_TheIconToldBefore_IsKept()
    {
        var before = new WeatherShown(new WeatherReading(16, false, "Cloudy", "CloudyV3"), false);

        var shown = WeatherService.Next(before, new TaskbarReading(17, null, "Cloudy"), icon: null, Noon, Noon, fahrenheit: true);

        Assert.Equal(new WeatherReading(17, false, "Cloudy", "CloudyV3"), shown.Reading);
    }

    [Fact]
    public void WithNoUnitOnTheTaskbar_WindowsRegionsIsTaken()
    {
        var shown = WeatherService.Next(default, new TaskbarReading(61, null, null), null, Noon, Noon, fahrenheit: true);

        Assert.True(shown.Reading?.Fahrenheit);
        Assert.Equal("61°F", shown.Reading?.DegreesWithUnit);
    }

    [Fact]
    public void WithNoWeatherOnTheTaskbar_TheLastReadingStaysAWhile_ThenTheItemSaysSo()
    {
        var before = new WeatherShown(new WeatherReading(16, false, "Cloudy", "CloudyV3"), false);
        var later = Noon + WeatherService.UnavailableAfter;

        Assert.Equal(before, WeatherService.Next(before, null, null, Noon, later - TimeSpan.FromSeconds(1), false));
        Assert.Equal(new WeatherShown(null, true), WeatherService.Next(before, null, null, Noon, later, false));
    }

    [Fact]
    public void ATaskbarThatHasNeverShownTheWeather_SaysItIsNotAvailable()
    {
        Assert.Equal(new WeatherShown(null, true), WeatherService.Next(default, null, null, DateTime.MinValue, Noon, false));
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

    /// <summary>A third, a green square, for the test that draws an icon on the item, apart from the matching.</summary>
    private const string Square = """
        <svg width="72" height="72" viewBox="0 0 72 72" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M12 12H60V60H12Z" fill="#20C040"/>
        </svg>
        """;

    /// <summary>A second, a blue cloud-shaped bar, so the two can be told apart.</summary>
    private const string Cloud = """
        <svg width="72" height="72" viewBox="0 0 72 72" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M8 40C8 30 16 24 26 26C30 18 46 16 52 28C62 28 66 36 64 44C62 52 56 54 50 54H18C12 54 8 48 8 40Z" fill="url(#paint0_linear)"/>
        <defs>
        <linearGradient id="paint0_linear" x1="8" y1="18" x2="64" y2="54" gradientUnits="userSpaceOnUse">
        <stop stop-color="#E7F1FF"/>
        <stop offset="1" stop-color="#5582D3"/>
        </linearGradient>
        </defs>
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
    public void TheTaskbarsPicture_IsToldApart_AmongTheIconsRead()
    {
        WeatherIcons.Use("WindyV2", Sun);
        WeatherIcons.Use("FogV2", Cloud);
        var ground = Color.FromRgb(0xD4, 0xE0, 0xEE);

        Assert.Equal("WindyV2", WeatherIcons.Match(Taskbar(Sun, ground)));
        Assert.Equal("FogV2", WeatherIcons.Match(Taskbar(Cloud, ground)));

        // Something that is neither — a headline's photo, say — is not taken for either.
        var stranger = Taskbar(Sun, ground);
        for (var i = 0; i < stranger.Pixels.Length; i += 4)
        {
            (stranger.Pixels[i], stranger.Pixels[i + 2]) = (stranger.Pixels[i + 2], (byte)(255 - stranger.Pixels[i]));
        }

        Assert.Null(WeatherIcons.Match(stranger));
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

    [Fact]
    public void TheDistance_IsNoneForTheSamePicture_AndGrowsWithTheDifference()
    {
        byte[] a = [10, 20, 30, 255, 40, 50, 60, 255];
        byte[] b = [13, 24, 30, 255, 40, 50, 60, 255];

        Assert.Equal(0, WeatherIcons.Distance(a, a));
        Assert.Equal(Math.Sqrt(25.0 / 6), WeatherIcons.Distance(a, b), 6);
    }

    /// <summary>An icon as the taskbar would show it: 24 pixels, over its colour, as BGRA.</summary>
    private static TaskbarPicture Taskbar(string svg, Color ground)
    {
        byte[] pixels = [];
        var thread = new Thread(() =>
        {
            var icon = WeatherIcons.Parse(svg)!;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(ground), null, new Rect(0, 0, 24, 24));
                context.PushTransform(new ScaleTransform(24 / icon.Box.Width, 24 / icon.Box.Height));
                context.DrawDrawing(icon.Drawing);
                context.Pop();
            }

            var bitmap = new RenderTargetBitmap(24, 24, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            pixels = new byte[24 * 24 * 4];
            bitmap.CopyPixels(pixels, 24 * 4, 0);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return new TaskbarPicture(24, 24, pixels);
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
