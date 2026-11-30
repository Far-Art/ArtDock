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
    /// every start: the first ready-made look, Graphite, since 2026-11-30, as asked — the look a
    /// dock has when <i>Match the taskbar</i> is off. Before that it was a pale frost,
    /// <c>#CCD2FF</c> at a half, which the Frost look keeps.
    /// </remarks>
    public static readonly Color Default = Color.FromRgb(0x1F, 0x22, 0x27);

    /// <summary>How opaque the stock bar is, 0 to 1.</summary>
    public const double DefaultOpacity = 0.8;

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

        // Brought into sRGB here, for everything that draws in it; the value stored keeps what
        // was chosen, which may reach further than sRGB does.
        if (TryParseOklch(value, out var oklch))
        {
            return ColorSpaces.ToColor(ColorModel.Oklch, oklch.L * 100, oklch.C, oklch.H);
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

    /// <summary>
    /// Which way a gradient bar ran before it ran at any angle: read from files and presets of
    /// then, as <see cref="AngleOf"/> turns it into one.
    /// </summary>
    public enum GradientDirection
    {
        /// <summary>From the bar's left end to its right.</summary>
        Horizontal,

        /// <summary>From the bar's top edge to its bottom.</summary>
        Vertical
    }

    /// <summary>Where a gradient's colours meet half and half by default: halfway, an even fade.</summary>
    public const double DefaultMidpoint = 0.5;

    /// <summary>The nearest a gradient's midpoint comes to either end, so neither colour vanishes.</summary>
    public const double MidpointMin = 0.05;

    /// <summary>The farthest, as <see cref="MidpointMin"/> from the other end.</summary>
    public const double MidpointMax = 0.95;

    /// <summary>A midpoint brought into its range; anything unreadable is the even fade.</summary>
    public static double Midpoint(double? midpoint) =>
        midpoint is { } value && double.IsFinite(value) ? Math.Clamp(value, MidpointMin, MidpointMax) : DefaultMidpoint;

    /// <summary>
    /// The colour a gradient passes through at its midpoint: half of each end, opacity and all —
    /// what an even fade has halfway, so a midpoint at the middle draws the fade it always did.
    /// </summary>
    public static Color Midway(Color start, Color end)
    {
        static byte Half(byte a, byte b) => (byte)Math.Round((a + b) / 2.0, MidpointRounding.AwayFromZero);

        return Color.FromArgb(Half(start.A, end.A), Half(start.R, end.R), Half(start.G, end.G), Half(start.B, end.B));
    }

    /// <summary>
    /// The shape a gradient bar fades in: along a line, at its angle, or out from the bar's
    /// middle in a circle.
    /// </summary>
    public enum GradientShape
    {
        /// <summary>Along a straight line, at the gradient's angle.</summary>
        Linear,

        /// <summary>Out from the middle in a circle, round as it is seen on the screen.</summary>
        Circle
    }

    /// <summary>
    /// A shape by its name, as the settings file stores it; anything else is
    /// <see cref="GradientShape.Linear"/>.
    /// </summary>
    /// <remarks>
    /// <c>Ellipse</c> was offered for a day, 2026-11-30, and taken out again, asked for; a file or
    /// preset that holds it reads as the circle, the round shape that is left.
    /// </remarks>
    public static GradientShape ShapeOf(string? name) =>
        string.Equals(name, "Ellipse", StringComparison.OrdinalIgnoreCase)
            ? GradientShape.Circle
            : Enum.TryParse<GradientShape>(name, ignoreCase: true, out var shape) && Enum.IsDefined(shape)
                ? shape
                : GradientShape.Linear;

    /// <summary>
    /// The gradient's two ends, and where they meet, the way round they are painted: as they are,
    /// or — <paramref name="inverted"/> — each end in the other's place, colour and opacity both,
    /// with the midpoint mirrored, so the colours still meet in the same place on the bar.
    /// </summary>
    /// <remarks>Asked for on 2026-11-30: a switch to invert the gradient.</remarks>
    public static (T Start, T End, double Midpoint) Inverted<T>(T start, T end, double midpoint, bool inverted) =>
        inverted ? (end, start, Midpoint(1 - midpoint)) : (start, end, Midpoint(midpoint));

    /// <summary>
    /// The radii, in the box's own pixels, of a round gradient centred in a box
    /// <paramref name="width"/> by <paramref name="height"/>: reaching just to its corners, as the
    /// linear fade's ends do (<see cref="GradientEnds"/>).
    /// </summary>
    /// <remarks>
    /// A circle to the corners is half the box's diagonal either way — round as it is seen, not
    /// in fractions of the box. On a bar many times wider than tall it is a fade from the middle
    /// out to the ends, hardly changing from top to bottom.
    /// </remarks>
    public static (double X, double Y) GradientRadii(GradientShape shape, double width, double height)
    {
        width = width > 0 && double.IsFinite(width) ? width : 1;
        height = height > 0 && double.IsFinite(height) ? height : 1;
        var radius = Math.Sqrt((width * width) + (height * height)) / 2;
        return (radius, radius);
    }

    /// <summary>
    /// Whether a gradient falls across a box the same way whatever the box's size, so its brush
    /// need not be made again as the bar grows: a line at a right angle to a side. Not a circle,
    /// whose radius is the box's.
    /// </summary>
    public static bool KeepsItsPlace(GradientShape shape, double angle) =>
        shape == GradientShape.Linear && AngleKeepsItsEnds(angle);

    /// <summary>The angle a direction of before ran at: left to right is 0°, top to bottom 90°.</summary>
    public static double AngleOf(GradientDirection direction) =>
        direction == GradientDirection.Vertical ? 90 : 0;

    /// <summary>An angle in degrees brought to 0 up to 360; anything unreadable is 0°, left to right.</summary>
    public static double Angle(double? degrees) =>
        degrees is { } value && double.IsFinite(value) ? ((value % 360) + 360) % 360 : 0;

    /// <summary>
    /// Where a gradient at <paramref name="angle"/> starts and ends across a box
    /// <paramref name="width"/> by <paramref name="height"/>, as fractions of it — the way WPF's
    /// relative brushes take them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The angle is turned clockwise from left to right, as the screen's are: 0° runs left to
    /// right, 90° top to bottom, 180° right to left, 270° bottom to top.
    /// </para>
    /// <para>
    /// It is the angle seen on the screen, not one in fractions of the box: a bar is many times
    /// wider than it is tall, and 45° in fractions of it is a line far flatter than 45°. So the
    /// line is laid at the true angle through the middle, and made just long enough for the
    /// corners to fall at its two ends, as CSS lays a linear gradient — every point of the bar
    /// is then on the fade, and the fade is all on the bar. Which is why the ends depend on the
    /// box's size, and are worked out again as the bar grows.
    /// </para>
    /// </remarks>
    public static (System.Windows.Point Start, System.Windows.Point End) GradientEnds(double angle, double width, double height)
    {
        width = width > 0 && double.IsFinite(width) ? width : 1;
        height = height > 0 && double.IsFinite(height) ? height : 1;
        var radians = Angle(angle) * Math.PI / 180;
        var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));

        // Half the line's length, in the box's own pixels, then as fractions of each side.
        var half = ((Math.Abs(width * cos)) + Math.Abs(height * sin)) / 2;
        var across = cos * half / width;
        var down = sin * half / height;
        return (new System.Windows.Point(0.5 - across, 0.5 - down), new System.Windows.Point(0.5 + across, 0.5 + down));
    }

    /// <summary>
    /// The colour a bar <paramref name="width"/> by <paramref name="height"/> is painted at the
    /// point (<paramref name="x"/>, <paramref name="y"/>) in it: <paramref name="start"/> where it
    /// is one colour, or where along its gradient to <paramref name="end"/> the point falls — the
    /// same three stops, ends and shape the bar's brush is made of — opaque.
    /// </summary>
    public static Color ColorAt(
        Color start,
        Color? end,
        double midpoint,
        double angle,
        GradientShape shape,
        double x,
        double y,
        double width,
        double height)
    {
        start = Color.FromRgb(start.R, start.G, start.B);
        if (end is not { } last)
        {
            return start;
        }

        last = Color.FromRgb(last.R, last.G, last.B);
        width = width > 0 && double.IsFinite(width) ? width : 1;
        height = height > 0 && double.IsFinite(height) ? height : 1;

        double along;
        if (shape == GradientShape.Linear)
        {
            var (from, to) = GradientEnds(angle, width, height);
            var (fx, fy) = (from.X * width, from.Y * height);
            var (dx, dy) = ((to.X - from.X) * width, (to.Y - from.Y) * height);
            var length = (dx * dx) + (dy * dy);
            along = length > 0 ? (((x - fx) * dx) + ((y - fy) * dy)) / length : 0;
        }
        else
        {
            var (radiusX, radiusY) = GradientRadii(shape, width, height);
            var (ox, oy) = ((x - (width / 2)) / radiusX, (y - (height / 2)) / radiusY);
            along = Math.Sqrt((ox * ox) + (oy * oy));
        }

        along = double.IsFinite(along) ? Math.Clamp(along, 0, 1) : 0;
        var middle = Midpoint(midpoint);
        var halfway = Midway(start, last);
        return along <= middle
            ? Between(start, halfway, along / middle)
            : Between(halfway, last, (along - middle) / (1 - middle));
    }

    /// <summary>The colour <paramref name="share"/> of the way from one to the other, 0 to 1.</summary>
    private static Color Between(Color from, Color to, double share)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + ((b - a) * share));
        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    /// <summary>
    /// Whether a gradient's ends fall at the same fractions of a box whatever its size: at a
    /// right angle to a side, the line runs from edge to edge, as the box grows or not.
    /// </summary>
    public static bool AngleKeepsItsEnds(double angle) => Math.Abs(Math.IEEERemainder(Angle(angle), 90)) < 1e-9;

    /// <summary>
    /// Formats a colour in OKLCH the way the settings file stores it, as CSS writes it:
    /// <c>oklch(87.415% 0.06312 279.118)</c> — lightness 0 to 1, chroma, hue in degrees.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Kept as the numbers that were chosen rather than rounded to the 16.7 million colours of
    /// <c>#RRGGBB</c>, so nothing is lost between the picker and the screen — and a display with
    /// more to show than eight bits a channel, or more than sRGB, can one day be given it. The
    /// places are enough to give any <c>#RRGGBB</c> colour back exactly, which a test holds.
    /// </para>
    /// <para>
    /// Hex is still read, and is what every file before it holds; a dock older than this reads an
    /// <c>oklch()</c> it does not know as its stock colour.
    /// </para>
    /// </remarks>
    public static string ToOklch(double lightness, double chroma, double hue) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"oklch({Math.Clamp(lightness, 0, 1) * 100:0.###}% {Math.Max(0, chroma):0.#####} {Wrap(hue):0.###})");

    /// <summary>
    /// Reads <c>oklch(L C H)</c> as CSS Color 4 writes it: the lightness as a percentage or 0 to
    /// 1, the chroma as a number or a percentage of 0.4, the hue in degrees, with or without
    /// <c>deg</c>, or <c>turn</c>; <c>none</c> for any of them is zero, and an alpha after a
    /// slash is ignored, as every colour here is.
    /// </summary>
    public static bool TryParseOklch(string? value, out (double L, double C, double H) oklch)
    {
        oklch = default;
        if (value is null)
        {
            return false;
        }

        var text = value.Trim();
        if (!text.StartsWith("oklch(", StringComparison.OrdinalIgnoreCase) || !text.EndsWith(')'))
        {
            return false;
        }

        var body = text[6..^1];
        var slash = body.IndexOf('/');
        if (slash >= 0)
        {
            body = body[..slash];
        }

        var parts = body.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3
            || !TryComponent(parts[0], percentOf: 1, out var lightness)
            || !TryComponent(parts[1], percentOf: 0.4, out var chroma)
            || !TryHue(parts[2], out var hue))
        {
            return false;
        }

        oklch = (Math.Clamp(lightness, 0, 1), Math.Max(0, chroma), Wrap(hue));
        return true;
    }

    /// <summary>
    /// A colour in OKLCH, from either form the settings file holds — <c>oklch()</c> as it is, or
    /// anything else <see cref="Parse"/> reads, converted.
    /// </summary>
    public static (double L, double C, double H) OklchOf(string? value)
    {
        if (TryParseOklch(value, out var oklch))
        {
            return oklch;
        }

        var color = Parse(value);
        return ColorSpaces.ToOklch(color.R / 255.0, color.G / 255.0, color.B / 255.0);
    }

    private static bool TryComponent(string part, double percentOf, out double value)
    {
        if (part.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            value = 0;
            return true;
        }

        if (part.EndsWith('%'))
        {
            var parsed = double.TryParse(part[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            value = value / 100 * percentOf;
            return parsed && double.IsFinite(value);
        }

        return double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static bool TryHue(string part, out double degrees)
    {
        var scale = 1.0;
        if (part.EndsWith("deg", StringComparison.OrdinalIgnoreCase))
        {
            part = part[..^3];
        }
        else if (part.EndsWith("turn", StringComparison.OrdinalIgnoreCase))
        {
            part = part[..^4];
            scale = 360;
        }

        if (part.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            degrees = 0;
            return true;
        }

        var parsed = double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out degrees);
        degrees *= scale;
        return parsed && double.IsFinite(degrees);
    }

    private static double Wrap(double degrees)
    {
        var wrapped = double.IsFinite(degrees) ? degrees % 360 : 0;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }

    /// <summary>
    /// Formats a colour as <c>#RRGGBB</c>: what the colour box shows, the saved colours are kept
    /// as, and every settings file before <see cref="ToOklch"/> held.
    /// </summary>
    public static string ToHex(Color color) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"#{color.R:X2}{color.G:X2}{color.B:X2}");
}
