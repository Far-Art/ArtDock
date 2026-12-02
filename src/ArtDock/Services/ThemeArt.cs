using System.Windows;
using System.Windows.Media;

namespace ArtDock.Services;

/// <summary>
/// The theme item's picture (<see cref="DockCommands.ThemeTarget"/>): a switch, its knob at the
/// left with a small sun in light mode and at the right with a crescent moon in dark mode, and every
/// step of the one sliding into the other.
/// </summary>
/// <remarks>
/// <para>
/// A switch rather than a sun and a moon on their own, because a sun on the dock beside the weather
/// item was read as weather (asked for on 2026-12-02). On the way to dark the knob slides right, the
/// track darkens, and the sun fades as the moon comes in; back to light is the same in reverse.
/// </para>
/// <para>
/// Vector, so it is sharp at any size the wave draws it, and kept a step at a time: the icon's
/// shadow and overlay are kept by the picture (<see cref="IconShadow"/>, <see cref="IconOverlay"/>),
/// so each step is worked out once and then served again. Every step has the same bounds, the
/// 256-unit box, so the picture never shifts in its slot as it changes.
/// </para>
/// </remarks>
public static class ThemeArt
{
    /// <summary>How many steps the way from light to dark is kept in.</summary>
    public const int Steps = 64;

    private const double Box = 256;
    private const double Centre = Box / 2;

    private static readonly DrawingImage?[] Kept = new DrawingImage?[Steps + 1];

    /// <summary>The picture at the resting point of a mode.</summary>
    public static ImageSource For(bool dark) => At(dark ? 1 : 0);

    /// <summary>The picture <paramref name="phase"/> of the way from light (0) to dark (1), before easing.</summary>
    public static ImageSource At(double phase)
    {
        var step = (int)Math.Round(Math.Clamp(phase, 0, 1) * Steps);
        return Kept[step] ??= Draw(Ease((double)step / Steps));
    }

    /// <summary>
    /// The Add menu's picture for the item: the switch with a sun at one end of its track and a moon
    /// at the other — both modes, since it is the switch between them that is being added.
    /// </summary>
    public static ImageSource Both => BothPicture.Value;

    private static readonly Lazy<DrawingImage> BothPicture = new(DrawBoth);

    /// <summary>Whether a picture is one of these — and so the item is drawn by them, not by an image of its own.</summary>
    public static bool Draws(ImageSource? picture) =>
        picture is DrawingImage drawn && Array.IndexOf(Kept, drawn) >= 0;

    /// <summary>Slow out of either end and into the other, as Windows' own transitions are.</summary>
    private static double Ease(double t) =>
        t < 0.5 ? 4 * t * t * t : 1 - (Math.Pow((-2 * t) + 2, 3) / 2);

    /// <summary>Smoothstep over part of the way: 0 before <paramref name="from"/>, 1 after <paramref name="to"/>.</summary>
    private static double Within(double t, double from, double to)
    {
        var x = Math.Clamp((t - from) / (to - from), 0, 1);
        return x * x * (3 - (2 * x));
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(Lerp(a.A, b.A, t)),
        (byte)Math.Round(Lerp(a.R, b.R, t)),
        (byte)Math.Round(Lerp(a.G, b.G, t)),
        (byte)Math.Round(Lerp(a.B, b.B, t)));

    // The track: a pale sky blue in light mode, a night blue in dark, with a grey rim that reads on
    // the light bar and the dark one. The knob is white in both. The sun and the moon in it keep the
    // light and dark switch's colours from before.
    private static readonly Color TrackLight = Color.FromRgb(0xCF, 0xE3, 0xF8);
    private static readonly Color TrackDark = Color.FromRgb(0x2E, 0x34, 0x4A);
    private static readonly Color Rim = Color.FromRgb(0x8C, 0x90, 0x99);
    private static readonly Color Knob = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color SunTop = Color.FromRgb(0xFF, 0xD8, 0x4D);
    private static readonly Color SunBottom = Color.FromRgb(0xF7, 0x9A, 0x0E);
    private static readonly Color MoonTop = Color.FromRgb(0xB8, 0xC6, 0xF0);
    private static readonly Color MoonBottom = Color.FromRgb(0x7D, 0x8F, 0xC9);

    // The switch's shape in the 256-unit box: a track the width of the box, the knob a circle inside
    // it at either end.
    private static readonly Rect Track = new(20, 78, 216, 100);
    private const double KnobRadius = 40;
    private const double KnobLeft = 70;
    private const double KnobRight = 186;

    /// <summary>One step of the picture, <paramref name="t"/> of the way to dark, eased.</summary>
    private static DrawingImage Draw(double t)
    {
        var group = Frame();
        group.Children.Add(TrackDrawing(Mix(TrackLight, TrackDark, t)));

        var knob = new Point(Lerp(KnobLeft, KnobRight, t), Centre);
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Knob), new Pen(new SolidColorBrush(Rim), 4), new EllipseGeometry(knob, KnobRadius, KnobRadius)));

        // The sun goes in the first half of the way, the moon comes in the second.
        var sun = 1 - Within(t, 0.15, 0.55);
        if (sun > 0.001)
        {
            group.Children.Add(new DrawingGroup { Children = { Sun(knob, 19) }, Opacity = sun });
        }

        var moon = Within(t, 0.45, 0.85);
        if (moon > 0.001)
        {
            group.Children.Add(new DrawingGroup { Children = { Moon(knob, 23) }, Opacity = moon });
        }

        return Keep(group);
    }

    /// <summary>The Add menu's switch: the knob between, a sun at the track's left and a moon at its right.</summary>
    private static DrawingImage DrawBoth()
    {
        var group = Frame();
        group.Children.Add(TrackDrawing(Mix(TrackLight, TrackDark, 0.5)));
        group.Children.Add(Sun(new Point(KnobLeft, Centre), 19));
        group.Children.Add(Moon(new Point(KnobRight, Centre), 23));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Knob), new Pen(new SolidColorBrush(Rim), 4), new EllipseGeometry(new Point(Centre, Centre), 30, 30)));
        return Keep(group);
    }

    private static DrawingGroup Frame()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Box, Box))));
        return group;
    }

    private static DrawingImage Keep(DrawingGroup group)
    {
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Drawing TrackDrawing(Color fill) => new GeometryDrawing(
        new SolidColorBrush(fill),
        new Pen(new SolidColorBrush(Rim), 8),
        new RectangleGeometry(Track, Track.Height / 2, Track.Height / 2));

    private static Drawing Sun(Point centre, double radius) => new GeometryDrawing(
        Fill(SunTop, SunBottom), null, new EllipseGeometry(centre, radius, radius));

    /// <summary>A crescent, its shadow from the upper right.</summary>
    private static Drawing Moon(Point centre, double radius) => new GeometryDrawing(
        Fill(MoonTop, MoonBottom),
        null,
        new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new EllipseGeometry(centre, radius, radius),
            new EllipseGeometry(new Point(centre.X + (radius * 0.48), centre.Y - (radius * 0.4)), radius * 0.8, radius * 0.8)));

    /// <summary>The paint: lighter at the upper left than at the lower right.</summary>
    private static LinearGradientBrush Fill(Color top, Color bottom) =>
        new(top, bottom, new Point(0.2, 0.1), new Point(0.85, 0.95));
}
