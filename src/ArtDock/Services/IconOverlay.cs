using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtDock.Services;

/// <summary>
/// A colour laid over the dock's icons: each icon recoloured in <see cref="Color"/>'s hue at its
/// own lightness — its shading kept, as CSS's <c>color</c> blend keeps it — and mixed into the
/// icon by <see cref="Strength"/>: at 1 recoloured in full, at a half halfway there
/// (<see cref="DockSettings.IconColorOverlay"/>).
/// </summary>
/// <remarks>
/// <para>
/// Worked out once per icon into a bitmap the dock draws in the icon's place, as the shadow is
/// (<see cref="IconShadow"/>), and for the same reason: an effect or an opacity mask would be
/// drawn again off-screen on every frame of the wave.
/// </para>
/// <para>
/// At the icon's own pixels, so the icon is no softer for it; and in the icon's own alpha, so
/// its outline, its shadow and what can be seen through it are as they were.
/// </para>
/// </remarks>
public sealed record IconOverlay(Color Color, double Strength)
{
    /// <summary>The colour a new overlay starts with: Windows' stock accent blue.</summary>
    public const string DefaultColor = "#0078D4";

    /// <summary>How strongly a new overlay is laid on, 0 to 1.</summary>
    public const double DefaultStrength = 1;

    /// <summary>
    /// How many pixels across its longer side a picture that is not a bitmap — a drawing — is
    /// drawn at to be coloured: twice the 128 the shell's icons come in, so it stays sharp at the
    /// top of the wave.
    /// </summary>
    public const int DrawingSize = 256;

    /// <summary>
    /// The overlaid pictures last worked out for each icon, newest first, kept for as long as the
    /// icon is.
    /// </summary>
    /// <remarks>
    /// A few for each icon, not one: one picture can stand in two places on the dock — two pins
    /// of a program — and, coloured by the bar (<see cref="Controls.DockBar.IconOverlayFromBar"/>),
    /// take a different colour in each, which with one kept would work the picture out again for
    /// each on every frame. And no more than a few, so dragging the colour's sliders keeps no
    /// trail of pictures behind it.
    /// </remarks>
    private static readonly ConditionalWeakTable<ImageSource, List<(IconOverlay Look, ImageSource Image)>> Cache = new();

    /// <summary>How many overlaid pictures are kept for each icon.</summary>
    private const int KeptPerIcon = 4;

    /// <summary>
    /// <paramref name="icon"/> with this overlay laid over it, worked out the first time it is
    /// asked for in this overlay; the icon as it is when the overlay is too faint to see or the
    /// picture cannot be read.
    /// </summary>
    public ImageSource Over(ImageSource icon)
    {
        if (Strength <= 0 || !double.IsFinite(Strength))
        {
            return icon;
        }

        var kept = Cache.GetValue(icon, static _ => []);
        foreach (var (look, made) in kept)
        {
            if (look == this)
            {
                return made;
            }
        }

        var image = (ImageSource?)Lay(icon) ?? icon;
        kept.Insert(0, (this, image));
        if (kept.Count > KeptPerIcon)
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return image;
    }

    /// <summary>
    /// <paramref name="icon"/> with this overlay laid over it, without keeping it; null for a
    /// picture that cannot be read.
    /// </summary>
    public BitmapSource? Lay(ImageSource icon)
    {
        try
        {
            return LayOn(icon);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException
            or ArgumentException or COMException or FileFormatException)
        {
            // A picture WPF could draw but not read back: better the icon as it is.
            return null;
        }
    }

    private BitmapSource? LayOn(ImageSource icon)
    {
        if ((icon as BitmapSource ?? Rasterize(icon)) is not { PixelWidth: > 0, PixelHeight: > 0 } source)
        {
            return null;
        }

        var pbgra = source.Format == PixelFormats.Pbgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);

        var width = pbgra.PixelWidth;
        var height = pbgra.PixelHeight;
        var pixels = new byte[width * height * 4];
        pbgra.CopyPixels(pixels, width * 4, 0);
        Mix(pixels, Color, Strength);

        // At the source's own resolution, so the picture has the icon's size wherever the icon's
        // is read from it.
        var dpiX = source.DpiX > 0 ? source.DpiX : 96;
        var dpiY = source.DpiY > 0 ? source.DpiY : 96;
        var image = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    /// <summary>
    /// Mixes premultiplied BGRA pixels towards themselves recoloured in <paramref name="color"/>,
    /// by <paramref name="strength"/> — keeping each pixel's alpha: the colour is laid on only
    /// where the icon is, and as solidly as the icon is there.
    /// </summary>
    /// <remarks>
    /// Worked on the pixel's own colour — its premultiplied channels divided by its alpha — and the
    /// result multiplied back.
    /// </remarks>
    public static void Mix(byte[] pbgra, Color color, double strength)
    {
        var s = Math.Clamp(strength, 0, 1);
        var keep = 1 - s;
        var laid = (R: color.R / 255.0, G: color.G / 255.0, B: color.B / 255.0);
        for (var i = 0; i < pbgra.Length; i += 4)
        {
            var alpha = pbgra[i + 3];
            if (alpha == 0)
            {
                continue;
            }

            var a = alpha / 255.0;
            var own = (R: Math.Min(1, pbgra[i + 2] / 255.0 / a), G: Math.Min(1, pbgra[i + 1] / 255.0 / a), B: Math.Min(1, pbgra[i] / 255.0 / a));
            var mixed = Recolour(own, laid);
            pbgra[i] = Channel(own.B, mixed.B, keep, s, a, alpha);
            pbgra[i + 1] = Channel(own.G, mixed.G, keep, s, a, alpha);
            pbgra[i + 2] = Channel(own.R, mixed.R, keep, s, a, alpha);
        }
    }

    /// <summary>One channel, the icon's mixed with the recoloured one's by the strength, premultiplied again.</summary>
    private static byte Channel(double own, double mixed, double keep, double strength, double a, byte alpha) =>
        (byte)Math.Clamp(Math.Round(((own * keep) + (mixed * strength)) * a * 255), 0, alpha);

    /// <summary>
    /// <paramref name="own"/> recoloured in <paramref name="laid"/>: the colour's hue and
    /// saturation at <paramref name="own"/>'s lightness — CSS's <c>color</c> blend. Channels 0 to 1.
    /// </summary>
    public static (double R, double G, double B) Recolour(
        (double R, double G, double B) own, (double R, double G, double B) laid) =>
        WithLuminosity(laid, Luminosity(own));

    private static double Luminosity((double R, double G, double B) c) => (0.3 * c.R) + (0.59 * c.G) + (0.11 * c.B);

    /// <summary>CSS's <c>SetLum</c>: <paramref name="c"/>'s hue and saturation at <paramref name="lum"/>, brought back inside the cube.</summary>
    private static (double R, double G, double B) WithLuminosity((double R, double G, double B) c, double lum)
    {
        var d = lum - Luminosity(c);
        var (r, g, b) = (c.R + d, c.G + d, c.B + d);
        var l = Luminosity((r, g, b));
        var n = Math.Min(r, Math.Min(g, b));
        var x = Math.Max(r, Math.Max(g, b));
        if (n < 0 && l - n > 1e-12)
        {
            (r, g, b) = (l + ((r - l) * l / (l - n)), l + ((g - l) * l / (l - n)), l + ((b - l) * l / (l - n)));
        }

        if (x > 1 && x - l > 1e-12)
        {
            (r, g, b) = (l + ((r - l) * (1 - l) / (x - l)), l + ((g - l) * (1 - l) / (x - l)), l + ((b - l) * (1 - l) / (x - l)));
        }

        return (Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
    }

    /// <summary>A picture that is not a bitmap drawn into one at <see cref="DrawingSize"/>.</summary>
    private static BitmapSource? Rasterize(ImageSource image)
    {
        if (!(image.Width > 0) || !(image.Height > 0))
        {
            return null;
        }

        var scale = DrawingSize / Math.Max(image.Width, image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(image, new Rect(0, 0, width, height));
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        return target;
    }
}
