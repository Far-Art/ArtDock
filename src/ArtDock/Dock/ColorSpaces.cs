using System.Windows.Media;

namespace ArtDock.Dock;

/// <summary>The colour models the settings dialog's sliders pick in.</summary>
public enum ColorModel
{
    /// <summary>
    /// Lightness, chroma and hue in Oklab, whose lightness looks equally light at every hue —
    /// so a slider moves the colour by about as much as it moves the thumb.
    /// </summary>
    Oklch,

    /// <summary>Hue, saturation and lightness, as most editing tools have them.</summary>
    Hsl,

    /// <summary>Red, green and blue, 0 to 255.</summary>
    Rgb
}

/// <summary>One of a model's three sliders: what it is called, its range and how it is shown.</summary>
/// <param name="Key">The string the slider is labelled with.</param>
/// <param name="Decimals">How many decimals the box beside it shows.</param>
/// <param name="Step">What an arrow key moves it by.</param>
/// <param name="Unit">What the box writes after the number: nothing, a percent sign or a degree sign.</param>
public sealed record ColorChannel(string Key, double Min, double Max, int Decimals, double Step, string Unit);

/// <summary>
/// Converts between sRGB colours and the three channels of each <see cref="ColorModel"/>.
/// Pure, and unit-tested.
/// </summary>
/// <remarks>
/// Oklab is Björn Ottosson's (2020), the space CSS's <c>oklch()</c> is in. Not every lightness,
/// chroma and hue can be shown on an sRGB screen; one that cannot is brought back by lowering its
/// chroma until it can, keeping its lightness and hue — the gamut mapping CSS Color 4 describes,
/// without its refinements.
/// </remarks>
public static class ColorSpaces
{
    /// <summary>The highest chroma the slider goes to, a little over the most any sRGB colour has.</summary>
    public const double MaxChroma = 0.37;

    private const string Percent = "%";
    private const string Degrees = "°";

    private static readonly ColorChannel[] OklchChannels =
    [
        new("Settings.Appearance.Picker.Lightness", 0, 100, 1, 0.5, Percent),
        new("Settings.Appearance.Picker.Chroma", 0, MaxChroma, 3, 0.002, ""),
        new("Settings.Appearance.Picker.Hue", 0, 360, 1, 1, Degrees)
    ];

    private static readonly ColorChannel[] HslChannels =
    [
        new("Settings.Appearance.Picker.Hue", 0, 360, 1, 1, Degrees),
        new("Settings.Appearance.Picker.Saturation", 0, 100, 1, 0.5, Percent),
        new("Settings.Appearance.Picker.Lightness", 0, 100, 1, 0.5, Percent)
    ];

    private static readonly ColorChannel[] RgbChannels =
    [
        new("Settings.Appearance.Picker.Red", 0, 255, 0, 1, ""),
        new("Settings.Appearance.Picker.Green", 0, 255, 0, 1, ""),
        new("Settings.Appearance.Picker.Blue", 0, 255, 0, 1, "")
    ];

    /// <summary>The three sliders of a model, in the order they are shown.</summary>
    public static IReadOnlyList<ColorChannel> Channels(ColorModel model) => model switch
    {
        ColorModel.Hsl => HslChannels,
        ColorModel.Rgb => RgbChannels,
        _ => OklchChannels
    };

    /// <summary>The channel that is a hue, which a grey has none of and so keeps from before; or -1.</summary>
    public static int HueChannel(ColorModel model) => model switch
    {
        ColorModel.Oklch => 2,
        ColorModel.Hsl => 0,
        _ => -1
    };

    /// <summary>The colour three channels make, brought into sRGB where they reach past it.</summary>
    public static Color ToColor(ColorModel model, double a, double b, double c)
    {
        var (red, green, blue) = ToRgb(model, a, b, c);
        return Color.FromRgb(ToByte(red), ToByte(green), ToByte(blue));
    }

    /// <summary>As <see cref="ToColor"/>, each component 0 to 1 and not yet rounded.</summary>
    public static (double R, double G, double B) ToRgb(ColorModel model, double a, double b, double c) => model switch
    {
        ColorModel.Hsl => FromHsl(a, b / 100, c / 100),
        ColorModel.Rgb => (Clamp01(a / 255), Clamp01(b / 255), Clamp01(c / 255)),
        _ => FromOklch(a / 100, b, c)
    };

    /// <summary>
    /// The channels of a colour, keeping <paramref name="hue"/> for a grey, which has no hue of
    /// its own — so taking the saturation down and up again does not turn the colour red.
    /// </summary>
    public static (double A, double B, double C) FromColor(ColorModel model, Color color, double hue = 0)
    {
        var red = color.R / 255.0;
        var green = color.G / 255.0;
        var blue = color.B / 255.0;

        switch (model)
        {
            case ColorModel.Rgb:
                return (color.R, color.G, color.B);

            case ColorModel.Hsl:
            {
                var (h, s, l) = ToHsl(red, green, blue);
                return (s < 1e-6 ? hue : h, s * 100, l * 100);
            }

            default:
            {
                var (l, chroma, h) = ToOklch(red, green, blue);
                return (l * 100, chroma, chroma < 1e-4 ? hue : h);
            }
        }
    }

    // ---- HSL ----------------------------------------------------------------------

    /// <summary>Hue in degrees, and saturation and lightness 0 to 1, of an sRGB colour 0 to 1, unrounded.</summary>
    public static (double H, double S, double L) HslOf(double r, double g, double b) => ToHsl(r, g, b);

    private static (double H, double S, double L) ToHsl(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;
        if (d < 1e-9)
        {
            return (0, 0, l);
        }

        var s = d / (1 - Math.Abs((2 * l) - 1));
        double h;
        if (max == r)
        {
            h = ((g - b) / d) % 6;
        }
        else if (max == g)
        {
            h = ((b - r) / d) + 2;
        }
        else
        {
            h = ((r - g) / d) + 4;
        }

        return (Wrap(h * 60), Clamp01(s), l);
    }

    private static (double R, double G, double B) FromHsl(double h, double s, double l)
    {
        s = Clamp01(s);
        l = Clamp01(l);
        var c = (1 - Math.Abs((2 * l) - 1)) * s;
        var hp = Wrap(h) / 60;
        var x = c * (1 - Math.Abs((hp % 2) - 1));
        var (r, g, b) = hp switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        var m = l - (c / 2);
        return (Clamp01(r + m), Clamp01(g + m), Clamp01(b + m));
    }

    // ---- Oklab ----------------------------------------------------------------------

    /// <summary>Lightness 0 to 1, chroma, and hue in degrees, of an sRGB colour 0 to 1.</summary>
    public static (double L, double C, double H) ToOklch(double r, double g, double b)
    {
        var (l, a, bb) = ToOklab(Linear(r), Linear(g), Linear(b));
        var chroma = Math.Sqrt((a * a) + (bb * bb));
        var hue = Wrap(Math.Atan2(bb, a) * 180 / Math.PI);
        return (l, chroma, hue);
    }

    /// <summary>The sRGB colour of a lightness, chroma and hue, its chroma lowered until it is one.</summary>
    public static (double R, double G, double B) FromOklch(double l, double chroma, double hue)
    {
        l = Clamp01(l);
        chroma = Math.Max(0, chroma);

        if (InGamut(l, chroma, hue, out var rgb))
        {
            return rgb;
        }

        // Bisected: twenty halvings put the chroma within a millionth of the gamut's edge.
        double low = 0, high = chroma;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) / 2;
            if (InGamut(l, mid, hue, out _))
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        InGamut(l, low, hue, out rgb);
        return rgb;
    }

    /// <summary>
    /// The most chroma an sRGB screen can show at a lightness, 0 to 1, and a hue — the edge the
    /// colour square draws. At most <see cref="MaxChroma"/>.
    /// </summary>
    public static double MaxChromaAt(double lightness, double hue)
    {
        const double edgeSlack = ScreenSlack;

        // Black and white are each one colour, with no chroma to give.
        lightness = Clamp01(lightness);
        if (lightness <= 0 || lightness >= 1)
        {
            return 0;
        }

        if (InGamut(lightness, MaxChroma, hue, out _, edgeSlack))
        {
            return MaxChroma;
        }

        double low = 0, high = MaxChroma;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) / 2;
            if (InGamut(lightness, mid, hue, out _, edgeSlack))
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    /// <summary>
    /// Whether a lightness, 0 to 1, a chroma and a hue make a colour an sRGB screen can show — to
    /// the same tolerance as the colours themselves are drawn to.
    /// </summary>
    /// <remarks>
    /// To <see cref="ScreenSlack"/>, as the edge (<see cref="MaxChromaAt"/>) is, so the square's
    /// dimmed part and its edge line agree.
    /// </remarks>
    public static bool IsOnScreen(double lightness, double chroma, double hue) =>
        InGamut(Clamp01(lightness), Math.Max(0, chroma), hue, out _, ScreenSlack);

    /// <summary>
    /// How far outside 0 to 1 a linear sRGB component may be and still count as on the screen,
    /// for where the edge of sRGB is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A millionth: above Oklab's own arithmetic, the published matrices there and back, which
    /// misses sRGB's corners by up to a few ten-millionths — pure blue comes back a hair below
    /// nothing in red — so the corners count as shown, as they are.
    /// </para>
    /// <para>
    /// Near blue the line of one hue itself bends a hair outside sRGB on its way to blue — red
    /// dips to −0.0007 between a chroma of 0.27 and blue's own 0.313, at blue's lightness — so
    /// the edge found by halving from the grey (<see cref="MaxChromaAt"/>) stops at 0.266 there,
    /// while blue itself, at the line's end, is shown. Too little to see, and left.
    /// </para>
    /// <para>
    /// And not the colours' own ten-thousandth, which is for drawing: near black every component is
    /// the cube of something small, and at that tolerance a chroma of 0.06 at no lightness at all
    /// counted as shown — a smear of black past the edge in the square's bottom corner.
    /// </para>
    /// </remarks>
    public const double ScreenSlack = 1e-6;

    /// <summary>Whether a colour is on an sRGB screen, and what it is there, clamped.</summary>
    private static bool InGamut(
        double l, double chroma, double hue, out (double R, double G, double B) rgb, double slack = 1e-4)
    {
        var radians = hue * Math.PI / 180;
        var (r, g, b) = FromOklab(l, chroma * Math.Cos(radians), chroma * Math.Sin(radians));
        var inside = r >= -slack && r <= 1 + slack && g >= -slack && g <= 1 + slack && b >= -slack && b <= 1 + slack;
        rgb = (Clamp01(Gamma(r)), Clamp01(Gamma(g)), Clamp01(Gamma(b)));
        return inside;
    }

    private static (double L, double A, double B) ToOklab(double r, double g, double b)
    {
        var l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
        var m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
        var s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));

        return (
            (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s),
            (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
            (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s));
    }

    /// <summary>Linear-light sRGB, each component possibly outside 0 to 1.</summary>
    private static (double R, double G, double B) FromOklab(double l, double a, double b)
    {
        var lp = l + (0.3963377774 * a) + (0.2158037573 * b);
        var mp = l - (0.1055613458 * a) - (0.0638541728 * b);
        var sp = l - (0.0894841775 * a) - (1.2914855480 * b);

        var lc = lp * lp * lp;
        var mc = mp * mp * mp;
        var sc = sp * sp * sp;

        return (
            (4.0767416621 * lc) - (3.3077115913 * mc) + (0.2309699292 * sc),
            (-1.2684380046 * lc) + (2.6097574011 * mc) - (0.3413193965 * sc),
            (-0.0041960863 * lc) - (0.7034186147 * mc) + (1.7076147010 * sc));
    }

    // ---- sRGB's curve ------------------------------------------------------------------

    private static double Linear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double Gamma(double c) =>
        c <= 0.0031308 ? 12.92 * c : (1.055 * Math.Pow(Math.Max(c, 0), 1 / 2.4)) - 0.055;

    private static byte ToByte(double c) => (byte)Math.Round(Clamp01(c) * 255, MidpointRounding.AwayFromZero);

    private static double Clamp01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static double Wrap(double degrees)
    {
        var wrapped = degrees % 360;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }
}
