using System.Windows;
using ArtDock.Localization;

namespace ArtDock.Dock;

/// <summary>A window on a virtual desktop, and where it is on the screen, in physical pixels.</summary>
public readonly record struct DesktopWindow(nint Window, Int32Rect Bounds);

/// <summary>Reading Windows' list of virtual desktops, and naming them as Task View does.</summary>
public static class DesktopOrder
{
    /// <summary>
    /// The desktops' IDs, in order, from the value Explorer writes them in: sixteen bytes each, one
    /// after another. Empty for none, and a short tail is left off.
    /// </summary>
    public static List<Guid> ParseIds(byte[]? value)
    {
        var ids = new List<Guid>();
        if (value is null)
        {
            return ids;
        }

        for (var at = 0; at + 16 <= value.Length; at += 16)
        {
            ids.Add(new Guid(value.AsSpan(at, 16)));
        }

        return ids;
    }

    /// <summary>A desktop's name: the one it was given, or <c>Desktop</c> and its number.</summary>
    public static string NameFor(string? given, int number) =>
        string.IsNullOrWhiteSpace(given) ? Localizer.Format("Desktops.Numbered", number) : given.Trim();
}

/// <summary>Windows' own keys for going between desktops, as the dock sends them.</summary>
public static class DesktopKeys
{
    public const ushort Control = 0x11;
    public const ushort Left = 0x25;
    public const ushort Right = 0x27;
    public const ushort Windows = 0x5B;
    public const ushort D = 0x44;
    public const ushort F4 = 0x73;

    /// <summary>Whether a key is one of the extended ones, which Windows is told so of: the arrows and the Windows key.</summary>
    public static bool IsExtended(ushort key) => key is Left or Right or Windows;

    /// <summary>
    /// Win+Ctrl held, an arrow pressed once a desktop — right for a positive count, left for a
    /// negative — and let go: no key left down. Nothing for none.
    /// </summary>
    public static List<(ushort Key, bool Up)> Step(int steps)
    {
        if (steps == 0)
        {
            return [];
        }

        var arrow = steps > 0 ? Right : Left;
        var keys = new List<(ushort, bool)> { (Windows, false), (Control, false) };
        for (var i = 0; i < Math.Abs(steps); i++)
        {
            keys.Add((arrow, false));
            keys.Add((arrow, true));
        }

        keys.Add((Control, true));
        keys.Add((Windows, true));
        return keys;
    }

    /// <summary>Win+Ctrl+F4: the desktop on the screen closed, its windows moved to the one beside it.</summary>
    public static List<(ushort Key, bool Up)> Close() =>
        [(Windows, false), (Control, false), (F4, false), (F4, true), (Control, true), (Windows, true)];

    /// <summary>Win+Ctrl+D: a new desktop, gone to.</summary>
    public static List<(ushort Key, bool Up)> New() =>
        [(Windows, false), (Control, false), (D, false), (D, true), (Control, true), (Windows, true)];
}

/// <summary>Where a window is drawn in a picture of its desktop.</summary>
public static class DesktopPicture
{
    /// <summary>
    /// <paramref name="window"/>'s place on <paramref name="screen"/>, scaled into
    /// <paramref name="picture"/> as the screen is — the picture having the screen's shape. Parts
    /// off the screen stay off the picture; the caller cuts them.
    /// </summary>
    public static Int32Rect Place(Int32Rect picture, Int32Rect screen, Int32Rect window)
    {
        if (screen.Width <= 0 || screen.Height <= 0)
        {
            return Int32Rect.Empty;
        }

        var sx = picture.Width / (double)screen.Width;
        var sy = picture.Height / (double)screen.Height;
        var left = picture.X + (int)Math.Round((window.X - screen.X) * sx);
        var top = picture.Y + (int)Math.Round((window.Y - screen.Y) * sy);
        var right = picture.X + (int)Math.Round((window.X + window.Width - screen.X) * sx);
        var bottom = picture.Y + (int)Math.Round((window.Y + window.Height - screen.Y) * sy);
        return new Int32Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
