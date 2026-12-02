using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using ArtDock.Services;

namespace ArtDock.Interop;

/// <summary>The weather as the taskbar's Widgets button writes it: the temperature, and its words for the sky.</summary>
/// <param name="Fahrenheit">Whether it shows Fahrenheit; null when it gives no unit.</param>
/// <param name="Caption">Its words for the sky, in the language the Widgets use; null when it shows none.</param>
public readonly record struct TaskbarReading(int Temperature, bool? Fahrenheit, string? Caption);

/// <summary>One look at the Widgets button: what it writes, and its picture when that could be seen.</summary>
/// <param name="Text">Its weather; null when it shows none.</param>
/// <param name="Picture">Its picture as it is on the screen; null when it is hidden or covered.</param>
public readonly record struct TaskbarSnapshot(TaskbarReading? Text, TaskbarPicture? Picture);

/// <summary>
/// Reads the weather off the taskbar's Widgets button: its two lines, <c>16°C</c> and the
/// conditions, by UI Automation, and its picture from the screen — so the dock shows exactly what
/// Windows does, and asks no weather service.
/// </summary>
/// <remarks>
/// <para>
/// Windows publishes nothing else of it: the Widgets ask Microsoft's weather service themselves.
/// The text is no reading when the taskbar shows no weather — Widgets turned off or not installed,
/// the button showing news instead for a while, Explorer restarting, or no taskbar at all.
/// </para>
/// <para>
/// The picture is not read off the screen but drawn for the dock by Windows (<c>PrintWindow</c>,
/// with the window's full content), so it is had whatever is in front of the taskbar — a
/// full-screen game, measured on 2026-12-02, gave the same picture as the screen — over a plain
/// ground where the screen shows the taskbar's material, which the matching allows for.
/// </para>
/// </remarks>
public static partial class TaskbarWeather
{
    /// <summary>Looks at the button now. Slow enough for a background thread: it asks Explorer.</summary>
    public static TaskbarSnapshot Read()
    {
        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0)
        {
            return default;
        }

        try
        {
            var button = AutomationElement.FromHandle(taskbar).FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton"));
            if (button is null)
            {
                return default;
            }

            var lines = button.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                .Cast<AutomationElement>()
                .Select(text => text.Current.Name);
            var text = Parse(lines);
            if (text is null)
            {
                return default;
            }

            var image = button.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image));
            return new TaskbarSnapshot(text, image is null ? null : Capture(taskbar, image.Current.BoundingRectangle));
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
        {
            return default;
        }
    }

    /// <summary>
    /// The weather from the button's lines: the first that is a temperature, and the first other
    /// line beside it for the conditions. Null when no line is a temperature.
    /// </summary>
    public static TaskbarReading? Parse(IEnumerable<string?> lines)
    {
        TaskbarReading? found = null;
        string? caption = null;
        foreach (var raw in lines)
        {
            // Right-to-left languages wrap the text in direction marks, and some write the minus
            // as the true minus sign.
            var line = Marks().Replace(raw ?? string.Empty, string.Empty).Replace('−', '-').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (found is null && Degrees().Match(line) is { Success: true } match)
            {
                found = new TaskbarReading(
                    int.Parse(match.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture),
                    match.Groups["unit"].Success ? match.Groups["unit"].Value is "F" or "f" : null,
                    null);
                continue;
            }

            if (caption is null && !Degrees().IsMatch(line))
            {
                caption = line;
            }
        }

        return found is { } reading ? reading with { Caption = caption } : null;
    }

    [GeneratedRegex(@"^(?<value>-?\d+)\s*°\s*(?<unit>[CFcf])?$")]
    private static partial Regex Degrees();

    [GeneratedRegex("[‎‏‪-‮⁦-⁩]")]
    private static partial Regex Marks();

    /// <summary>
    /// The picture's pixels, drawn by Windows from the taskbar window — whatever is in front of it —
    /// and cut from it at the picture's place, in physical pixels as UI Automation gives them to a
    /// per-monitor-aware process. Null when Windows would not draw it.
    /// </summary>
    private static TaskbarPicture? Capture(nint taskbar, System.Windows.Rect bounds)
    {
        var size = (int)Math.Round(Math.Min(bounds.Width, bounds.Height));
        if (bounds.IsEmpty || size < 8 || size > 256 || !GetWindowRect(taskbar, out var window))
        {
            return null;
        }

        var (width, height) = (window.Right - window.Left, window.Bottom - window.Top);
        var (left, top) = ((int)Math.Round(bounds.X) - window.Left, (int)Math.Round(bounds.Y) - window.Top);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384
            || left < 0 || top < 0 || left + size > width || top + size > height)
        {
            return null;
        }

        var screen = GetDC(0);
        if (screen == 0)
        {
            return null;
        }

        var memory = CreateCompatibleDC(screen);
        var info = new BITMAPINFO
        {
            Header = new BITMAPINFOHEADER
            {
                Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32
            }
        };
        var bitmap = CreateDIBSection(memory, ref info, 0, out var bits, 0, 0);
        try
        {
            if (memory == 0 || bitmap == 0)
            {
                return null;
            }

            var old = SelectObject(memory, bitmap);
            var drawn = PrintWindow(taskbar, memory, PwRenderFullContent);
            SelectObject(memory, old);
            if (!drawn)
            {
                return null;
            }

            // The picture's rows, out of the whole taskbar's.
            var pixels = new byte[size * size * 4];
            for (var row = 0; row < size; row++)
            {
                Marshal.Copy(bits + ((((top + row) * width) + left) * 4), pixels, row * size * 4, size * 4);
            }

            return new TaskbarPicture(size, size, pixels);
        }
        finally
        {
            if (bitmap != 0)
            {
                DeleteObject(bitmap);
            }

            if (memory != 0)
            {
                DeleteDC(memory);
            }

            ReleaseDC(0, screen);
        }
    }

    /// <summary>Has the window drawn with everything in it, composition content included.</summary>
    private const uint PwRenderFullContent = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER Header;
        public uint Colours;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint window, nint dc, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BITMAPINFO info, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint thing);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint thing);

}
