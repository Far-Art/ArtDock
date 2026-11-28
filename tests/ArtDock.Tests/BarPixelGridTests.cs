using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Holds the resting bar to the display's pixels: its four edges on whole device pixels, and
/// its rim a whole number of them wide.
/// </summary>
/// <remarks>
/// A straight edge between two pixels is drawn across both, so a rim one pixel wide came out
/// two wide at under half its strength — and the shadow's room under the bar, 42.44 DIPs, kept
/// the bar's bottom off the grid at every scale. What it looks like is for the eye; that the
/// edges are whole numbers is for here.
/// </remarks>
public class BarPixelGridTests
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

    /// <summary>Runs the dispatcher until something has happened, or two seconds.</summary>
    private static void Pump(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var until = DateTime.UtcNow.AddSeconds(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) =>
        {
            if (done() || DateTime.UtcNow > until)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };

        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Sizes that put every edge of the bar at a fraction of a pixel, left alone.</summary>
    private static DockMetrics Fractional() => new() { BaseSize = 50.3, MaxSize = 70.4, Gap = 8.2, PaddingX = 14.3 };

    private static DockItem[] Pins(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new DockItem { Id = $"p{i}", Label = $"P{i}" })];

    /// <summary>A dock in a window of its own, never shown, and laid out.</summary>
    private static (HwndSource Host, DockBar Bar) Hosted(DockMetrics metrics, int pins)
    {
        var bar = new DockBar(metrics);
        bar.SetItems(Pins(pins));

        var size = bar.PreferredSize();
        var host = new HwndSource(new HwndSourceParameters("ArtDock.Tests.PixelGrid")
        {
            WindowStyle = unchecked((int)0x8000_0000),
            PositionX = 100,
            PositionY = 100,
            Width = (int)Math.Ceiling(size.Width),
            Height = (int)Math.Ceiling(size.Height)
        })
        {
            RootVisual = bar
        };

        bar.Measure(size);
        bar.Arrange(new Rect(size));
        bar.UpdateLayout();
        return (host, bar);
    }

    private static void AssertWhole(double pixels, string edge) =>
        Assert.True(
            Math.Abs(pixels - Math.Round(pixels)) < 1e-6,
            $"the bar's {edge} is at {pixels} device pixels, between two of them");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    public void AtRest_TheBarsEdgesStandOnWholePixels(int pins) => OnStaThread(() =>
    {
        var (host, bar) = Hosted(Fractional(), pins);
        using (host)
        {
            Pump(() => !bar.RenderedBarRect.IsEmpty);

            var scale = host.CompositionTarget.TransformToDevice.M11;
            var rect = bar.BarRect;

            AssertWhole(rect.Left * scale, "left");
            AssertWhole(rect.Right * scale, "right");
            AssertWhole(rect.Top * scale, "top");
            AssertWhole(rect.Bottom * scale, "bottom");

            // Moved to the pixels, not resized: each edge within half a pixel of where the
            // metrics alone would put it.
            var metrics = bar.Metrics;
            Assert.InRange(rect.Height, metrics.BarHeight - (1 / scale), metrics.BarHeight + (1 / scale));
            var resting = pins > 0 ? new DockLayout(metrics).RestingWidth(pins) : rect.Width;
            Assert.InRange(rect.Width, resting - (1 / scale), resting + (1 / scale));
        }
    });

    /// <summary>
    /// In no window there are no pixels, and the bar is where its metrics put it — which every
    /// test of the geometry relies on.
    /// </summary>
    [Fact]
    public void InNoWindow_TheBarIsLeftWhereItsMetricsPutIt() => OnStaThread(() =>
    {
        var metrics = Fractional();
        var bar = new DockBar(metrics);
        bar.SetItems(Pins(4));

        var size = bar.PreferredSize();
        bar.Measure(size);
        bar.Arrange(new Rect(size));
        bar.UpdateLayout();

        Assert.Equal(metrics.BarHeight, bar.BarRect.Height, 9);
        Assert.Equal(new DockLayout(metrics).RestingWidth(4), bar.BarRect.Width, 9);
    });

    /// <summary>
    /// A DIP to the nearest whole pixel, never less than one, and halfway to the wider: one
    /// pixel up to 125%, two from 150%.
    /// </summary>
    [Theory]
    [InlineData(1.0, 1)]
    [InlineData(1.25, 1)]
    [InlineData(1.5, 2)]
    [InlineData(1.75, 2)]
    [InlineData(2.0, 2)]
    [InlineData(2.5, 3)]
    [InlineData(3.0, 3)]
    [InlineData(0.5, 1)]
    [InlineData(double.NaN, 1)]
    public void TheRim_IsAWholeNumberOfPixelsWide(double scale, double pixels)
    {
        Assert.Equal(pixels, BarOutline.RimWidth(scale));
    }
}
