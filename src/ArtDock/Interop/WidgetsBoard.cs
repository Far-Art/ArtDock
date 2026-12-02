using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace ArtDock.Interop;

/// <summary>
/// The Widgets board: whether it is open, and closing it as the taskbar's Widgets button does — so
/// the weather item opens it and, clicked again, puts it away.
/// </summary>
/// <remarks>
/// The board is one window that Windows keeps and hides between showings, so it is open only while
/// that window is shown and not cloaked. It is closed by pressing the taskbar's own button, by UI
/// Automation: Windows publishes no other way, and the button's press is what the board answers to.
/// </remarks>
public static class WidgetsBoard
{
    /// <summary>The board's window class, as Windows 11's Widgets have it.</summary>
    private const string BoardClass = "WindowsDashboard";

    /// <summary>Whether the board is showing now. Quick: no UI Automation.</summary>
    public static bool IsOpen()
    {
        var board = NativeMethods.FindWindow(BoardClass, null);
        if (board == 0 || !IsWindowVisible(board))
        {
            return false;
        }

        return DwmGetWindowAttribute(board, DwmwaCloaked, out var cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    /// <summary>
    /// Closes the board by pressing the taskbar's Widgets button. Slow enough for a background
    /// thread: it asks Explorer. False when there is no such button to press.
    /// </summary>
    public static bool Close()
    {
        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0)
        {
            return false;
        }

        try
        {
            var button = AutomationElement.FromHandle(taskbar).FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton"));
            if (button is null)
            {
                return false;
            }

            if (button.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
            {
                ((TogglePattern)toggle).Toggle();
                return true;
            }

            if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                ((InvokePattern)invoke).Invoke();
                return true;
            }

            return false;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {
            return false;
        }
    }

    private const int DwmwaCloaked = 14;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
