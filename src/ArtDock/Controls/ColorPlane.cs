using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Dock;

namespace ArtDock.Controls;

/// <summary>
/// A square of every colour at one hue: lightness up the side, how vivid across — chroma in
/// OKLCH, saturation in HSL — with a ring on the colour chosen. Drawn, not templated, as the
/// wheel it replaces was.
/// </summary>
/// <remarks>
/// <para>
/// In OKLCH not every point is a colour an sRGB screen can show. Those past it are drawn dimmed
/// — the nearest colour the screen has, half lost in grey — and a line runs along the edge
/// between, so how vivid a hue can be at a lightness is there to see rather than found by the
/// slider stopping. The chroma's axis is fixed, the same as its slider's, so the ring does not
/// move when only the hue does.
/// </para>
/// <para>
/// The picture is made at the display's own pixels, once per hue and model, by
/// <see cref="ColorSpaces"/>; the ring is drawn over it on every move.
/// </para>
/// </remarks>
public sealed class ColorPlane : FrameworkElement
{
    /// <summary>The square's side, in device-independent pixels.</summary>
    public const double Side = 168;

    private static readonly Pen RingPen = Frozen(new Pen(Brushes.White, 2));
    private static readonly Pen RingShadowPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 4));
    private static readonly Pen EdgePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Pen BorderPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80)), 1));

    /// <summary>What a colour past the screen's reach is mixed with, and how much of it.</summary>
    private static readonly Color Dim = Color.FromRgb(0x60, 0x60, 0x60);
    private const double DimShare = 0.55;

    private BitmapSource? _picture;
    private (bool Oklch, double Hue, int Pixels)? _drawn;
    private Geometry? _edge;

    private bool _oklch = true;
    private double _hue;
    private Point _at;
    private bool _dragging;

    public ColorPlane()
    {
        Width = Side;
        Height = Side;
        Focusable = false;
        Cursor = Cursors.Cross;
        SnapsToDevicePixels = true;
    }

    /// <summary>Raised as the ring is pressed or dragged, with where it now is, each 0 to 1.</summary>
    /// <remarks>Across is how vivid, from none; down is how dark, from white.</remarks>
    public event EventHandler<Point>? Moved;

    /// <summary>
    /// Sets which square is shown — OKLCH's lightness and chroma, or HSL's lightness and
    /// saturation — at which hue, and where the ring is, each 0 to 1.
    /// </summary>
    public void Show(bool oklch, double hue, Point at)
    {
        var redraw = oklch != _oklch || Math.Abs(hue - _hue) > 1e-9;
        _oklch = oklch;
        _hue = hue;
        _at = new Point(Math.Clamp(at.X, 0, 1), Math.Clamp(at.Y, 0, 1));
        if (redraw)
        {
            _drawn = null;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(0, 0, Side, Side);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var pixels = Math.Max(16, (int)Math.Round(Side * scale));

        if (_drawn != (_oklch, _hue, pixels))
        {
            (_picture, _edge) = Paint(_oklch, _hue, pixels);
            _drawn = (_oklch, _hue, pixels);
        }

        drawingContext.PushClip(new RectangleGeometry(bounds, 6, 6));
        drawingContext.DrawImage(_picture, bounds);
        if (_edge is not null)
        {
            drawingContext.DrawGeometry(null, EdgePen, _edge);
        }

        drawingContext.Pop();
        drawingContext.DrawRoundedRectangle(null, BorderPen, bounds, 6, 6);

        var ring = new Point(_at.X * Side, _at.Y * Side);
        drawingContext.DrawEllipse(null, RingShadowPen, ring, 7, 7);
        drawingContext.DrawEllipse(null, RingPen, ring, 7, 7);
    }

    /// <summary>
    /// The square's picture at a hue, <paramref name="pixels"/> to a side, and — in OKLCH — the
    /// edge of what sRGB can show, in device-independent pixels.
    /// </summary>
    public static (BitmapSource Picture, Geometry? Edge) Paint(bool oklch, double hue, int pixels)
    {
        var stride = pixels * 4;
        var data = new byte[stride * pixels];

        // How far chroma reaches on the screen at each row's lightness, found once a row: a pixel
        // is past the edge when its chroma is past the row's.
        var reach = new double[pixels];
        for (var row = 0; row < pixels; row++)
        {
            var lightness = 1 - ((row + 0.5) / pixels);
            reach[row] = oklch ? ColorSpaces.MaxChromaAt(lightness, hue) : double.PositiveInfinity;
        }

        for (var row = 0; row < pixels; row++)
        {
            var lightness = 1 - ((row + 0.5) / pixels);
            for (var column = 0; column < pixels; column++)
            {
                var across = (column + 0.5) / pixels;
                double r, g, b;
                var outside = false;
                if (oklch)
                {
                    var chroma = across * ColorSpaces.MaxChroma;
                    // Past the row's edge and not a colour the screen shows: near blue, whose hue
                    // bends, a little of what lies past the edge can still be shown, and picked.
                    outside = chroma > reach[row] && !ColorSpaces.IsOnScreen(lightness, chroma, hue);
                    (r, g, b) = ColorSpaces.FromOklch(lightness, outside ? reach[row] : chroma, hue);
                }
                else
                {
                    (r, g, b) = ColorSpaces.ToRgb(ColorModel.Hsl, hue, across * 100, lightness * 100);
                }

                var i = (row * stride) + (column * 4);
                data[i] = Channel(b, Dim.B, outside);
                data[i + 1] = Channel(g, Dim.G, outside);
                data[i + 2] = Channel(r, Dim.R, outside);
                data[i + 3] = 0xFF;
            }
        }

        var picture = BitmapSource.Create(pixels, pixels, 96, 96, PixelFormats.Bgra32, null, data, stride);
        picture.Freeze();

        return (picture, oklch ? Edge(reach) : null);
    }

    private static byte Channel(double value, byte dim, bool outside)
    {
        var mixed = outside ? (value * 255 * (1 - DimShare)) + (dim * DimShare) : value * 255;
        return (byte)Math.Round(Math.Clamp(mixed, 0, 255));
    }

    /// <summary>The line along the edge of sRGB, from the rows' reach.</summary>
    private static Geometry? Edge(double[] reach)
    {
        var rows = reach.Length;
        var figure = new PathFigure { IsClosed = false, IsFilled = false };
        var started = false;
        for (var row = 0; row < rows; row++)
        {
            var x = Math.Min(reach[row] / ColorSpaces.MaxChroma, 1) * Side;
            var y = (row + 0.5) / rows * Side;
            if (!started)
            {
                figure.StartPoint = new Point(x, y);
                started = true;
            }
            else
            {
                figure.Segments.Add(new LineSegment(new Point(x, y), isStroked: true));
            }
        }

        if (!started)
        {
            return null;
        }

        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragging = CaptureMouse();
        MoveTo(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && e.LeftButton == MouseButtonState.Pressed)
        {
            MoveTo(e.GetPosition(this));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    private void MoveTo(Point point)
    {
        _at = new Point(Math.Clamp(point.X / Side, 0, 1), Math.Clamp(point.Y / Side, 0, 1));
        InvalidateVisual();
        Moved?.Invoke(this, _at);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
