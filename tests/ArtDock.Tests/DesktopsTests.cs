using System.Windows;
using ArtDock.Dock;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Covers the Task View item's desktops: reading Windows' list of them, naming them, the keys sent
/// to go between them, and where a window is drawn in a desktop's picture.
/// </summary>
public class DesktopsTests
{
    [Fact]
    public void TheIds_AreReadSixteenBytesAtATime_InOrder()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var ids = DesktopOrder.ParseIds([.. first.ToByteArray(), .. second.ToByteArray()]);

        Assert.Equal([first, second], ids);
    }

    [Fact]
    public void NoValue_OrAShortTail_ReadsAsNoDesktops()
    {
        Assert.Empty(DesktopOrder.ParseIds(null));
        Assert.Empty(DesktopOrder.ParseIds(new byte[15]));
        Assert.Single(DesktopOrder.ParseIds(new byte[20]));
    }

    [Fact]
    public void ADesktop_IsCalledByItsName_OrDesktopAndItsNumber()
    {
        Assert.Equal("Work", DesktopOrder.NameFor(" Work ", 2));
        Assert.Equal("Desktop 2", DesktopOrder.NameFor(null, 2));
        Assert.Equal("Desktop 3", DesktopOrder.NameFor("  ", 3));
    }

    [Theory]
    [InlineData(2, DesktopKeys.Right)]
    [InlineData(-3, DesktopKeys.Left)]
    public void Stepping_PressesTheArrowOnceADesktop_WithWinAndCtrlHeldRoundThem(int steps, ushort arrow)
    {
        var keys = DesktopKeys.Step(steps);

        Assert.Equal([(DesktopKeys.Windows, false), (DesktopKeys.Control, false)], keys.Take(2));
        Assert.Equal([(DesktopKeys.Control, true), (DesktopKeys.Windows, true)], keys.TakeLast(2));
        var presses = keys.Skip(2).SkipLast(2).ToList();
        Assert.Equal(Math.Abs(steps) * 2, presses.Count);
        Assert.All(presses, key => Assert.Equal(arrow, key.Key));
    }

    [Fact]
    public void NoStep_SendsNothing() => Assert.Empty(DesktopKeys.Step(0));

    [Fact]
    public void EveryKeySent_IsLetGoOf()
    {
        // A key left down would be the user's Win or Ctrl stuck down after a click on a card.
        foreach (var keys in new[] { DesktopKeys.Step(4), DesktopKeys.Step(-1), DesktopKeys.New(), DesktopKeys.Close() })
        {
            foreach (var key in keys.Select(key => key.Key).Distinct())
            {
                Assert.Equal(keys.Count(k => k.Key == key && !k.Up), keys.Count(k => k.Key == key && k.Up));
            }
        }
    }

    [Fact]
    public void OnlyTheArrowsAndTheWindowsKey_AreSentAsExtended()
    {
        // Ctrl marked extended is the right-hand Ctrl, and a letter or F4 marked so is no key at all.
        Assert.True(DesktopKeys.IsExtended(DesktopKeys.Left));
        Assert.True(DesktopKeys.IsExtended(DesktopKeys.Right));
        Assert.True(DesktopKeys.IsExtended(DesktopKeys.Windows));
        Assert.False(DesktopKeys.IsExtended(DesktopKeys.Control));
        Assert.False(DesktopKeys.IsExtended(DesktopKeys.D));
        Assert.False(DesktopKeys.IsExtended(DesktopKeys.F4));
    }

    [Fact]
    public void AWindow_IsDrawnInThePicture_AsItIsOnTheScreen()
    {
        var screen = new Int32Rect(1920, 0, 1920, 1080);
        var picture = new Int32Rect(10, 20, 240, 135);

        // The right half of the screen, on a display to the right of the main one.
        var placed = DesktopPicture.Place(picture, screen, new Int32Rect(2880, 0, 960, 1080));

        Assert.Equal(new Int32Rect(130, 20, 120, 135), placed);
    }

    [Fact]
    public void AWindowPartlyOffTheScreen_ReachesPastThePicture_ForTheCallerToCut()
    {
        var placed = DesktopPicture.Place(new Int32Rect(0, 0, 192, 108), new Int32Rect(0, 0, 1920, 1080), new Int32Rect(-8, -8, 1936, 1096));

        Assert.True(placed.X < 0 && placed.Y < 0);
        Assert.True(placed.X + placed.Width > 192);
    }

    [Fact]
    public void ADesktopsCard_IsTheSame_WhileItsWindowsAreTheSame()
    {
        // The panel draws its cards again only when they change, and the windows come in a new
        // list every time they are read.
        var screen = new Int32Rect(0, 0, 1920, 1080);
        var id = Guid.NewGuid();
        PreviewDesktop Read(params DesktopWindow[] windows) => new(id, 0, true, false, null, screen, [.. windows]);
        var window = new DesktopWindow(42, new Int32Rect(0, 0, 800, 600));

        Assert.Equal(Read(window), Read(window));
        Assert.NotEqual(Read(window), Read(window with { Bounds = new Int32Rect(10, 0, 800, 600) }));
        Assert.NotEqual(Read(window), Read());
    }
}
