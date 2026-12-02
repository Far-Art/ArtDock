using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace ArtDock.Services;

/// <summary>
/// Windows' weather icons — the ones the taskbar's Widgets button shows, Microsoft's own files
/// (<c>taskbar_v10/Condition_Card</c>) — fetched once from Microsoft's file server, kept in the
/// settings folder, and read into WPF drawings for <see cref="WeatherArt"/>. Which one the weather
/// shows is named by its condition code (<see cref="MsnWeather.IconFor"/>).
/// </summary>
/// <remarks>
/// <para>
/// The set is the taskbar's: drawn at the taskbar's 24 px and set against the taskbar's own pixels,
/// its cloud matched to within a few levels, while the Widgets board's set
/// (<c>bundles/v1/weather/latest</c>) and MSN's older ones were three times as far.
/// </para>
/// <para>
/// They are not shipped with the dock: they are plain files, fetched the first time the weather item
/// is on the dock. Until they are, or if they cannot be had, the dock draws its own sky.
/// </para>
/// <para>
/// They are small SVGs in a 72-unit box, and only the little of SVG they use is read: paths,
/// circles and ellipses, filled with a colour or a linear or radial gradient, at an opacity. A drop
/// shadow (a filter) would be left out, as the dock casts its own shadow under every icon, and an
/// alpha mask — only ever a shape at one opacity — taken as a clip at that opacity. Anything else in
/// a file makes it unreadable, and the dock's own picture is used.
/// </para>
/// </remarks>
public static class WeatherIcons
{
    /// <summary>Every one of Windows' weather icons, by its file's name.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "SunnyDayV3", "MostlySunnyDay", "PartlyCloudyDayV3", "MostlyCloudyDayV2", "CloudyV3", "BlowingHailV2",
        "BlowingSnowV2", "LightRainV2", "FogV2", "FreezingRainV2", "HazySmokeV2", "ModerateRainV2", "HeavySnowV2",
        "HailDayV2", "LightRainShowerDay", "LightRainV3", "LightSnowV2", "RainShowersDayV2", "RainSnowV2",
        "SnowShowersDayV2", "ThunderstormsV2", "ClearNightV3", "MostlyClearNight", "PartlyCloudyNightV2",
        "MostlyCloudyNightV2", "HazeSmokeNightV2_106", "HailNightV2", "LightRainShowerNight", "RainShowersNightV2",
        "RainSnowShowersNightV2", "SnowShowersNightV2", "WindyV2"
    ];

    /// <summary>The pictures read so far, by name; null for one that could not be had.</summary>
    private static readonly ConcurrentDictionary<string, WeatherIcon?> Read = new(StringComparer.Ordinal);

    /// <summary>The picture with no reading, and with the red mark: the sun behind a cloud.</summary>
    public const string PlainName = "PartlyCloudyDayV3";

    /// <summary>Where they are kept once fetched.</summary>
    /// <remarks>A folder of the set's own, apart from the Widgets board's files an earlier build kept.</remarks>
    private static string Folder => Path.Combine(SettingsStore.Folder, "WeatherIcons", "Taskbar");

    /// <summary>Where Microsoft serves an icon.</summary>
    public static Uri UriFor(string name) =>
        new($"https://assets.msn.com/weathermapdata/1/static/weather/Icons/taskbar_v10/Condition_Card/{name}.svg");

    /// <summary>A picture read already, or null for one not yet read or that could not be.</summary>
    public static WeatherIcon? Get(string name) => Read.TryGetValue(name, out var icon) ? icon : null;

    /// <summary>Whether every icon has been read.</summary>
    public static bool AllRead => Names.All(name => Get(name) is not null);

    /// <summary>
    /// Makes sure every icon is read: from the folder they are kept in, or else fetched with
    /// <paramref name="get"/> and kept. One that cannot be fetched is asked for again next time.
    /// </summary>
    public static async Task EnsureAllAsync(Func<Uri, CancellationToken, Task<string?>> get, CancellationToken stop)
    {
        foreach (var name in Names)
        {
            if (stop.IsCancellationRequested)
            {
                return;
            }

            await EnsureAsync(name, get, stop).ConfigureAwait(false);
        }
    }

    private static async Task EnsureAsync(string name, Func<Uri, CancellationToken, Task<string?>> get, CancellationToken stop)
    {
        if (Get(name) is not null)
        {
            return;
        }

        var file = Path.Combine(Folder, name + ".svg");
        string? svg = null;
        try
        {
            if (File.Exists(file))
            {
                svg = await File.ReadAllTextAsync(file, stop).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            svg = null;
        }

        var fetched = false;
        if (svg is null)
        {
            svg = await get(UriFor(name), stop).ConfigureAwait(false);
            fetched = svg is not null;
        }

        if (svg is null)
        {
            return;
        }

        var icon = Use(name, svg);
        if (icon is not null && fetched)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                await File.WriteAllTextAsync(file, svg, stop).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept in memory for this run; fetched again next time.
            }
        }
    }

    /// <summary>Reads a picture's SVG and keeps what it read — null, and kept as such, for one it cannot.</summary>
    public static WeatherIcon? Use(string name, string svg)
    {
        var icon = Parse(svg);
        Read[name] = icon;
        return icon;
    }

    // ---- reading the files -----------------------------------------------------

    /// <summary>Reads one of Windows' weather SVGs into a frozen drawing, or null for one it cannot read.</summary>
    public static WeatherIcon? Parse(string svg)
    {
        try
        {
            var root = XDocument.Parse(svg).Root;
            if (root is null || root.Name.LocalName != "svg"
                || Numbers(Attr(root, "viewBox")) is not [var x, var y, var width, var height] || width <= 0 || height <= 0)
            {
                return null;
            }

            var defs = new Defs();
            foreach (var element in root.Descendants())
            {
                if (Attr(element, "id") is not { } id)
                {
                    continue;
                }

                switch (element.Name.LocalName)
                {
                    case "linearGradient":
                        defs.Brushes[id] = Gradient(element);
                        break;
                    case "radialGradient":
                        defs.Brushes[id] = RadialGradient(element);
                        break;
                    case "mask":
                        defs.Masks[id] = MaskOf(element, defs);
                        break;
                }
            }

            var drawing = Group(root, defs);
            drawing.Freeze();
            return new WeatherIcon(drawing, new Rect(x, y, width, height));
        }
        catch (Exception e) when (e is XmlException or FormatException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed class Defs
    {
        public Dictionary<string, Brush> Brushes { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (Geometry Shape, double Opacity)> Masks { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The children of a group, drawn in order.</summary>
    private static DrawingGroup Group(XElement element, Defs defs)
    {
        var group = new DrawingGroup();
        if (Url(Attr(element, "mask")) is { } maskId && defs.Masks.TryGetValue(maskId, out var mask))
        {
            group.ClipGeometry = mask.Shape;
            group.Opacity = mask.Opacity;
        }

        foreach (var child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "g":
                    group.Children.Add(Group(child, defs));
                    break;
                case "path" or "circle" or "ellipse" or "rect":
                    if (Shape(child, defs) is { } shape)
                    {
                        group.Children.Add(shape);
                    }

                    break;
                case "defs" or "mask" or "clipPath" or "filter" or "title" or "desc":
                    // Read beforehand, or not drawn: a clip to the picture's own box, a shadow.
                    break;
                default:
                    throw new NotSupportedException(child.Name.LocalName);
            }
        }

        return group;
    }

    private static Drawing? Shape(XElement element, Defs defs)
    {
        var fill = Attr(element, "fill") ?? "black";
        if (fill == "none")
        {
            return null;
        }

        Brush brush = Url(fill) is { } id
            ? defs.Brushes.TryGetValue(id, out var gradient) ? gradient : throw new FormatException(fill)
            : new SolidColorBrush(ColourOf(fill));

        var opacity = (Number(Attr(element, "fill-opacity")) ?? 1) * (Number(Attr(element, "opacity")) ?? 1);
        if (opacity < 1)
        {
            brush = brush.Clone();
            brush.Opacity = opacity;
        }

        return new GeometryDrawing(brush, null, Geometry(element));
    }

    private static Geometry Geometry(XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "path":
                // SVG fills non-zero unless told otherwise; WPF's path language starts even-odd.
                var rule = Attr(element, "fill-rule") == "evenodd" ? "F0 " : "F1 ";
                return System.Windows.Media.Geometry.Parse(rule + (Attr(element, "d") ?? throw new FormatException("d")));
            case "circle":
                var r = Number(Attr(element, "r")) ?? 0;
                return new EllipseGeometry(new Point(Number(Attr(element, "cx")) ?? 0, Number(Attr(element, "cy")) ?? 0), r, r);
            case "ellipse":
                return new EllipseGeometry(
                    new Point(Number(Attr(element, "cx")) ?? 0, Number(Attr(element, "cy")) ?? 0),
                    Number(Attr(element, "rx")) ?? 0,
                    Number(Attr(element, "ry")) ?? 0);
            default:
                return new RectangleGeometry(new Rect(
                    Number(Attr(element, "x")) ?? 0, Number(Attr(element, "y")) ?? 0,
                    Number(Attr(element, "width")) ?? 0, Number(Attr(element, "height")) ?? 0));
        }
    }

    /// <summary>A mask: the shapes in it, joined, and the opacity they are drawn at.</summary>
    private static (Geometry Shape, double Opacity) MaskOf(XElement mask, Defs defs)
    {
        Geometry? shape = null;
        var opacity = 1.0;
        foreach (var child in mask.Elements().Where(child => child.Name.LocalName is "path" or "circle" or "ellipse" or "rect"))
        {
            var geometry = Geometry(child);
            shape = shape is null ? geometry : new CombinedGeometry(GeometryCombineMode.Union, shape, geometry);
            opacity = Math.Min(opacity, Number(Attr(child, "fill-opacity")) ?? 1);
        }

        return (shape ?? System.Windows.Media.Geometry.Empty, opacity);
    }

    private static LinearGradientBrush Gradient(XElement element)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(Number(Attr(element, "x1")) ?? 0, Number(Attr(element, "y1")) ?? 0),
            EndPoint = new Point(Number(Attr(element, "x2")) ?? 0, Number(Attr(element, "y2")) ?? 0)
        };

        return Stopped(element, brush);
    }

    /// <summary>
    /// A radial gradient, in the drawing's own units, its circle carried by its
    /// <c>gradientTransform</c> — as MSN draws one: a unit circle at the origin, moved, turned and
    /// stretched into place.
    /// </summary>
    private static RadialGradientBrush RadialGradient(XElement element)
    {
        var centre = new Point(Number(Attr(element, "cx")) ?? 0, Number(Attr(element, "cy")) ?? 0);
        var radius = Number(Attr(element, "r")) ?? 0;
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = centre,
            GradientOrigin = new Point(Number(Attr(element, "fx")) ?? centre.X, Number(Attr(element, "fy")) ?? centre.Y),
            RadiusX = radius,
            RadiusY = radius
        };

        return Stopped(element, brush);
    }

    /// <summary>A gradient's stops, and the transform that places it, given to <paramref name="brush"/>.</summary>
    private static T Stopped<T>(XElement element, T brush)
        where T : GradientBrush
    {
        if (Attr(element, "gradientUnits") != "userSpaceOnUse")
        {
            throw new NotSupportedException("gradientUnits");
        }

        if (Attr(element, "gradientTransform") is { } transform)
        {
            brush.Transform = new MatrixTransform(TransformOf(transform));
        }

        foreach (var stop in element.Elements().Where(child => child.Name.LocalName == "stop"))
        {
            var colour = ColourOf(Attr(stop, "stop-color") ?? "black");
            colour.A = (byte)Math.Round(255 * Math.Clamp(Number(Attr(stop, "stop-opacity")) ?? 1, 0, 1));
            brush.GradientStops.Add(new GradientStop(colour, Number(Attr(stop, "offset")) ?? 0));
        }

        return brush;
    }

    /// <summary>
    /// An SVG transform list — <c>translate</c>, <c>rotate</c>, <c>scale</c> and <c>matrix</c> — as
    /// one matrix. SVG applies the last first, so each is put before the ones already read.
    /// </summary>
    public static Matrix TransformOf(string text)
    {
        var matrix = Matrix.Identity;
        foreach (System.Text.RegularExpressions.Match part in System.Text.RegularExpressions.Regex.Matches(text, @"(\w+)\s*\(([^)]*)\)"))
        {
            var values = Numbers(part.Groups[2].Value);
            var step = (part.Groups[1].Value, values) switch
            {
                ("translate", [var x]) => new Matrix(1, 0, 0, 1, x, 0),
                ("translate", [var x, var y]) => new Matrix(1, 0, 0, 1, x, y),
                ("scale", [var both]) => new Matrix(both, 0, 0, both, 0, 0),
                ("scale", [var x, var y]) => new Matrix(x, 0, 0, y, 0, 0),
                ("rotate", [var angle]) => Rotation(angle, 0, 0),
                ("rotate", [var angle, var x, var y]) => Rotation(angle, x, y),
                ("matrix", [var a, var b, var c, var d, var e, var f]) => new Matrix(a, b, c, d, e, f),
                _ => throw new NotSupportedException(part.Value)
            };
            matrix.Prepend(step);
        }

        return matrix;
    }

    private static Matrix Rotation(double angle, double x, double y)
    {
        var rotation = Matrix.Identity;
        rotation.RotateAt(angle, x, y);
        return rotation;
    }

    private static Color ColourOf(string text) => (Color)ColorConverter.ConvertFromString(text.Trim());

    private static string? Attr(XElement element, string name) => element.Attribute(name)?.Value;

    private static string? Url(string? value) =>
        value is { Length: > 6 } && value.StartsWith("url(#", StringComparison.Ordinal) && value.EndsWith(')')
            ? value[5..^1]
            : null;

    private static double? Number(string? text) =>
        text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double[] Numbers(string? text) =>
        text is null
            ? []
            : [.. text.Split([' ', ',', '\n', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => double.Parse(part, NumberStyles.Float, CultureInfo.InvariantCulture))];
}

/// <summary>One of Windows' weather icons, read: the drawing, and the box it is drawn in.</summary>
public sealed record WeatherIcon(Drawing Drawing, Rect Box);
