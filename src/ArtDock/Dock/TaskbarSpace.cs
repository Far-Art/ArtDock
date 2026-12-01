using System.Windows;

namespace ArtDock.Dock;

/// <summary>
/// An auto-hiding taskbar at the bottom of the dock's display: the room the dock keeps clear for
/// it, and whether it is coming up.
/// </summary>
/// <remarks>
/// <para>
/// A taskbar that shows takes its strip out of the work area, and the dock rests above the work
/// area. One that hides does not, so the dock rested where the taskbar comes up, and the two took
/// turns on top of each other (reported 2026-12-01). The dock keeps the taskbar's height clear
/// either way now, so both can be up at once.
/// </para>
/// <para>
/// Read off the taskbar's window, which keeps its full height while hidden: Windows leaves it
/// all but below the display, two pixels showing — measured here, <c>(0,1438)–(2560,1486)</c> on a
/// 1440-pixel display at 100%, and 72 pixels tall with two showing on the 4K one at 150%.
/// </para>
/// <para>
/// All in physical pixels: the display, its work area and the taskbar's window as Windows gives
/// them. <see cref="Rect.Empty"/> for no taskbar on the display.
/// </para>
/// </remarks>
public static class TaskbarSpace
{
    /// <summary>
    /// How much more of the display's bottom the dock keeps clear than the work area already
    /// does: an auto-hiding taskbar's height, and 0 for one that shows, which the work area
    /// leaves out already, or for none at the bottom.
    /// </summary>
    public static double Reserve(Rect display, Rect workArea, Rect taskbar)
    {
        if (!IsAtBottom(display, taskbar) || workArea.IsEmpty)
        {
            return 0;
        }

        return Math.Max(0, workArea.Bottom - (display.Bottom - taskbar.Height));
    }

    /// <summary>
    /// True while an auto-hiding taskbar at the bottom of the display is coming up or up: more
    /// of it shows than the sliver Windows leaves of one that is hidden.
    /// </summary>
    /// <remarks>
    /// An eighth of its height, rather than the two pixels seen: the sliver is Windows' to
    /// choose, and an eighth is a frame or two into the taskbar's slide.
    /// </remarks>
    public static bool IsComingUp(Rect display, Rect workArea, Rect taskbar) =>
        Reserve(display, workArea, taskbar) > 0
        && display.Bottom - taskbar.Top > taskbar.Height / 8;

    /// <summary>
    /// True when <paramref name="taskbar"/> lies along the display's bottom, shown or hidden
    /// below it — a taskbar wider than it is tall, across the display, whose top is in the
    /// display's lower half and whose bottom is at or below the display's.
    /// </summary>
    private static bool IsAtBottom(Rect display, Rect taskbar) =>
        !display.IsEmpty
        && !taskbar.IsEmpty
        && taskbar.Width > taskbar.Height
        && taskbar.Left < display.Right
        && taskbar.Right > display.Left
        && taskbar.Top > display.Top + (display.Height / 2)
        && taskbar.Top <= display.Bottom
        && taskbar.Bottom >= display.Bottom - 1;
}
