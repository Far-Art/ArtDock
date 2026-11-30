using System.Runtime.ExceptionServices;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the colour laid over the icons: that it recolours the icon in the colour's hue at the
/// icon's own lightness, keeps its outline, is laid on as strongly as asked, and is off on a new dock.
/// </summary>
public class IconOverlayTests
{
    private static readonly Color Red = Color.FromRgb(0xFF, 0x00, 0x00);

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>A blue picture, opaque inside a margin and clear outside it.</summary>
    private static BitmapSource Square(int size = 64, int margin = 8)
    {
        var pixels = new byte[size * size * 4];
        for (var y = margin; y < size - margin; y++)
        {
            for (var x = margin; x < size - margin; x++)
            {
                var at = ((y * size) + x) * 4;
                pixels[at] = 0xD7;
                pixels[at + 1] = 0x78;
                pixels[at + 2] = 0x00;
                pixels[at + 3] = 0xFF;
            }
        }

        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        image.Freeze();
        return image;
    }

    private static byte[] Pixels(BitmapSource image)
    {
        var bgra = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(bgra, image.PixelWidth * 4, 0);
        return bgra;
    }

    private static double Lum(double r, double g, double b) => (0.3 * r) + (0.59 * g) + (0.11 * b);

    /// <summary>A premultiplied BGRA pixel's own colour, 0 to 1.</summary>
    private static (double R, double G, double B) Own(byte[] pbgra, int at)
    {
        var a = pbgra[at + 3] / 255.0;
        return (pbgra[at + 2] / 255.0 / a, pbgra[at + 1] / 255.0 / a, pbgra[at] / 255.0 / a);
    }

    [Fact]
    public void AtFullStrength_TheIconIsRecoloured_KeepingItsLightnessAndAlpha()
    {
        // Opaque blue, half-covered blue (premultiplied), and clear.
        byte[] pixels = [0xD7, 0x78, 0x00, 0xFF, 0x6B, 0x3C, 0x00, 0x80, 0, 0, 0, 0];
        var before = (Own(pixels, 0), Own(pixels, 4));

        IconOverlay.Mix(pixels, Red, 1);

        foreach (var (at, was) in new[] { (0, before.Item1), (4, before.Item2) })
        {
            var now = Own(pixels, at);
            Assert.True(now.R > now.G && Math.Abs(now.G - now.B) < 0.01, $"not red: {now}");
            Assert.Equal(Lum(was.R, was.G, was.B), Lum(now.R, now.G, now.B), 1);
        }

        Assert.Equal(0xFF, pixels[3]);
        Assert.Equal(0x80, pixels[7]);
        Assert.True(pixels[4] <= 0x80 && pixels[5] <= 0x80 && pixels[6] <= 0x80);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, pixels[8..12]);
    }

    [Fact]
    public void AtHalfStrength_TheIconIsHalfwayToRecoloured()
    {
        byte[] original = [0xD8, 0x78, 0x00, 0xFF];
        var full = (byte[])original.Clone();
        var half = (byte[])original.Clone();

        IconOverlay.Mix(full, Red, 1);
        IconOverlay.Mix(half, Red, 0.5);

        for (var i = 0; i < 3; i++)
        {
            Assert.InRange(half[i], ((original[i] + full[i]) / 2) - 1, ((original[i] + full[i]) / 2) + 1);
        }

        Assert.Equal(0xFF, half[3]);
    }

    [Fact]
    public void Recolouring_KeepsTheIconsShading_InTheColoursHue()
    {
        // A mid grey and a light grey become reds as light as each was.
        var mid = IconOverlay.Recolour((0.5, 0.5, 0.5), (1, 0, 0));
        var light = IconOverlay.Recolour((0.8, 0.8, 0.8), (1, 0, 0));

        Assert.Equal(0.5, Lum(mid.R, mid.G, mid.B), 6);
        Assert.Equal(0.8, Lum(light.R, light.G, light.B), 6);
        Assert.True(mid.R > mid.G && mid.G == mid.B);
        Assert.True(light.R > light.G && light.G == light.B);
    }

    [Fact]
    public void WhiteAndBlack_StayWhiteAndBlack()
    {
        foreach (var (grey, expected) in new[] { (1.0, 1.0), (0.0, 0.0) })
        {
            var (r, g, b) = IconOverlay.Recolour((grey, grey, grey), (1, 0, 0));
            Assert.Equal(expected, r, 9);
            Assert.Equal(expected, g, 9);
            Assert.Equal(expected, b, 9);
        }
    }

    [Fact]
    public void TheOverlaidPicture_KeepsTheIconsSizeAndOutline() => OnStaThread(() =>
    {
        var icon = Square();
        var overlaid = new IconOverlay(Red, 1).Lay(icon);

        Assert.NotNull(overlaid);
        Assert.Equal(icon.PixelWidth, overlaid.PixelWidth);
        Assert.Equal(icon.PixelHeight, overlaid.PixelHeight);

        var before = Pixels(icon);
        var after = Pixels(overlaid);
        for (var i = 3; i < before.Length; i += 4)
        {
            Assert.Equal(before[i], after[i]);
        }
    });

    [Fact]
    public void AnOverlay_IsWorkedOutOnce_AndAgainOnlyForANewOne() => OnStaThread(() =>
    {
        var icon = Square();

        var first = new IconOverlay(Red, 0.5).Over(icon);
        Assert.NotSame(icon, first);
        Assert.Same(first, new IconOverlay(Red, 0.5).Over(icon));
        Assert.NotSame(first, new IconOverlay(Red, 0.6).Over(icon));
    });

    [Fact]
    public void NoStrength_LeavesTheIconAsItIs() => OnStaThread(() =>
    {
        var icon = Square();

        Assert.Same(icon, new IconOverlay(Red, 0).Over(icon));
    });

    [Fact]
    public void TheDock_DrawsTheIconInTheColour() => OnStaThread(() =>
    {
        var visual = new DockItemVisual(new DockItem { Id = "app", Label = "App", Icon = Square() }, 64)
        {
            Overlay = new IconOverlay(Red, 1)
        };
        visual.Measure(new Size(64, 64));
        visual.Arrange(new Rect(0, 0, 64, 64));

        var target = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var middle = Pixels(target)[(((32 * 64) + 32) * 4)..((((32 * 64) + 32) * 4) + 4)];

        byte[] expected = [0xD7, 0x78, 0x00, 0xFF];
        IconOverlay.Mix(expected, Red, 1);
        Assert.Equal(expected, middle);
    });

    [Fact]
    public void ANewDock_HasNoOverlay()
    {
        var settings = new DockSettings();

        Assert.False(settings.IconColorOverlay);
        Assert.Null(settings.IconOverlay);

        // Turned on, it recolours the icons wholly.
        Assert.Equal(1, settings.IconOverlayStrength);

        // A file from before the overlay reads the same.
        WithFolder(dir =>
        {
            var path = Path.Combine(dir, "before.json");
            File.WriteAllText(path, """{ "BaseSize": 44 }""");
            Assert.Null(SettingsStore.Import(path).IconOverlay);
        });
    }

    [Fact]
    public void TheOverlay_IsTheColourAtItsStrength_AndKeptByACopy()
    {
        var settings = new DockSettings
        {
            IconColorOverlay = true,
            IconOverlayColor = "#FF0000",
            IconOverlayStrength = 0.25
        };

        Assert.Equal(new IconOverlay(Red, 0.25), settings.IconOverlay);
        Assert.Equal(settings.IconOverlay, settings.Clone().IconOverlay);

        WithFolder(dir =>
        {
            var path = Path.Combine(dir, "saved.json");
            SettingsStore.Export(settings, path);
            Assert.Equal(settings.IconOverlay, SettingsStore.Import(path).IconOverlay);
        });
    }

    private static readonly Color Blue = Color.FromRgb(0x00, 0x00, 0xFF);

    [Fact]
    public void TheBarsColour_IsItsColour_OrWhereAlongItsGradientAPointFalls()
    {
        // One colour: that colour, opaque, anywhere.
        Assert.Equal(Red, BarPalette.ColorAt(Color.FromArgb(0x40, 0xFF, 0, 0), null, 0.5, 0, BarPalette.GradientShape.Linear, 10, 5, 100, 20));

        // Left to right: the start at the left, the end at the right, halfway in the middle.
        Color At(double x, double midpoint = 0.5) =>
            BarPalette.ColorAt(Red, Blue, midpoint, 0, BarPalette.GradientShape.Linear, x, 10, 100, 20);
        Assert.Equal(Red, At(0));
        Assert.Equal(Blue, At(100));
        Assert.Equal(Color.FromRgb(0x80, 0, 0x80), At(50));

        // The midpoint moves where they meet half and half.
        Assert.Equal(Color.FromRgb(0x80, 0, 0x80), At(25, midpoint: 0.25));

        // Top to bottom: the same colour all along a row.
        Assert.Equal(
            BarPalette.ColorAt(Red, Blue, 0.5, 90, BarPalette.GradientShape.Linear, 5, 10, 100, 20),
            BarPalette.ColorAt(Red, Blue, 0.5, 90, BarPalette.GradientShape.Linear, 95, 10, 100, 20));

        // A circle: the start in the middle, nearer the end towards the ends.
        Assert.Equal(Red, BarPalette.ColorAt(Red, Blue, 0.5, 0, BarPalette.GradientShape.Circle, 50, 10, 100, 20));
        var nearEnd = BarPalette.ColorAt(Red, Blue, 0.5, 0, BarPalette.GradientShape.Circle, 98, 10, 100, 20);
        Assert.True(nearEnd.B > nearEnd.R, $"not towards the end: {nearEnd}");
    }

    [Fact]
    public void TakingTheBarsColour_ColoursEachIconWhereItStands() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics { BaseSize = 50, MaxSize = 70, Gap = 8 });
        bar.SetItems([new DockItem { Id = "a", Label = "A" }, new DockItem { Id = "b", Label = "B" }, new DockItem { Id = "c", Label = "C" }]);
        bar.SetBarAppearance("#FF0000", 1, "#0000FF", angle: 0.0);
        bar.IconOverlay = new IconOverlay(Colors.Lime, 1);

        // Its own colour, everywhere, until told to take the bar's.
        var visuals = bar.Children.OfType<DockItemVisual>().ToList();
        Assert.All(visuals, visual => Assert.Equal(Colors.Lime, visual.Overlay!.Color));

        bar.IconOverlayFromBar = true;
        var (first, middle, last) = (visuals[0].Overlay!.Color, visuals[1].Overlay!.Color, visuals[2].Overlay!.Color);
        Assert.True(first.R > first.B, $"the first icon is not red-ward: {first}");
        Assert.True(last.B > last.R, $"the last icon is not blue-ward: {last}");
        Assert.InRange(Math.Abs(middle.R - middle.B), 0, 2);
        Assert.All(visuals, visual => Assert.Equal(1, visual.Overlay!.Strength));

        // And follows the bar's paint.
        bar.SetBarAppearance("#00FF00", 1);
        Assert.All(visuals, visual => Assert.Equal(Colors.Lime, visual.Overlay!.Color));
        Assert.Equal(Colors.Lime, bar.OverlayOf("b")!.Color);
    });

    [Fact]
    public void APreset_KeepsTheIconsOverlay_AndPutsItBack()
    {
        var look = new DockSettings
        {
            IconColorOverlay = true,
            IconOverlayColor = "#FF0000",
            IconOverlayStrength = 0.75
        };
        var preset = AppearancePreset.Of(look);

        var other = new DockSettings();
        preset.ApplyTo(other);
        Assert.Equal(new IconOverlay(Red, 0.75), other.IconOverlay);
        Assert.False(other.IconOverlayFromBar);

        // Taking the bar's colour, the preset keeps that rather than a colour of its own.
        look.IconOverlayFromBar = true;
        var fromBar = AppearancePreset.Of(look);
        Assert.True(fromBar.IconOverlayFromBar);
        Assert.Null(fromBar.IconOverlayColor);
        fromBar.ApplyTo(other);
        Assert.True(other.IconOverlayFromBar);

        // A look without the overlay turns it off, and is the same look whatever colour it was left at.
        var off = new DockSettings { IconOverlayColor = "#FF0000" };
        var plain = AppearancePreset.Of(off);
        Assert.Equal(plain, AppearancePreset.Of(new DockSettings { IconOverlayColor = "#00FF00" }));
        plain.ApplyTo(other);
        Assert.Null(other.IconOverlay);
    }

    [Fact]
    public void APresetFromBeforeTheOverlay_LeavesItAsItIs()
    {
        var settings = new DockSettings { IconColorOverlay = true, IconOverlayColor = "#FF0000" };

        new AppearancePreset { Color = "#112233", Opacity = 0.5, Blur = true, Gradient = false }.ApplyTo(settings);
        AppearancePreset.OfColor("#445566").ApplyTo(settings);

        Assert.Equal(Red, settings.IconOverlay!.Color);
    }

    private static void WithFolder(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            body(dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
