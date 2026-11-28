using System.Globalization;
using System.Windows.Media;

namespace ArtDock.Dock;

/// <summary>
/// Turns the stored bar colour into something drawable, and offers a few starting points.
/// </summary>
/// <remarks>
/// Stored as a hex string rather than a serialised <see cref="Color"/> so the settings file
/// stays legible and hand-editable, which is the point of keeping it as JSON.
/// </remarks>
public static class BarPalette
{
    /// <summary>The bar's stock colour, and the fallback for anything unparseable.</summary>
    /// <remarks>
    /// With <see cref="DefaultOpacity"/>, the look every dock on the stock settings has had at
    /// every start. Until 2026-10-01 the settings said <c>#EEF1FF</c> at 0.76 and the dock
    /// painted this instead — see <c>DockSettings.Migrate</c> — so when the two were made to
    /// agree, it was the settings that moved to what had been on the screen.
    /// </remarks>
    public static readonly Color Default = Color.FromRgb(0xCC, 0xD2, 0xFF);

    /// <summary>How opaque the stock bar is, 0 to 1.</summary>
    public const double DefaultOpacity = 0.5;

    /// <summary>
    /// Ready-made colours offered in the settings dialog, so choosing one does not require
    /// knowing hex.
    /// </summary>
    public static readonly IReadOnlyList<string> Swatches =
    [
        "#1B1E2B", "#000000", "#2E3345", "#3A2B4C",
        "#1E3330", "#3A2222", "#2B2418", "#E8EAF2"
    ];

    /// <summary>
    /// Reads <c>#RRGGBB</c> (or <c>#AARRGGBB</c>, or any name WPF knows), falling back to
    /// <see cref="Default"/>. Alpha is dropped: the bar's transparency is a separate setting,
    /// and letting a colour carry its own would make the two fight.
    /// </summary>
    public static Color Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Default;
        }

        try
        {
            if (ColorConverter.ConvertFromString(value.Trim()) is Color color)
            {
                return Color.FromRgb(color.R, color.G, color.B);
            }
        }
        catch (FormatException)
        {
            // Half-typed hex, which is normal while the user is still typing.
        }
        catch (NotSupportedException)
        {
        }

        return Default;
    }

    /// <summary>
    /// What stands in for the desktop behind the bar where the bar is painted solid, under
    /// <c>DockSettings.NoGpu</c>: the grey its colour is mixed with in place of whatever would
    /// have shown through.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A bar is chosen by eye at the opacity it has, over a desktop: the stock one is a pale
    /// blue at a half, and what is seen is a good deal greyer than the colour stored. Painted
    /// solid in that colour alone it came out too light — reported the first time it was
    /// looked at — and a white separator all but vanished on it.
    /// </para>
    /// <para>
    /// The grey is what the acrylic sheet would have put there over a desktop of mid grey: its
    /// wash, <c>#141620</c> at 22%, over <c>#808080</c>. A desktop is not mid grey, but it is
    /// the one guess that is wrong by the same amount in both directions, and a bar that
    /// neither darkens nor lightens much against the one it replaces is the point.
    /// </para>
    /// </remarks>
    public static readonly Color Underlay = Color.FromRgb(0x68, 0x69, 0x6B);

    /// <summary>
    /// The opaque colour that <paramref name="color"/> at <paramref name="opacity"/> makes over
    /// <paramref name="under"/>.
    /// </summary>
    public static Color Over(Color color, double opacity, Color under)
    {
        var share = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1;

        byte Mix(byte top, byte bottom) =>
            (byte)Math.Round((top * share) + (bottom * (1 - share)), MidpointRounding.AwayFromZero);

        return Color.FromRgb(Mix(color.R, under.R), Mix(color.G, under.G), Mix(color.B, under.B));
    }

    /// <summary>How opaque a light bar's rim is: its deep shade, at three tenths.</summary>
    private const byte DarkRimAlpha = 0x4D;

    /// <summary>How much of a light bar's own colour is left in its rim: a deep shade of it.</summary>
    private const double RimShade = 0.3;

    /// <summary>How opaque a dark bar's rim is: its lighter shade, at a half.</summary>
    private const byte LitRimAlpha = 0x80;

    /// <summary>How much lighter than a dark bar its rim's colour is, of the whole range of lightness.</summary>
    private const double RimLift = 0.3;

    /// <summary>The lightness, 0 to 1, above which a bar's rim is darker than the bar and not lighter.</summary>
    public const double RimTurnsAt = 0.6;

    /// <summary>
    /// The rim for a bar painted in <paramref name="bar"/>: the bar's own colour, lighter on a
    /// dark bar and deeper on a light one, laid over the fill — so it is of the bar's hue
    /// whatever that is, and tells against the ground the bar would be lost on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rim is what gives the bar an edge where its fill does not: a dark bar is lost on a
    /// dark desktop and a light one on a light desktop, so each gets the rim that tells there.
    /// It was white for every bar of the dock's own colour until 2026-11-28, which on a pale
    /// bar — the stock one is — over a pale wallpaper left no edge but the shadow's.
    /// </para>
    /// <para>
    /// And for a bar that matches the taskbar it was the taskbar's own edge line, a mid grey at
    /// four tenths, the same on every taskbar. On the neutral ones it reads as this does. On a
    /// taskbar in the accent it is a grey line round a coloured bar — reported the same day as
    /// a border that is always grey — so the matching bar takes the rim of its colour too.
    /// </para>
    /// <para>
    /// By the colour alone, not by how opaque it is painted: what shows through a translucent
    /// bar is the desktop's to decide, and the case a rim is for is the one where that is as
    /// light, or as dark, as the bar's own colour. The lighter shade keeps the bar's hue and
    /// saturation and is not a wash of white, which greys a colour as it lightens it.
    /// </para>
    /// </remarks>
    public static Color Rim(Color bar)
    {
        if (Lightness(bar) > RimTurnsAt)
        {
            return Color.FromArgb(DarkRimAlpha, Shade(bar.R), Shade(bar.G), Shade(bar.B));
        }

        var (hue, saturation, lightness) = ToHsl(bar);
        var lit = FromHsl(hue, saturation, Math.Min(1, lightness + RimLift));
        return Color.FromArgb(LitRimAlpha, lit.R, lit.G, lit.B);
    }

    /// <summary>A colour as hue in sixths of a turn, 0 to 6, and saturation and lightness, 0 to 1.</summary>
    private static (double Hue, double Saturation, double Lightness) ToHsl(Color color)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var lightness = (max + min) / 2;
        var chroma = max - min;
        if (chroma <= 0)
        {
            return (0, 0, lightness);
        }

        var saturation = chroma / (1 - Math.Abs((2 * lightness) - 1));
        var hue = max == r ? ((g - b) / chroma) % 6
            : max == g ? ((b - r) / chroma) + 2
            : ((r - g) / chroma) + 4;
        return (hue < 0 ? hue + 6 : hue, Math.Min(1, saturation), lightness);
    }

    private static Color FromHsl(double hue, double saturation, double lightness)
    {
        var chroma = (1 - Math.Abs((2 * lightness) - 1)) * saturation;
        var second = chroma * (1 - Math.Abs((hue % 2) - 1));
        var (r, g, b) = hue switch
        {
            < 1 => (chroma, second, 0.0),
            < 2 => (second, chroma, 0.0),
            < 3 => (0.0, chroma, second),
            < 4 => (0.0, second, chroma),
            < 5 => (second, 0.0, chroma),
            _ => (chroma, 0.0, second)
        };

        var floor = lightness - (chroma / 2);
        return Color.FromRgb(Channel(r + floor), Channel(g + floor), Channel(b + floor));
    }

    private static byte Channel(double value) =>
        (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    /// <summary>How light a colour reads, 0 to 1: its luma, by the weights of sRGB's primaries.</summary>
    public static double Lightness(Color color) =>
        ((0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B)) / 255;

    private static byte Shade(byte channel) =>
        (byte)Math.Round(channel * RimShade, MidpointRounding.AwayFromZero);

    /// <summary>Formats a colour the way the settings file stores it.</summary>
    public static string ToHex(Color color) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"#{color.R:X2}{color.G:X2}{color.B:X2}");
}
