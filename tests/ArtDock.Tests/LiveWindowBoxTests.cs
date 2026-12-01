using System.Windows;
using ArtDock.Controls;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers where a running app's live window goes in its item: Windows draws it over anything in its
/// rectangle, so it must never reach the app's icon on the corner — whatever the window's shape.
/// </summary>
public class LiveWindowBoxTests
{
    private static readonly Rect Square = new(4, 4, 42, 42);
    private static readonly Rect Badge = ThumbnailBadge.In(Square, ThumbnailBadge.Place.Default);

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 1080)]
    [InlineData(1000, 1000)]
    [InlineData(800, 1600)]
    [InlineData(160, 28)]
    public void TheWindow_StaysAboveTheBadge_AndInsideTheSquare(double width, double height)
    {
        var box = LiveWindowBoxOf(width, height);

        Assert.True(box.Bottom < Badge.Top, $"{box} reaches the badge at {Badge.Top}");
        Assert.True(box.Left >= Square.Left - 1e-9 && box.Right <= Square.Right + 1e-9);
        Assert.True(box.Top >= Square.Top - 1e-9);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(800, 1600)]
    public void TheWindow_KeepsItsShape_AcrossTheMiddle(double width, double height)
    {
        var box = LiveWindowBoxOf(width, height);

        Assert.Equal(width / height, box.Width / box.Height, 6);
        Assert.Equal(Square.X + (Square.Width / 2), box.X + (box.Width / 2), 6);
    }

    [Fact]
    public void AWideWindow_KeepsTheSquaresWidth_AndRisesInstead()
    {
        var box = LiveWindowBoxOf(1920, 1080);

        Assert.Equal(Square.Width, box.Width, 6);
        Assert.True(box.Top + (box.Height / 2) < Square.Top + (Square.Height / 2));
    }

    private static Rect LiveWindowBoxOf(double width, double height) =>
        DockItemVisual.LiveWindowBox(Square, Badge, new Size(width, height));
}
