using System.Windows;
using ArtDock.Dock;

namespace ArtDock.Tests;

/// <summary>
/// Covers the room the dock keeps for an auto-hiding taskbar, and telling that taskbar coming up
/// — against this machine's displays and taskbars as measured on 2026-12-01: the main display at
/// 100% with a 48-pixel taskbar, the 4K one to its left at 150% with a 72-pixel one, both hidden
/// with two pixels showing.
/// </summary>
public class TaskbarSpaceTests
{
    private static readonly Rect Main = new(0, 0, 2560, 1440);

    private static readonly Rect MainHidden = new(0, 1438, 2560, 48);

    private static readonly Rect MainShown = new(0, 1392, 2560, 48);

    private static readonly Rect Wide = new(-3840, 8, 3840, 2160);

    private static readonly Rect WideHidden = new(-3840, 2166, 3840, 72);

    [Fact]
    public void An_auto_hiding_taskbar_has_its_height_kept_hidden_or_up()
    {
        Assert.Equal(48, TaskbarSpace.Reserve(Main, Main, MainHidden));
        Assert.Equal(48, TaskbarSpace.Reserve(Main, Main, MainShown));
        Assert.Equal(72, TaskbarSpace.Reserve(Wide, Wide, WideHidden));
    }

    /// <summary>One that shows is out of the work area already, and nothing more is kept.</summary>
    [Fact]
    public void A_taskbar_that_shows_needs_nothing_more()
    {
        var work = new Rect(0, 0, 2560, 1392);

        Assert.Equal(0, TaskbarSpace.Reserve(Main, work, MainShown));
        Assert.False(TaskbarSpace.IsComingUp(Main, work, MainShown));
    }

    [Fact]
    public void No_taskbar_or_one_elsewhere_needs_nothing()
    {
        Assert.Equal(0, TaskbarSpace.Reserve(Main, Main, Rect.Empty));

        // At the top, hidden above the display with two pixels showing.
        Assert.Equal(0, TaskbarSpace.Reserve(Main, Main, new Rect(0, -46, 2560, 48)));

        // Down the left side.
        Assert.Equal(0, TaskbarSpace.Reserve(Main, Main, new Rect(-46, 0, 48, 1440)));

        // The other display's.
        Assert.Equal(0, TaskbarSpace.Reserve(Main, Main, WideHidden));
    }

    [Fact]
    public void Hidden_it_is_not_coming_up_and_on_its_way_it_is()
    {
        Assert.False(TaskbarSpace.IsComingUp(Main, Main, MainHidden));
        Assert.False(TaskbarSpace.IsComingUp(Wide, Wide, WideHidden));

        Assert.True(TaskbarSpace.IsComingUp(Main, Main, new Rect(0, 1428, 2560, 48)));
        Assert.True(TaskbarSpace.IsComingUp(Main, Main, MainShown));
        Assert.True(TaskbarSpace.IsComingUp(Wide, Wide, new Rect(-3840, 2150, 3840, 72)));
    }
}
