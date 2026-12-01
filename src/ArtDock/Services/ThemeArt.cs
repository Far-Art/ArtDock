using System.Windows;
using System.Windows.Media;

namespace ArtDock.Services;

/// <summary>
/// The theme item's picture (<see cref="DockCommands.ThemeTarget"/>): a sun in light mode, a
/// crescent moon with two stars in dark mode, and every step of the one turning into the other.
/// </summary>
/// <remarks>
/// <para>
/// On the way to the moon the sun turns, its rays draw in, it pales and grows, and a shadow comes
/// over it from the upper right to leave the crescent; the stars come out last. Back to the sun is
/// the same in reverse.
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
    /// <summary>How many steps the way from the sun to the moon is kept in.</summary>
    public const int Steps = 64;

    private const double Box = 256;
    private const double Centre = Box / 2;

    private static readonly DrawingImage?[] Kept = new DrawingImage?[Steps + 1];

    /// <summary>The picture at the resting point of a mode.</summary>
    public static ImageSource For(bool dark) => At(dark ? 1 : 0);

    /// <summary>The picture <paramref name="phase"/> of the way from the sun (0) to the moon (1), before easing.</summary>
    public static ImageSource At(double phase)
    {
        var step = (int)Math.Round(Math.Clamp(phase, 0, 1) * Steps);
        return Kept[step] ??= Draw(Ease((double)step / Steps));
    }

    /// <summary>
    /// The Add menu's picture for the item: a sun and a crescent moon, either side of a slash —
    /// both modes, since it is the switch between them that is being added.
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

    // The sun: a warm yellow, deeper toward the bottom right. The moon: a pale blue-white, deeper
    // the same way, dark enough at its edge to read on the light bar as well as the dark one.
    private static readonly Color SunTop = Color.FromRgb(0xFF, 0xD8, 0x4D);
    private static readonly Color SunBottom = Color.FromRgb(0xF7, 0x9A, 0x0E);
    private static readonly Color SunRim = Color.FromArgb(0x80, 0xD9, 0x79, 0x00);
    private static readonly Color MoonTop = Color.FromRgb(0xEE, 0xF2, 0xFF);
    private static readonly Color MoonBottom = Color.FromRgb(0x9C, 0xAD, 0xDB);
    private static readonly Color MoonRim = Color.FromArgb(0x99, 0x5E, 0x70, 0xA8);
    private static readonly Color Star = Color.FromRgb(0xFF, 0xE0, 0x7A);
    private static readonly Color StarRim = Color.FromArgb(0x80, 0xC9, 0x93, 0x10);

    /// <summary>One step of the picture, <paramref name="t"/> of the way to the moon, eased.</summary>
    private static DrawingImage Draw(double t)
    {
        var group = new DrawingGroup();

        // The box, clear, so every step has the same bounds.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Box, Box))));

        // A quarter turn over the way, which brings the eight rays back to where they started:
        // the sun at rest looks the same either side of it, and the moon is drawn upright.
        var turning = new DrawingGroup { Transform = new RotateTransform(90 * (1 - t), Centre, Centre) };

        var radius = Lerp(54, 90, t);
        var body = Mix(SunTop, MoonTop, t);
        var deep = Mix(SunBottom, MoonBottom, t);
        var rim = Mix(SunRim, MoonRim, t);

        // The rays, drawing in toward the sun and fading as they go.
        var rays = 1 - Within(t, 0, 0.55);
        if (rays > 0.001)
        {
            var inner = radius + 18;
            var outer = inner + (30 * rays);
            var pen = new Pen(Fill(body, deep), 17 * Math.Max(rays, 0.4))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            var lines = new GeometryGroup();
            for (var i = 0; i < 8; i++)
            {
                var angle = i * Math.PI / 4;
                var (sin, cos) = Math.SinCos(angle);
                lines.Children.Add(new LineGeometry(
                    new Point(Centre + (cos * inner), Centre + (sin * inner)),
                    new Point(Centre + (cos * outer), Centre + (sin * outer))));
            }

            var rayGroup = new DrawingGroup { Opacity = Math.Min(1, rays * 1.4) };
            rayGroup.Children.Add(new GeometryDrawing(null, pen, lines));
            turning.Children.Add(rayGroup);
        }

        // The disc, less the shadow coming over it from the upper right. Far enough off at the
        // start that it takes nothing; at the end it leaves the crescent.
        var disc = new EllipseGeometry(new Point(Centre, Centre), radius, radius);
        var biteRadius = radius * 0.8;
        var (biteX, biteY) = (0.76, -0.65);
        var reach = Lerp(radius + biteRadius + 6, radius * 0.6, Within(t, 0.12, 1));
        var bite = new EllipseGeometry(
            new Point(Centre + (biteX * reach), Centre + (biteY * reach)), biteRadius, biteRadius);
        var shape = new CombinedGeometry(GeometryCombineMode.Exclude, disc, bite);
        turning.Children.Add(new GeometryDrawing(Fill(body, deep), new Pen(new SolidColorBrush(rim), 4), shape));

        // The stars, coming out last, where the shadow has left the sky clear.
        var stars = Within(t, 0.55, 1);
        if (stars > 0.001)
        {
            var starFill = new SolidColorBrush(Star);
            var starPen = new Pen(new SolidColorBrush(StarRim), 2.5);
            turning.Children.Add(new GeometryDrawing(starFill, starPen, Sparkle(new Point(178, 70), 30 * stars)));
            turning.Children.Add(new GeometryDrawing(starFill, starPen, Sparkle(new Point(206, 128), 19 * Within(t, 0.7, 1))));
        }

        group.Children.Add(turning);

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>
    /// One round picture cut along a slash: the sun's half at the upper left, its rays out that
    /// side, and the moon's at the lower right, a crescent hugging the edge.
    /// </summary>
    private static DrawingImage DrawBoth()
    {
        const double centre = 136;
        const double radius = 78;

        // Each half stops short of the cut, so the slash has a clear gap to sit in.
        const double gap = 17;
        const double tips = gap;
        const double thickness = 44;

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, Box, Box))));

        // The cut runs from lower left to upper right through the middle: x + y = 2 * centre.
        var offset = gap * Math.Sqrt(2);
        var sunSide = Side(2 * centre - offset, sunSide: true);
        var moonSide = Side(2 * centre + offset, sunSide: false);
        var disc = new EllipseGeometry(new Point(centre, centre), radius, radius);

        // The sun: its half of the disc, and five rays fanned toward the upper left.
        var sunFill = Fill(SunTop, SunBottom);
        var rays = new GeometryGroup();
        for (var i = 0; i < 5; i++)
        {
            var (sin, cos) = Math.SinCos(Math.PI * (1 + (i / 4.0 / 2)));
            rays.Children.Add(new LineGeometry(
                new Point(centre + (cos * (radius + 16)), centre + (sin * (radius + 16))),
                new Point(centre + (cos * (radius + 38)), centre + (sin * (radius + 38)))));
        }

        group.Children.Add(new GeometryDrawing(
            null, new Pen(sunFill, 15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, rays));
        group.Children.Add(new GeometryDrawing(
            sunFill, new Pen(new SolidColorBrush(SunRim), 4),
            new CombinedGeometry(GeometryCombineMode.Intersect, disc, sunSide)));

        // The moon: what is left of its half once a larger circle, from the sun's side, has
        // taken the middle — a crescent along the rim, ending in points at the cut.
        var inner = radius - thickness;
        var reach = ((radius * radius) - (inner * inner)) / (2 * (inner - tips));
        var biteRadius = inner + reach;
        var away = reach / Math.Sqrt(2);
        var bite = new EllipseGeometry(new Point(centre - away, centre - away), biteRadius, biteRadius);
        var crescent = new CombinedGeometry(
            GeometryCombineMode.Exclude, new CombinedGeometry(GeometryCombineMode.Intersect, disc, moonSide), bite);
        group.Children.Add(new GeometryDrawing(Fill(MoonTop, MoonBottom), new Pen(new SolidColorBrush(MoonRim), 4), crescent));

        // The slash, in a grey that reads on a light menu and a dark one.
        var arm = radius + 10;
        group.Children.Add(new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(0x8C, 0x90, 0x99)), 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            new LineGeometry(
                new Point(centre - (arm / Math.Sqrt(2)), centre + (arm / Math.Sqrt(2))),
                new Point(centre + (arm / Math.Sqrt(2)), centre - (arm / Math.Sqrt(2))))));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>The part of the box on one side of the line x + y = <paramref name="sum"/>.</summary>
    private static Geometry Side(double sum, bool sunSide)
    {
        var figure = new PathFigure { IsClosed = true };
        if (sunSide)
        {
            figure.StartPoint = new Point(-Box, -Box);
            figure.Segments.Add(new LineSegment(new Point(sum + Box, -Box), false));
            figure.Segments.Add(new LineSegment(new Point(-Box, sum + Box), false));
        }
        else
        {
            figure.StartPoint = new Point(2 * Box, 2 * Box);
            figure.Segments.Add(new LineSegment(new Point(sum - (2 * Box), 2 * Box), false));
            figure.Segments.Add(new LineSegment(new Point(2 * Box, sum - (2 * Box)), false));
        }

        return new PathGeometry([figure]);
    }

    /// <summary>The picture's paint: lighter at the upper left than at the lower right.</summary>
    private static LinearGradientBrush Fill(Color top, Color bottom) =>
        new(top, bottom, new Point(0.2, 0.1), new Point(0.85, 0.95));

    /// <summary>A four-pointed star, its points curving in, <paramref name="size"/> across.</summary>
    private static Geometry Sparkle(Point centre, double size)
    {
        var r = Math.Max(size / 2, 0.01);
        var pinch = r * 0.18;
        var figure = new PathFigure { StartPoint = new Point(centre.X, centre.Y - r), IsClosed = true };
        Point[] tips =
        [
            new(centre.X + r, centre.Y),
            new(centre.X, centre.Y + r),
            new(centre.X - r, centre.Y),
            new(centre.X, centre.Y - r)
        ];
        Point[] waists =
        [
            new(centre.X + pinch, centre.Y - pinch),
            new(centre.X + pinch, centre.Y + pinch),
            new(centre.X - pinch, centre.Y + pinch),
            new(centre.X - pinch, centre.Y - pinch)
        ];
        for (var i = 0; i < 4; i++)
        {
            figure.Segments.Add(new QuadraticBezierSegment(waists[i], tips[i], isStroked: true));
        }

        return new PathGeometry([figure]);
    }
}
