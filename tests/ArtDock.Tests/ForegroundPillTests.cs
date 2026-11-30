using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Covers the dot under the app in front drawn out into a pill: the way there and back, and how
/// long it is drawn.
/// </summary>
public class ForegroundPillTests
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

    /// <summary>A new icon starts where its item is, with nothing to move.</summary>
    [Fact]
    public void ANewIcon_StartsAsItsItemIs() => OnStaThread(() =>
    {
        var front = new DockItemVisual(new DockItem { Id = "a", Label = "A", IsRunning = true, IsForeground = true }, 64);
        var behind = new DockItemVisual(new DockItem { Id = "b", Label = "B", IsRunning = true }, 64);

        Assert.Equal(1, front.Pill);
        Assert.False(front.IsPillMoving);
        Assert.Equal(0, behind.Pill);
        Assert.False(behind.IsPillMoving);
    });

    /// <summary>
    /// Coming to the front draws the dot out over a few frames, and leaving it takes it back the
    /// same way — from wherever it stands, when it turns round on the way.
    /// </summary>
    [Fact]
    public void TheDot_GoesToThePillAndBackOverTime() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "a", Label = "A", IsRunning = true };
        var visual = new DockItemVisual(item, 64);

        item.IsForeground = true;
        Assert.True(visual.IsPillMoving);
        Assert.True(visual.AdvancePill(50, instant: false));
        Assert.InRange(visual.Pill, 0.1, 0.4);

        // Turned round part-way: it goes back from there, not from the end.
        item.IsForeground = false;
        var turned = visual.Pill;
        Assert.True(visual.AdvancePill(16, instant: false));
        Assert.True(visual.Pill < turned);

        for (var i = 0; i < 100 && visual.AdvancePill(16, instant: false); i++)
        {
        }

        Assert.Equal(0, visual.Pill);
        Assert.False(visual.IsPillMoving);
    });

    /// <summary>Under reduced motion it is there in one step.</summary>
    [Fact]
    public void ReducedMotion_TakesOneStep() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "a", Label = "A", IsRunning = true };
        var visual = new DockItemVisual(item, 64);

        item.IsForeground = true;
        Assert.True(visual.AdvancePill(0, instant: true));
        Assert.Equal(1, visual.Pill);
        Assert.False(visual.AdvancePill(16, instant: false));
    });

    /// <summary>An app that is not running has no pill, whatever was last heard of the front.</summary>
    [Fact]
    public void NotRunning_HasNoPill() => OnStaThread(() =>
    {
        var visual = new DockItemVisual(new DockItem { Id = "a", Label = "A", IsForeground = true }, 64);

        Assert.Equal(0, visual.Pill);
    });

    /// <summary>
    /// The dot keeps its height and grows to both sides of its centre: the pill is wider than the
    /// dot, no taller, and level about the same middle.
    /// </summary>
    [Fact]
    public void ThePill_IsTheDotDrawnOutSideways() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "a", Label = "A", IsRunning = true };
        var dot = Inked(item, pill: 0);
        var pill = Inked(item, pill: 1);

        Assert.Equal(dot.Height, pill.Height);
        Assert.Equal(dot.Top, pill.Top);
        Assert.True(pill.Width >= dot.Width + 8, $"dot {dot.Width} px wide, pill {pill.Width} px");
        Assert.Equal(dot.Left + dot.Right, pill.Left + pill.Right);
    });

    /// <summary>The rows and columns a dot drawn at the middle of a 40 px picture puts any ink in.</summary>
    private static (int Left, int Top, int Right, int Bottom, int Width, int Height) Inked(DockItem item, double pill)
    {
        const int size = 40;
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            DockBar.DrawDot(context, new Point(size / 2.0, size / 2.0), item, pill);
        }

        var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        target.Render(drawing);
        var pixels = new byte[size * size * 4];
        target.CopyPixels(pixels, size * 4, 0);

        int left = size, top = size, right = -1, bottom = -1;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (pixels[(((y * size) + x) * 4) + 3] == 0)
                {
                    continue;
                }

                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }

        return (left, top, right, bottom, right - left + 1, bottom - top + 1);
    }
}
