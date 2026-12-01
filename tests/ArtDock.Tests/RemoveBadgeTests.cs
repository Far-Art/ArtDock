using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Covers the bin drawn on an icon pulled far enough off the dock to be removed: off unless asked
/// for, and drawn when it is.
/// </summary>
public class RemoveBadgeTests
{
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

    private static BitmapSource Square()
    {
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xD7;
            pixels[i + 1] = 0x78;
            pixels[i + 3] = 0xFF;
        }

        var image = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Pbgra32, null, pixels, 64 * 4);
        image.Freeze();
        return image;
    }

    private static byte[] Drawn(double removeBadge, DockItem? item = null)
    {
        var visual = new DockItemVisual(item ?? new DockItem { Id = "app", Label = "App" }, 64) { RemoveBadge = removeBadge };
        visual.Measure(new Size(64, 64));
        visual.Arrange(new Rect(0, 0, 64, 64));

        var target = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = new byte[64 * 64 * 4];
        target.CopyPixels(pixels, 64 * 4, 0);
        return pixels;
    }

    [Fact]
    public void AnIcon_HasNoBin() => OnStaThread(() =>
    {
        var visual = new DockItemVisual(new DockItem { Id = "app", Label = "App" }, 64);

        Assert.Equal(0, visual.RemoveBadge);
    });

    [Fact]
    public void ABin_IsDrawnWhenAskedFor() => OnStaThread(() =>
    {
        Assert.NotEqual(Drawn(0), Drawn(1));
    });

    [Fact]
    public void TheBin_IsOnRed() => OnStaThread(() =>
    {
        static bool IsRed(byte[] pbgra, int at) =>
            pbgra[at + 3] == 0xFF && pbgra[at + 2] > 0xB0 && pbgra[at + 1] < 0x50 && pbgra[at] < 0x50;

        var with = Drawn(1);
        var without = Drawn(0);
        var red = Enumerable.Range(0, 64 * 64).Count(i => IsRed(with, i * 4));

        Assert.Equal(0, Enumerable.Range(0, 64 * 64).Count(i => IsRed(without, i * 4)));
        Assert.True(red > 50, $"{red} red pixels");
    });

    [Fact]
    public void AFilesType_GivesWayToTheBin() => OnStaThread(() =>
    {
        var icon = Square();
        DockItem File(string? type) => new() { Id = "file", Label = "File", Icon = icon, TypeLabel = type };

        Assert.NotEqual(Drawn(0, File(null)), Drawn(0, File("PDF")));
        Assert.Equal(Drawn(1, File(null)), Drawn(1, File("PDF")));
    });
}
