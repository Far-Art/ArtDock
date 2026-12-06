using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Interop;

namespace ArtDock.Views;

/// <summary>
/// A blurred sheet of whatever is behind the dock, sitting directly under the bar and cut
/// to the bar's own shape — and, where the compositor is there to do it, the bar itself.
/// </summary>
/// <remarks>
/// <para>
/// A second window because the dock's own cannot do this. <c>AllowsTransparency</c> puts
/// that window on a layered surface, and nothing — not DWM's materials, not the accent
/// policy, not a composition target — composes a backdrop behind a layered window. That is
/// why the bar was a flat fill where the web component it was modelled on has a blur.
/// </para>
/// <para>
/// Deliberately not a WPF <see cref="Window"/>, and deliberately created by hand: it needs
/// <c>WS_EX_NOREDIRECTIONBITMAP</c>, which can only be given at creation and which WPF's own
/// window never has. Without it the window keeps a redirection surface that DWM composes
/// <i>over</i> the composition visual, and the sheet comes out solid black. Nothing else about
/// the setup gives that away, so it is worth stating plainly. Not through WPF's
/// <see cref="HwndSource"/> either, which drops <c>WS_EX_LAYERED</c> from any style it is given.
/// </para>
/// <para>
/// It never takes input, which matters because it lies under the whole of a dock whose design
/// is that you can click through the gaps. <c>WS_EX_TRANSPARENT</c> was once thought enough
/// for that, and is not, reliably: a window with only that can still be where
/// <c>WindowFromPoint</c>, and so a click, lands — and the sheet, parked wider than the bar, was
/// found swallowing clicks beside both of the bar's ends. Layered as well, a window is passed by
/// altogether. The bar still takes clicks while this draws it: the dock paints an invisible
/// stand-in over it — see <see cref="DockBar.DrawsBar"/>.
/// </para>
/// </remarks>
public sealed class BackdropWindow : IDisposable
{
    /// <summary>Wash drawn over the blur, so it reads as a material rather than frosting.</summary>
    private static readonly Windows.UI.Color Tint =
        Windows.UI.Color.FromArgb(0x38, 0x14, 0x16, 0x20);

    private const string ClassName = "ArtDock.Backdrop";

    /// <summary>Held for as long as the process runs: Windows calls it for every sheet.</summary>
    private static readonly NativeMethods.WindowProc Procedure = OnWindowMessage;

    private static bool _registered;

    private readonly nint _hwnd;

    private CompositionBackdrop? _composition;
    private bool _acrylic;
    private bool _visible;
    private bool _disposed;
    private bool _topmost = true;

    private int _left;
    private int _top;
    private int _width;
    private int _height;

    /// <param name="tint">The wash over the blur, or null for the dock's own.</param>
    /// <param name="shadow">
    /// Whether the sheet draws a shadow round its shape, as the bar has: not for a sheet under
    /// something that casts its own.
    /// </param>
    /// <param name="shadowAs">The shape of that shadow: the bar's when not given.</param>
    public BackdropWindow(Color? tint = null, bool shadow = true, BarShadow.Profile? shadowAs = null)
    {
        Register();

        _hwnd = NativeMethods.CreateWindowEx(
            NativeMethods.WS_EX_TOOLWINDOW
                | NativeMethods.WS_EX_NOACTIVATE
                | NativeMethods.WS_EX_TRANSPARENT
                | NativeMethods.WS_EX_LAYERED
                | NativeMethods.WS_EX_NOREDIRECTIONBITMAP,
            ClassName,
            "ArtDock.Backdrop",
            NativeMethods.WS_POPUP,
            -32000, -32000, 1, 1,
            0, 0, NativeMethods.GetModuleHandle(null), 0);

        // As WPF's own window would, rather than carry a null handle into everything after.
        if (_hwnd == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        // A layered window shows nothing until it has been told how; fully opaque, since the
        // visuals carry their own alpha.
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 0xFF, NativeMethods.LWA_ALPHA);

        // Preferred over the accent policy for one reason: shape. A composition visual takes
        // a rounded-rectangle clip of any radius; the accent policy blurs the whole window
        // rect and cannot be told otherwise — see DesktopComposition.
        _composition = CompositionBackdrop.TryCreate(
            _hwnd, tint is { } wash ? Windows.UI.Color.FromArgb(wash.A, wash.R, wash.G, wash.B) : Tint, shadowAs);
        if (_composition is not null)
        {
            _composition.ShowShadow(shadow);
            _acrylic = true;
            return;
        }

        ApplyAccentFallback();
    }

    private static void Register()
    {
        if (_registered)
        {
            return;
        }

        var windowClass = new NativeMethods.WindowClass
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
            WindowProc = Marshal.GetFunctionPointerForDelegate(Procedure),
            Instance = NativeMethods.GetModuleHandle(null),
            ClassName = ClassName
        };

        NativeMethods.RegisterClassEx(ref windowClass);
        _registered = true;
    }

    /// <summary>True when the system gave us a backdrop of some kind.</summary>
    public bool IsAcrylic => _acrylic;

    /// <summary>
    /// True when the sheet draws the bar — fill, rim and shadow — as well as the blur under it,
    /// so the dock must not. The composition path: there the sheet is exactly the bar's shape,
    /// and the bar and its blur are drawn in one batch, which is the only way found to keep them
    /// on the same frame. The fallback can do neither, and only blurs, a rectangle kept inside
    /// the bar that the dock goes on drawing.
    /// </summary>
    public bool DrawsBar => _composition is not null;

    /// <summary>
    /// True when DWM is drawing this window's shadow. Only ever on the fallback path: DWM
    /// shadows a window's rect, so a rectangular window holding a pill-shaped visual would
    /// cast a rectangular shadow.
    /// </summary>
    public bool HasNativeShadow => _acrylic && _composition is null;

    /// <summary>
    /// How strong the shadow the sheet draws round the bar is, 0 to 1 — see
    /// <c>DockBar.ShadowStrength</c>, which it must match. Nothing to do on the fallback path,
    /// whose shadow is DWM's.
    /// </summary>
    public void SetShadowStrength(double strength) => _composition?.SetShadowStrength(strength);

    public bool IsVisible => _visible;

    /// <summary>
    /// Whether the sheet draws the bar — fill, rim and shadow — over its blur, or the blur alone
    /// for the window in front to draw the bar on. Nothing to do on the fallback path, which only
    /// ever blurs.
    /// </summary>
    public void ShowBar(bool show) => _composition?.ShowFace(show);

    /// <summary>
    /// Whether the bar the sheet draws is over the blur or over nothing. True when it is as
    /// asked: never without the blur on the fallback path, which draws no bar, nor where the
    /// shadow cannot be kept from under the bar — see <see cref="CompositionBackdrop.SetBlurred"/>.
    /// </summary>
    public bool SetBlurred(bool blurred) => _composition?.SetBlurred(blurred) ?? blurred;

    /// <summary>
    /// Shows the sheet straight under <paramref name="window"/>, in that window's band, in the
    /// one step: <see cref="Show"/> puts it at the top of its band first, over the window it
    /// belongs under, and a frame composed before it is put back under shows the blur over the
    /// dock's icons.
    /// </summary>
    public void ShowUnder(nint window)
    {
        if (_disposed || _visible)
        {
            return;
        }

        if (window == 0)
        {
            Show();
            return;
        }

        _visible = true;
        NativeMethods.SetWindowPos(
            _hwnd, window, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_SHOWWINDOW);
    }

    public nint Hwnd => _hwnd;

    public void Show()
    {
        if (_disposed || _visible)
        {
            return;
        }

        _visible = true;

        // SW_SHOWNA rather than SW_SHOW: this window must never take the foreground.
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNA);
        ApplyBand();
    }

    /// <summary>
    /// Keeps the sheet in the same z-order band as the dock. They are re-stacked against
    /// each other afterwards, and that only works between windows of the same band.
    /// </summary>
    /// <remarks>
    /// Only when the sheet is not in that band already — as the window says, not as last asked,
    /// so a band changed behind its back is still put right. This runs on every re-apply of the
    /// settings, every tick of every slider among them, and <c>HWND_TOPMOST</c> does not leave a
    /// window already in the topmost band where it is: it lifts it to the top, over the dock,
    /// until the restack that follows puts it back under. The sheet draws the bar, so whatever
    /// DWM composed in between was the bar over the icons — the icons flickering while the
    /// colour or the roundness slider was dragged.
    /// </remarks>
    public void SetTopmost(bool topmost)
    {
        _topmost = topmost;

        if (_visible && WindowChrome.IsTopmostWindow(_hwnd) != topmost)
        {
            ApplyBand();
        }
    }

    private void ApplyBand() =>
        NativeMethods.SetWindowPos(
            _hwnd,
            _topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

    public void Hide()
    {
        if (_disposed || !_visible)
        {
            return;
        }

        _visible = false;
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
    }

    /// <summary>
    /// Puts the sheet under the bar of <paramref name="dock"/>, which is drawn in the window
    /// <paramref name="window"/> — and, where the sheet draws the bar, draws it there.
    /// </summary>
    /// <returns>
    /// False when there was nothing to measure: a dock not laid out and drawn yet.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The bar is taken as the dock has drawn it (<see cref="DockBar.RenderedBarRect"/>), not as
    /// it is being computed, so it arrives on the screen with the icons the same frame drew —
    /// the dock's window gets there by a longer road. And it is measured in the dock window's
    /// device pixels, exactly as WPF draws it, not through <see cref="Visual.PointToScreen"/>,
    /// which rounds to whole pixels. That did not matter while the sheet was only the blur under
    /// a bar drawn in the dock; it would now, since whole pixels are what made an edge that
    /// follows the wave step.
    /// </para>
    /// <para>
    /// On the composition path the sheet's window is the dock window's twin — the same place,
    /// the same size, directly under it — and the bar is drawn in it where the dock would draw
    /// it. So the sheet moves exactly when the dock's window moves, and while it slides the
    /// shape inside it is left alone. When the dock's window changes size, the old shape is
    /// drawn in the new window until the dock's next frame, which is what the dock's own window
    /// shows too: a layered window keeps its old bitmap in its new bounds until it repaints, and
    /// the bar and its icons are best out of place together. The sheet used to be parked at the
    /// widest the bar gets, which moved it at moments the dock's window stayed where it was.
    /// </para>
    /// </remarks>
    public bool Follow(DockBar dock, nint window)
    {
        if (_disposed
            || PresentationSource.FromVisual(dock) is not { CompositionTarget: { } target, RootVisual: { } root }
            || dock.ActualWidth <= 0 || dock.ActualHeight <= 0
            || !NativeMethods.GetWindowRect(window, out var frame))
        {
            return false;
        }

        var bar = dock.RenderedBarRect;
        if (bar.IsEmpty || bar.Width <= 0 || bar.Height <= 0)
        {
            return false;
        }

        var toDevice = target.TransformToDevice;
        var toWindow = dock.TransformToAncestor(root);
        var scale = toDevice.M11;
        var radius = dock.RenderedBarRadius;
        var corners = dock.RenderedBarCorners;

        Point ToWindow(Point point) => toDevice.Transform(toWindow.Transform(point));

        if (_composition is not null)
        {
            // The dock's window has no frame, so its rect is its client area — which is what
            // WPF draws the bar in, and so what the bar's device pixels are measured from.
            var width = frame.Right - frame.Left;
            var height = frame.Bottom - frame.Top;

            var topLeft = ToWindow(bar.TopLeft);
            var bottomRight = ToWindow(bar.BottomRight);

            // Cut off at the display's sides, as the dock is: the part of the window that is on
            // the screen, in the window's device pixels.
            var (onLeft, onRight) = dock.OnScreen;
            var spanLeft = double.IsFinite(onLeft) ? ToWindow(new Point(onLeft, 0)).X : 0;
            var spanRight = double.IsFinite(onRight) ? ToWindow(new Point(onRight, 0)).X : width;

            Place(frame.Left, frame.Top, width, height);

            // The taskbar's material is the sheet's to draw, and then nothing goes over it but
            // the rim: a fill there would be a second tint.
            var clad = Clad(scale);
            Paint(clad ? Colors.Transparent : dock.BarFill, dock.BarRim, clad ? null : dock.BarGradient);
            Span(spanLeft, spanRight, width);
            Shape(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y, radius * scale, scale, corners);
            return true;
        }

        // The fallback cannot be shaped, so a rectangle of blur has to be kept inside the bar
        // instead — which costs a sliver of blur under each rounded end. Nor clipped, so it is
        // kept on the display by being placed only there.
        var (screenLeft, screenRight) = dock.OnScreen;
        var onScreen = new Rect(
            double.IsFinite(screenLeft) ? screenLeft : bar.Left, bar.Top,
            Math.Max(0, (double.IsFinite(screenRight) ? screenRight : bar.Right)
                - (double.IsFinite(screenLeft) ? screenLeft : bar.Left)),
            bar.Height);
        bar.Intersect(onScreen);
        if (bar.IsEmpty)
        {
            return false;
        }

        (bar, var inside) = BarOutline.RoundedInside(bar, radius, corners);
        var (insetX, insetY) = Inset(bar, inside);
        bar.Inflate(-insetX, -insetY);
        if (bar.Width <= 0 || bar.Height <= 0)
        {
            return false;
        }

        var near = ToWindow(bar.TopLeft);
        var far = ToWindow(bar.BottomRight);
        var left = (int)Math.Round(frame.Left + near.X);
        var top = (int)Math.Round(frame.Top + near.Y);

        Place(left, top, (int)Math.Round(frame.Left + far.X) - left, (int)Math.Round(frame.Top + far.Y) - top);
        return true;
    }

    /// <summary>How far in from a display's edges a sheet laid over it stops (<see cref="ShortOfFullScreen"/>).</summary>
    private const int FullScreenMargin = 1;

    /// <summary>
    /// A display's area, a pixel short of it all round: for a sheet laid over the display it is
    /// on — under an open group, under a menu — which is to cover it all but must not seem to.
    /// </summary>
    /// <remarks>
    /// Covering all of it, the sheet was taken by Windows for a program gone full-screen:
    /// notifications were held back, and the taskbar showed its bell and changed its shade, for
    /// as long as a group was open (reported 2026-11-30). What stands on the sheet never reaches
    /// the display's outermost pixels.
    /// </remarks>
    internal static NativeMethods.NativeRect ShortOfFullScreen(NativeMethods.NativeRect display) => new()
    {
        Left = display.Left + FullScreenMargin,
        Top = display.Top + FullScreenMargin,
        Right = display.Right - FullScreenMargin,
        Bottom = display.Bottom - FullScreenMargin
    };

    /// <summary>
    /// Puts the sheet over an area of the screen, in device pixels, straight under a window
    /// there: for a sheet that is not the dock's own — the one under an open group, or a menu.
    /// Over a whole display, a pixel short of it (<see cref="ShortOfFullScreen"/>).
    /// </summary>
    /// <remarks>
    /// Only where the sheet can be cut to a shape (<see cref="DrawsBar"/>): the fallback blurs
    /// the whole of its window, which is no use under a rounded card. Shown with nothing of it
    /// showing, until <see cref="DrawSheet"/> says where the blur goes: showing a topmost
    /// window puts it at the top of its band, over the window it belongs under, until it is
    /// put under that one.
    /// </remarks>
    public void Cover(int left, int top, int width, int height, nint under)
    {
        if (_disposed || _composition is null || under == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        if (!_visible)
        {
            Fade(0);
        }

        var was = (_left, _top, _width, _height);
        Place(left, top, width, height);
        if (was != (_left, _top, _width, _height))
        {
            // As the shape is not taken to have survived the move, nor is how much of it shows.
            _composition.SetOpacity(_sheetOpacity);
        }

        Show();
        KeepUnder(under);
    }

    /// <summary>
    /// Makes the sheet one of <paramref name="owner"/>'s windows, or nobody's for 0 — for a sheet
    /// under a window that owner has, so the two stay together (see <see cref="KeepUnder"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Windows moves a window's owner and everything the owner has as one: a menu's submenu
    /// coming up lifts the dialog the menu belongs to, and the menu, over everything else — a
    /// sheet that was nobody's too. Measured 2026-12-05 with windows off every display: the
    /// order went from menu, sheet, dialog to submenu, menu, dialog, sheet, the dialog now over
    /// the sheet, and the menu over it showing the dialog, for the frame it took to be put back
    /// — a blink. The dialog's own, the sheet goes up with the rest and stays under the menu.
    /// </para>
    /// <para>
    /// Given back before the owner can go (<c>MenuMaterial</c> does, as the menu closes): Windows
    /// destroys a window's owned windows with it, and this one is kept for the next menu.
    /// </para>
    /// </remarks>
    public void SetOwner(nint owner)
    {
        if (_disposed || WindowsApi.GetWindow(_hwnd, WindowsApi.GW_OWNER) == owner)
        {
            return;
        }

        NativeMethods.SetWindowLongPtr(_hwnd, GwlpHwndParent, owner);
    }

    /// <summary>GWLP_HWNDPARENT: for a window with no parent, its owner.</summary>
    private const int GwlpHwndParent = -8;

    /// <summary>Whether the sheet's window is still there: not destroyed with an owner it was left with.</summary>
    public bool IsAlive => !_disposed && WindowsApi.IsWindow(_hwnd);

    /// <summary>
    /// Puts a shown sheet back straight under <paramref name="under"/> if anything has come between
    /// them; nothing when it is there already, as every window operation here (see <see cref="SetTopmost"/>).
    /// </summary>
    /// <remarks>
    /// For a sheet under a window that can be restacked without it. A menu opened from a dialog
    /// that stays on top is that dialog's, and goes up with the dialog when the dialog is raised —
    /// as it was when a submenu opened from it (reported 2026-12-05): the dialog came up over the
    /// sheet, under the menu still on it, and the menu, its ground all but clear for the sheet to
    /// show through, showed the dialog instead. Put back a frame later, it still blinked; a sheet
    /// in the same owner's hands (<see cref="SetOwner"/>) is not parted from its menu at all, and
    /// this stays as the net under that.
    /// </remarks>
    public void KeepUnder(nint under)
    {
        if (_disposed || !_visible || under == 0 || NativeMethods.GetWindow(_hwnd, NativeMethods.GW_HWNDPREV) == under)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _hwnd, under, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Draws the blur alone at a rounded rectangle in the window, in device pixels from its
    /// top-left, that much of it showing: no fill and no rim, which are for what stands on it.
    /// </summary>
    public void DrawSheet(double x, double y, double width, double height, double radius, double scale, double opacity)
    {
        if (_disposed || _composition is null)
        {
            return;
        }

        Paint(Colors.Transparent, Colors.Transparent);
        if (width <= 0 || height <= 0)
        {
            Fade(0);
            return;
        }

        // The sheet's material, where it has been given one — a menu's — and the blur alone
        // otherwise, as under an open group.
        Clad(scale);
        Shape(x, y, width, height, radius, scale);
        Fade(opacity);
    }

    /// <summary>How much of the sheet last showed, so an unchanged amount is not set again.</summary>
    private double _sheetOpacity = 1;

    private void Fade(double opacity)
    {
        opacity = Math.Clamp(opacity, 0, 1);
        if (opacity == _sheetOpacity)
        {
            return;
        }

        _sheetOpacity = opacity;
        _composition?.SetOpacity(opacity);
    }

    /// <summary>
    /// Moves the sheet's window, in device pixels. Only when it has actually moved: re-placing
    /// a composition window where it already is still costs a recomposition, and this runs on
    /// every tick of every slider.
    /// </summary>
    private void Place(int left, int top, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // Checked against where the window actually is, not only against what was asked
        // for last time. Something else can move it — the DPI handling below is swallowed
        // now, but a cached request that no longer matches reality would otherwise never be
        // re-applied, and the sheet would stay wrong for the life of the process.
        if (left == _left && top == _top && width == _width && height == _height
            && NativeMethods.GetWindowRect(_hwnd, out var actual)
            && actual.Left == left && actual.Top == top
            && actual.Right - actual.Left == width
            && actual.Bottom - actual.Top == height)
        {
            return;
        }

        (_left, _top, _width, _height) = (left, top, width, height);

        NativeMethods.SetWindowPos(
            _hwnd, 0, left, top, width, height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);

        // The composition visual is rebuilt with the window, so a shape set before this
        // move cannot be assumed to have survived it. Nor the span it is cut to.
        _shaped = false;
        _span = null;
    }

    /// <summary>
    /// Adds the sheet's move to a batch of window moves (<c>BeginDeferWindowPos</c>), to go with
    /// the dock's window in the one step. Returns the batch to go on with, or 0 if Windows
    /// refused it — and then nothing in the batch has moved.
    /// </summary>
    /// <remarks>
    /// For the dock's slide, where the two windows used to move by a call each: the dock's, and
    /// then the sheet's as it heard of it. They were measured half a millisecond apart, which is
    /// room for a frame to be composed between them — the bar a step behind its icons. Its size
    /// is left as it is; <see cref="Follow"/>, after the batch, finds the sheet in place and
    /// puts the shape back as after any other move.
    /// </remarks>
    public nint DeferMove(nint batch, int left, int top)
    {
        if (_disposed || batch == 0)
        {
            return batch;
        }

        batch = NativeMethods.DeferWindowPos(
            batch, _hwnd, 0, left, top, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        if (batch != 0)
        {
            (_left, _top) = (left, top);
            _shaped = false;
            _span = null;
        }

        return batch;
    }

    /// <summary>The bar last drawn, so an unchanged one is not drawn again.</summary>
    private (double X, double Y, double Width, double Height, double Radius, double Scale, BarCorners? Corners) _shape;

    private bool _shaped;

    /// <summary>
    /// The bar as the sheet last drew it, in device pixels from the window's top-left — empty
    /// until it has drawn one, and always on the fallback path, which draws no bar.
    /// </summary>
    public Rect DrawnBar => _shaped ? new Rect(_shape.X, _shape.Y, _shape.Width, _shape.Height) : Rect.Empty;

    /// <summary>
    /// Draws the bar at a rounded rectangle inside the window, in device pixels relative to
    /// the window's top-left: its blur, fill, rim and shadow, all at once.
    /// </summary>
    /// <remarks>
    /// Once per sync, with the bar's real shape and nothing before it. Anything that drew an
    /// interim shape first — the window's own rectangle, say, which is how this once began —
    /// was composed by DWM whenever a frame fell between the two, and showed as a flash of the
    /// sheet at the full width of its window, far past the ends of the bar.
    /// </remarks>
    private void Shape(
        double x, double y, double width, double height, double radius, double scale, BarCorners? corners = null)
    {
        // Re-applying the shape it already has re-composes the sheet for nothing, and this
        // runs on every frame of the settings dialog's demonstration wave as well as on
        // every tick of every slider.
        if (_shaped && Same(x, _shape.X) && Same(y, _shape.Y) && Same(width, _shape.Width)
            && Same(height, _shape.Height) && Same(radius, _shape.Radius) && Same(scale, _shape.Scale)
            && corners == _shape.Corners)
        {
            return;
        }

        _shape = (x, y, width, height, radius, scale, corners);
        _shaped = true;
        _composition?.SetShape(x, y, width, height, radius, scale, corners);
    }

    /// <summary>The span last cut to, so an unchanged one is not set again.</summary>
    private (double Left, double Right, double Width)? _span;

    /// <summary>Cuts the sheet off outside a span across its window, in device pixels — see <see cref="CompositionBackdrop.SetSpan"/>.</summary>
    private void Span(double left, double right, double width)
    {
        if (_span is { } last && Same(last.Left, left) && Same(last.Right, right) && Same(last.Width, width))
        {
            return;
        }

        _span = (left, right, width);
        _composition?.SetSpan(left, right, width);
    }

    /// <summary>
    /// The taskbar's material, for the sheet to draw in place of the dock's own blur and fill —
    /// or null, for those. Taken up at the next <see cref="Follow"/>.
    /// </summary>
    /// <remarks>
    /// Only the composition path can draw it. On the fallback the dock goes on painting the bar,
    /// in the nearest flat colour to it (<c>DockSettings.TaskbarPaint</c>).
    /// </remarks>
    public TaskbarMaterial? Material { get; set; }

    /// <summary>The material last given to the sheet and the scale it was given at, and whether the sheet took it.</summary>
    private (TaskbarMaterial? Material, double Scale)? _clad;

    private bool _cladDrawn;

    /// <summary>
    /// True when the sheet is drawing <see cref="Material"/> as the bar, as of the last
    /// <see cref="Follow"/> — and false on the dock's own blur, whether that was asked for or is
    /// all this machine's sheet can do.
    /// </summary>
    public bool DrawsMaterial => _cladDrawn;

    /// <summary>
    /// Gives the sheet <see cref="Material"/>, if it has changed. True when the sheet draws it.
    /// </summary>
    /// <remarks>
    /// Checked first like everything else here: the material is an effect the compositor builds,
    /// and this runs on every tick of every slider.
    /// </remarks>
    private bool Clad(double scale)
    {
        if (_clad is { } last && last.Material == Material && Same(last.Scale, scale))
        {
            return _cladDrawn;
        }

        _clad = (Material, scale);
        _cladDrawn = _composition?.SetMaterial(Material, scale) ?? false;
        return _cladDrawn;
    }

    /// <summary>The colours last painted, so unchanged ones are not painted again.</summary>
    private (Color Fill, Color Rim, (Color End, double Angle, double Midpoint, BarPalette.GradientShape Shape)? Gradient)? _paint;

    /// <summary>
    /// Paints the bar's face: <paramref name="fill"/>, or a gradient from it to the end
    /// <paramref name="gradient"/> gives, and its rim.
    /// </summary>
    private void Paint(
        Color fill, Color rim, (Color End, double Angle, double Midpoint, BarPalette.GradientShape Shape)? gradient = null)
    {
        if (_paint == (fill, rim, gradient))
        {
            return;
        }

        _paint = (fill, rim, gradient);
        _composition?.SetColors(
            ToComposition(fill),
            gradient is { } fade ? ToComposition(fade.End) : null,
            gradient?.Angle ?? 0,
            ToComposition(rim),
            gradient is { } meet ? ToComposition(BarPalette.Midway(fill, meet.End)) : null,
            gradient?.Midpoint ?? BarPalette.DefaultMidpoint,
            gradient?.Shape ?? BarPalette.GradientShape.Linear);
    }

    private static Windows.UI.Color ToComposition(Color color) =>
        Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>Equal to well under a device pixel, which is all this geometry is measured in.</summary>
    private static bool Same(double a, double b) => Math.Abs(a - b) < 0.01;

    /// <summary>
    /// How far inside the bar the fallback's sheet has to sit for its own corners to clear the
    /// bar's, in device-independent pixels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sheet's radius is DWM's, the bar's is the user's, and a rounded rectangle of
    /// radius <c>a</c> sits inside one of radius <c>b</c> exactly when the corner arcs'
    /// centres are no more than <c>b - a</c> apart. That is one equation in two unknowns —
    /// the horizontal and vertical inset — so there is a whole family of insets that work
    /// and the cheapest one can be picked.
    /// </para>
    /// <para>
    /// Cheapest meaning least blur given up, which is the area of bar left uncovered:
    /// <c>2·insetX·height + 2·insetY·width</c>. Minimising that against the constraint puts
    /// almost all of the inset on the horizontal, because the bar is far wider than it is
    /// tall — an unblurred sliver under each rounded end costs a third of what a full-width
    /// band along the top and bottom would, and reads as very much less.
    /// </para>
    /// </remarks>
    private static (double X, double Y) Inset(Rect bar, double barRadius)
    {
        var slack = Math.Max(0, barRadius - DwmCornerRadius);
        if (slack <= 0)
        {
            return (0, 0);
        }

        var diagonal = Math.Sqrt((bar.Width * bar.Width) + (bar.Height * bar.Height));
        if (diagonal <= 0)
        {
            return (slack, slack);
        }

        return (
            Math.Min(slack * (1 - (bar.Height / diagonal)), (bar.Width / 2) - 1),
            Math.Min(slack * (1 - (bar.Width / diagonal)), (bar.Height / 2) - 1));
    }

    /// <summary>The radius DWM rounds windows to, in device-independent pixels.</summary>
    private const double DwmCornerRadius = 8;

    /// <summary>
    /// The route for machines without composition: DWM's accent blur, which cannot be
    /// shaped, plus the sizing frame DWM wants before it will draw a shadow.
    /// </summary>
    /// <remarks>
    /// Not layered: DWM blurs behind no layered window. The fallback's sheet is kept inside the
    /// bar, which the dock paints over, so it has nothing to be click-through for.
    /// </remarks>
    private void ApplyAccentFallback()
    {
        var exStyle = (uint)NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLongPtr(
            _hwnd, NativeMethods.GWL_EXSTYLE, (nint)(exStyle & ~NativeMethods.WS_EX_LAYERED));

        var style = (uint)NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE);
        NativeMethods.SetWindowLongPtr(
            _hwnd, NativeMethods.GWL_STYLE, (nint)(style | NativeMethods.WS_THICKFRAME));

        NativeMethods.SetWindowPos(
            _hwnd, 0, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER
                | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        // A light tint only. The bar's own colour and opacity are drawn over this, so a
        // heavy one here would just be a second, uncontrollable darkening of it.
        _acrylic = DesktopComposition.EnableAcrylic(_hwnd, tint: 0x33000000);
        DesktopComposition.SetRoundedCorners(_hwnd, rounded: true);
    }

    /// <summary>
    /// Collapses the non-client frame, so the client area fills the window rect exactly.
    /// </summary>
    /// <remarks>
    /// Returning zero for a <c>WM_NCCALCSIZE</c> that proposed a rect keeps that rect as the
    /// client area — the frame is claimed to take up no room. The window therefore measures
    /// exactly the bar while still counting as framed for the purposes of the shadow.
    /// </remarks>
    private static nint OnWindowMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        // Swallowed. This window is created off screen, which on a machine whose monitors
        // differ in scale means it is born on one and then moved to another — and WPF, which
        // used to host it, rescaled it for that, shrinking the sheet by the ratio between the
        // two. The dock sizes this window in device pixels and nothing else may.
        if (msg == NativeMethods.WM_DPICHANGED)
        {
            return 0;
        }

        if (msg == NativeMethods.WM_NCCALCSIZE && wParam != 0)
        {
            return 0;
        }

        return NativeMethods.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _composition?.Dispose();
        _composition = null;
        NativeMethods.DestroyWindow(_hwnd);
    }
}
