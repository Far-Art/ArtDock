using System.Numerics;
using System.Runtime.InteropServices;
using ArtDock.Dock;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace ArtDock.Interop;

/// <summary>
/// The bar, drawn by the compositor: a blurred sheet of whatever is behind a window, cut to a
/// rounded rectangle of any radius, with the bar's fill, rim and shadow drawn with it.
/// </summary>
/// <remarks>
/// <para>
/// The composition API rather than <c>SetWindowCompositionAttribute</c>, for one reason:
/// shape. The accent policy blurs the whole window rect and there is no way to tell it
/// otherwise — a window region is accepted, and <c>GetWindowRgnBox</c> reads the rounded
/// shape back, but DWM composes straight over it. That left a square-cornered slab of blur
/// poking out of a stadium-ended bar, and the only way round it was to shrink the sheet
/// until its corners cleared, which trades the poking corners for unblurred gaps under the
/// bar's ends.
/// </para>
/// <para>
/// A composition visual takes a <see cref="CompositionGeometricClip"/>, which does take a
/// radius. The sheet is then exactly the bar's shape at any roundness, with nothing given
/// up at the ends.
/// </para>
/// <para>
/// The bar itself is drawn here as well, and not by the dock's own window, because the two
/// cannot be made to reach the screen together. Changes made here go to DWM straight from the
/// thread that makes them; the dock's window is drawn by WPF's render thread and handed over
/// with <c>UpdateLayeredWindow</c>. Captured frame by frame, the blur's edge arrived a frame or
/// two ahead of the bar's while it grew or shrank, and by no fixed amount — so no delay could
/// keep two edges that have to coincide on the same frame. Drawn here, the bar's outline, the
/// blur under it and the shadow around it are set in one batch and cannot come apart. Only the
/// icons are left to the dock's window: they sit well inside the bar, where arriving a frame
/// apart moves nothing into view, and the dock tells the sheet of the bar's shape late enough
/// that, most frames, they arrive together (<c>DockBar.RenderedBarRect</c>).
/// </para>
/// <para>
/// The window shadow DWM would give a framed window is no use: DWM shadows a window's rect,
/// so a rectangular window holding a pill-shaped visual would cast a rectangular shadow. The
/// shadow drawn here is the dock's own, ring for ring (<see cref="BarShadow"/>).
/// </para>
/// </remarks>
internal sealed class CompositionBackdrop : IDisposable
{
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root;

    /// <summary>The shadow's rings, one shape each, under everything else.</summary>
    private readonly ShapeVisual _shadow;
    private readonly CompositionRoundedRectangleGeometry[] _rings;
    private readonly CompositionSpriteShape[] _ringShapes;
    private readonly CompositionColorBrush[] _ringBrushes;

    /// <summary>The shadow's shape: the bar's, or a menu's.</summary>
    private readonly BarShadow.Profile _shadowAs;

    /// <summary>Where the rings were last put, in device pixels, for drawing them again holed or whole.</summary>
    private readonly BarShadow.Ring[] _ringLayout;

    /// <summary>How wide each ring's band was last stroked, so one that has not changed is not set again.</summary>
    private readonly float[] _ringStrokes;

    /// <summary>
    /// Everything round the bar but the bar, which the shadow is clipped to under the material —
    /// see <see cref="HoleShadow"/>. Made the first time it is wanted.
    /// </summary>
    private CompositionPathGeometry? _aroundBar;

    private CompositionGeometricClip? _shadowClip;

    /// <summary>True while <see cref="_shadowClip"/> is on the shadow.</summary>
    private bool _shadowClipped;

    /// <summary>True while the shadow is drawn with the bar taken out of it.</summary>
    private bool _holed;

    /// <summary>Holds the blur and its wash, sized to the bar and clipped to its shape.</summary>
    private readonly InsetClip _span;
    private readonly ContainerVisual _sheet;
    private readonly CompositionRoundedRectangleGeometry _shape;
    private readonly CompositionGeometricClip _clip;
    private readonly SpriteVisual _blur;
    private readonly SpriteVisual _tint;

    /// <summary>The bare frosting the blur is by default: Windows' own blur of the desktop.</summary>
    private readonly CompositionBrush _frost;

    /// <summary>
    /// The taskbar's acrylic and what it is made from, while the bar matches the taskbar — see
    /// <see cref="SetMaterial"/>. Made the first time it is asked for, so a dock that never
    /// matches the taskbar never makes them.
    /// </summary>
    private CompositionEffectBrush? _acrylic;

    private CompositionBackdropBrush? _behind;
    private CompositionImages? _images;
    private CompositionDrawingSurface? _grainSurface;
    private CompositionSurfaceBrush? _grain;
    private bool _grainTried;

    /// <summary>The bar's fill, to its edge, and its rim over that, over the blur.</summary>
    private readonly ShapeVisual _face;
    private readonly CompositionRoundedRectangleGeometry _body;
    private readonly CompositionSpriteShape _fillShape;
    private readonly CompositionRoundedRectangleGeometry _outline;
    private readonly CompositionSpriteShape _faceShape;
    private readonly CompositionColorBrush _fill;
    private readonly CompositionColorBrush _rim;

    /// <summary>The bar's fill while it is a gradient, made the first time one is asked for.</summary>
    private CompositionLinearGradientBrush? _gradient;
    private CompositionColorGradientStop? _gradientStart;
    private CompositionColorGradientStop? _gradientMiddle;
    private CompositionColorGradientStop? _gradientEnd;
    private double _gradientAngle;

    /// <summary>The bar's fill while it is a round gradient, with stops of its own: a stop is one brush's.</summary>
    private CompositionRadialGradientBrush? _radial;
    private CompositionColorGradientStop[]? _radialStops;
    private BarPalette.GradientShape _gradientShape;

    /// <summary>
    /// The sheet's clip and the bar's face as paths, for the bar's corners —
    /// none of which the compositor's rounded rectangle can draw, its own round ones being plain
    /// circles. Made the first time they are wanted; the rounded rectangles above are kept up to
    /// date alongside, and swapped back in for a sheet given no corners to draw, as the one under
    /// an open group is.
    /// </summary>
    private CompositionPathGeometry? _shapePath;

    private CompositionPathGeometry? _bodyPath;

    private CompositionPathGeometry? _outlinePath;

    /// <summary>The corners drawn as paths, or null while the plain rounded rectangles are.</summary>
    private BarCorners? _corners;

    /// <summary>Set once a path has failed to build, after which every shape is drawn round.</summary>
    private bool _noPaths;

    /// <summary>The bar last set, in device pixels, for the hole in the shadow — see <see cref="HoleShadow"/>.</summary>
    private (double X, double Y, double Width, double Height, double Radius) _bar;

    private CompositionBackdrop(Compositor compositor, DesktopWindowTarget target, Color tint, BarShadow.Profile shadowAs)
    {
        _compositor = compositor;
        _target = target;
        _shadowAs = shadowAs;
        _ringLayout = new BarShadow.Ring[shadowAs.RingCount];
        _ringStrokes = new float[shadowAs.RingCount];

        _root = compositor.CreateContainerVisual();
        _root.RelativeSizeAdjustment = Vector2.One;

        // What reaches past the display's sides is cut off there, as the dock's own drawing is:
        // see SetSpan.
        _span = compositor.CreateInsetClip();
        _root.Clip = _span;

        // The shadow: the dock's rings, drawn here as the bands between them. Nothing punches the
        // bar out of them here: the blur laid over the bar next is opaque, and hides whatever is
        // under it.
        _shadow = compositor.CreateShapeVisual();
        _shadow.RelativeSizeAdjustment = Vector2.One;
        _rings = new CompositionRoundedRectangleGeometry[shadowAs.RingCount];
        _ringShapes = new CompositionSpriteShape[shadowAs.RingCount];
        _ringBrushes = new CompositionColorBrush[shadowAs.RingCount];

        // Each ring a band at the alpha the stack comes to there, faded to the shadow's strength,
        // with no opacity over the visual — see BarShadow.Profile.BandAlphas. A band is a stroke
        // and the innermost ring of a pass a fill, which is the layout's and never changes: set
        // here, once. Where and how wide is DrawRings', once the bar is known.
        shadowAs.Rings(default, 0, 1, _ringLayout);
        var faded = shadowAs.BandAlphas(BarShadow.Opacity(BarShadow.DefaultStrength));
        for (var i = 0; i < _rings.Length; i++)
        {
            _rings[i] = compositor.CreateRoundedRectangleGeometry();
            _ringShapes[i] = compositor.CreateSpriteShape(_rings[i]);
            _ringBrushes[i] = compositor.CreateColorBrush(Color.FromArgb(faded[i], 0, 0, 0));
            if (Inside(i) is null)
            {
                _ringShapes[i].FillBrush = _ringBrushes[i];
            }
            else
            {
                _ringShapes[i].StrokeBrush = _ringBrushes[i];
            }

            _shadow.Shapes.Add(_ringShapes[i]);
        }

        // The blur, as a sheet the size of the bar, cut to its shape. Sized to the bar rather
        // than to the window, so DWM is not asked to blur the window's whole width for the
        // sake of the part the clip keeps.
        _sheet = compositor.CreateContainerVisual();
        _shape = compositor.CreateRoundedRectangleGeometry();
        _clip = compositor.CreateGeometricClip(_shape);
        _sheet.Clip = _clip;

        // Blurs what is behind the window, which is what the taskbar shows and what the web
        // component's backdrop-filter does.
        _blur = compositor.CreateSpriteVisual();
        _blur.RelativeSizeAdjustment = Vector2.One;
        _frost = compositor.CreateHostBackdropBrush();
        _blur.Brush = _frost;

        // The host backdrop is bare frosting; without a wash over it the bar reads as washed
        // out rather than as a material.
        _tint = compositor.CreateSpriteVisual();
        _tint.RelativeSizeAdjustment = Vector2.One;
        _tint.Brush = compositor.CreateColorBrush(tint);

        _sheet.Children.InsertAtTop(_blur);
        _sheet.Children.InsertAtTop(_tint);

        // The bar's face: its fill to the edge, and its rim drawn over the fill just inside the
        // edge, as the dock draws them with the blur off. Two shapes, not one filled and
        // stroked: that stops the fill at the rim's middle, and leaves the rim's outer half on
        // whatever is behind the bar.
        _face = compositor.CreateShapeVisual();
        _face.RelativeSizeAdjustment = Vector2.One;
        _fill = compositor.CreateColorBrush(default);
        _rim = compositor.CreateColorBrush(default);
        _body = compositor.CreateRoundedRectangleGeometry();
        _fillShape = compositor.CreateSpriteShape(_body);
        _fillShape.FillBrush = _fill;
        _outline = compositor.CreateRoundedRectangleGeometry();
        _faceShape = compositor.CreateSpriteShape(_outline);
        _faceShape.StrokeBrush = _rim;
        _face.Shapes.Add(_fillShape);
        _face.Shapes.Add(_faceShape);

        _root.Children.InsertAtTop(_shadow);
        _root.Children.InsertAtTop(_sheet);
        _root.Children.InsertAtTop(_face);
        target.Root = _root;
    }

    /// <summary>
    /// Attaches a backdrop to a window, or returns null if this machine will not give us one.
    /// </summary>
    /// <param name="tint">Wash drawn over the blur, to keep it from reading as bare frosting.</param>
    /// <param name="shadowAs">The shape of the shadow drawn round it: the bar's when not given.</param>
    public static CompositionBackdrop? TryCreate(nint hwnd, Color tint, BarShadow.Profile? shadowAs = null)
    {
        try
        {
            EnsureDispatcherQueue();

            // Without this the host backdrop brush comes back solid black: it was built for
            // windows that are handed the desktop's blur, and a plain Win32 window has to
            // opt in before DWM will sample anything for it.
            DesktopComposition.EnableHostBackdropSampling(hwnd);

            var compositor = new Compositor();

            // The only route from a Compositor to a target on an ordinary HWND.
            var interop = compositor.As<ICompositorDesktopInterop>();
            interop.CreateDesktopWindowTarget(hwnd, isTopmost: false, out var abi);
            var target = MarshalInterface<DesktopWindowTarget>.FromAbi(abi);
            Marshal.Release(abi);

            return new CompositionBackdrop(compositor, target, tint, shadowAs ?? BarShadow.Bar);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException
            or TypeLoadException or DllNotFoundException or EntryPointNotFoundException)
        {
            // No composition on this machine, or the interop moved, or the compositor refused this
            // thread — which it does, as access denied, on a thread with no dispatcher queue. The
            // caller falls back.
            return null;
        }
    }

    /// <summary>
    /// Puts the bar — blur, fill, rim and shadow — at a rounded rectangle inside the window.
    /// Everything is in device pixels, relative to the window's top-left.
    /// </summary>
    /// <param name="scale">Device pixels to a DIP, for the rim's width and the shadow's reach,
    /// which are the dock's in DIPs.</param>
    /// <remarks>
    /// Every part at once, in one batch, which is the point: the compositor sends a batch to
    /// DWM whole, so no frame can show the bar at one place and its blur or shadow at another.
    /// Fractions of a pixel are kept — the bar's width drifts by well under a pixel a frame
    /// near the ends of a wave, and an edge that followed it in whole pixels would step.
    /// </remarks>
    /// <param name="corners">The bar's corners, drawn as paths; null for a plain rounded rectangle,
    /// as is also drawn where this machine will not build a path.</param>
    public void SetShape(
        double x, double y, double width, double height, double radius, double scale, BarCorners? corners = null)
    {
        _bar = (x, y, width, height, radius);
        var shaped = _noPaths ? null : corners;
        _sheet.Offset = new Vector3((float)x, (float)y, 0);
        _sheet.Size = new Vector2((float)width, (float)height);
        SetRoundedRect(_shape, 0, 0, width, height, radius);

        // The rim is a whole number of pixels wide and drawn half its width inside the edge, so
        // it lands exactly inside the bar, as the dock's own pen does.
        var rim = BarOutline.RimWidth(scale);
        var inset = rim / 2;
        SetRoundedRect(_body, x, y, width, height, radius);
        SetRoundedRect(_outline, x + inset, y + inset, width - rim, height - rim, radius);
        _faceShape.StrokeThickness = (float)rim;

        // In the same batch, so a gradient stretches with the bar on every frame of the wave.
        PlaceGradient();

        SetCorners(shaped, x, y, width, height, radius, inset, rim);

        var bar = new System.Windows.Rect(x, y, width, height);
        var (caster, castRadius) = shaped is { } shape ? BarOutline.RoundedInside(bar, radius, shape) : (bar, radius);

        // The bar's shadow is cast from a little in from each end, as the dock casts it; a
        // menu's from the menu's own edges.
        if (_shadowAs == BarShadow.Bar)
        {
            caster = BarShadow.CastFrom(caster, pixel: 1);
        }

        _shadowAs.Rings(caster, castRadius, scale, _ringLayout);
        if (!DrawRings())
        {
            // The hole could not be made this time: the shadow is left whole rather than drawn
            // with holes in some rings and not others.
            _holed = false;
            DrawRings();
        }
    }

    /// <summary>
    /// Draws the clip and the face as paths of the corners' shape, or puts the rounded rectangles
    /// back for none. The shadow's rings stay rounded rectangles, of a size that keeps them inside
    /// the shape (<see cref="BarOutline.RoundedInside"/>): soft as the shadow is, the difference
    /// does not show, and a path for each ring on every frame of the wave would — under the
    /// material too, where the bar is taken out of all of them at once (<see cref="HoleShadow"/>).
    /// </summary>
    private void SetCorners(BarCorners? shape, double x, double y, double width, double height, double radius, double inset, double rim)
    {
        var paths = shape.HasValue;
        if (shape is { } corners)
        {
            try
            {
                _shapePath ??= _compositor.CreatePathGeometry();
                _bodyPath ??= _compositor.CreatePathGeometry();
                _outlinePath ??= _compositor.CreatePathGeometry();
                _shapePath.Path = Path(0, 0, width, height, radius, corners);
                _bodyPath.Path = Path(x, y, width, height, radius, corners);
                _outlinePath.Path = Path(x + inset, y + inset, width - rim, height - rim, radius, corners);
            }
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException
                or NotSupportedException or UnauthorizedAccessException)
            {
                _noPaths = true;
                paths = false;
            }
        }

        _corners = paths ? shape : null;
        _clip.Geometry = paths ? _shapePath : (CompositionGeometry)_shape;
        _fillShape.Geometry = paths ? _bodyPath : (CompositionGeometry)_body;
        _faceShape.Geometry = paths ? _outlinePath : (CompositionGeometry)_outline;
    }

    private static CompositionPath Path(double x, double y, double width, double height, double radius, BarCorners corners) =>
        new(new D2DOutline(new System.Windows.Rect(x, y, Math.Max(0, width), Math.Max(0, height)), radius, corners));

    /// <summary>
    /// Cuts everything off outside <paramref name="left"/> to <paramref name="right"/> across
    /// the window, in device pixels — the part of it on the dock's display, so a bar whose wave
    /// reaches past the display's side is not drawn on the display next door.
    /// </summary>
    /// <param name="width">The window's width, which the right inset is measured from.</param>
    public void SetSpan(double left, double right, double width)
    {
        _span.LeftInset = (float)Math.Max(0, left);
        _span.RightInset = (float)Math.Max(0, width - right);
    }

    /// <summary>The bar's fill, at its opacity, and its rim.</summary>
    public void SetColors(Color fill, Color rim) =>
        SetColors(fill, end: null, angle: 0, rim, middle: null, BarPalette.DefaultMidpoint, BarPalette.GradientShape.Linear);

    /// <summary>
    /// The bar's fill — one colour, or a gradient from <paramref name="fill"/> to
    /// <paramref name="end"/> at <paramref name="angle"/> degrees, each at its own opacity,
    /// passing through <paramref name="middle"/> at <paramref name="midpoint"/>, along a line or
    /// out from the middle as <paramref name="shape"/> has it — and its rim.
    /// </summary>
    /// <remarks>
    /// Drawn by the compositor, so the fade is blended at the precision the display composes in —
    /// ten bits a channel and more under Windows' advanced colour — where WPF would band it in eight.
    /// </remarks>
    public void SetColors(
        Color fill, Color? end, double angle, Color rim, Color? middle, double midpoint, BarPalette.GradientShape shape)
    {
        _rim.Color = rim;

        if (end is not { } last)
        {
            _fill.Color = fill;
            _fillShape.FillBrush = _fill;
            return;
        }

        _gradientShape = shape;
        if (shape != BarPalette.GradientShape.Linear)
        {
            if (_radial is null)
            {
                _radial = _compositor.CreateRadialGradientBrush();
                _radial.MappingMode = CompositionMappingMode.Absolute;
                _radialStops =
                [
                    _compositor.CreateColorGradientStop(0, fill),
                    _compositor.CreateColorGradientStop((float)midpoint, middle ?? fill),
                    _compositor.CreateColorGradientStop(1, last)
                ];
                foreach (var stop in _radialStops)
                {
                    _radial.ColorStops.Add(stop);
                }
            }

            _radialStops![0].Color = fill;
            _radialStops[1].Color = middle ?? fill;
            _radialStops[1].Offset = (float)midpoint;
            _radialStops[2].Color = last;
            PlaceGradient();
            _fillShape.FillBrush = _radial;
            return;
        }

        if (_gradient is null)
        {
            // Placed in the face's own pixels rather than relative to anything, so where its
            // ends fall does not hang on what a shape's brush is taken to be relative to.
            _gradient = _compositor.CreateLinearGradientBrush();
            _gradient.MappingMode = CompositionMappingMode.Absolute;
            _gradientStart = _compositor.CreateColorGradientStop(0, fill);
            _gradientMiddle = _compositor.CreateColorGradientStop((float)midpoint, middle ?? fill);
            _gradientEnd = _compositor.CreateColorGradientStop(1, last);
            _gradient.ColorStops.Add(_gradientStart);
            _gradient.ColorStops.Add(_gradientMiddle);
            _gradient.ColorStops.Add(_gradientEnd);
        }

        _gradientStart!.Color = fill;
        _gradientMiddle!.Color = middle ?? fill;
        _gradientMiddle.Offset = (float)midpoint;
        _gradientEnd!.Color = last;
        _gradientAngle = angle;
        PlaceGradient();
        _fillShape.FillBrush = _gradient;
    }

    /// <summary>Lays the gradient's ends across the bar at its angle, as <see cref="BarPalette.GradientEnds"/> has them.</summary>
    private void PlaceGradient()
    {
        var (x, y, width, height, _) = _bar;

        // A round one centred on the bar, reaching its corners, as the dock's own is.
        if (_gradientShape != BarPalette.GradientShape.Linear)
        {
            if (_radial is not null)
            {
                var (radiusX, radiusY) = BarPalette.GradientRadii(_gradientShape, width, height);
                _radial.EllipseCenter = new Vector2((float)(x + (width / 2)), (float)(y + (height / 2)));
                _radial.EllipseRadius = new Vector2((float)radiusX, (float)radiusY);
            }

            return;
        }

        if (_gradient is null)
        {
            return;
        }

        var (start, end) = BarPalette.GradientEnds(_gradientAngle, width, height);
        _gradient.StartPoint = new Vector2((float)(x + (start.X * width)), (float)(y + (start.Y * height)));
        _gradient.EndPoint = new Vector2((float)(x + (end.X * width)), (float)(y + (end.Y * height)));
    }

    /// <summary>
    /// How much of the whole sheet shows, 0 to 1 — blur, wash, fill, rim and shadow together:
    /// for a sheet that comes and goes by degrees, as the one under an open group does.
    /// </summary>
    public void SetOpacity(double opacity) => _root.Opacity = (float)Math.Clamp(opacity, 0, 1);

    private bool _shadowShown = true;
    private double _shadowStrength = BarShadow.DefaultStrength;
    private bool _faceShown = true;

    /// <summary>Whether the shadow is drawn round the shape: not under what casts its own.</summary>
    public void ShowShadow(bool show)
    {
        _shadowShown = show;
        ShowRings();
    }

    /// <summary>
    /// Whether the bar's face — its fill and rim — and its shadow are drawn, or only the blur:
    /// for while the window in front draws the bar, as the dock does while it hands the bar to
    /// the sheet or takes it back.
    /// </summary>
    public void ShowFace(bool show)
    {
        _faceShown = show;
        _face.IsVisible = show;
        ShowRings();
    }

    private void ShowRings() => _shadow.IsVisible = _faceShown && _shadowShown && _shadowStrength > 0;

    /// <summary>
    /// How strong the shadow is, 0 to 1 — the dock's own <c>DockBar.ShadowStrength</c>, which
    /// this one must match. Taken into each ring's alpha, not laid over the rings as an opacity
    /// (<see cref="BarShadow.Profile.BandAlphas"/>).
    /// </summary>
    public void SetShadowStrength(double strength)
    {
        strength = double.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : BarShadow.DefaultStrength;
        if (strength != _shadowStrength)
        {
            _shadowStrength = strength;
            var faded = _shadowAs.BandAlphas(BarShadow.Opacity(strength));
            for (var i = 0; i < _ringBrushes.Length; i++)
            {
                _ringBrushes[i].Color = Color.FromArgb(faded[i], 0, 0, 0);
            }
        }

        ShowRings();
    }

    /// <summary>
    /// Makes the sheet the taskbar's own material, or puts it back to the dock's: the bare blur
    /// under a wash, for a fill of the dock's choosing to go over.
    /// </summary>
    /// <param name="material">The taskbar's material, or null for the dock's own.</param>
    /// <param name="scale">Device pixels to a DIP, which the material's blur grows with.</param>
    /// <returns>
    /// True when the sheet now draws the material, and wants nothing painted over it. False when
    /// it is the dock's own blur — asked for, or because the material is a plain colour, or
    /// because this machine's compositor would not build it — and the fill is the caller's.
    /// </returns>
    /// <remarks>
    /// The material takes the blur's place and the wash's both: it blurs for itself, by its own
    /// amount, and a wash over it would be a second tint the taskbar does not have.
    /// </remarks>
    public bool SetMaterial(TaskbarMaterial? material, double scale)
    {
        // The shadow first: the material shows what is under it, so it cannot be had with the
        // shadow lying there.
        var acrylic = material is { Opaque: false } taskbar && HoleShadow(true)
            ? TaskbarAcrylic.TryCreate(
                _compositor, taskbar, scale, _behind ??= _compositor.CreateBackdropBrush(), Grain())
            : null;

        if (acrylic is null)
        {
            HoleShadow(!_blurred);
        }

        _blur.Brush = acrylic ?? _frost;
        _tint.IsVisible = acrylic is null;

        _acrylic?.Dispose();
        _acrylic = acrylic;
        return acrylic is not null;
    }

    /// <summary>True while the blur is drawn under the bar's face — see <see cref="SetBlurred"/>.</summary>
    private bool _blurred = true;

    /// <summary>
    /// Whether the bar's face is drawn over the blur, or over nothing — the bar with the blur
    /// off, drawn here all the same. True when it is as asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// So that turning the blur off or on is this and nothing else: the blur shown or not, under
    /// the same bar, in the one batch. The dock used to take the bar back when the blur went off
    /// and give it up when it came on, and its frames reach the screen at their own pace, a frame
    /// or two after this window's: however the hand-over was timed, the bar was seen to blink.
    /// </para>
    /// <para>
    /// With no blur, nothing hides the shadow lying under the bar, and a translucent fill would
    /// show it: so the bar is taken out of the shadow, as under the taskbar's material. False
    /// when that cannot be had, and the blur is left on.
    /// </para>
    /// </remarks>
    public bool SetBlurred(bool blurred)
    {
        if (blurred == _blurred)
        {
            return true;
        }

        _blurred = blurred;
        _sheet.IsVisible = blurred;
        if (HoleShadow(!blurred || _acrylic is not null))
        {
            return true;
        }

        _blurred = true;
        _sheet.IsVisible = true;
        HoleShadow(_acrylic is not null);
        return false;
    }

    /// <summary>
    /// Takes the bar's shape out of the shadow, or puts the shadow back whole. True when it is
    /// as asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Whole, the shadow runs on under the bar — its rings are whole rounded rectangles — and
    /// nothing shows it, since the dock's own blur is opaque. The taskbar's material is not:
    /// it works on whatever is behind it <i>in this window too</i>, and with the shadow there
    /// it came out three or four levels darker than the taskbar, measured. So under the
    /// material the shadow has a hole the shape of the bar.
    /// </para>
    /// <para>
    /// The rings are drawn whole, and the shadow clipped to everything round the bar but the bar
    /// (<see cref="D2DOutline.Around"/>) — a clip of a shape, as the blur has always had — in the
    /// one batch with everything else, so the hole cannot be a frame behind the bar.
    /// </para>
    /// <para>
    /// The hole was first cut by flattening the shadow and the bar's shape into a layer whose
    /// effect took one from the other. Found on 2026-11-28: on a 10-bit display with Windows'
    /// automatic colour management, the monitor showed that layer a couple of pixels off — a
    /// second outline below and left of the bar, there to the eye and in a photograph, never in
    /// a screenshot, which the display is composed afresh for. Then, until 2026-12-05, each ring
    /// was a path with the bar taken out of it by Direct2D: plain shapes, with no layer to
    /// misplace, but thirty-eight paths built on every frame the bar changed shape — 2.8 ms of
    /// the dock's thread a frame, and enough garbage to have the collector stop the dock twice a
    /// second through the wave's entry. The clip is one path a frame, and no layer either.
    /// </para>
    /// </remarks>
    private bool HoleShadow(bool hole)
    {
        if (hole == _holed)
        {
            return true;
        }

        _holed = hole;
        if (DrawRings())
        {
            return true;
        }

        _holed = false;
        DrawRings();
        return false;
    }

    /// <summary>
    /// Puts each ring's band where <see cref="_ringLayout"/> says — the ring less the next one in
    /// its pass, or the whole of the innermost — and takes the bar out of them all while
    /// <see cref="_holed"/>. False when the hole could not be made, and the caller draws the
    /// shadow whole.
    /// </summary>
    /// <remarks>
    /// Bands, so that nowhere is a pass laid down more than once: see
    /// <see cref="BarShadow.Profile.BandAlphas"/>. A band between two rings is a stroke along the
    /// line midway between them, as wide as the gap: a rounded rectangle drawn in by any amount
    /// is the one with its radius less by as much, so the stroke's inner edge is the next ring.
    /// A stroke rather than a path, which would have to be built afresh on every frame of the
    /// wave.
    /// </remarks>
    private bool DrawRings()
    {
        var reach = System.Windows.Rect.Empty;
        for (var i = 0; i < _rings.Length; i++)
        {
            var ring = _ringLayout[i];
            reach.Union(ring.Bounds);
            if (Inside(i) is { } next)
            {
                var gap = Gap(ring, next);
                SetRoundedRect(
                    _rings[i], ring.Bounds.X + (gap / 2), ring.Bounds.Y + (gap / 2),
                    ring.Bounds.Width - gap, ring.Bounds.Height - gap, ring.Radius - (gap / 2));

                // The gap is the layout's at this scale, and the same on every frame of the wave.
                if ((float)gap != _ringStrokes[i])
                {
                    _ringStrokes[i] = (float)gap;
                    _ringShapes[i].StrokeThickness = (float)gap;
                }
            }
            else
            {
                SetRoundedRect(_rings[i], ring.Bounds.X, ring.Bounds.Y, ring.Bounds.Width, ring.Bounds.Height, ring.Radius);
            }
        }

        if (!_holed || _noPaths)
        {
            ClipShadow(false);
            return !_holed;
        }

        try
        {
            // Everything the rings reach, and the bar, which they are pushed down from under:
            // the hole has to be wholly inside what it is taken out of. A pixel more all round,
            // for the rings' soft edges.
            var bar = new System.Windows.Rect(_bar.X, _bar.Y, Math.Max(0, _bar.Width), Math.Max(0, _bar.Height));
            reach.Union(bar);
            reach.Inflate(1, 1);

            _aroundBar ??= _compositor.CreatePathGeometry();
            _aroundBar.Path = new CompositionPath(D2DOutline.Around(reach, bar, _bar.Radius, _corners));
            _shadowClip ??= _compositor.CreateGeometricClip(_aroundBar);
            ClipShadow(true);
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException
            or NotSupportedException or UnauthorizedAccessException)
        {
            ClipShadow(false);
            return false;
        }
    }

    /// <summary>Puts the clip round the bar on the shadow, or takes it off: only when that is a change.</summary>
    private void ClipShadow(bool clip)
    {
        if (clip == _shadowClipped)
        {
            return;
        }

        _shadowClipped = clip;
        _shadow.Clip = clip ? _shadowClip : null;
    }

    /// <summary>The next ring in from ring <paramref name="index"/> in its pass, or null for the innermost.</summary>
    private BarShadow.Ring? Inside(int index) =>
        index + 1 < _ringLayout.Length && _ringLayout[index + 1].Pass == _ringLayout[index].Pass
            ? _ringLayout[index + 1]
            : null;

    /// <summary>How far in from a ring the next one lies, on every side: a pass's rings are concentric.</summary>
    private static double Gap(BarShadow.Ring ring, BarShadow.Ring next) =>
        Math.Max(0, Math.Max(ring.Bounds.Width - next.Bounds.Width, ring.Bounds.Height - next.Bounds.Height) / 2);

    /// <summary>
    /// The material's grain, as a brush that tiles from the sheet's corner at its own size —
    /// or null where it cannot be had, and the material goes without its texture.
    /// </summary>
    /// <remarks>
    /// Tried once. It takes a Direct3D device to hand the compositor a picture, and a machine
    /// that refuses one will refuse it again on the next slider tick.
    /// </remarks>
    private CompositionSurfaceBrush? Grain()
    {
        if (_grainTried)
        {
            return _grain;
        }

        _grainTried = true;
        _images = CompositionImages.TryCreate(_compositor);
        _grainSurface = _images?.Upload(TaskbarAcrylic.Grain());
        if (_grainSurface is null)
        {
            return null;
        }

        _grain = _compositor.CreateSurfaceBrush(_grainSurface);
        _grain.Stretch = CompositionStretch.None;
        _grain.HorizontalAlignmentRatio = 0;
        _grain.VerticalAlignmentRatio = 0;
        return _grain;
    }

    /// <summary>
    /// Clamped, because a radius over half the shorter side makes the geometry invalid rather
    /// than simply rounder.
    /// </summary>
    private static void SetRoundedRect(
        CompositionRoundedRectangleGeometry geometry, double x, double y, double width, double height, double radius)
    {
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        var corner = (float)Math.Clamp(radius, 0, Math.Min(width, height) / 2);

        geometry.Offset = new Vector2((float)x, (float)y);
        geometry.Size = new Vector2((float)width, (float)height);
        geometry.CornerRadius = new Vector2(corner, corner);
    }

    public void Dispose()
    {
        _root.Children.RemoveAll();
        _face.Shapes.Clear();
        _shadow.Shapes.Clear();
        _fillShape.Dispose();
        _body.Dispose();
        _bodyPath?.Dispose();
        _faceShape.Dispose();
        _outline.Dispose();
        _fill.Dispose();
        _gradient?.ColorStops.Clear();
        _gradientStart?.Dispose();
        _gradientMiddle?.Dispose();
        _gradientEnd?.Dispose();
        _gradient?.Dispose();
        _radial?.ColorStops.Clear();
        foreach (var stop in _radialStops ?? [])
        {
            stop.Dispose();
        }

        _radial?.Dispose();
        _rim.Dispose();
        _face.Dispose();
        _sheet.Children.RemoveAll();
        _tint.Dispose();
        _blur.Dispose();
        _acrylic?.Dispose();
        _shapePath?.Dispose();
        _outlinePath?.Dispose();
        _frost.Dispose();
        _behind?.Dispose();
        _grain?.Dispose();
        _grainSurface?.Dispose();
        _images?.Dispose();
        _sheet.Clip = null;
        _clip.Dispose();
        _shape.Dispose();
        _sheet.Dispose();

        foreach (var ring in _ringShapes)
        {
            ring.Dispose();
        }

        foreach (var ring in _rings)
        {
            ring.Dispose();
        }

        _shadow.Clip = null;
        _shadowClip?.Dispose();
        _aroundBar?.Dispose();

        foreach (var brush in _ringBrushes)
        {
            brush.Dispose();
        }

        _shadow.Dispose();
        _root.Clip = null;
        _span.Dispose();
        _root.Dispose();
        _target.Dispose();
        _compositor.Dispose();
    }

    /// <summary>
    /// A <c>Compositor</c> can only be built on a thread that has a dispatcher queue, and
    /// WPF's message loop is not one — so one is made, the first time a sheet is made on a
    /// thread that has none.
    /// </summary>
    /// <remarks>
    /// Per thread, since a queue belongs to the thread that made it. It used to be made once for
    /// the whole process, and a sheet made on any thread but the first found none: the compositor
    /// refused with access denied, which the fallback did not catch, so the sheet's constructor
    /// threw. The dock makes its sheet on its one UI thread and never met that; tests, each on a
    /// thread of its own, did at once.
    /// </remarks>
    internal static void EnsureDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null)
        {
            return;
        }

        var options = new DispatcherQueueOptions
        {
            Size = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = 2,      // DQTYPE_THREAD_CURRENT
            ApartmentType = 2    // DQTAT_COM_STA
        };

        CreateDispatcherQueueController(options, out _controller);
    }

    /// <summary>
    /// The controller of this thread's queue, held — never released — so the queue lasts as long
    /// as its thread.
    /// </summary>
    [ThreadStatic]
    private static nint _controller;

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [DllImport("CoreMessaging.dll", PreserveSig = false)]
    private static extern void CreateDispatcherQueueController(
        DispatcherQueueOptions options, out nint controller);

    [ComImport]
    [Guid("29E691FA-4567-4DCA-B319-D0F207EB6807")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(
            nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out nint target);

        void EnsureOnThread(uint threadId);
    }
}
