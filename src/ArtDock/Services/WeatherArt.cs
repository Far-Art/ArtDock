using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace ArtDock.Services;

/// <summary>
/// The weather item's picture (<see cref="DockCommands.WeatherTarget"/>): the sky now — sun, moon,
/// cloud, rain, snow, fog or a storm — with the temperature and its unit on a tab at its lower right, and every
/// step of one reading fading into the next.
/// </summary>
/// <remarks>
/// The sky is Windows' own icon for the conditions (<see cref="WeatherIcons"/>), as the taskbar shows
/// it, once that has been read, and the dock's own drawing until then or if it cannot be had.
/// Vector, so it is sharp at any size the wave draws it, in the 256-unit box every command's
/// picture fills, so it never shifts in its slot as it changes. Each picture is kept once drawn:
/// the icon's shadow and overlay are kept by the picture (<see cref="IconShadow"/>,
/// <see cref="IconOverlay"/>), so a picture served again costs nothing.
/// </remarks>
public static class WeatherArt
{
    /// <summary>How many steps a fade from one reading to the next is kept in.</summary>
    public const int Steps = 16;

    private const double Box = 256;
    private const double Centre = Box / 2;

    /// <summary>The pictures drawn, by the sky's key, the temperature and whether the red mark is on it.</summary>
    private static readonly Dictionary<(string Sky, string? Degrees, bool Mark), DrawingImage> Kept = [];

    private static readonly ConditionalWeakTable<ImageSource, object> Drawn = [];

    private static (ImageSource? From, ImageSource? To) _fading;
    private static readonly DrawingImage?[] FadeSteps = new DrawingImage?[Steps + 1];

    /// <summary>The picture with no reading yet: the sun behind a cloud, and no temperature.</summary>
    public static ImageSource Plain => For((WeatherReading?)null);

    /// <summary>
    /// The picture while the weather is not available — the taskbar has shown none for a while: the
    /// sun behind a cloud, with a red mark where the temperature would be.
    /// </summary>
    public static ImageSource NotAvailable => Make(WeatherIcons.PlainName, degrees: null, mark: true);

    /// <summary>The picture for what the item shows: a reading, the red mark, or <see cref="Plain"/>.</summary>
    public static ImageSource For(WeatherShown shown) =>
        shown.Reading is { } reading ? For(reading) : shown.Unavailable ? NotAvailable : Plain;

    /// <summary>The picture for a reading, or <see cref="Plain"/> for none.</summary>
    public static ImageSource For(WeatherReading? reading) => reading is null
        ? Make(WeatherIcons.PlainName, degrees: null, mark: false)
        : Make(reading.Icon ?? WeatherIcons.PlainName, reading.DegreesWithUnit, mark: false);

    /// <summary>
    /// A picture, kept: Windows' <paramref name="icon"/> if it has been read, or the dock's own sky;
    /// with the temperature on its tab, or the red mark, or neither.
    /// </summary>
    private static ImageSource Make(string icon, string? degrees, bool mark)
    {
        var windows = WeatherIcons.Get(icon);
        var key = (windows is null ? "own" : icon, degrees, mark);
        if (Kept.TryGetValue(key, out var kept))
        {
            return kept;
        }

        // A day's worth of readings is a handful of pictures; a dock up for weeks starts again.
        if (Kept.Count > 64)
        {
            Kept.Clear();
        }

        var sky = windows is null ? Sky(WeatherKind.PartlyCloudy, night: false) : Fitted(windows);
        var group = Frame();
        if (degrees is null && !mark)
        {
            group.Children.Add(sky);
        }
        else
        {
            // The sky drawn smaller, toward the upper left, to leave the tab or the mark its corner.
            var smaller = new DrawingGroup { Transform = new MatrixTransform(0.74, 0, 0, 0.74, -4, -12) };
            smaller.Children.Add(sky);
            group.Children.Add(smaller);
            group.Children.Add(mark ? Mark() : Tab(degrees!));
        }

        return Kept[key] = Keep(group);
    }

    /// <summary>
    /// MSN's picture, its whole box fitted to the 256-unit one and centred in it, as the taskbar
    /// draws it — so each sky keeps the size Windows gives it.
    /// </summary>
    private static Drawing Fitted(WeatherIcon icon)
    {
        var box = icon.Box;
        var scale = Box / Math.Max(box.Width, box.Height);
        var group = new DrawingGroup
        {
            Transform = new MatrixTransform(
                scale, 0, 0, scale,
                ((Box - (box.Width * scale)) / 2) - (box.X * scale),
                ((Box - (box.Height * scale)) / 2) - (box.Y * scale))
        };
        group.Children.Add(icon.Drawing);
        return group;
    }

    /// <summary>
    /// The picture <paramref name="phase"/> of the way from what the item showed to what it shows
    /// now: the old fading out as the new fades in.
    /// </summary>
    public static ImageSource Between(WeatherShown from, WeatherShown to, double phase) =>
        Between(For(from), For(to), phase);

    private static ImageSource Between(ImageSource from, ImageSource to, double phase)
    {
        var step = (int)Math.Round(Math.Clamp(phase, 0, 1) * Steps);
        if (step == Steps || ReferenceEquals(from, to))
        {
            return to;
        }

        if (step == 0)
        {
            return from;
        }

        if (_fading != (from, to))
        {
            _fading = (from, to);
            Array.Clear(FadeSteps);
        }

        if (FadeSteps[step] is { } kept)
        {
            return kept;
        }

        var t = (double)step / Steps;
        var group = Frame();
        group.Children.Add(new DrawingGroup { Children = { ((DrawingImage)from).Drawing }, Opacity = 1 - t });
        group.Children.Add(new DrawingGroup { Children = { ((DrawingImage)to).Drawing }, Opacity = t });
        return FadeSteps[step] = Keep(group);
    }

    /// <summary>Whether a picture is one of these — and so the item is drawn by them, not by an image of its own.</summary>
    public static bool Draws(ImageSource? picture) => picture is not null && Drawn.TryGetValue(picture, out _);

    private static DrawingGroup Frame()
    {
        // Held to the box, so a rim at its edge cannot widen it.
        var box = new RectangleGeometry(new Rect(0, 0, Box, Box));
        var group = new DrawingGroup { ClipGeometry = box };
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, box));
        return group;
    }

    private static DrawingImage Keep(DrawingGroup group)
    {
        var image = new DrawingImage(group);
        image.Freeze();
        Drawn.AddOrUpdate(image, null!);
        return image;
    }

    // The paints: the sun's and the moon's as the light and dark switch has them, a white cloud
    // and a grey one, and rain, snow and lightning — each with a rim deep enough to read on the
    // light bar as well as the dark one.
    private static readonly Color SunTop = Color.FromRgb(0xFF, 0xD8, 0x4D);
    private static readonly Color SunBottom = Color.FromRgb(0xF7, 0x9A, 0x0E);
    private static readonly Color SunRim = Color.FromArgb(0x80, 0xD9, 0x79, 0x00);
    private static readonly Color MoonTop = Color.FromRgb(0xEE, 0xF2, 0xFF);
    private static readonly Color MoonBottom = Color.FromRgb(0x9C, 0xAD, 0xDB);
    private static readonly Color MoonRim = Color.FromArgb(0x99, 0x5E, 0x70, 0xA8);
    private static readonly Color CloudTop = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color CloudBottom = Color.FromRgb(0xD3, 0xDB, 0xE8);
    private static readonly Color CloudRim = Color.FromArgb(0x99, 0x70, 0x80, 0x98);
    private static readonly Color GreyTop = Color.FromRgb(0xCF, 0xD6, 0xE2);
    private static readonly Color GreyBottom = Color.FromRgb(0x87, 0x94, 0xAA);
    private static readonly Color GreyRim = Color.FromArgb(0xB3, 0x4F, 0x5C, 0x72);
    private static readonly Color RainTop = Color.FromRgb(0x6C, 0xB8, 0xFF);
    private static readonly Color RainBottom = Color.FromRgb(0x1F, 0x7C, 0xE8);
    private static readonly Color SnowFill = Color.FromRgb(0xDD, 0xEC, 0xFF);
    private static readonly Color SnowRim = Color.FromRgb(0x6E, 0x8F, 0xBF);
    private static readonly Color BoltTop = Color.FromRgb(0xFF, 0xE0, 0x66);
    private static readonly Color BoltBottom = Color.FromRgb(0xF5, 0xA4, 0x00);
    private static readonly Color BoltRim = Color.FromArgb(0xB3, 0xC7, 0x7A, 0x00);
    private static readonly Color FogLine = Color.FromRgb(0x96, 0xA3, 0xB8);
    private static readonly Color TabFill = Color.FromArgb(0xE6, 0x26, 0x29, 0x30);
    private static readonly Color TabRim = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

    private static DrawingGroup Sky(WeatherKind kind, bool night)
    {
        var group = new DrawingGroup();
        switch (kind)
        {
            case WeatherKind.Clear:
                group.Children.Add(night ? Moon(Centre, Centre, 80) : Sun(Centre, Centre, 56, 18));
                break;

            case WeatherKind.PartlyCloudy:
                group.Children.Add(night ? Moon(98, 92, 58) : Sun(98, 90, 42, 14));
                group.Children.Add(Cloud(grey: false, 0.82, 18, 36));
                break;

            case WeatherKind.Cloudy:
                group.Children.Add(Cloud(grey: true, 0.72, -30, -18));
                group.Children.Add(Cloud(grey: false, 0.9, 10, 22));
                break;

            case WeatherKind.Fog:
                group.Children.Add(Cloud(grey: true, 0.8, 0, -26));
                group.Children.Add(FogLines());
                break;

            case WeatherKind.Drizzle:
                group.Children.Add(Cloud(grey: true, 0.86, 0, -30));
                group.Children.Add(Drops([92, 136, 180], long_: false));
                break;

            case WeatherKind.Rain:
                group.Children.Add(Cloud(grey: true, 0.86, 0, -30));
                group.Children.Add(Drops([92, 136, 180], long_: true));
                break;

            case WeatherKind.Sleet:
                group.Children.Add(Cloud(grey: true, 0.86, 0, -30));
                group.Children.Add(Drops([92, 180], long_: true));
                group.Children.Add(Flakes([136]));
                break;

            case WeatherKind.Snow:
                group.Children.Add(Cloud(grey: false, 0.86, 0, -30));
                group.Children.Add(Flakes([92, 136, 180]));
                break;

            case WeatherKind.Thunder:
                group.Children.Add(Cloud(grey: true, 0.86, 0, -30));
                group.Children.Add(Bolt());
                break;
        }

        return group;
    }

    private static Drawing Sun(double x, double y, double radius, double width)
    {
        var group = new DrawingGroup();
        var fill = Fill(SunTop, SunBottom);
        var lines = new GeometryGroup();
        var inner = radius + (width * 1.15);
        var outer = inner + (radius * 0.5);
        for (var i = 0; i < 8; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.PI / 4);
            lines.Children.Add(new LineGeometry(
                new Point(x + (cos * inner), y + (sin * inner)), new Point(x + (cos * outer), y + (sin * outer))));
        }

        group.Children.Add(new GeometryDrawing(
            null, new Pen(fill, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, lines));
        group.Children.Add(new GeometryDrawing(
            fill, new Pen(new SolidColorBrush(SunRim), 4), new EllipseGeometry(new Point(x, y), radius, radius)));
        return group;
    }

    /// <summary>A crescent, its shadow from the upper right, as the light and dark switch's moon.</summary>
    private static Drawing Moon(double x, double y, double radius)
    {
        var disc = new EllipseGeometry(new Point(x, y), radius, radius);
        var biteRadius = radius * 0.8;
        var reach = radius * 0.6;
        var bite = new EllipseGeometry(new Point(x + (0.76 * reach), y - (0.65 * reach)), biteRadius, biteRadius);
        return new GeometryDrawing(
            Fill(MoonTop, MoonBottom), new Pen(new SolidColorBrush(MoonRim), 4),
            new CombinedGeometry(GeometryCombineMode.Exclude, disc, bite));
    }

    /// <summary>A cloud, <paramref name="scale"/> of the full size about the box's middle, then moved.</summary>
    private static Drawing Cloud(bool grey, double scale, double dx, double dy)
    {
        Geometry shape = new RectangleGeometry(new Rect(28, 136, 184, 64), 32, 32);
        foreach (var (cx, cy, r) in new[] { (84.0, 140.0, 46.0), (142.0, 116.0, 62.0), (188.0, 150.0, 42.0) })
        {
            shape = new CombinedGeometry(GeometryCombineMode.Union, shape, new EllipseGeometry(new Point(cx, cy), r, r));
        }

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scale, scale, Centre, Centre));
        transform.Children.Add(new TranslateTransform(dx, dy));
        shape.Transform = transform;

        return new GeometryDrawing(
            grey ? Fill(GreyTop, GreyBottom) : Fill(CloudTop, CloudBottom),
            new Pen(new SolidColorBrush(grey ? GreyRim : CloudRim), 4),
            shape);
    }

    /// <summary>Rain falling below the cloud, slanting left; drizzle shorter and finer.</summary>
    private static Drawing Drops(double[] xs, bool long_)
    {
        var lines = new GeometryGroup();
        var length = long_ ? 46 : 26;
        foreach (var x in xs)
        {
            lines.Children.Add(new LineGeometry(new Point(x, 178), new Point(x - (length * 0.32), 178 + length)));
        }

        var pen = new Pen(new LinearGradientBrush(RainTop, RainBottom, 90), long_ ? 15 : 12)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        return new GeometryDrawing(null, pen, lines);
    }

    private static Drawing Flakes(double[] xs)
    {
        var dots = new GeometryGroup();
        for (var i = 0; i < xs.Length; i++)
        {
            var y = (i % 2 == 0) == (xs.Length != 1) ? 196 : 224;
            dots.Children.Add(new EllipseGeometry(new Point(xs[i] - 6, y), 15, 15));
        }

        return new GeometryDrawing(new SolidColorBrush(SnowFill), new Pen(new SolidColorBrush(SnowRim), 4), dots);
    }

    private static Drawing Bolt()
    {
        var figure = new PathFigure { StartPoint = new Point(146, 160), IsClosed = true };
        foreach (var point in new Point[] { new(102, 216), new(130, 216), new(114, 252), new(170, 192), new(140, 192), new(164, 160) })
        {
            figure.Segments.Add(new LineSegment(point, true) { IsSmoothJoin = true });
        }

        return new GeometryDrawing(
            Fill(BoltTop, BoltBottom),
            new Pen(new SolidColorBrush(BoltRim), 4) { LineJoin = PenLineJoin.Round },
            new PathGeometry([figure]));
    }

    private static Drawing FogLines()
    {
        var lines = new GeometryGroup();
        lines.Children.Add(new LineGeometry(new Point(56, 188), new Point(200, 188)));
        lines.Children.Add(new LineGeometry(new Point(80, 220), new Point(176, 220)));
        return new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(FogLine), 15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            lines);
    }

    /// <summary>
    /// The temperature, white on a dark rounded tab at the lower right, which reads on the light
    /// bar and the dark one alike.
    /// </summary>
    private static Drawing Tab(string degrees)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double size = 80;
        Geometry text;
        Rect bounds;
        while (true)
        {
            var formatted = new FormattedText(
                degrees, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, 1.0);
            text = formatted.BuildGeometry(new Point(0, 0));
            bounds = text.Bounds;
            if (bounds.Width + 36 <= Box - 4 || size <= 44)
            {
                break;
            }

            size -= 8;
        }

        const double height = 86;
        var width = Math.Max(height, bounds.Width + 36);
        var tab = new Rect(Box - 2 - width, Box - 2 - height, width, height);
        text.Transform = new TranslateTransform(
            tab.X + ((tab.Width - bounds.Width) / 2) - bounds.X,
            tab.Y + ((tab.Height - bounds.Height) / 2) - bounds.Y);

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(TabFill), new Pen(new SolidColorBrush(TabRim), 3), new RectangleGeometry(tab, height / 2, height / 2)));
        group.Children.Add(new GeometryDrawing(Brushes.White, null, text));
        return group;
    }

    /// <summary>
    /// A red disc with a white exclamation mark at the lower right, where the temperature's tab
    /// would be: the weather wants a place.
    /// </summary>
    private static Drawing Mark()
    {
        const double radius = 52;
        var centre = new Point(Box - 2 - radius, Box - 2 - radius);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new LinearGradientBrush(Color.FromRgb(0xF0, 0x4A, 0x4A), Color.FromRgb(0xC4, 0x2B, 0x1C), 90),
            new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), 5),
            new EllipseGeometry(centre, radius, radius)));

        var stroke = new Pen(Brushes.White, 15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        group.Children.Add(new GeometryDrawing(
            null, stroke, new LineGeometry(new Point(centre.X, centre.Y - 28), new Point(centre.X, centre.Y + 6))));
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new EllipseGeometry(new Point(centre.X, centre.Y + 27), 9, 9)));
        return group;
    }

    /// <summary>The picture's paint: lighter at the upper left than at the lower right.</summary>
    private static LinearGradientBrush Fill(Color top, Color bottom) =>
        new(top, bottom, new Point(0.2, 0.1), new Point(0.85, 0.95));
}
