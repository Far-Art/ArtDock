using System.Runtime.InteropServices;

namespace ArtDock.Interop;

/// <summary>
/// The taskbars, as windows in the z-order: what the dock is kept above, set to float or not.
/// </summary>
/// <remarks>
/// <para>
/// The main display's is <c>Shell_TrayWnd</c>, every other display's a
/// <c>Shell_SecondaryTrayWnd</c> of its own, all top-level windows of Explorer's in the topmost
/// band. Each puts itself at the top of that band when it comes forward — clicked, or an
/// auto-hiding one sliding up — so a dock that was over it is under it until it is put back.
/// </para>
/// <para>
/// Found by class and matched to a display by the monitor Windows puts it on, nearest rather than
/// within: an auto-hiding taskbar, out of the way, lies all but off its display's edge.
/// </para>
/// </remarks>
internal static class Taskbars
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")]
    private static extern nint FindWindowEx(nint parent, nint childAfter, string className, string? windowName);

    private static readonly string[] Classes = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// <summary>
    /// The taskbar on the display <paramref name="window"/> is on, or 0 when that display has
    /// none — Windows' taskbars shown on the main display only, say.
    /// </summary>
    /// <param name="window">The window whose display is meant: the dock's.</param>
    /// <param name="last">
    /// The taskbar this last found, which is asked first and kept up to date: this runs on the
    /// dock's every look at the pointer, and the taskbar changes only when Explorer restarts or
    /// the dock changes display.
    /// </param>
    public static nint On(nint window, ref nint last)
    {
        var monitor = NativeMethods.MonitorFromWindow(window, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == 0)
        {
            return 0;
        }

        if (last != 0 && IsTaskbarOn(last, monitor))
        {
            return last;
        }

        last = Find(monitor);
        return last;
    }

    /// <summary>
    /// Where the taskbar of the display at <paramref name="display"/> is, in physical pixels — the
    /// whole window, a hidden one's included — or <see cref="System.Windows.Rect.Empty"/> when that
    /// display has none.
    /// </summary>
    /// <param name="display">The display's bounds, in physical pixels.</param>
    /// <param name="last">The taskbar this last found, asked first — see <see cref="On"/>.</param>
    /// <remarks>
    /// By the display rather than by a window: the dock is placed for the display it is being sent
    /// to, which need not be the one it is on yet.
    /// </remarks>
    public static System.Windows.Rect RectOn(System.Windows.Rect display, ref nint last)
    {
        if (display.IsEmpty)
        {
            return System.Windows.Rect.Empty;
        }

        var bounds = new NativeMethods.NativeRect
        {
            Left = (int)Math.Round(display.Left),
            Top = (int)Math.Round(display.Top),
            Right = (int)Math.Round(display.Right),
            Bottom = (int)Math.Round(display.Bottom)
        };

        var monitor = NativeMethods.MonitorFromRect(ref bounds, NativeMethods.MONITOR_DEFAULTTONULL);
        if (monitor == 0)
        {
            return System.Windows.Rect.Empty;
        }

        var taskbar = last != 0 && IsTaskbarOn(last, monitor) ? last : Find(monitor);
        last = taskbar;

        return taskbar != 0 && NativeMethods.GetWindowRect(taskbar, out var rect)
            ? new System.Windows.Rect(rect.Left, rect.Top, Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top))
            : System.Windows.Rect.Empty;
    }

    private static nint Find(nint monitor)
    {
        foreach (var name in Classes)
        {
            for (var taskbar = FindWindowEx(0, 0, name, null); taskbar != 0; taskbar = FindWindowEx(0, taskbar, name, null))
            {
                if (IsTaskbarOn(taskbar, monitor))
                {
                    return taskbar;
                }
            }
        }

        return 0;
    }

    private static bool IsTaskbarOn(nint taskbar, nint monitor) =>
        WindowsApi.IsWindow(taskbar)
        && WindowsApi.IsWindowVisible(taskbar)
        && WindowsApi.GetWindowClass(taskbar) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
        && NativeMethods.MonitorFromWindow(taskbar, NativeMethods.MONITOR_DEFAULTTONEAREST) == monitor;

    /// <summary>True when <paramref name="taskbar"/> is above <paramref name="window"/> in the z-order.</summary>
    /// <remarks>
    /// A walk up from the window, which is short for the one it is asked of: a dock in the topmost
    /// band, where the windows above it are the few others that float.
    /// </remarks>
    public static bool IsAbove(nint taskbar, nint window)
    {
        for (var above = NativeMethods.GetWindow(window, NativeMethods.GW_HWNDPREV);
             above != 0;
             above = NativeMethods.GetWindow(above, NativeMethods.GW_HWNDPREV))
        {
            if (above == taskbar)
            {
                return true;
            }
        }

        return false;
    }
}
