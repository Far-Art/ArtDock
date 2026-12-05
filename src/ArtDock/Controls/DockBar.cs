using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ArtDock.Dock;
using ArtDock.Interop;

namespace ArtDock.Controls;

/// <summary>
/// The dock's rendering surface: paints the translucent bar, its icons' tooltips and
/// running-app indicators, and drives the magnification wave.
/// </summary>
/// <remarks>
/// <para>
/// Per frame this control touches only render state — each icon's scale and translate
/// transforms, plus a redraw of the bar. Nothing invalidates layout, so magnification never
/// runs a measure or arrange pass. That is the design the web original filed under "Tier 3,
/// previously rejected as too complex"; with positions computed analytically rather than
/// inherited from flexbox, it is simply the direct way to do it.
/// </para>
/// <para>
/// The wave is driven by polling the cursor rather than by mouse events, because the window
/// is transparent and hit-tests only where the dock draws — mouse events cut out over the
/// gaps between magnified icons, and the wave would collapse and re-form as the pointer
/// crossed one.
/// </para>
/// </remarks>
public sealed class DockBar : Canvas
{
    /// <summary>
    /// How long the launch flash runs, covering both of its pulses.
    /// </summary>
    /// <remarks>
    /// Slow enough that each pulse reads as the icon breathing rather than as a glitch.
    /// At 620ms — where this started — the two pulses were quick enough to look like a
    /// dropped frame, which is the opposite of the reassurance the flash exists to give.
    /// </remarks>
    private const double FlashDurationMs = 1150;

    /// <summary>
    /// The least headroom kept above the bar for the tooltip, whatever its label measures.
    /// </summary>
    private const double MinTooltipReserve = 34;

    /// <summary>Gap between an icon's top and the bubble above it.</summary>
    internal const double TooltipGap = 8;

    /// <summary>Padding inside the tooltip bubble.</summary>
    internal const double TooltipPadX = 9;
    internal const double TooltipPadY = 4;

    /// <summary>
    /// Headroom actually reserved above the bar, measured from the labels in the dock.
    /// </summary>
    /// <remarks>
    /// It used to be a flat 34px, which is about what a 12pt label needs and nothing more.
    /// A fully magnified icon reaches exactly the top of that reserve, so the bubble sat
    /// against the window's edge and the window clips its own content — anything taller
    /// than the default label lost its top edge. Sizing the reserve to the labels present
    /// means the window grows to fit them instead.
    /// </remarks>
    private double _tooltipReserve = MinTooltipReserve;

    /// <summary>
    /// Slack on each side of the widest the bar ever gets. Without it the bar's rounded caps
    /// sit exactly on the window edge at peak magnification, leaving nowhere for the drop
    /// shadow to fall. Wide enough for the whole of <see cref="BarShadow"/> beside the bar,
    /// which <c>BarShadowTests</c> holds it to.
    /// </summary>
    private const double HorizontalSlack = 32;

    /// <summary>
    /// How far round the bar the stand-in takes clicks for the shadow, at most: the depth the
    /// shadow reached before it was softened and widened on 2026-11-28.
    /// </summary>
    /// <remarks>
    /// The window reaches down past the work area, over the taskbar, for the shadow to fall
    /// into, and the stand-in takes every click it is painted under. Over the whole of the
    /// softer shadow's reach that would be the top half of the taskbar's icons under the dock;
    /// its faint tail is no part of the dock anyone means to click.
    /// </remarks>
    private const double StandInReach = 26;

    // ---- shadow ---------------------------------------------------------------

    /// <summary>
    /// One brush per ring of <see cref="BarShadow"/>, which says what the shadow is, in the order
    /// the rings are painted.
    /// </summary>
    private static readonly Brush[] ShadowBrushes =
        [.. BarShadow.Passes.SelectMany(pass => pass.Alphas).Select(alpha => Frozen(Color.FromArgb(alpha, 0x00, 0x00, 0x00)))];

    /// <summary>
    /// Room below the bar for the shadow to fall into. The window clips its own content, so
    /// with the bar flush against the window's bottom edge the shadow is sliced off in a hard
    /// flat line — and so does the acrylic sheet, which is the same size as the window and
    /// draws the shadow itself while the blur is on.
    /// </summary>
    private static readonly double ShadowSlack = BarShadow.Reach;

    /// <summary>
    /// What stands in for the bar while the sheet behind it draws it: a single step of alpha,
    /// which no eye can tell from nothing and Windows can — see <see cref="DrawsBar"/>.
    /// </summary>
    private static readonly Brush StandInBrush = Frozen(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
    /// <summary>
    /// The running dot's radius and its rim's width, in DIPs: a 6 DIP dot inside a 1 DIP rim,
    /// which fills all but two DIPs of the bar's bottom padding (where it sits: <see cref="DotLift"/>).
    /// </summary>
    /// <remarks>
    /// The dot was 4 DIP across with no edge, and on a pale bar — the stock lavender at a half,
    /// over the blur — a white dot or an amber one was barely there: a light colour on a light
    /// ground, too small for its hue to tell. A darker rim of the dot's own colour keeps it
    /// apart from any bar, light or dark. Asked for 2026-10-03, from four drawn side by side.
    /// </remarks>
    private const double DotRadius = 3;

    private const double DotRim = 1;

    /// <summary>
    /// How far the dot's centre sits above the middle of the bar's bottom padding, in DIPs. It
    /// was centred there, which read as low — sitting on the bar's edge more than under the icon.
    /// Raised 2026-11-28; the icon's own transparent margin takes the DIP it now reaches into
    /// the icon's square.
    /// </summary>
    private const double DotLift = 2;

    private static readonly Brush DotBrush = Frozen(Colors.White);

    private static readonly Pen DotRimPen = FrozenPen(Color.FromArgb(0x8C, 0x1E, 0x23, 0x46));

    /// <summary>
    /// The dot under an app running as administrator: amber, the yellow of Windows' own UAC
    /// shield, in a rim of a dark brown of its own hue.
    /// </summary>
    public static Color ElevatedDot { get; } = Color.FromRgb(0xFF, 0xB9, 0x00);

    private static readonly Brush ElevatedDotBrush = Frozen(ElevatedDot);

    private static readonly Pen ElevatedDotRimPen = FrozenPen(Color.FromRgb(0x7A, 0x4A, 0x00));

    /// <summary>The closing dot's white ring, a DIP wide, inside its rim.</summary>
    private static readonly Pen ClosingRingPen = FrozenPen(Colors.White);

    /// <summary>The closing dot's fine inner rim, round its hole.</summary>
    private static readonly Pen ClosingInnerRimPen = FrozenPen(Color.FromArgb(0x8C, 0x1E, 0x23, 0x46), 0.5);

    private static Pen FrozenPen(Color color, double width = DotRim)
    {
        var pen = new Pen(Frozen(color), width);
        pen.Freeze();
        return pen;
    }

    /// <summary>The label bubble. Keep it all but opaque: the labels are ClearType, which
    /// is blended against this colour, and any of the desktop showing through would show
    /// through with coloured fringes.</summary>
    internal static readonly Brush TooltipFill = Frozen(Color.FromArgb(0xF0, 0x14, 0x16, 0x20));
    internal static readonly Brush TooltipText = Frozen(Colors.White);

    private readonly List<DockItemVisual> _items = [];

    private Color _barColor = BarPalette.Default;
    private double _barOpacity = BarPalette.DefaultOpacity;

    /// <summary>
    /// Made from the two fields above, and never written out beside them. It was, once — a
    /// colour and an opacity of its own, <c>#CCD2FF</c> at a half, under fields that said
    /// <c>#EEF1FF</c> at 0.76 — and <see cref="SetBarAppearance"/>, which changes nothing when
    /// it is given what the fields already hold, left that fill up on every dock started with
    /// the stock colour: the dock did not paint what its settings said until one of them was
    /// changed, and then never went back.
    /// </summary>
    private Brush _barFill = Fill(BarPalette.Default, BarPalette.DefaultOpacity, end: null, angle: 0);

    /// <summary>The bar's size <see cref="_barFill"/> was made for, while it is a gradient at an angle that depends on it.</summary>
    private Size _barFillSize;

    /// <summary>The colour a gradient bar ends in, or null for a bar of one colour.</summary>
    private Color? _barEnd;

    /// <summary>How opaque a gradient bar's end is, 0 to 1; its start is at <see cref="_barOpacity"/>.</summary>
    private double _barEndOpacity = BarPalette.DefaultOpacity;

    /// <summary>Where along a gradient bar its colours meet half and half, 0 to 1.</summary>
    private double _barMidpoint = BarPalette.DefaultMidpoint;

    /// <summary>The angle a gradient bar runs at, in degrees clockwise from left to right.</summary>
    private double _barAngle;

    /// <summary>The shape a gradient bar fades in.</summary>
    private BarPalette.GradientShape _barShape;

    /// <summary>
    /// The bar's fill as it is painted: its colour, at its opacity — where a gradient starts.
    /// </summary>
    public Color BarFill => Painted(_barColor, _barOpacity);

    /// <summary>
    /// Where a gradient bar's fill ends, at its own opacity, which way it runs, and where along
    /// it the colours meet; null for a bar of one colour.
    /// </summary>
    public (Color End, double Angle, double Midpoint, BarPalette.GradientShape Shape)? BarGradient =>
        _barEnd is { } end ? (Painted(end, _barEndOpacity), _barAngle, _barMidpoint, _barShape) : null;

    private DockLayout _layout;

    /// <summary>Pointer position in the resting frame; null when the pointer is away.</summary>
    /// <remarks>
    /// Where the wave's driver wants it, which is not quite where the wave is: see
    /// <see cref="WaveCentre"/> and <see cref="_handoverLag"/>.
    /// </remarks>
    private double? _pointer;

    /// <summary>What the wave can be following.</summary>
    private enum WaveDriver
    {
        /// <summary>Nothing: the pointer is away and no preview is holding it.</summary>
        None,

        /// <summary>The cursor, whether it is hovering or dragging an icon.</summary>
        Pointer,

        /// <summary>The settings dialog's demonstration, walking the wave across the dock.</summary>
        Sweep,

        /// <summary>An item held for a menu, an edit dialog, or the dialog's preview.</summary>
        Parked
    }

    /// <summary>What set <see cref="_pointer"/> last.</summary>
    /// <remarks>
    /// Only so that a change of hands can be told from the same hand moving. The wave has
    /// several possible drivers and they take it from each other at unrelated moments —
    /// the pointer arriving on a dock the settings dialog is demonstrating, and leaving it
    /// again, being the pair the user actually watches.
    /// </remarks>
    private WaveDriver _driver;

    /// <summary>
    /// How far the wave is still behind where its driver wants it, easing to zero.
    /// </summary>
    /// <remarks>
    /// A driver taking over used to move the wave to its own position on the frame it took
    /// it, which is a teleport across however much dock lay between the two: pointing at a
    /// dock the dialog was demonstrating snapped the wave to the cursor from wherever the
    /// sweep had got to, and taking the cursor away snapped it back to the middle icon.
    ///
    /// Carried as a lag rather than as an eased position on purpose. The wave still moves
    /// with the cursor exactly, one pixel per pixel, while the gap left by the handover
    /// closes underneath — so the smoothing is never felt as the dock lagging the pointer,
    /// which is the one thing it must not do.
    /// </remarks>
    private double _handoverLag;

    /// <summary>
    /// Time constant for closing that gap.
    /// </summary>
    /// <remarks>
    /// A little slower than the slot slide, because a handover can be the whole width of the
    /// dock rather than one pitch, and the same rate over that distance reads as a snap.
    /// </remarks>
    private const double HandoverEaseMs = 70;

    /// <summary>
    /// Where the wave is actually centred: its driver's position, less whatever is left of
    /// the last handover. Null when nothing is driving it.
    /// </summary>
    private double? WaveCentre => _pointer is { } centre ? centre + _handoverLag : null;

    /// <summary>
    /// Moves the wave's centre, easing the move if the wave is changing hands — or when asked
    /// to, for a parked wave sent on to another icon, which nobody's hand is moving either.
    /// </summary>
    private void SetWaveCentre(double centre, WaveDriver driver, bool ease = false)
    {
        if (driver != _driver || ease)
        {
            // Keep the wave where it is being drawn and let the gap close on its own.
            _handoverLag = WaveCentre is { } drawn ? drawn - centre : 0;
            _driver = driver;
        }

        _pointer = centre;
    }

    /// <summary>Takes the wave away from whatever was driving it.</summary>
    private void ReleaseWaveCentre()
    {
        _pointer = null;
        _handoverLag = 0;
        _driver = WaveDriver.None;
    }

    /// <summary>Closes what is left of a handover.</summary>
    private void AdvanceHandover(double deltaMs)
    {
        if (_handoverLag == 0 || deltaMs <= 0)
        {
            return;
        }

        _handoverLag *= Math.Exp(-deltaMs / HandoverEaseMs);

        // Arriving exactly matters: a lag left running is a wave that follows the cursor a
        // fraction of a pixel off for ever, and it would hold the render loop open.
        if (Math.Abs(_handoverLag) < 0.3)
        {
            _handoverLag = 0;
        }
    }

    /// <summary>Wave amplitude, 0 (flat) to 1 (full).</summary>
    private double _progress;

    /// <summary>How fast the amplitude is changing, per second: see <see cref="WaveRamp"/>.</summary>
    private double _rampVelocity;
    private double _rampTo;
    private double _rampRate;
    private bool _rampRunning;

    private TimeSpan _lastFrame;
    private bool _renderingHooked;

    private int _hoveredIndex = -1;
    private int _pressedIndex = -1;

    /// <summary>The icon the middle button went down on, or -1: a press of its own, which never drags.</summary>
    private int _middlePressedIndex = -1;

    /// <summary>Item currently playing the launch flash, or -1.</summary>
    private int _flashIndex = -1;
    private double _flashElapsedMs;

    // ---- drop preview ---------------------------------------------------------

    /// <summary>The dock's real contents, without any drop preview mixed in.</summary>
    private IReadOnlyList<DockItem> _pinnedItems = [];

    /// <summary>What a drop would add, shown faded in place until it lands.</summary>
    private IReadOnlyList<DockItem> _ghostItems = [];

    /// <summary>Where the preview sits in <see cref="_pinnedItems"/>, or -1 for none.</summary>
    private int _ghostIndex = -1;

    /// <summary>True while any icon is still sliding toward its slot.</summary>
    private bool _slotsMoving;

    /// <summary>True while an arriving icon is still growing into its slot.</summary>
    private bool _iconsGrowing;

    /// <summary>True while the light and dark switch's picture is on its way from one mode to the other.</summary>
    private bool _themeMorphing;

    /// <summary>True while the weather item's picture is fading from one reading to the next.</summary>
    private bool _weatherFading;

    /// <summary>
    /// How many slots wide the bar is currently drawn, which lags the row's real count while
    /// the bar opens up for a new icon or closes over a departed one. Negative until the
    /// first row arrives, so a dock does not grow out of nothing on startup.
    /// </summary>
    private double _barSlots = -1;

    /// <summary>
    /// Time constant of that growth, in milliseconds.
    /// </summary>
    /// <remarks>
    /// The same as the slide between slots, deliberately: the bar and the icons inside it
    /// are one movement, and a bar that settled at a different rate from its contents reads
    /// as the two coming apart.
    /// </remarks>
    private const double BarGrowthEaseMs = 60;

    /// <summary>Below this, in slots, the bar has arrived at its width.</summary>
    private const double BarSlotEpsilon = 0.002;

    /// <summary>
    /// How many slots the bar is drawn for, which is never fewer than one.
    /// </summary>
    /// <remarks>
    /// An empty dock still draws a slot's worth of bar — see <see cref="EmptyBarWidth"/> —
    /// so the growth has to start from one slot rather than from nothing. Easing toward the
    /// item count instead made the bar collapse to a stub and swell back out when the first
    /// icon was added: the width came out as one slot minus a whole pitch, because the icon
    /// was being counted as opening a slot the bar was already drawn as having. Removing the
    /// last icon is the same in reverse — the bar stays where it is and the icon leaves it.
    /// </remarks>
    private int BarSlotTarget => Math.Max(1, _items.Count);

    /// <summary>True while the bar is still opening or closing over a change of contents.</summary>
    private bool BarIsResizing =>
        _barSlots >= 0 && Math.Abs(BarSlotTarget - _barSlots) > BarSlotEpsilon;

    /// <summary>Icon count the window was last sized for, so a reorder does not resize it.</summary>
    private int _sizedForCount = -1;

    // ---- drag to reorder ------------------------------------------

    /// <summary>
    /// How far the cursor must travel before a press becomes a drag.
    /// </summary>
    /// <remarks>
    /// Without a threshold every slightly shaky click would nudge the dock's order.
    /// </remarks>
    private const double DragThreshold = 8;

    /// <summary>Item being dragged, or -1.</summary>
    private int _dragIndex = -1;

    /// <summary>Slot the dragged item would land in.</summary>
    private int _dragTarget = -1;

    /// <summary>
    /// The group the dragged icon would go into if let go now — the pointer over the middle of
    /// one of the dock's groups — or -1.
    /// </summary>
    private int _intoGroup = -1;

    /// <summary>How much of a group's width at each side does not count as its middle: there, letting go moves the icon past it.</summary>
    private const double GroupEdge = 0.2;

    /// <summary>How the dragged icon is drawn while letting go would put it in a group.</summary>
    private const double IntoGroupOpacity = 0.55;

    /// <summary>Where the press started, for measuring against the threshold.</summary>
    private double _pressX;

    /// <summary>Where the press started, down the dock — a drag can begin by pulling the icon straight off.</summary>
    private double _pressY;

    private bool _dragging;

    /// <summary>Whether the dragged icon has been pulled clear of the dock, and held there long enough to go.</summary>
    private readonly DragOff _dragOff = new();

    /// <summary>The state last announced by <see cref="DragOffChanged"/>.</summary>
    private DragOffState _dragOffShown;

    /// <summary>
    /// The hovered item's label, laid out once and reused.
    /// </summary>
    /// <remarks>
    /// <see cref="FormattedText"/> runs full text layout in its constructor, and the tooltip
    /// is redrawn on every frame of the wave — so building it per frame means shaping the
    /// same handful of characters sixty times a second for no reason.
    /// </remarks>
    /// <remarks>
    /// Keyed rather than single-slot because the reserve above the bar is measured from
    /// every label in the dock, not only the one on screen — a one-entry cache would be
    /// thrown away and rebuilt on each of those measurements.
    /// </remarks>
    private readonly Dictionary<string, FormattedText> _tooltipLayouts = [];

    /// <summary>
    /// Item the dock is holding magnified, or -1 when the pointer is in charge.
    /// </summary>
    /// <remarks>
    /// Used whenever something outside the dock needs a particular icon held up for review:
    /// the settings dialog pins the item selected on its Items page, or the middle one, so its
    /// appearance sliders have something to act on, and the item menu and edit dialog pin the
    /// icon they were opened for, so it stays the subject of whatever the user does next.
    /// </remarks>
    private int _focusIndex = -1;

    /// <summary>Whether the focused item's label is pinned open alongside it.</summary>
    private bool _focusShowsLabel;

    /// <summary>
    /// True when the held item is the settings dialog's preview rather than a particular
    /// item someone is working on.
    /// </summary>
    /// <remarks>
    /// The two want opposite things when the contents change. A menu or edit dialog holds
    /// <em>that</em> item and must keep holding it; the preview holds <em>the middle</em>,
    /// and has to be re-centred or it drifts toward the end as items are removed — which
    /// narrows the bar, because an icon near the end has fewer neighbours to lift, and makes
    /// the dock look like it is resizing by the wrong amount each time. Or it holds the item
    /// selected in the dialog, which it has to find again wherever the change has put it.
    /// </remarks>
    private bool _focusIsPreview;

    /// <summary>
    /// The item whose window previews are open, by id; null while they are closed. See
    /// <see cref="HoldForPreviews"/>.
    /// </summary>
    private string? _previewsFor;

    /// <summary>Whether the settings dialog is open and showing the dock off.</summary>
    /// <remarks>
    /// What the dock goes back to when a menu or a dialog lets go of the item it was holding:
    /// the preview, rather than nothing. Without it, an icon's menu opened while the settings
    /// dialog was up left the dock flat once it closed, the demonstration gone until the
    /// dialog was opened again.
    /// </remarks>
    private bool _previewing;

    /// <summary>
    /// The item the settings dialog's preview holds up — the row selected on its Items page —
    /// or null for the middle icon.
    /// </summary>
    /// <remarks>
    /// Kept by id, not by index, and looked for again on every rebuild: the dialog previews each
    /// change to the list as it is made, so the item moves under it — and the dock may not have
    /// it yet at all, since a row added in the dialog is selected before the dock is told of it.
    /// </remarks>
    private string? _previewId;

    /// <summary>
    /// Whether the wave is being walked back and forth across the dock by itself.
    /// </summary>
    /// <remarks>
    /// Magnification and influence range describe the wave, and the wave only exists while
    /// a pointer is over the dock — so with the settings dialog holding the pointer's
    /// attention, both sliders looked dead. Sweeping shows what they do without asking the
    /// user to put the mouse back on the dock and lose sight of the slider.
    /// </remarks>
    private bool _sweeping;

    private double _sweepElapsedMs;

    /// <summary>
    /// True while the sweep has stood down because the pointer is on the dock, or because the
    /// settings dialog has an item selected for the preview to hold up instead.
    /// </summary>
    /// <remarks>
    /// The demonstration exists to show what the wave does when nobody is pointing at the
    /// dock. The moment somebody is, they outrank it — and it picks up again, from where
    /// they left off, when they go away. A selected item is somebody pointing by other means.
    /// </remarks>
    private bool _sweepYielded;

    /// <summary>
    /// One full there-and-back. Slow enough to follow, quick enough to show both ends of
    /// the dock while a slider is being adjusted.
    /// </summary>
    private const double SweepPeriodMs = 4200;

    /// <summary>
    /// A name being typed for the focused item, shown on its label in place of its own; null
    /// for its own.
    /// </summary>
    /// <remarks>
    /// Set while the edit dialog is open so the name is judged on the dock itself, at the size
    /// and against the background it will actually be shown at.
    /// </remarks>
    private string? _labelPreview;

    /// <summary>The labels' typeface, or null for <see cref="DefaultTooltipFont"/>.</summary>
    private string? _labelFamily;

    /// <summary>The labels' size in points, or null for <see cref="DefaultTooltipSize"/>.</summary>
    private double? _labelSize;

    /// <summary>The labels' emphasis, or null for <see cref="DefaultTooltipStyle"/>.</summary>
    private string? _labelEmphasis;

    /// <summary>
    /// The sizes last actually painted, so a frame that would change nothing can be skipped.
    /// </summary>
    /// <remarks>
    /// The per-frame loop keeps running whenever the wave is up — including while it is held
    /// still for the settings preview. Without this the dock repaints a layered window sixty
    /// times a second to produce an identical image, which is both wasted work and a drag on
    /// how quickly it responds to anything else.
    /// </remarks>
    private double[] _paintedSizes = [];

    /// <summary>Live geometry of the last rendered frame, reused for hit-testing and tooltips.</summary>
    /// <remarks>
    /// Indexed by item, which is not the same thing as indexed by slot while a drag is in
    /// flight — see <see cref="_displaySlots"/>. These are the slot arrays scattered into
    /// item order, because everything downstream of the wave asks about an item.
    /// </remarks>
    private double[] _sizes = [];
    private double[] _offsets = [];

    /// <summary>The same geometry in the order the row is drawn.</summary>
    private double[] _slotSizes = [];
    private double[] _slotOffsets = [];

    /// <summary>
    /// The slot each item occupies on screen.
    /// </summary>
    /// <remarks>
    /// Identity except during a reorder drag, when the row shows an order the model has not
    /// been told about yet. Keeping the two apart is what lets the wave be computed for the
    /// row as displayed while the item list stays untouched until the drop.
    /// </remarks>
    private int[] _displaySlots = [];
    private double _barLeft;
    private double _barWidth;

    /// <summary>
    /// Left edge of the icon block. The bar no longer wraps the icons tightly, so they are
    /// centred within it instead of defining it — see <see cref="DockLayout.SteadyBarWidth"/>.
    /// </summary>
    private double _iconsLeft;

    /// <summary>
    /// Watches for the cursor arriving over the dock.
    /// </summary>
    /// <remarks>
    /// A <c>MouseEnter</c> handler is not enough on its own: the window hit-tests only where
    /// the dock actually draws, so WPF's mouse events are unreliable at exactly the moments
    /// that matter. Polling costs one <c>GetCursorPos</c> per tick and never misses.
    /// </remarks>
    private readonly DispatcherTimer _cursorWatch = new()
    {
        Interval = PollInterval
    };

    public DockBar(DockMetrics metrics)
    {
        _layout = new DockLayout(metrics);

        // No Background: WPF only hit-tests where something is drawn, so the empty space
        // above the bar stays click-through for the window underneath.
        Background = null;

        // Labels in ClearType, as Windows draws its own text. The dock window is
        // AllowsTransparency, where WPF turns ClearType off — subpixel coverage cannot be
        // composited against per-pixel alpha — and falls back to grayscale, which smooths
        // only horizontally: the tops and bottoms of every curve stay hard steps. The hint
        // puts ClearType back, and it is safe here because every word the dock draws sits
        // on a bubble (TooltipFill) all but opaque. The rendering mode is left alone, so the
        // system's own font smoothing still decides. Animated hinting was tried first: it
        // smooths both ways, but unhinted, and the labels came out soft and heavy.
        RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);

        // Ideal formatting places glyphs at their true sub-pixel positions instead of
        // snapping them to the pixel grid, which matters because the tooltip slides with
        // the wave: snapped text visibly steps as it moves.
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        // The beat: one pixel of what the dock already paints over its bar to be clickable
        // there, which no eye can tell from nothing — see KeepPace.
        using (var drawing = _beat.RenderOpen())
        {
            drawing.DrawRectangle(StandInBrush, pen: null, new Rect(0, 0, 1, 1));
        }

        AddVisualChild(_beat);

        _cursorWatch.Tick += OnCursorWatchTick;
        Loaded += (_, _) =>
        {
            RefreshPixelScale();
            _cursorWatch.Start();
        };
        Unloaded += (_, _) =>
        {
            _cursorWatch.Stop();
            UnhookRendering();
        };
    }

    /// <summary>Raised when an icon is activated by click, with what the click asked for.</summary>
    public event EventHandler<(DockItem Item, DockClick Click)>? Activated;

    /// <summary>
    /// Raised on every look the dock takes at the pointer, some thirty times a second, whatever it
    /// finds — for what else has to be looked at as often, without a timer of its own to wake the
    /// machine: the keys the items' numbers wait for, and the window previews.
    /// </summary>
    /// <remarks>
    /// From the cursor watch while the dock is idle, and from the frame loop while it runs, at
    /// most once a <see cref="PollInterval"/> either way (<see cref="RaisePolled"/>). The watch
    /// alone was not enough: it is a <c>DispatcherTimer</c> at Background priority, and WPF runs
    /// nothing at that priority while each frame leaves too little of the frame interval over.
    /// Measured on 2026-10-03 with a frame loop of the dock's kind at 120 Hz: 24 ticks a second
    /// with up to 6 ms of work a frame, 1.3 with 8 ms — gaps of 1.3 to 1.6 s — and none with 12.
    /// That was the window previews taking seconds to move to another icon while the wave ran.
    /// </remarks>
    public event EventHandler? Polled;

    /// <summary>How often <see cref="Polled"/> is raised at most: the cursor watch's interval.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(32);

    /// <summary>When <see cref="Polled"/> was last raised, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    private long _lastPolled;

    /// <summary>
    /// Raises <see cref="Polled"/> unless it was raised less than a <see cref="PollInterval"/>
    /// ago, give or take a couple of milliseconds, so the watch and the frames can both ask.
    /// </summary>
    private void RaisePolled()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastPolled, now) < PollInterval - TimeSpan.FromMilliseconds(2))
        {
            return;
        }

        _lastPolled = now;
        Polled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when a press on an icon has moved far enough to become a reorder drag.</summary>
    public event EventHandler? DragStarted;

    /// <summary>Raised when a drag has moved an icon to a new position.</summary>
    public event EventHandler<(int From, int To)>? Reordered;

    /// <summary>
    /// Raised when the dragged icon leaves the dock, is held clear of it long enough to be
    /// removed, or comes back — <see cref="DragOffState.OnBar"/> too when a drag that had lifted
    /// it ends without removing it. The dock's own icon is hidden while it is off, so whatever
    /// carries it under the pointer is the listener's.
    /// </summary>
    public event EventHandler<(DockItem Item, DragOffState State)>? DragOffChanged;

    /// <summary>Raised when an icon pulled far enough from the dock that <i>Remove</i> showed is let go of: it is to come off the dock.</summary>
    public event EventHandler<DockItem>? DraggedOff;

    /// <summary>Raised when a dragged icon is let go over the middle of one of the dock's groups: it is to go into it.</summary>
    public event EventHandler<(DockItem Item, DockItem Group)>? DroppedIntoGroup;

    /// <summary>
    /// Whether an icon dragged onto a group may go into it — not while the dock's contents are
    /// locked. Over a group the row still holds still while this is off; letting go there drops
    /// the icon back where the gap is.
    /// </summary>
    public bool GroupDropEnabled { get; set; } = true;

    /// <summary>
    /// Whether an icon pulled far off the dock can be let go of to remove it — not while the
    /// dock's items are locked, when it lifts and drops back instead (<see cref="DragOff.Removable"/>).
    /// Arriving mid-drag, as the settings dialog's checkbox can, it takes <i>Remove</i> away
    /// from an icon already showing it.
    /// </summary>
    public bool RemoveEnabled
    {
        get => _dragOff.Removable;
        set
        {
            if (_dragOff.Removable == value)
            {
                return;
            }

            _dragOff.Removable = value;
            if (_dragging && _dragOff.State != _dragOffShown)
            {
                AnnounceDragOff(_dragOff.State);
            }
        }
    }

    /// <summary>True from a press becoming a drag until it ends.</summary>
    public bool IsDragging => _dragging;

    /// <summary>
    /// Raised when an icon off the dock is let go of short of <i>Remove</i>'s distance: it goes
    /// back to its slot, and stays hidden there until <see cref="Land"/>, so whatever is carrying
    /// it can fly it home first (<see cref="LandingRect"/>).
    /// </summary>
    public event EventHandler<DockItem>? DroppedBack;

    /// <summary>The icon dropped back and still hidden, waiting for <see cref="Land"/>; null when none is.</summary>
    private DockItemVisual? _landing;

    /// <summary>
    /// Where the icon dropped back is drawn now, hidden, in this element's coordinates — read on
    /// every frame of its flight home, since the wave may still be settling under it. Null once
    /// it has landed, or if it has left the row.
    /// </summary>
    public Rect? LandingRect()
    {
        var index = _landing is null ? -1 : _items.IndexOf(_landing);
        if (index < 0 || index >= _sizes.Length || index >= _offsets.Length)
        {
            return null;
        }

        var size = _sizes[index];
        var left = _iconsLeft + _offsets[index] + SlotShift(index);
        return new Rect(left, BarBottom - Metrics.PaddingY - size, size, size);
    }

    /// <summary>Shows the icon dropped back in its slot: its flight home is over, or was cut short.</summary>
    public void Land()
    {
        if (_landing is { } landing)
        {
            _landing = null;
            landing.Opacity = 1;
        }
    }

    /// <summary>
    /// Raised when the window this dock needs has changed size — a drop preview appearing,
    /// or a label tall enough to want more headroom.
    /// </summary>
    public event EventHandler? PreferredSizeChanged;

    /// <summary>
    /// Raised when the drawn bar changes shape, so anything sitting under it can follow —
    /// with <see cref="RenderedBarRect"/>, as the frame after the one that drew it begins.
    /// </summary>
    /// <remarks>
    /// Not once per frame, despite the bar being redrawn that often: the raised-cosine
    /// falloff sums to a constant across the middle of the dock, so the bar's width holds
    /// steady once the wave is up and only moves during the entry and exit ramps, and a
    /// little at the ends. That is what makes it practical for a second window to track it —
    /// which, while the blur is on, is what draws the bar, so it is told of every change and
    /// not only of whole pixels: see <see cref="AnnounceDrawnBar"/>.
    /// </remarks>
    public event EventHandler<Rect>? BarRectChanged;

    /// <summary>
    /// Whether the bar draws its own shadow. Off when something behind it is casting a
    /// real one, since two shadows for one object is one too many.
    /// </summary>
    public bool DrawsShadow
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            InvalidateVisual();
        }
    } = true;

    /// <summary>
    /// How strong the bar's shadow is, 0 to 1: the opacity <see cref="BarShadow"/>'s rings are
    /// drawn at, as a whole. Nothing at 0 — not even the faint footprint that takes clicks.
    /// </summary>
    public double ShadowStrength
    {
        get;
        set
        {
            value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : BarShadow.DefaultStrength;
            if (field == value)
            {
                return;
            }

            field = value;
            InvalidateVisual();
        }
    } = BarShadow.DefaultStrength;

    /// <summary>Whether there is any shadow to draw, or to keep the footprint of.</summary>
    private bool CastsShadow => DrawsShadow && ShadowStrength > 0;

    /// <summary>
    /// Whether this control paints the bar — its fill, its rim and its shadow. Off while the
    /// acrylic sheet behind the dock paints them instead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sheet draws the bar so that the bar's outline and the blur under it are one thing
    /// on screen. Drawn here, they were two: this window's frames reach the screen through
    /// WPF's render thread and <c>UpdateLayeredWindow</c>, the sheet's straight from this
    /// thread through the compositor, and measured frame by frame the blur's edge ran ahead of
    /// the bar's by one frame or two — a strip of blur past the bar's end while it grew, and of
    /// bar without blur while it shrank, plain to see over a white window.
    /// </para>
    /// <para>
    /// Off, the bar is not simply left out: a window with <c>AllowsTransparency</c> is
    /// hit-tested by the alpha of what it paints, and a bar that painted nothing would pass
    /// every click, right-click and drop through to whatever is behind — the lesson of the empty
    /// dock. So the area the bar and its shadow cover is painted with a single step of alpha,
    /// which keeps it the dock's without anyone being able to see it.
    /// </para>
    /// </remarks>
    public bool DrawsBar
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            InvalidateVisual();

            // Announced as a change of the bar's shape is, once it has been drawn: whatever
            // takes the bar over, or gives it back, does so on the frame this one reaches the
            // screen — see RenderedDrawsBar.
            if (BarRectChanged is null)
            {
                RenderedDrawsBar = value;
                return;
            }

            var drawnIn = _inFrame ? _frame : _frame + 1;
            _announceAt = Math.Max(_announceAt ?? 0, drawnIn + 1);
            EnsureRendering();
        }
    } = true;

    /// <summary>
    /// <see cref="DrawsBar"/> as of the frames already drawn — what is on the screen, announced
    /// with <see cref="BarRectChanged"/> as the bar's shape is.
    /// </summary>
    /// <remarks>
    /// For the blur's sheet, which hands the bar over by it. The dock's frames reach the screen
    /// up to two frames after the sheet's changes do, so a hand-over made in the one step showed:
    /// switching the blur on, frames with no bar at all, the dock's gone and the sheet's not yet
    /// there; switching it off, frames with both, the shadow and a translucent fill twice over.
    /// </remarks>
    public bool RenderedDrawsBar { get; private set; } = true;

    /// <summary>
    /// Whether each icon casts a shadow of its own onto the bar — see
    /// <see cref="Services.IconShadow"/>.
    /// </summary>
    /// <remarks>
    /// A repaint of the icons and nothing else: the shadow fits the room around each icon at
    /// rest and grows with it in the wave, so no metric changes and nothing is laid out again.
    /// </remarks>
    public bool IconShadows
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            foreach (var visual in _items)
            {
                visual.CastsShadow = value;
            }
        }
    }

    /// <summary>
    /// The colour laid over every icon, or null for none — see <see cref="Services.IconOverlay"/>.
    /// A repaint of the icons and nothing else, as <see cref="IconShadows"/> is.
    /// </summary>
    public Services.IconOverlay? IconOverlay
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            ColourIcons();
        }
    }

    /// <summary>
    /// Whether each icon takes its overlay's colour from the bar where the icon stands, rather
    /// than from <see cref="IconOverlay"/>'s own: the bar's colour, or along its gradient.
    /// </summary>
    public bool IconOverlayFromBar
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            ColourIcons();
        }
    }

    /// <summary>The overlay an item's icon is drawn with, by its id: the overlay, or its own share of the bar's colour.</summary>
    public Services.IconOverlay? OverlayOf(string id) =>
        _items.FirstOrDefault(visual => visual.Item.Id == id)?.Overlay ?? IconOverlay;

    /// <summary>
    /// Gives every icon its overlay: the one overlay, or — taking the bar's colour — the colour the
    /// bar is painted at the icon's middle as the dock rests, so a gradient passes along the row.
    /// </summary>
    /// <remarks>
    /// By the resting row, never the wave's: a colour that moved with the pointer would have every
    /// icon worked out again on every frame. Called whenever the bar's paint, the row or its
    /// measures change.
    /// </remarks>
    private void ColourIcons()
    {
        var width = _layout.RestingWidth(_items.Count);
        var height = Metrics.BarHeight;
        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].Overlay = IconOverlay is { } overlay && IconOverlayFromBar
                ? overlay with
                {
                    Color = BarPalette.ColorAt(
                        _barColor, _barEnd, _barMidpoint, _barAngle, _barShape, _layout.RestingCentre(i), height / 2, width, height)
                }
                : IconOverlay;
        }
    }

    /// <summary>The item under the cursor, or null if the cursor is not on one.</summary>
    public DockItem? HoveredItem =>
        _hoveredIndex >= 0 && _hoveredIndex < _items.Count ? _items[_hoveredIndex].Item : null;

    /// <summary>
    /// Whether icons magnify at all. Hover, tooltips and clicks keep working when this is
    /// off — only the wave's amplitude is suppressed, which is what "reduce motion" should
    /// mean for a dock.
    /// </summary>
    public bool MagnificationEnabled { get; set; } = true;

    /// <summary>
    /// The most frames a second the wave and the dock's own animations are worked on, or 0 for
    /// every frame the display shows (<c>DockSettings.Performance</c>).
    /// </summary>
    public int MaxFrameRate
    {
        get => _maxFrameRate;
        set
        {
            _maxFrameRate = value;
            PaceFrames();
        }
    }

    private int _maxFrameRate;

    /// <summary>One of the display's frames, in ms, as of when the frame loop last started.</summary>
    private double _refreshMs = 1000.0 / 60;

    /// <summary>The time between the frames worked on under <see cref="MaxFrameRate"/>, or 0 for all of them.</summary>
    private double _frameIntervalMs;

    /// <summary>
    /// Works out which frames to take, from the display's rate as it is now — read again each time
    /// the loop starts, so a display changed to another rate is followed.
    /// </summary>
    private void PaceFrames()
    {
        _refreshMs = DisplayFrames.RefreshPeriodMs();
        _frameIntervalMs = FramePacing.IntervalMs(_refreshMs, _maxFrameRate);
    }

    /// <summary>
    /// Whether a drag along the bar may rearrange the icons.
    /// </summary>
    /// <remarks>
    /// Off, a press still presses and still activates — only its promotion into a drag is
    /// refused, so an icon held with an unsteady hand launches rather than doing nothing at
    /// all. The lock can also arrive mid-gesture, since the settings dialog previews its
    /// checkbox the moment it is ticked, so turning it off puts back a drag already in
    /// flight rather than leaving it to land in a slot that is no longer allowed.
    /// </remarks>
    public bool ReorderEnabled
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;

            if (!value)
            {
                CancelPress();
            }
        }
    } = true;

    /// <summary>
    /// The wave's amplitude this frame, 0 to 1.
    /// </summary>
    /// <remarks>
    /// Reduce-motion suppresses the amplitude only; <c>_progress</c> keeps ramping so
    /// tooltips and hover still behave normally. Said once because the geometry and the
    /// hover zone are both built on it, and a zone computed for a wave the dock is not
    /// drawing is a zone whose edges are somewhere else.
    /// </remarks>
    private double WaveAmplitude => MagnificationEnabled ? _progress : 0;

    public DockMetrics Metrics => _layout.Metrics;

    /// <summary>
    /// How far the bar's bottom edge sits above the window's, so the window can be positioned
    /// by where the bar appears rather than by its own bounds.
    /// </summary>
    public static double BottomInset => ShadowSlack;

    /// <summary>
    /// The least room the window keeps beside the widest the bar gets, at either end — the
    /// same use as <see cref="BottomInset"/>, along the edge rather than across it.
    /// </summary>
    public static double SideInset => HorizontalSlack;

    /// <summary>
    /// The bar's bottom edge, inset from the window's by the shadow's room — on a whole device
    /// pixel (<see cref="Snap"/>).
    /// </summary>
    private double BarBottom => Snap(ActualHeight - ShadowSlack);

    /// <summary>The bar's top edge, on a whole device pixel as its bottom is.</summary>
    private double BarTop => Snap(BarBottom - Metrics.BarHeight);

    // ---- the pixel grid --------------------------------------------------------

    /// <summary>
    /// Device pixels to a DIP where this dock is drawn, or 0 while it is in no window — where
    /// there are no pixels to land on, and nothing is moved to meet them.
    /// </summary>
    private double _pixelScale;

    /// <summary>
    /// Reads the scale this dock is drawn at, and lays the dock out again if it has changed.
    /// </summary>
    /// <remarks>
    /// From the window's own transform, which is the one WPF draws with and the one the sheet
    /// behind the dock measures the bar by (<c>BackdropWindow.Follow</c>) — so the dock, the
    /// sheet and the screen agree on where a pixel is, even in the moment WPF's idea of the
    /// scale lags a change of display.
    /// </remarks>
    private void RefreshPixelScale(bool relayout = true)
    {
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget is { } target
            ? target.TransformToDevice.M22
            : 0;
        if (!double.IsFinite(scale) || scale < 0)
        {
            scale = 0;
        }

        if (Math.Abs(scale - _pixelScale) < 1e-9)
        {
            return;
        }

        _pixelScale = scale;
        _rimPen = null;
        if (relayout)
        {
            LayoutAtRest();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// A length across or along the window, in DIPs, moved to the nearest whole device pixel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For the bar's resting edges, and nothing that moves. The window does not snap to pixels,
    /// on purpose — the wave moves icons by fractions of one — but the bar's edges at rest are
    /// static chrome, and a straight edge between two pixels is drawn across both: the rim, a
    /// pixel wide, came out two pixels wide at under half its strength. Found 2026-11-28: the
    /// shadow's room under the bar is 42.44 DIPs, so the bar's bottom never sat on a pixel at
    /// any scale, and its top did not either at 150% with an odd icon size.
    /// </para>
    /// <para>
    /// The dock fills its window from the window's corner, so a whole pixel here is a whole
    /// pixel on the screen.
    /// </para>
    /// </remarks>
    private double Snap(double dips) =>
        _pixelScale > 0 ? Math.Round(dips * _pixelScale) / _pixelScale : dips;

    /// <summary>
    /// How far to move a resting bar's left and right edges, in DIPs, for each to stand on a
    /// whole device pixel.
    /// </summary>
    private (double Left, double Right) PixelNudge(double left, double width) =>
        (Snap(left) - left, Snap(left + width) - (left + width));

    /// <summary>
    /// Where the row sits across the window: 0 against its left, ½ centred, 1 against its
    /// right.
    /// </summary>
    /// <remarks>
    /// The dock's place along its edge, said inside the window. <c>DockWindow</c> slides the
    /// window the same fraction of the way along the screen, and aligning a box within a box
    /// composes (<see cref="DockLayout.Align"/>), so the row lands where the setting puts it
    /// whatever size the window happens to be. What it changes in here is which way the row
    /// grows when its width changes — see <see cref="DockLayout.RestingLeft"/>. The wave is
    /// untouched by it.
    /// </remarks>
    public double RowAlignment
    {
        get;
        set
        {
            var aligned = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
            if (aligned == field)
            {
                return;
            }

            field = aligned;

            // What a change of metrics does, for the same reason: the row moves under a wave
            // that must not drop, and a held item has to be re-found where it now is.
            PinFocusPointer(claim: false);
            LayoutAtRest();
            InvalidateVisual();
        }
    } = 0.5;

    /// <summary>Where a resting row of the given width starts, in this element's coordinates.</summary>
    private double RowLeft(double restingWidth) =>
        _layout.RestingLeft(
            restingWidth, HorizontalSlack, ActualWidth - (2 * HorizontalSlack), RowAlignment, RowRoom);

    /// <summary>
    /// How wide the resting row may be, in DIPs: the display's width less the margin the bar
    /// keeps from its sides. Unlimited until <c>DockWindow</c> says.
    /// </summary>
    /// <remarks>
    /// A dock fitted to its display (<see cref="DockFit"/>) all but fills this, and the room
    /// <see cref="DockLayout.RestingLeft"/> keeps for the wave at each end then gives way, so a
    /// dock moved to an end of its edge still rests on the display.
    /// </remarks>
    public double RowRoom
    {
        get;
        set
        {
            var room = double.IsNaN(value) ? double.PositiveInfinity : Math.Max(0, value);
            if (room == field)
            {
                return;
            }

            field = room;
            PinFocusPointer(claim: false);
            LayoutAtRest();
            InvalidateVisual();
        }
    } = double.PositiveInfinity;

    /// <summary>
    /// The part of this element that is on the screen, left to right, in its own coordinates.
    /// </summary>
    /// <remarks>
    /// Labels are kept inside it as well as inside the window. The two were the same thing
    /// for as long as the dock was centred; one moved to the end of its edge has its window
    /// reaching past the side of the screen by the slack beside the bar, and a long name on
    /// the end icon was drawn partly off the screen — or onto the display next door.
    /// <para>
    /// Everything else is cut off at it too (<see cref="ClipToScreen"/>): the wave at the end of
    /// a dock that fills its display, and a drop preview's slot on a full one, reach past it, and
    /// nothing of the dock is drawn on the display next door — nor answers the pointer there.
    /// </para>
    /// </remarks>
    public (double Left, double Right) OnScreen
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            ClipToScreen();
            InvalidateVisual();
        }
    } = (double.NegativeInfinity, double.PositiveInfinity);

    /// <summary>
    /// Cuts everything the dock draws — bar, icons, labels, and the all-but-clear stand-in that
    /// takes the bar's clicks — at the sides of <see cref="OnScreen"/>.
    /// </summary>
    /// <remarks>
    /// The window is hit-tested by alpha, so where nothing is drawn a click goes through to the
    /// display next door, as it should. Vertically the clip reaches well past the element, so
    /// it never cuts a label or a shadow there.
    /// </remarks>
    private void ClipToScreen()
    {
        var (left, right) = OnScreen;
        if (!double.IsFinite(left) && !double.IsFinite(right))
        {
            Clip = null;
            return;
        }

        left = double.IsFinite(left) ? left : -1e5;
        right = double.IsFinite(right) ? right : 1e5;
        var clip = new Rect(left, -1e5, Math.Max(0, right - left), 2e5);
        if (Clip is RectangleGeometry { Rect: var current } && current == clip)
        {
            return;
        }

        var geometry = new RectangleGeometry(clip);
        geometry.Freeze();
        Clip = geometry;
    }

    /// <summary>Whether a point across the element lies on the screen — see <see cref="OnScreen"/>.</summary>
    private bool IsOnScreen(double x) => x >= OnScreen.Left && x < OnScreen.Right;

    /// <summary>
    /// Where a bubble <paramref name="width"/> wide goes to be centred on
    /// <paramref name="centreX"/>, kept inside the window and on the screen.
    /// </summary>
    private double BubbleLeft(double centreX, double width)
    {
        var min = Math.Max(2, OnScreen.Left + 2);
        var max = Math.Min(ActualWidth, OnScreen.Right) - width - 2;

        // A bubble wider than the room has nowhere to go but the start of it, and Math.Clamp
        // throws when its bounds cross.
        return Math.Clamp(centreX - (width / 2), min, Math.Max(min, max));
    }

    /// <summary>
    /// Replaces the tuning values, re-using the existing icon visuals.
    /// </summary>
    /// <remarks>
    /// Deliberately does not go through <see cref="SetItems"/>. Rebuilding every visual for
    /// what is only a geometry change means discarding and re-creating seven elements on
    /// each tick of a slider, and that is what made the appearance settings feel laggy.
    /// </remarks>
    public void UpdateMetrics(DockMetrics metrics)
    {
        // Value equality on a record, so this is the whole comparison. The appearance path
        // is shared by every control in the settings dialog, and the colour and opacity ones
        // do not touch geometry at all — re-laying the row out for them threw away the
        // painted-size cache and forced a full repaint on every tick of a slider that had
        // not moved a single icon.
        if (_layout.Metrics == metrics)
        {
            return;
        }

        _layout = new DockLayout(metrics);

        foreach (var visual in _items)
        {
            visual.SetRestingSize(metrics.BaseSize);
        }

        // Re-pin first: new metrics move where the held item sits, and laying out against a
        // pointer still expressed in the old geometry would jerk the wave sideways.
        PinFocusPointer(claim: false);
        LayoutAtRest();
        ColourIcons();
        _paintedSizes = [];
        InvalidateVisual();
    }

    /// <summary>Replaces the dock's contents.</summary>
    public void SetItems(IReadOnlyList<DockItem> items)
    {
        _pinnedItems = items;
        RebuildVisuals();
    }

    /// <summary>
    /// Rebuilds the row from the pinned items plus whatever drop preview is showing, so a
    /// preview occupies a real slot and everything else moves aside for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Visuals are carried over by identity rather than recreated. Clearing the canvas and
    /// building fresh elements is what made a moving drop preview flicker — every icon in
    /// the dock was discarded and re-rastered on each slot the preview passed through — and
    /// it also threw away the animation state that makes the row slide rather than jump.
    /// </para>
    /// <para>
    /// An icon that changes position gets a new <b>target</b> slot and eases to it; only
    /// icons that were not there before are placed outright.
    /// </para>
    /// </remarks>
    private void RebuildVisuals()
    {
        _rebuilds++;
        var display = ComposeDisplay();

        // Carried by id, so the same icon keeps its element — and its slide — across a
        // rebuild even though settings hand over freshly built items each time.
        var carried = new Dictionary<string, DockItemVisual>(StringComparer.Ordinal);
        foreach (var visual in _items)
        {
            carried.TryAdd(VisualKey(visual.Item, visual.IsGhost), visual);
        }

        var hovered = _hoveredIndex >= 0 && _hoveredIndex < _items.Count
            ? _items[_hoveredIndex]
            : null;

        var next = new List<DockItemVisual>(display.Count);
        for (var slot = 0; slot < display.Count; slot++)
        {
            var (item, isGhost) = display[slot];

            if (carried.Remove(VisualKey(item, isGhost), out var visual))
            {
                visual.Rebind(item);
                visual.SetRestingSize(Metrics.BaseSize);
                visual.MoveToSlot(slot);
            }
            else
            {
                visual = new DockItemVisual(item, Metrics.BaseSize, isGhost) { CastsShadow = IconShadows, Overlay = IconOverlay };
                visual.SnapToSlot(slot);

                // A running app let go among the pins arrives as its pin with the pin it was let go
                // with on its corner, and the pin fades off it.
                if (!isGhost && item.Id == _pinFadeId)
                {
                    visual.StartKeepFade();
                    _pinFadeId = null;
                }

                // A drop preview grows into the slot the row is opening for it, rather than
                // being placed in it whole. Reduce-motion covers this the way it covers the
                // launch pulse: it is motion, and nothing depends on seeing it.
                if (isGhost && MagnificationEnabled)
                {
                    visual.BeginEntry();
                }

                Children.Add(visual);
            }

            next.Add(visual);
        }

        // Whatever is left was removed from the dock.
        foreach (var stale in carried.Values)
        {
            Children.Remove(stale);
        }

        _items.Clear();
        _items.AddRange(next);
        ApplyBadges();
        ColourIcons();

        // The row that was just composed is the order to draw, so nothing is displaced.
        ResetDisplayOrder();

        // The settings dialog's preview holds the item selected there, wherever the change has
        // put it, or the middle icon, which moves when the contents do. Either can be in
        // another slot now, and the wave travels to it rather than jumping.
        var previewMoved = false;
        if (PreviewHolds)
        {
            var preview = PreviewIndex();
            previewMoved = preview != _focusIndex;
            _focusIndex = preview;
            _focusIsPreview = preview >= 0;
        }

        // The held item may have just been removed, or the row shortened past it. Left
        // dangling, the wave stays parked off the end of the bar and the bar narrows around
        // a pointer position that no longer refers to anything.
        if (_focusIndex >= _items.Count)
        {
            _focusIndex = _items.Count - 1;
        }

        // Hover survives a rebuild now that the elements do: a settings change while the
        // pointer rests on an icon should not blink its label off and on.
        _hoveredIndex = hovered is null ? -1 : _items.IndexOf(hovered);
        _pressedIndex = -1;
        _middlePressedIndex = -1;

        PinFocusPointer(claim: false, ease: previewMoved);
        LayoutAtRest();
        ApplyHiddenItem();
        _paintedSizes = [];
        InvalidateVisual();
        BeginSlotAnimation();

        // Against the count the window is sized for, not the number of icons on the bar:
        // splicing a preview in changes the second and not the first, which is the whole
        // point of reserving the slot.
        ReserveWindowSlots();
        var countChanged = SizedCount != _sizedForCount;
        _sizedForCount = SizedCount;

        // Only when the window actually has to change size. Re-sizing it for a reorder
        // would move the whole dock sideways mid-drag for no reason.
        if (RefreshTooltipReserve() || countChanged)
        {
            RaisePreferredSizeChanged();
        }
    }

    /// <summary>The places whose numbers are up, as bits — see <see cref="ShowBadges"/>.</summary>
    private int _badgedPlaces;

    /// <summary>
    /// Puts each item's number for the hotkeys on its icon — its place, 1 to 9, counted without
    /// the separators as the hotkeys count them — for the places whose bits are set in
    /// <paramref name="places"/>, bit 1 for the first, and takes every other number down; 0 takes
    /// them all down.
    /// </summary>
    /// <remarks>
    /// Kept, and put on the row again whenever it is rebuilt, so an item added or moved while the
    /// numbers are up is numbered where it now stands. A drop preview is not an item yet, and is
    /// not counted.
    /// </remarks>
    public void ShowBadges(int places)
    {
        if (places == _badgedPlaces)
        {
            return;
        }

        _badgedPlaces = places;
        ApplyBadges();
    }

    private void ApplyBadges()
    {
        var place = 0;
        foreach (var visual in _items)
        {
            var counted = !visual.IsGhost && !visual.Item.IsOverflow && !visual.Item.IsUnpinned && DockKeys.CanHold(visual.Item);
            if (counted)
            {
                place++;
            }

            visual.Badge = counted && place <= 9 && (_badgedPlaces & (1 << place)) != 0 ? place : null;
        }
    }

    /// <summary>The row as it should read: the pinned items with any preview spliced in.</summary>
    private List<(DockItem Item, bool IsGhost)> ComposeDisplay()
    {
        var display = new List<(DockItem, bool)>(_pinnedItems.Count + _ghostItems.Count);
        var ghostAt = _ghostItems.Count > 0
            ? Math.Clamp(_ghostIndex, 0, _pinnedItems.Count)
            : -1;

        for (var i = 0; i <= _pinnedItems.Count; i++)
        {
            if (i == ghostAt)
            {
                foreach (var ghost in _ghostItems)
                {
                    display.Add((ghost, true));
                }
            }

            if (i < _pinnedItems.Count)
            {
                display.Add((_pinnedItems[i], false));
            }
        }

        return display;
    }

    /// <summary>What makes two entries "the same icon" across a rebuild.</summary>
    private static string VisualKey(DockItem item, bool isGhost) =>
        isGhost ? "\u001fghost:" + item.Id : item.Id;

    private void RaisePreferredSizeChanged() =>
        PreferredSizeChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Starts the per-frame loop if anything has a slot to slide into or fill.</summary>
    private void BeginSlotAnimation()
    {
        _slotsMoving = _items.Exists(visual => visual.IsSlotMoving);
        _iconsGrowing = _items.Exists(visual => visual.IsEntering || visual.IsKeepFading || visual.IsDriveMoving);

        // The first row is placed rather than grown into.
        if (_barSlots < 0)
        {
            _barSlots = BarSlotTarget;
        }

        if (_slotsMoving || _iconsGrowing || BarIsResizing)
        {
            EnsureRendering();
        }
    }

    /// <summary>Sends every icon back to the slot its position in the row implies.</summary>
    private void SettleSlots()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].MoveToSlot(i);
        }

        BeginSlotAnimation();
    }

    /// <summary>Advances both of the movements an icon can be making of its own: the slide
    /// between slots, and the growth of one that has just arrived.</summary>
    private void AdvanceIcons(double deltaMs)
    {
        var moving = false;
        var growing = false;
        foreach (var visual in _items)
        {
            moving |= visual.AdvanceSlot(deltaMs);
            growing |= visual.AdvanceEntry(deltaMs);
            growing |= visual.AdvanceDrop(deltaMs, instant: !MagnificationEnabled);
            growing |= visual.AdvanceKeep(deltaMs, instant: !MagnificationEnabled);
            growing |= visual.AdvanceDrive(deltaMs, instant: !MagnificationEnabled);
        }

        _slotsMoving = moving;
        _iconsGrowing = growing;
        _themeMorphing = AdvanceThemeArt();
        _weatherFading = AdvanceWeatherArt();

        AdvanceBarWidth(deltaMs);
    }

    /// <summary>
    /// Sets the light and dark switch on its way to the mode Windows is now in: the sun turning
    /// into the moon, or back (<see cref="Services.ThemeArt"/>), on the dock's frames.
    /// </summary>
    public void MorphTheme()
    {
        _themeMorphing = true;
        EnsureRendering();
    }

    /// <summary>
    /// Gives each item drawn by the light and dark switch's picture the step it is at now
    /// (<see cref="Services.ThemeSwitch.Phase"/>) — at once under reduced motion.
    /// </summary>
    /// <returns>Whether it is still on its way.</returns>
    private bool AdvanceThemeArt()
    {
        if (!_themeMorphing)
        {
            return false;
        }

        var instant = !MagnificationEnabled;
        var picture = Services.ThemeArt.At(Services.ThemeSwitch.Phase(instant));
        foreach (var visual in _items)
        {
            if (Services.ThemeArt.Draws(visual.Item.Icon) && !ReferenceEquals(visual.Item.Icon, picture))
            {
                visual.Item.Icon = picture;
                visual.InvalidateVisual();
            }
        }

        return !instant && Services.ThemeSwitch.IsMorphing;
    }

    /// <summary>
    /// Sets the weather item's picture fading from the last reading to the new one
    /// (<see cref="Services.WeatherArt"/>), on the dock's frames.
    /// </summary>
    public void FadeWeather()
    {
        _weatherFading = true;
        EnsureRendering();
    }

    /// <summary>
    /// Gives each item drawn by the weather's picture the step of the fade it is at now — at once
    /// under reduced motion.
    /// </summary>
    /// <returns>Whether it is still fading.</returns>
    private bool AdvanceWeatherArt()
    {
        if (!_weatherFading)
        {
            return false;
        }

        var instant = !MagnificationEnabled;
        var picture = Services.WeatherArt.Between(
            Services.WeatherService.Previous, Services.WeatherService.Shown, Services.WeatherService.Fade(instant));
        foreach (var visual in _items)
        {
            if (Services.WeatherArt.Draws(visual.Item.Icon) && !ReferenceEquals(visual.Item.Icon, picture))
            {
                visual.Item.Icon = picture;
                visual.InvalidateVisual();
            }
        }

        return !instant && Services.WeatherService.IsFading;
    }

    /// <summary>Eases the bar toward the width its contents now ask for.</summary>
    private void AdvanceBarWidth(double deltaMs)
    {
        if (_barSlots < 0)
        {
            _barSlots = BarSlotTarget;
            return;
        }

        if (!BarIsResizing)
        {
            _barSlots = BarSlotTarget;
            return;
        }

        if (deltaMs > 0)
        {
            _barSlots += (BarSlotTarget - _barSlots) * (1 - Math.Exp(-deltaMs / BarGrowthEaseMs));
            if (!BarIsResizing)
            {
                _barSlots = BarSlotTarget;
            }
        }
    }

    /// <summary>
    /// How far an icon is displaced from the slot it has been given, because it is still
    /// sliding into it or riding the cursor.
    /// </summary>
    /// <remarks>
    /// Measured against the display slot rather than the item index, because the slot is
    /// what <see cref="RecomputeGeometry"/> has already placed the icon at. The two differ
    /// only during a drag, and counting the displacement twice there would leave every icon
    /// a slot ahead of where the wave put it.
    /// </remarks>
    private double SlotShift(int index) =>
        index >= 0 && index < _items.Count
            ? (_items[index].CurrentSlot - DisplaySlot(index)) * Metrics.Pitch
            : 0;

    /// <summary>The slot an item is drawn in.</summary>
    private int DisplaySlot(int index) =>
        index >= 0 && index < _displaySlots.Length ? _displaySlots[index] : index;

    /// <summary>Puts the row back in item order, which is where it sits outside a drag.</summary>
    private void ResetDisplayOrder()
    {
        if (_displaySlots.Length != _items.Count)
        {
            _displaySlots = new int[_items.Count];
        }

        for (var i = 0; i < _displaySlots.Length; i++)
        {
            _displaySlots[i] = i;
        }
    }

    /// <summary>The window size this dock needs, including room for a fully magnified wave.</summary>
    /// <remarks>
    /// The width is also enough for the row to sit against either end with its wave's reach
    /// still inside the window, which is what a dock moved along its edge asks of it. For a
    /// row long enough to hold a whole wave the two are the same number; a shorter one lifts
    /// by less than the reach it is given, so it gets a little more room than it can fill.
    /// </remarks>
    public Size PreferredSize() =>
        new(
            Math.Max(
                _layout.MaxBarWidth(SizedCount),
                _layout.RestingWidth(SizedCount) + (2 * _layout.WaveReach))
            + (HorizontalSlack * 2),
            Metrics.MaxSize + Metrics.PaddingY + _tooltipReserve + ShadowSlack);

    /// <summary>
    /// The number of icons the window is sized for: at least one more than the dock holds, and
    /// a few more besides, kept as icons come and go (<see cref="ReserveWindowSlots"/>).
    /// </summary>
    /// <remarks>
    /// The slot a drop preview opens is paid for in advance, because a window that grew to
    /// fit it would have to shrink again the moment the drag moved away — and each of those
    /// is a re-place of a layered window, which shows its old bitmap inside its new bounds
    /// until it repaints. Waving a file over the dock made it flinch by half a pitch every
    /// time the preview came and went, and a drop did it twice in one message: the preview
    /// came down, the window shrank, the pin went in, the window grew back.
    ///
    /// Costs nothing to look at. The window is transparent where the dock does not draw, and
    /// where the bar lands does not depend on the window's width — see
    /// <see cref="RowAlignment"/> — so the reserve is invisible: the same reasoning that lets
    /// the window stay oversized while the settings dialog is open.
    /// </remarks>
    private int SizedCount => Math.Max(_windowSlots, NeededSlots);

    /// <summary>The fewest icons the window can be sized for: what is on the bar, and one more.</summary>
    private int NeededSlots => Math.Max(_items.Count, _pinnedItems.Count + 1);

    /// <summary>The icons the window is sized for, spare ones included; see <see cref="ReserveWindowSlots"/>.</summary>
    private int _windowSlots;

    /// <summary>How many slots beyond what it needs the window takes when it has to grow.</summary>
    private const int SpareSlots = 3;

    /// <summary>
    /// Sizes the window for a few icons more than it needs, and changes that only when it runs
    /// out of them, or has far more than it needs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A window sized for just one more than the dock held had to grow with every icon added.
    /// Growing, it moves out by half a slot to stay centred, and Windows moves a layered window
    /// at once but shows its old picture in it until it is drawn again: the whole dock stood
    /// half a slot to one side for a frame each time an icon went in — seen frame by frame on
    /// 2026-11-21, an icon let go on the dock from a group. Grown by a few slots at a time, it
    /// grows once in a few additions, and shrinks only once a few more have gone, so taking
    /// one off and putting it back moves nothing.
    /// </para>
    /// <para>
    /// Never more than the room the row has along the edge, which a full dock fills: there the
    /// spare slots would only reach off the display.
    /// </para>
    /// </remarks>
    private void ReserveWindowSlots()
    {
        var needed = NeededSlots;
        if (needed <= _windowSlots && needed + (2 * SpareSlots) >= _windowSlots)
        {
            return;
        }

        var slots = needed + SpareSlots;
        while (slots > needed && _layout.RestingWidth(slots) > RowRoom)
        {
            slots--;
        }

        _windowSlots = slots;
    }

    /// <summary>
    /// Sets each drive's bar on its way to the reading its item now has
    /// (<see cref="DockItem.DriveUsed"/>), on the dock's frames.
    /// </summary>
    public void RefreshDrives()
    {
        var instant = PresentationSource.FromVisual(this) is null || !MagnificationEnabled;
        foreach (var visual in _items)
        {
            visual.SyncDrive(instant);
        }

        BeginSlotAnimation();
    }

    /// <summary>
    /// Repaints the indicator dots after a change in which apps are running, and sets the dot
    /// of an app that has come to the front, or left it, on its way to the pill or back.
    /// </summary>
    public void RefreshRunningState()
    {
        InvalidateVisual();
        if (!_items.Exists(visual => visual.IsPillMoving))
        {
            return;
        }

        // Drawn into a picture there are no frames to move over, and reduced motion wants none.
        if (PresentationSource.FromVisual(this) is null || !MagnificationEnabled)
        {
            foreach (var visual in _items)
            {
                visual.AdvancePill(0, instant: true);
            }

            return;
        }

        _pillsMoving = true;
        EnsureRendering();
    }

    /// <summary>Whether any dot is on its way to the pill or back (<see cref="AdvancePills"/>).</summary>
    private bool _pillsMoving;

    /// <summary>One frame of the dots on their way to the pill or back, drawn again for it.</summary>
    private void AdvancePills(double deltaMs)
    {
        if (!_pillsMoving)
        {
            return;
        }

        var moving = false;
        foreach (var visual in _items)
        {
            moving |= visual.AdvancePill(deltaMs, instant: !MagnificationEnabled);
        }

        _pillsMoving = moving;
        if (moving)
        {
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Repaints an item whose <see cref="DockItem.Icon"/> has been swapped in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Needed because WPF keeps what an element drew: a visual goes on showing the picture
    /// it rendered until it is told to render again, whatever its item now holds.
    /// </para>
    /// <para>
    /// For the Recycle Bin, whose icon changes while nothing else about the dock does. A
    /// rebuild through <see cref="SetItems"/> would show it too, and would also re-lay the
    /// row out and drop a press in progress — for a change that arrives whenever anything on
    /// the machine touches the bin, not when the user did something here.
    /// </para>
    /// </remarks>
    public void RefreshIcon(DockItem item)
    {
        foreach (var visual in _items)
        {
            if (ReferenceEquals(visual.Item, item))
            {
                visual.InvalidateVisual();
            }
        }

        // Its window may have come to be shown live, or gone from it, or changed shape.
        NoteLiveBoxes();
    }

    /// <summary>
    /// Puts the dock into the settings dialog's demonstration, or takes it out: the wave held
    /// up on the item the dialog has selected (<see cref="PreviewItem"/>), or on the middle icon
    /// while it has none, so the appearance sliders have something visible to act on.
    /// </summary>
    public void PreviewMagnification(bool active)
    {
        _previewing = active;

        if (!active)
        {
            // The next dialog opens with nothing selected, and so starts from the middle.
            _previewId = null;
            ClearFocus();
            return;
        }

        FocusPreview();
    }

    /// <summary>
    /// Holds up the item the settings dialog has selected — magnified, and labelled as a
    /// hovered one is — or, given null, goes back to the middle icon.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The pointer outranks it as it outranks the rest of the demonstration, and the sweep
    /// stands aside for it: an item picked out of the list is the one being looked at.
    /// </para>
    /// <para>
    /// Kept until the dialog says otherwise, through anything else that holds an item for a
    /// while. A menu or an edit dialog holding one of its own outranks the preview, and the
    /// preview comes back to this item when it lets go.
    /// </para>
    /// </remarks>
    /// <param name="id">The item's <see cref="DockItem.Id"/>, or null for none.</param>
    public void PreviewItem(string? id)
    {
        if (id == _previewId)
        {
            return;
        }

        _previewId = id;

        if (PreviewHolds)
        {
            FocusPreview();
        }
    }

    /// <summary>
    /// The item the settings dialog's preview is holding up because it is selected there; null
    /// while it holds the middle icon, while a menu or a dialog holds an item of its own, and
    /// while the dialog is closed.
    /// </summary>
    /// <remarks>
    /// The condition <see cref="DrawTooltip"/> labels the preview on, said once for the same
    /// reason <see cref="IsHoldingLabel"/> is.
    /// </remarks>
    public DockItem? PreviewedItem =>
        _focusIsPreview && IsPreviewItem(_focusIndex) ? _items[_focusIndex].Item : null;

    /// <summary>
    /// True while the preview is what holds the wave: the dialog is open, and no menu or dialog
    /// holds an item of its own. With nothing held at all only while the dock is empty.
    /// </summary>
    private bool PreviewHolds => _previewing && (_focusIsPreview || _focusIndex < 0);

    /// <summary>
    /// Where the preview holds the wave: the selected item, if the dock has it, and otherwise
    /// the middle icon. -1 for an empty dock.
    /// </summary>
    private int PreviewIndex()
    {
        if (_previewId is not null)
        {
            var selected = _items.FindIndex(visual => !visual.IsGhost && visual.Item.Id == _previewId);
            if (selected >= 0)
            {
                return selected;
            }
        }

        return _items.Count > 0 ? _items.Count / 2 : -1;
    }

    /// <summary>Whether the icon at an index is the item the dialog has selected.</summary>
    private bool IsPreviewItem(int index) =>
        _previewId is not null
        && index >= 0
        && index < _items.Count
        && !_items[index].IsGhost
        && _items[index].Item.Id == _previewId;

    /// <summary>Hands the wave to the preview, on the icon <see cref="PreviewIndex"/> names.</summary>
    /// <remarks>
    /// No label of its own: the selected item is labelled through <see cref="PreviewedItem"/>,
    /// as a hovered one is, so the pointer can take the label with the wave.
    /// </remarks>
    private void FocusPreview()
    {
        _focusIsPreview = true;
        FocusIndex(PreviewIndex(), showLabel: false);
    }

    /// <summary>Walks the wave from one end of the dock to the other and back, forever.</summary>
    public void PreviewSweep(bool active)
    {
        if (_sweeping == active)
        {
            return;
        }

        _sweeping = active;
        _sweepElapsedMs = 0;
        _sweepYielded = false;

        if (active)
        {
            EnsureRendering();
        }
    }

    /// <summary>Moves the sweep on, and parks the pointer where it has got to.</summary>
    private void AdvanceSweep(double deltaMs)
    {
        if (!_sweeping || _sweepYielded || PreviewedItem is not null || _items.Count < 2)
        {
            return;
        }

        _sweepElapsedMs = (_sweepElapsedMs + deltaMs) % SweepPeriodMs;

        // A raised cosine rather than a triangle: it eases to a stop at each end instead of
        // reversing on the spot, which is what the pointer does when a person is looking at
        // an icon.
        var phase = (1 - Math.Cos(_sweepElapsedMs / SweepPeriodMs * 2 * Math.PI)) / 2;

        var from = _layout.RestingCentre(0);
        var to = _layout.RestingCentre(_items.Count - 1);
        SetWaveCentre(from + ((to - from) * phase), WaveDriver.Sweep);
    }

    /// <summary>
    /// Winds the sweep to the phase that puts it where the pointer just was, so handing
    /// back is a continuation rather than a jump.
    /// </summary>
    private void ResumeSweepFrom(double? pointer)
    {
        if (_items.Count < 2 || pointer is not { } x)
        {
            _sweepElapsedMs = 0;
            return;
        }

        var from = _layout.RestingCentre(0);
        var to = _layout.RestingCentre(_items.Count - 1);
        if (Math.Abs(to - from) < 0.001)
        {
            _sweepElapsedMs = 0;
            return;
        }

        // Inverting the raised cosine. Two phases give any position — the outbound and the
        // return leg — and the outbound one is taken, so the wave always leaves in the same
        // direction it would have been travelling from a standing start.
        var phase = Math.Clamp((x - from) / (to - from), 0, 1);
        _sweepElapsedMs = Math.Acos(1 - (2 * phase)) / (2 * Math.PI) * SweepPeriodMs;
    }

    /// <summary>
    /// Which claim on the held item is current.
    /// </summary>
    /// <remarks>
    /// A context menu and the dialog it opens hold the same item one after the other, and
    /// the menu's release arrives <b>after</b> the dialog has taken over: the entry's action
    /// is deferred so the popup can finish tearing itself down, and WPF raises the menu's
    /// <c>Closed</c> later still — measured, after the dialog was already up. Releasing
    /// unconditionally therefore took the label down in front of the dialog that had just
    /// asked for it. A claim lets the late release discover it is stale and do nothing.
    /// </remarks>
    private int _focusClaim;

    /// <summary>
    /// Holds one item magnified with its label open — the item a menu or edit dialog was
    /// opened for, so it stays the subject of what happens next.
    /// </summary>
    /// <param name="item">The item to hold.</param>
    /// <param name="showLabel">
    /// Whether its label shows — not under an open group, whose title says the same thing.
    /// </param>
    /// <returns>
    /// The claim on the focus, to hand back to <see cref="ReleaseFocus"/>; zero when there
    /// was no such item to hold.
    /// </returns>
    public int FocusItem(DockItem item, bool showLabel = true)
    {
        var index = _items.FindIndex(visual => ReferenceEquals(visual.Item, item));
        if (index < 0)
        {
            index = _items.FindIndex(visual => visual.Item.Id == item.Id);
        }

        // Asked of the index rather than of what ends up held: with the settings dialog open,
        // letting go of the old hold puts the preview back, which is no claim of this caller's.
        if (index < 0)
        {
            ClearFocus();
            return 0;
        }

        _focusIsPreview = false;
        FocusIndex(index, showLabel);

        return _focusClaim;
    }

    /// <summary>
    /// True while an item's label is being held open for a menu or a dialog.
    /// </summary>
    /// <remarks>
    /// The same condition <see cref="DrawTooltip"/> paints on, said once so the two cannot
    /// disagree about what "holding a label" means.
    /// </remarks>
    public bool IsHoldingLabel => _focusIndex >= 0 && _focusShowsLabel && !_focusIsPreview;

    /// <summary>
    /// Holds the wave on the item whose window previews are open, labelled, while the pointer is
    /// off the dock and inside <paramref name="reach"/> — on its way up to them, or on them; null
    /// lets go.
    /// </summary>
    /// <param name="item">The item whose previews are open; null when they are closed.</param>
    /// <param name="reach">
    /// The previews and the way up to them, in physical screen pixels. The dock tests the pointer
    /// against it itself, on every frame: asked by the previews on their own look at the pointer,
    /// every 32 ms, the hold arrived a frame or more after the pointer left the icon, and the label
    /// blinked off and the icon sank on the way up (seen 2026-11-20).
    /// </param>
    /// <remarks>
    /// <para>
    /// Not a <see cref="FocusItem"/> hold, which would lock the pointer out of the dock: the
    /// pointer coming back onto the dock takes the wave as it always does, and the previews go
    /// with it or close. A menu's or a dialog's hold outranks this one, and this one outranks the
    /// settings dialog's preview, which takes the wave back when this lets go.
    /// </para>
    /// <para>
    /// Without it the icon falls back into the row as the pointer climbs off it, and the previews
    /// are left floating over a dock that no longer reaches them. The label stays up, under them:
    /// they stand above it (<see cref="PreviewFloor"/>).
    /// </para>
    /// <para>
    /// Not held for the pointer leaving the dock any other way, which until 2026-11-20 it was:
    /// the wave swung back to the item on its own and stayed there until the previews timed out.
    /// </para>
    /// </remarks>
    public void HoldForPreviews(DockItem? item, Int32Rect reach = default)
    {
        var id = item?.Id;

        // Down to the bar's top, over the dock's own space: between a magnified icon's top and
        // the top of the hover zone is a strip that is on the dock but on no icon, where the
        // hovered label had gone and the held one not yet come, so the label blinked off on the
        // way up (seen 2026-11-20). Pointing at the dock still drives the wave there, as it is
        // asked first; only the label goes by this.
        if (id is not null && reach is { Width: > 0, Height: > 0 } && PresentationSource.FromVisual(this) is not null)
        {
            var barTop = (int)Math.Ceiling(PointToScreen(new Point(0, BarBottom - Metrics.BarHeight)).Y);
            reach = new Int32Rect(reach.X, reach.Y, reach.Width, Math.Max(reach.Height, barTop - reach.Y));
        }

        var inReach = id is not null && NativeMethods.GetCursorPos(out var cursor) && InReach(reach, cursor);
        if (id == _previewsFor && reach == _previewsReach && inReach == _previewsInReach)
        {
            return;
        }

        if (id != _previewsFor)
        {
            // Another app's previews, or none: frozen afresh where the pointer is next held.
            _steadyCentre = null;
            _steadyFor = null;
        }

        _previewsFor = id;
        _previewsReach = reach;
        _previewsInReach = inReach;

        // The hold is applied by the frame loop, which may be idle with the pointer away.
        EnsureRendering();
        InvalidateVisual();
    }

    /// <summary>The previews and the way up to them, in physical screen pixels: see <see cref="HoldForPreviews"/>.</summary>
    private Int32Rect _previewsReach;

    /// <summary>
    /// Holds the wave on an open group's place as <see cref="HoldForPreviews"/> holds it under
    /// window previews — frozen where it stood as the group opened — or lets go, for null. A
    /// hold of its own, beside the previews', which they let go of on their own schedule.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked for on 2026-11-21. Not held, the wave followed the pointer up off the dock and fell
    /// flat under the open group, and came back as it closed.
    /// </para>
    /// <para>
    /// Held wherever the pointer is off the dock, not only up on the open group as the previews'
    /// hold is: the group stays open until a click, and its card stands on its place. Held only
    /// within reach, the wave fell flat once an icon dragged out of the group was let go away
    /// from it to be removed, and the group's place moved out from under the card still open
    /// over it (reported 2026-11-21).
    /// </para>
    /// </remarks>
    /// <param name="group">The open group, or null.</param>
    /// <param name="reach">The open group's window, in physical screen pixels.</param>
    public void HoldForGroup(DockItem? group, Int32Rect reach = default)
    {
        var id = group?.Id;
        if (id is not null && reach is { Width: > 0, Height: > 0 } && PresentationSource.FromVisual(this) is not null)
        {
            var barTop = (int)Math.Ceiling(PointToScreen(new Point(0, BarBottom - Metrics.BarHeight)).Y);
            reach = new Int32Rect(reach.X, reach.Y, reach.Width, Math.Max(reach.Height, barTop - reach.Y));
        }

        if (id == _groupFor && reach == _groupReach)
        {
            return;
        }

        if (id != _groupFor && _previewsFor is null)
        {
            _steadyCentre = null;
            _steadyFor = null;
        }

        _groupFor = id;
        _groupReach = reach;
        ArtDock.Services.WaveTrace.Event($"hold for group {id ?? "-"}");
        EnsureRendering();
        InvalidateVisual();
    }

    /// <summary>The open group the wave is held for, by <see cref="HoldForGroup"/>; null for none.</summary>
    private string? _groupFor;

    /// <summary>The open group's window and the way up to it, in physical screen pixels.</summary>
    private Int32Rect _groupReach;

    /// <summary>The item the wave is held for — the previews', or else an open group's — and where it reaches.</summary>
    private string? HeldFor => _previewsFor ?? _groupFor;

    private Int32Rect HeldReach => _previewsFor is not null ? _previewsReach : _groupReach;

    /// <summary>Whether the pointer was in reach when the previews last said where it is.</summary>
    private bool _previewsInReach;

    /// <summary>
    /// The item the wave stays on while the pointer is on the dock: the one whose window previews
    /// are open, while the pointer is on its icon or in the strip just above it; -1 otherwise.
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-11-20. Following the pointer to the pixel, the wave moved with every
    /// sideways wobble of a hand reaching up for the previews, and the icon under them with it.
    /// Now it is frozen where it stood as they opened (<see cref="SteadyCentre"/>) and does not
    /// move at all until the pointer is on another icon, the handover easing it back to the
    /// pointer then (<see cref="SetWaveCentre"/>). Frozen, not moved to the icon's middle, which
    /// it was for an hour that day: the pointer seldom rests on the middle, so the wave moved as
    /// the previews opened.
    /// </remarks>
    private int SteadyIndex()
    {
        if (HeldFor is not { } held)
        {
            return -1;
        }

        var index = _items.FindIndex(visual => !visual.IsGhost && visual.Item.Id == held);
        if (index < 0)
        {
            return -1;
        }

        return _hoveredIndex == index || (_hoveredIndex < 0 && PreviewsIndex == index) ? index : -1;
    }

    /// <summary>Where the wave was frozen for the previews of <see cref="_steadyFor"/>; null while it is not.</summary>
    private double? _steadyCentre;

    private string? _steadyFor;

    /// <summary>
    /// Whether the wave has been held steady without a break since it was frozen — on the icon,
    /// or up on the way to the previews and back.
    /// </summary>
    private bool _steadyHeld;

    /// <summary>
    /// The wave's centre while it is held steady: where the pointer had it when it was first held
    /// for these previews — as they opened, with the pointer resting — and the same from then on.
    /// </summary>
    private double SteadyCentre(double pointer)
    {
        if (_steadyFor != HeldFor || _steadyCentre is null)
        {
            _steadyFor = HeldFor;
            _steadyCentre = pointer;
        }

        return _steadyCentre.Value;
    }

    private static bool InReach(Int32Rect reach, NativeMethods.NativePoint point) =>
        point.X >= reach.X && point.X < reach.X + reach.Width && point.Y >= reach.Y && point.Y < reach.Y + reach.Height;

    /// <summary>
    /// Where the item <see cref="HoldForPreviews"/> holds is in the row, while the pointer — as the
    /// frame loop last read it — is in reach of the previews, or the open group's place wherever
    /// the pointer is (<see cref="HoldForGroup"/>); -1 otherwise.
    /// </summary>
    private int PreviewsIndex =>
        HeldFor is not { } held || (_previewsFor is not null && !InReach(HeldReach, _screenCursor))
            ? -1
            : _items.FindIndex(visual => !visual.IsGhost && visual.Item.Id == held);

    /// <summary>Releases a claim taken by <see cref="FocusItem"/>, if it is still the current one.</summary>
    public void ReleaseFocus(int claim)
    {
        if (claim != 0 && claim == _focusClaim)
        {
            ClearFocus();
        }
    }

    /// <summary>
    /// Releases the held item: back to the settings dialog's preview while the dialog is open,
    /// and otherwise to the pointer.
    /// </summary>
    public void ClearFocus()
    {
        _labelPreview = null;

        if (_previewing && PreviewIndex() >= 0)
        {
            // What the dock was showing before the hold, and still should be: the dialog is
            // open behind whatever held the item. Supersedes the old claim as it takes its own.
            FocusPreview();
        }
        else
        {
            // Superseded, so anything still holding the old claim can no longer act on it.
            _focusClaim++;

            _focusIndex = -1;
            _focusShowsLabel = false;
            _focusIsPreview = false;

            // Hand control back to the pointer; the wave eases down if it is not over the dock.
            EndGesture();
        }

        // A previewed name may have been in a script whose fallback font is taller than
        // anything actually pinned; dropping it gives the window its headroom back.
        if (RefreshTooltipReserve())
        {
            RaisePreferredSizeChanged();
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Renames the focused item's label, for previewing an edit in progress. Does nothing if
    /// nothing is focused; blank shows the item's own name.
    /// </summary>
    /// <remarks>
    /// The label on the dock is what the editor's name box describes: typing a new name and
    /// seeing the old one still sitting there reads as the preview having stopped working.
    /// </remarks>
    public void PreviewLabel(string? label)
    {
        if (_focusIndex < 0 || _focusIndex >= _items.Count)
        {
            return;
        }

        _labelPreview = string.IsNullOrWhiteSpace(label) ? null : label;
        _focusShowsLabel = true;

        // A name in another script can fall back to a taller font, and the preview is the
        // whole point of this call — showing it clipped would defeat it.
        if (RefreshTooltipReserve())
        {
            RaisePreferredSizeChanged();
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Sets the lettering of every label on the dock, and of the drop notice, which is drawn
    /// as one. Null for any of the three is the dock's own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The dock's rather than each item's — see <see cref="Services.DockSettings.LabelFontFamily"/>.
    /// </para>
    /// <para>
    /// Cheap enough for every tick of the settings dialog's size slider: it lays the labels out
    /// again and nothing else. And a no-op when nothing has changed, which is every tick of
    /// every other slider.
    /// </para>
    /// </remarks>
    public void SetLabelFont(string? family, double? size, string? style)
    {
        family = string.IsNullOrWhiteSpace(family) ? null : family;
        style = string.IsNullOrWhiteSpace(style) ? null : style;

        if (family == _labelFamily && size == _labelSize && style == _labelEmphasis)
        {
            return;
        }

        _labelFamily = family;
        _labelSize = size;
        _labelEmphasis = style;

        // Every label laid out so far was laid out in the old lettering.
        _tooltipLayouts.Clear();
        _dropNoticeLayout = null;

        // A bigger label needs more room above the bar, and a smaller one gives it back.
        if (RefreshTooltipReserve())
        {
            RaisePreferredSizeChanged();
        }

        InvalidateVisual();
    }

    private void FocusIndex(int index, bool showLabel)
    {
        if (index < 0 || index >= _items.Count)
        {
            ClearFocus();
            return;
        }

        // A new hold supersedes whatever was holding the label before it.
        _focusClaim++;

        // Another icon than the one held — the preview following the dialog's selection down
        // the list, say — and the wave travels there rather than jumping.
        var moved = index != _focusIndex;

        _focusIndex = index;
        _focusShowsLabel = showLabel;
        _labelPreview = null;
        PinFocusPointer(ease: moved);
        InvalidateVisual();
    }

    /// <summary>
    /// Parks the wave on the focused item. Re-applied whenever the items are rebuilt, since
    /// a change to icon size or gap moves where that item sits.
    /// </summary>
    /// <param name="claim">
    /// Whether this may take the wave off whatever is driving it now. False for the re-pin
    /// after a rebuild, which is only bringing the parked position up to date with geometry
    /// that has moved: a rebuild that claimed the wave would take it off the cursor and hand
    /// it straight back on the next tick, and since a handover is eased that is a visible
    /// wobble on every tick of a settings slider.
    /// </param>
    /// <param name="ease">
    /// Whether a parked wave travels to the new place rather than being put there: true when
    /// the focus has moved to another icon. False for the same icon moved by new geometry,
    /// which the wave has to stay on exactly, or it trails the slider being dragged.
    /// </param>
    private void PinFocusPointer(bool claim = true, bool ease = false)
    {
        if (_focusIndex < 0 || _focusIndex >= _items.Count)
        {
            return;
        }

        if (!claim && _driver is WaveDriver.Pointer or WaveDriver.Sweep)
        {
            // The cursor's position is expressed against the resting bar, which the new
            // metrics have just moved. Re-reading it costs one GetCursorPos and keeps the
            // layout this rebuild is about to run from being computed against the old.
            if (_driver == WaveDriver.Pointer && TryGetLocalCursor(out var cursor))
            {
                _pointer = cursor.X - RestingBarLeft();
            }

            return;
        }

        SetWaveCentre(_layout.RestingCentre(_focusIndex), WaveDriver.Parked, ease);
        EnsureRendering();
        StartRamp(1, WaveRamp.EnterRate);
    }

    /// <summary>Sets the bar's fill colour and how opaque it is, 0 to 1.</summary>
    public void SetBarAppearance(string? color, double opacity) =>
        SetBarAppearance(color, opacity, gradientEnd: null, angle: 0);

    /// <summary>As the angled overload, for a gradient run the way <paramref name="direction"/> ran.</summary>
    public void SetBarAppearance(
        string? color,
        double opacity,
        string? gradientEnd,
        BarPalette.GradientDirection direction,
        double? endOpacity = null,
        double? midpoint = null) =>
        SetBarAppearance(color, opacity, gradientEnd, BarPalette.AngleOf(direction), endOpacity, midpoint);

    /// <summary>
    /// Sets the bar's fill: a colour, or a gradient from it to <paramref name="gradientEnd"/> at
    /// <paramref name="angle"/> degrees, clockwise from left to right, and how opaque each is, 0
    /// to 1 — the end at <paramref name="endOpacity"/>, or at the start's when it is not given.
    /// </summary>
    public void SetBarAppearance(
        string? color,
        double opacity,
        string? gradientEnd,
        double angle,
        double? endOpacity = null,
        double? midpoint = null,
        BarPalette.GradientShape shape = BarPalette.GradientShape.Linear)
    {
        angle = BarPalette.Angle(angle);
        var resolved = BarPalette.Parse(color);
        var clamped = Math.Clamp(opacity, 0, 1);
        var endClamped = Math.Clamp(endOpacity ?? opacity, 0, 1);
        var middle = BarPalette.Midpoint(midpoint);
        Color? end = gradientEnd is null ? null : BarPalette.Parse(gradientEnd);

        // A gradient that ends where it starts, as opaque, is one colour, and is drawn as one.
        if (end == resolved && Math.Abs(endClamped - clamped) < 0.001)
        {
            end = null;
        }

        if (resolved == _barColor
            && Math.Abs(clamped - _barOpacity) < 0.001
            && end == _barEnd
            && (end is null
                || (Math.Abs(angle - _barAngle) < 0.001
                    && shape == _barShape
                    && Math.Abs(endClamped - _barEndOpacity) < 0.001
                    && Math.Abs(middle - _barMidpoint) < 0.001)))
        {
            return;
        }

        _barColor = resolved;
        _barOpacity = clamped;
        _barEnd = end;
        _barEndOpacity = endClamped;
        _barAngle = angle;
        _barShape = shape;
        _barMidpoint = middle;
        _barFill = Fill(resolved, clamped, end, angle, endClamped, middle, _barFillSize, shape);
        _rimPen = null;
        ColourIcons();
        InvalidateVisual();
    }

    /// <summary>
    /// The bar's rim as it is painted: a line just inside its edge, drawn over its fill, in the
    /// shade of the bar's colour that suits it (<see cref="BarPalette.Rim"/>). Made from the
    /// colour and never kept beside it, so it cannot be left behind by a change of colour.
    /// </summary>
    public Color BarRim => BarPalette.Rim(_barColor);

    /// <summary>
    /// The brush for a bar of a colour at an opacity, 0 to 1 — or, given an end, of a gradient
    /// from the one colour to the other across the bar, the end at <paramref name="endOpacity"/>.
    /// </summary>
    private static Brush Fill(
        Color color,
        double opacity,
        Color? end,
        double angle,
        double? endOpacity = null,
        double midpoint = BarPalette.DefaultMidpoint,
        Size size = default,
        BarPalette.GradientShape shape = BarPalette.GradientShape.Linear)
    {
        if (end is not { } last)
        {
            return Frozen(Painted(color, opacity));
        }

        if (shape != BarPalette.GradientShape.Linear)
        {
            return Round(color, opacity, last, endOpacity ?? opacity, midpoint, size, shape);
        }

        // Relative to the bar's own bounds, so the gradient stretches with the bar as the wave
        // grows it rather than being cut off at its resting width — at the angle seen on the
        // screen, for the bar's size (BarPalette.GradientEnds).
        var (start, finish) = BarPalette.GradientEnds(angle, size.Width, size.Height);
        // Three stops: the ends, and the colour halfway between them where the slider puts the
        // middle — which, at the middle, is the even fade two stops make.
        var first = Painted(color, opacity);
        var final = Painted(last, endOpacity ?? opacity);
        var brush = new LinearGradientBrush(
            [
                new GradientStop(first, 0),
                new GradientStop(BarPalette.Midway(first, final), midpoint),
                new GradientStop(final, 1)
            ],
            start,
            finish)
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// A round gradient's brush: out from the bar's middle to its corners, in a circle or in an
    /// ellipse of the bar's proportions (<see cref="BarPalette.GradientRadii"/>), through the same
    /// three stops as the linear one.
    /// </summary>
    private static Brush Round(
        Color color, double opacity, Color last, double endOpacity, double midpoint, Size size, BarPalette.GradientShape shape)
    {
        var first = Painted(color, opacity);
        var final = Painted(last, endOpacity);
        var width = size.Width > 0 ? size.Width : 1;
        var height = size.Height > 0 ? size.Height : 1;
        var (radiusX, radiusY) = BarPalette.GradientRadii(shape, width, height);
        var brush = new RadialGradientBrush(
            [
                new GradientStop(first, 0),
                new GradientStop(BarPalette.Midway(first, final), midpoint),
                new GradientStop(final, 1)
            ])
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = radiusX / width,
            RadiusY = radiusY / height
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// The bar's fill for a bar of <paramref name="size"/>: the one made, unless it is a gradient
    /// that falls across the bar differently as the bar grows — a line at an angle, or a circle —
    /// when it is made again for the size, by the half pixel, so the wave's every frame does not
    /// make one.
    /// </summary>
    private Brush FillFor(Size size)
    {
        if (_barEnd is not { } end
            || BarPalette.KeepsItsPlace(_barShape, _barAngle)
            || (Math.Abs(size.Width - _barFillSize.Width) < 0.5 && Math.Abs(size.Height - _barFillSize.Height) < 0.5))
        {
            return _barFill;
        }

        _barFillSize = size;
        _barFill = Fill(_barColor, _barOpacity, end, _barAngle, _barEndOpacity, _barMidpoint, size, _barShape);
        return _barFill;
    }

    /// <summary>
    /// A colour at an opacity, 0 to 1 - never below one step of alpha, which no eye can tell from
    /// nothing and Windows can: the window is hit-tested by the alpha it paints, so a bar set
    /// wholly clear would otherwise pass every click on it to whatever is behind, as the stand-in
    /// keeps the bar's clicks where the sheet draws it (<see cref="DrawsBar"/>).
    /// </summary>
    private static Color Painted(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Clamp(opacity * 255, 1, 255), color.R, color.G, color.B);

    /// <summary>
    /// The index a drop at <paramref name="screenPoint"/> should insert at, from 0 to
    /// the item count. Compares against each icon's live centre, so the insertion point
    /// follows what the user can actually see rather than resting geometry.
    /// </summary>
    public int DropIndexAt(Point screenPoint)
    {
        if (PresentationSource.FromVisual(this) is null || _items.Count == 0)
        {
            return _items.Count;
        }

        var local = PointFromScreen(screenPoint);
        for (var i = 0; i < _items.Count; i++)
        {
            if (local.X < _iconsLeft + _offsets[i] + (_sizes[i] / 2))
            {
                return Math.Min(i, MovableCount);
            }
        }

        return MovableCount;
    }

    /// <summary>
    /// How many slots, from the start of the row, things can be moved into and dropped among —
    /// all of them, but for the running apps that are not pinned and an overflow item, which
    /// stay at the end, after the pins.
    /// </summary>
    private int MovableCount
    {
        get
        {
            var count = 0;
            while (count < _items.Count && !_items[count].Item.IsOverflow && !_items[count].Item.IsUnpinned)
            {
                count++;
            }

            return count;
        }
    }

    /// <summary>
    /// Shows what a drop would add, at the slot it would land in.
    /// </summary>
    /// <remarks>
    /// The preview is a real item in a real slot — same icon, same size, same spreading —
    /// only faded, so the dock answers "where will this go and what will it look like"
    /// before the drop rather than after it. Rebuilding costs a handful of visuals and
    /// happens only when the slot changes, not on every drag-over message.
    /// </remarks>
    /// <returns>True when the preview moved or appeared.</returns>
    public bool ShowGhosts(IReadOnlyList<DockItem> ghosts, Point screenPoint)
    {
        if (ghosts.Count == 0)
        {
            return ClearGhosts();
        }

        var index = GhostIndexAt(screenPoint);
        if (ReferenceEquals(ghosts, _ghostItems) && index == _ghostIndex)
        {
            return false;
        }

        // A drag owns the dock while it is over it: no press can be in flight, and the
        // wave is held flat so the slot the preview sits in does not move underneath it.
        _pressedIndex = -1;
        _middlePressedIndex = -1;
        EndDragOff();
        _dragging = false;
        _dragIndex = -1;

        _ghostItems = ghosts;
        _ghostIndex = index;
        RebuildVisuals();
        return true;
    }

    /// <summary>Takes the drop preview back down.</summary>
    /// <returns>True when there was one to remove.</returns>
    public bool ClearGhosts()
    {
        if (_ghostItems.Count == 0)
        {
            return false;
        }

        _ghostItems = [];
        _ghostIndex = -1;
        RebuildVisuals();
        return true;
    }

    /// <summary>
    /// Lands the drop preview: takes it down and runs <paramref name="land"/>, which puts the
    /// real item in its place, as one change to the row — the item where the preview stood, and
    /// no row between the two without either.
    /// </summary>
    /// <remarks>
    /// Taken down first and the item put in after, the dock drew the row without the preview in
    /// between: narrower, and moved over by half a slot, for a frame — the dock's width blinked
    /// as an icon dragged out of a group was let go on it (seen frame by frame on 2026-11-21).
    /// Should <paramref name="land"/> not change the row after all, the preview goes as usual.
    /// </remarks>
    public void LandGhosts(Action land)
    {
        if (_ghostItems.Count == 0)
        {
            land();
            return;
        }

        _ghostItems = [];
        _ghostIndex = -1;
        var rebuilds = _rebuilds;
        land();
        if (_rebuilds == rebuilds)
        {
            RebuildVisuals();
        }
    }

    /// <summary>How many times the row has been rebuilt, for <see cref="LandGhosts"/> to tell whether it was.</summary>
    private int _rebuilds;

    /// <summary>True while a drop preview is on the dock.</summary>
    public bool IsShowingGhosts => _ghostItems.Count > 0;

    /// <summary>Why the dock is currently refusing a drop. Null when it is refusing nothing.</summary>
    private string? _dropNotice;

    /// <summary>
    /// The notice's laid-out text, kept for the length of the refusal.
    /// </summary>
    /// <remarks>
    /// Not taken from the tooltip cache, which the labels share: the notice is ellipsised to
    /// the window's width, and that is a setting on the layout itself.
    /// </remarks>
    private FormattedText? _dropNoticeLayout;

    /// <summary>The scale it was laid out at, so a move between displays re-does it.</summary>
    private double _dropNoticeDpi;

    /// <summary>
    /// Says why a drag hovering over the dock will not be accepted, in place of the label
    /// the pointer would otherwise be showing.
    /// </summary>
    /// <remarks>
    /// A refused drop shows no preview by definition, so without this the dock answers a
    /// deliberate gesture with nothing at all — the cursor changes, in the source
    /// application, and that is the whole of it. The message is drawn in the labels'
    /// lettering rather than like a system message — they are the only text this dock draws —
    /// and at the top of the reserve those labels are measured for, so it needs no more room
    /// than the tallest of them already has.
    /// </remarks>
    public void ShowDropNotice(string? message)
    {
        if (string.Equals(_dropNotice, message, StringComparison.Ordinal))
        {
            return;
        }

        _dropNoticeLayout = null;
        _dropNotice = message;
        InvalidateVisual();
    }

    /// <summary>Where a drop would insert, in the dock's real contents.</summary>
    public int GhostDropIndex =>
        _ghostIndex < 0 ? _pinnedItems.Count : Math.Clamp(_ghostIndex, 0, _pinnedItems.Count);

    /// <summary>
    /// The slot a drop at <paramref name="screenPoint"/> belongs in, expressed against the
    /// real contents rather than the preview-inclusive layout.
    /// </summary>
    /// <remarks>
    /// Hovering over the preview itself maps back to where the preview already is, so the
    /// slot does not oscillate as the cursor crosses the gap the preview opened.
    /// </remarks>
    private int GhostIndexAt(Point screenPoint)
    {
        var display = DropIndexAt(screenPoint);
        var ghosts = _ghostItems.Count;
        if (ghosts == 0 || _ghostIndex < 0)
        {
            return display;
        }

        if (display <= _ghostIndex)
        {
            return display;
        }

        return display >= _ghostIndex + ghosts ? display - ghosts : _ghostIndex;
    }

    /// <summary>
    /// True when the cursor is inside the dock's hover zone. Auto-hide asks this rather than
    /// tracking the pointer itself, so "over the dock" means exactly one thing.
    /// </summary>
    public bool IsPointerOverDock() =>
        TryGetLocalCursor(out var local) && IsPointingAtDock(local);

    /// <summary>
    /// Asks whether another window lies over the dock at a point on the screen, in physical
    /// pixels. Null, as in a test, answers no.
    /// </summary>
    /// <remarks>
    /// The cursor is polled rather than delivered, so without this the dock answers it
    /// wherever it is — including under a window that covers the dock, where the wave ran
    /// out of sight and the visible end of the bar lifted its icons for a pointer that was
    /// on something else entirely.
    /// </remarks>
    public Func<int, int, bool>? IsCoveredAt { get; set; }

    /// <summary>The cursor in physical screen pixels, as <see cref="TryGetLocalCursor"/> last read it.</summary>
    private NativeMethods.NativePoint _screenCursor;

    /// <summary>
    /// True when the pointer is inside the hover zone and on the dock itself, not on a window
    /// that lies over it there. Call after <see cref="TryGetLocalCursor"/>, whose reading it uses.
    /// </summary>
    private bool IsPointingAtDock(Point local) =>
        IsInsideHoverZone(local) && IsCoveredAt?.Invoke(_screenCursor.X, _screenCursor.Y) != true;

    /// <summary>
    /// Whether the pointer is close enough to the dock, on its way in, for the frame loop to be
    /// running before it arrives: the hover zone grown by <see cref="NearReach"/> each way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WPF posts each frame of a loop like the dock's at Render priority — unless its own marker
    /// for input having been seen has not run for half a second, when it posts it at Input
    /// priority instead, behind any mouse input waiting (<c>MediaContext.ScheduleNextRenderOp</c>,
    /// <c>MaxTicksWithoutInput</c>). A loop woken by the pointer arriving was always in that state,
    /// having slept, and the pointer moving over the dock is a stream of mouse input: recorded
    /// 2026-12-05 at 120 Hz, the wave's second frame came 11 to 39 ms after its first, always as an
    /// Input render, with the dock's thread idle in between — a fifth to two fifths of the wave's
    /// growth in one step, at the start of every entry and nowhere else.
    /// </para>
    /// <para>
    /// Running ahead of the pointer lets the marker run while nothing is waiting, so the wave's
    /// first frames go out at Render priority. A loop with nothing to draw costs a cursor read a
    /// frame and no drawing, and only while the pointer is this close to a dock it can reach.
    /// </para>
    /// </remarks>
    private bool IsNearDock(Point local)
    {
        if (_items.Count == 0 || !IsOnScreen(local.X))
        {
            return false;
        }

        var (left, right) = _layout.HoverSpan(_items.Count, WaveAmplitude, RestingBarLeft());
        var reach = NearReach;

        return local.X >= left - reach
            && local.X <= right + reach
            && local.Y >= HoverTop - reach
            && local.Y <= ActualHeight
            && IsCoveredAt?.Invoke(_screenCursor.X, _screenCursor.Y) != true;
    }

    /// <summary>
    /// How far outside the hover zone the frame loop starts, in DIPs: two icons, a little over the
    /// way a quick pointer travels between two of the cursor watch's looks.
    /// </summary>
    private double NearReach => 2 * Metrics.BaseSize;

    /// <summary>
    /// Places every icon at its resting position once. Magnification only ever adjusts the
    /// transforms from here, so these coordinates stay put for the life of the dock.
    /// </summary>
    private void LayoutAtRest()
    {
        var restingLeft = RestingBarLeft();
        var top = BarBottom - Metrics.PaddingY - Metrics.BaseSize;

        for (var i = 0; i < _items.Count; i++)
        {
            SetLeft(_items[i], restingLeft + _layout.RestingCentre(i) - (Metrics.BaseSize / 2));
            SetTop(_items[i], top);
        }

        // Deliberately does not flatten the icons to their resting size. Doing that left the
        // dock un-magnified until the next rendering tick, which is invisible for a one-off
        // relayout but shows as a flicker when relayouts come in a stream — dragging a
        // settings slider produces one per change. Re-applying the current wave here means
        // the geometry changes underneath a wave that never drops.
        RecomputeGeometry();
        ApplyWaveTransforms();
        NoteLiveBoxes();
    }

    /// <summary>Pushes this frame's geometry onto the icons' transforms.</summary>
    /// <remarks>
    /// Two displacements, added: the wave's spreading, which is a property of where the
    /// pointer is, and the slot slide, which is a property of where the icon is going. They
    /// are independent, so a row that is still settling from a reorder magnifies correctly
    /// while it settles, and a settled row adds nothing.
    /// </remarks>
    private void ApplyWaveTransforms()
    {
        var restingLeft = RestingBarLeft();
        for (var i = 0; i < _items.Count; i++)
        {
            // Where the icon's magnified box sits now, against where it was laid out at
            // rest. The scale is anchored at bottom-centre, so this translation carries
            // the spreading and the scale carries the growth.
            var target = _iconsLeft + _offsets[i] + ((_sizes[i] - Metrics.BaseSize) / 2);
            var resting = restingLeft + _layout.RestingCentre(i) - (Metrics.BaseSize / 2);
            _items[i].ApplyWave(_sizes[i], target - resting + SlotShift(i));
        }
    }

    private double RestingBarLeft() => RowLeft(_layout.RestingWidth(_items.Count));

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RefreshPixelScale(relayout: false);
        LayoutAtRest();
        InvalidateVisual();
    }

    /// <summary>
    /// A change of scale moves the pixels the bar's edges stand on, with or without a change of
    /// the dock's size in its own units.
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshPixelScale();
    }

    // ---- input ---------------------------------------------------------------

    /// <summary>Wakes the wave as soon as the cursor is over the dock.</summary>
    /// <summary>The beat's pixel, after the icons: a visual of the dock's own, not one of its children.</summary>
    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;

    protected override Visual GetVisualChild(int index) =>
        index == base.VisualChildrenCount ? _beat : base.GetVisualChild(index);

    /// <summary>
    /// A pixel inside the bar, redrawn on the frames that draw nothing else — see
    /// <see cref="KeepPace"/>.
    /// </summary>
    private readonly DrawingVisual _beat = new();

    private bool _beatDimmed;

    /// <summary>Until when the beat is kept up, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    private long _beatUntil;

    /// <summary>Where the pointer was at the last frame, for telling that it has moved.</summary>
    private NativeMethods.NativePoint _beatCursor;

    /// <summary>Set by a frame that painted the dock anew.</summary>
    private bool _framePainted;

    /// <summary>How long after the pointer last moved, or the dock last changed, the beat is kept up.</summary>
    private static readonly TimeSpan BeatHold = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Keeps WPF raising a frame for each of the display's while the pointer is moving on the
    /// dock, by drawing something on every one of them: a single pixel, inside the bar, changed
    /// by an amount that cannot be seen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WPF raises <c>Rendering</c> on the display's frames only for as long as each frame draws
    /// something. After one that drew nothing it raises the next 12 to 26 ms on, at no frame in
    /// particular (measured 2026-11-28, 120 Hz; see <see cref="FramePacing"/>) — and a frame
    /// draws nothing whenever the pointer has not moved since the one before, which with a
    /// pointer moving slowly is every second or third. So the wave followed a slow pointer on an
    /// uneven beat, a step late here and there. Until 2026-12-05 nothing was done about it,
    /// since drawing the whole dock again on every frame the pointer rests would be paid for by
    /// a layered window's update each time.
    /// </para>
    /// <para>
    /// One pixel is not the whole dock: WPF draws and hands over only what changed. And it is
    /// kept up only for <see cref="BeatHold"/> after the pointer last moved or the dock last
    /// changed, so a pointer left resting on the dock costs what it did.
    /// </para>
    /// <para>
    /// The pixel is the stand-in's own (<see cref="StandInBrush"/>), over the bar, where the
    /// dock's window already takes the pointer: nowhere else, or it would be one more pixel of
    /// the desktop that clicks do not reach.
    /// </para>
    /// </remarks>
    private void KeepPace()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var moved = _screenCursor.X != _beatCursor.X || _screenCursor.Y != _beatCursor.Y;
        _beatCursor = _screenCursor;
        if (moved || _framePainted || (_sweeping && !_sweepYielded))
        {
            _beatUntil = now + (long)(BeatHold.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        }

        _framePainted = false;
        if (!(ArtDock.Services.Bench.Beat ?? now < _beatUntil))
        {
            return;
        }

        // In the middle of the bar, on a whole pixel, and moved only when the bar has.
        var bar = BarRect;
        var at = new Vector(Math.Floor(bar.Left + (bar.Width / 2)), Math.Floor(bar.Top + (bar.Height / 2)));
        if (_beat.Offset != at)
        {
            _beat.Offset = at;
        }

        _beatDimmed = !_beatDimmed;
        _beat.Opacity = _beatDimmed ? 0.5 : 1;
    }

    private void OnCursorWatchTick(object? sender, EventArgs e)
    {
        RaisePolled();

        // A measuring run that wants the loop's frames with nothing to draw on them.
        if (ArtDock.Services.Bench.KeepLoop)
        {
            EnsureRendering();
        }

        // A drop preview holds the dock flat and drives its own redraws; waking the wave
        // here would only start a ramp the next tick immediately cancels.
        if (_renderingHooked || _ghostItems.Count > 0 || DragHovering || !TryGetLocalCursor(out var local))
        {
            return;
        }

        if (_pressedIndex >= 0 || IsPointingAtDock(local))
        {
            BeginGesture();
        }
        else if (IsNearDock(local))
        {
            // Frames run ahead of the pointer, so the wave's first ones are drawn on time.
            EnsureRendering();
        }
    }

    /// <summary>
    /// Presses whichever icon the cursor is over.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Driven by the window procedure rather than by WPF's <c>MouseLeftButtonDown</c>, which
    /// never fires here: <c>WS_EX_NOACTIVATE</c> stops WPF routing mouse input to this window
    /// at all. The messages still reach the HWND, and the cursor is read here, so this needs
    /// nothing WPF's routing would have supplied.
    /// </para>
    /// <para>
    /// The icon is read afresh rather than taken from the last frame's hover, which stops
    /// following the cursor while an item is held (<see cref="TrackCursor"/>). The keyboard holds
    /// one, and lets go only as the press that ends it arrives — the hover from before that still
    /// named the icon the keys were on, or none, and the click landed there. Not while something
    /// else holds an item: that hold is in charge of what the dock shows, the hover included.
    /// </para>
    /// </remarks>
    public void BeginPress()
    {
        ShowKeepCue(false);
        Land();
        SetIntoGroup(-1);
        EndDragOff();
        _dragging = false;
        _dragIndex = -1;
        _dragTarget = -1;

        if (TryGetLocalCursor(out var local))
        {
            _pressX = local.X;
            _pressY = local.Y;
        }

        _pressedIndex = PressedNow();
    }

    /// <summary>
    /// The icon a button going down presses: the one under the cursor, read afresh — see
    /// <see cref="BeginPress"/>.
    /// </summary>
    private int PressedNow()
    {
        if (TryGetLocalCursor(out var local) && (_focusIndex < 0 || _focusIsPreview))
        {
            UpdateHovered(IsPointingAtDock(local) ? local : null);
        }

        return _hoveredIndex;
    }

    /// <summary>Releases a press, activating the icon if the cursor never left it.</summary>
    /// <param name="click">What the click asks for, by the keys held as the button came up.</param>
    /// <returns>True when the press was consumed — an activation or a reorder.</returns>
    public bool EndPress(DockClick click = DockClick.Open)
    {
        var pressed = _pressedIndex;
        _pressedIndex = -1;

        if (_dragging)
        {
            // Taken off once the drop has been acted on: one pinned is gone from the row by then,
            // so its icon is never seen to turn back into its window on the way.
            var ended = EndDrag();
            ShowKeepCue(false);
            return ended;
        }

        return Activate(pressed, click);
    }

    /// <summary>
    /// Presses whichever icon the cursor is over with the middle button, which opens another
    /// window of it, as the taskbar's does. Never a drag: only the left button reorders.
    /// </summary>
    public void BeginMiddlePress() => _middlePressedIndex = PressedNow();

    /// <summary>Releases a middle press, activating the icon if the cursor never left it.</summary>
    /// <returns>True when the press was consumed.</returns>
    public bool EndMiddlePress(DockClick click)
    {
        var pressed = _middlePressedIndex;
        _middlePressedIndex = -1;
        return Activate(pressed, click);
    }

    /// <summary>Activates the icon a press began on, if the cursor is still on it.</summary>
    private bool Activate(int pressed, DockClick click)
    {
        // Only a press and release on the same icon counts, matching every other button.
        if (pressed < 0 || pressed != _hoveredIndex || pressed >= _items.Count)
        {
            return false;
        }

        var item = _items[pressed].Item;
        if (item.IsDisabled || item.IsSeparator || _items[pressed].IsGhost)
        {
            return false;
        }

        Activated?.Invoke(this, (item, click));
        return true;
    }

    /// <summary>
    /// Abandons a press or drag without acting on it, for when the gesture is taken away
    /// rather than finished — losing mouse capture, say.
    /// </summary>
    public void CancelPress()
    {
        _middlePressedIndex = -1;
        ShowKeepCue(false);
        if (_pressedIndex < 0 && !_dragging)
        {
            return;
        }

        _pressedIndex = -1;
        SetIntoGroup(-1);
        EndDragOff();
        _dragging = false;
        _dragIndex = -1;
        _dragTarget = -1;

        ResetDisplayOrder();
        SettleSlots();
    }

    /// <summary>
    /// Promotes a held press into a drag once the cursor has travelled far enough,
    /// and tracks which slot the icon would land in.
    /// </summary>
    private void UpdateDrag(Point local)
    {
        if (_pressedIndex < 0 || !ReorderEnabled
            || (_pressedIndex < _items.Count
                && _items[_pressedIndex].Item is { IsOverflow: true } or { IsUnpinned: true, IsSeparator: true }))
        {
            return;
        }

        if (!_dragging)
        {
            // Either way: along the bar is a reorder, and straight up is the start of pulling
            // the icon off.
            if (Math.Abs(local.X - _pressX) < DragThreshold && Math.Abs(local.Y - _pressY) < DragThreshold)
            {
                return;
            }

            _dragging = true;
            _dragIndex = _pressedIndex;
            _dragOff.Reset();
            _dragOffShown = DragOffState.OnBar;
            DragStarted?.Invoke(this, EventArgs.Empty);
        }

        // Half an icon past the space the magnified icons fill, the icon leaves the row; five
        // icons, letting go removes it — an icon and a half at first, then three, each raised
        // on request.
        _dragOff.LiftDistance = Metrics.BaseSize / 2;
        _dragOff.RemoveDistance = Metrics.BaseSize * 5;
        _dragOff.Slack = Metrics.BaseSize / 4;

        // A running app that is not pinned only moves among the others: it is not taken off the
        // dock, which it goes from when it quits.
        var state = IsDraggingUnpinned ? DragOffState.OnBar : _dragOff.Look(HoverTop - local.Y);

        // Off the dock, the gap stays where the icon came from, which is where letting go
        // short of Remove's distance drops it back. Over a group the row holds still, so the
        // group stays under the pointer rather than sliding away from it as the gap opens; its
        // middle is a way into it, and only past it does the gap move on.
        var over = state == DragOffState.OnBar ? GroupUnder(local.X) : null;
        if (over is var (group, across))
        {
            if (_dragTarget < 0)
            {
                _dragTarget = _dragIndex;
            }

            SetIntoGroup(GroupDropEnabled && across is > GroupEdge and < 1 - GroupEdge ? group : -1);
        }
        else
        {
            SetIntoGroup(-1);
            _dragTarget = state == DragOffState.OnBar ? SlotAt(local.X) : _dragIndex;
        }

        ShowKeepCue(IsDraggingUnpinned && _dragTarget >= 0 && _dragTarget < FirstUnpinnedIndex());

        if (state != _dragOffShown)
        {
            AnnounceDragOff(state);
        }
    }

    /// <summary>
    /// The group under the pointer as the row is drawn, other than the icon being dragged, and
    /// how far across it the pointer is, 0 to 1 — or null when it is over no group, or the
    /// dragged icon is one that cannot go in a group.
    /// </summary>
    private (int Index, double Across)? GroupUnder(double localX)
    {
        if (_dragIndex < 0 || _dragIndex >= _items.Count || _sizes.Length != _items.Count
            || _offsets.Length != _items.Count)
        {
            return null;
        }

        var dragged = _items[_dragIndex].Item;
        if (dragged.IsGroup || dragged.IsSeparator || dragged.IsOverflow || dragged.IsUnpinned)
        {
            return null;
        }

        return GroupAt(localX, skip: _dragIndex);
    }

    /// <summary>
    /// The group drawn under <paramref name="localX"/>, other than the item at
    /// <paramref name="skip"/> and any drop preview, and how far across it the point is, 0 to 1.
    /// </summary>
    private (int Index, double Across)? GroupAt(double localX, int skip)
    {
        if (_sizes.Length != _items.Count || _offsets.Length != _items.Count)
        {
            return null;
        }

        for (var i = 0; i < _items.Count; i++)
        {
            if (i == skip || _items[i].IsGhost || !_items[i].Item.IsGroup)
            {
                continue;
            }

            var left = _iconsLeft + _offsets[i] + SlotShift(i);
            var width = _sizes[i];
            if (width > 0 && localX >= left && localX <= left + width)
            {
                return (i, (localX - left) / width);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether something new is being dragged over the dock — files from outside, or an item out
    /// of one of its groups. The wave is held flat for as long as it is, preview or not.
    /// </summary>
    public bool DragHovering
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            if (value)
            {
                // The frame loop eases a standing wave down; it may not be running yet.
                EnsureRendering();
            }
        }
    }

    /// <summary>
    /// Freezes the wave exactly as it stands, for an item carried out of an open group: it neither
    /// follows the pointer nor lies down under the item's preview, from the item being picked up
    /// until it is let go of.
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-11-21. Laid down for the preview and the preview opened after, the dock
    /// narrowed by a slot's worth as the wave went and widened by it again as the gap came — two
    /// quick changes of size that came to nothing, every time the item reached the dock. Frozen,
    /// the only change is the gap's own: a slot wider as the item arrives, a slot narrower if it
    /// leaves. A frozen wave moves no slot's edge under the pointer, which is what a preview is
    /// otherwise laid flat for; and its centre is kept in the row's own measure, so a slot opening
    /// beside it moves nothing but the icons past the gap.
    /// </remarks>
    public bool FreezeWave
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            if (value)
            {
                // No label left up from where the pointer was as it froze.
                UpdateHovered(local: null);
            }

            EnsureRendering();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// How far a point on screen is past the top of the dock's space, away from its edge, in this
    /// element's units: negative inside it. What <see cref="DragOff"/> measures an icon pulled off
    /// the dock by.
    /// </summary>
    public double DistanceBeyond(Point screenPoint) =>
        PresentationSource.FromVisual(this) is null ? double.NaN : HoverTop - PointFromScreen(screenPoint).Y;

    /// <summary>
    /// The group a drop from outside the dock — files dragged from Explorer — would go into at
    /// <paramref name="screenPoint"/>: one whose middle it is over, as for an icon dragged along
    /// the dock. Null over anything else, which a drop lands beside.
    /// </summary>
    /// <remarks>
    /// Across only, the group's whole height and the room above and below it alike: a drag
    /// coming down onto a group, or leaving one, never crosses a strip where it would be put on
    /// the dock beside the group instead, for a frame or two on its way in. The caller has
    /// already settled that the point is on the dock at all — the drag is over its window, or
    /// inside its space.
    /// </remarks>
    public DockItem? DropGroupAt(Point screenPoint)
    {
        if (!GroupDropEnabled || PresentationSource.FromVisual(this) is null)
        {
            return null;
        }

        var local = PointFromScreen(screenPoint);
        return GroupAt(local.X, skip: -1) is var (index, across) && across is > GroupEdge and < 1 - GroupEdge
            ? _items[index].Item
            : null;
    }

    /// <summary>
    /// Opens <paramref name="group"/> to take a drop from outside the dock, as it opens for an icon
    /// dragged onto it, or lets whichever group was open close again when null. While one is
    /// open the drop's preview, if any, stays where it was and is not drawn: the drop is going
    /// into the group, not beside it, and the row holding still keeps the group under the pointer.
    /// </summary>
    public void ShowDropInto(DockItem? group)
    {
        var index = group is null ? -1 : IndexOfItem(group);
        SetIntoGroup(index);
        foreach (var visual in _items)
        {
            if (visual.IsGhost)
            {
                visual.Opacity = index >= 0 ? 0 : DockItemVisual.GhostOpacity;
            }
        }
    }

    /// <summary>
    /// Marks the group letting go would put the dragged icon in: the group swells, as if opening
    /// to take it, and the icon is drawn fainter over it. -1 lets the group settle back.
    /// </summary>
    private void SetIntoGroup(int group)
    {
        if (group == _intoGroup)
        {
            return;
        }

        _intoGroup = group;
        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].IsDropTarget = i == group;
        }

        if (_dragIndex >= 0 && _dragIndex < _items.Count && _dragOffShown == DragOffState.OnBar)
        {
            _items[_dragIndex].Opacity = group >= 0 ? IntoGroupOpacity : 1;
        }

        // The swell is drawn by the frame loop, which may have nothing else to do once the
        // icon has been let go.
        _iconsGrowing = true;
        EnsureRendering();
    }

    /// <summary>
    /// Hides the dragged icon in the row while it is off the dock, or shows it again, and says
    /// so — the window that carries it under the pointer is the dock window's.
    /// </summary>
    private void AnnounceDragOff(DragOffState state)
    {
        _dragOffShown = state;
        if (_dragIndex < 0 || _dragIndex >= _items.Count)
        {
            return;
        }

        var visual = _items[_dragIndex];
        visual.Opacity = state == DragOffState.OnBar ? 1 : 0;
        DragOffChanged?.Invoke(this, (visual.Item, state));
    }

    /// <summary>Puts a dragged icon that is off the dock back in the row, for a drag ending or abandoned.</summary>
    private void EndDragOff()
    {
        var wasOff = _dragOffShown != DragOffState.OnBar;
        _dragOff.Reset();
        if (wasOff)
        {
            AnnounceDragOff(DragOffState.OnBar);
        }
    }

    /// <summary>The slot the cursor sits over, clamped to the dock.</summary>
    /// <remarks>
    /// Measured against the row as it is drawn rather than as it rests. The wave stays up
    /// through a drag, so the icon under the pointer is no longer the one the resting pitch
    /// would name — reading the slot from the resting frame made the gap open a place or two
    /// away from where the cursor was. The boundary is still an icon's leading edge, which
    /// is what the resting arithmetic worked out to, so the gesture needs the same travel to
    /// change slots as it always did.
    /// </remarks>
    private int SlotAt(double localX)
    {
        // Within the dragged item's own part of the row: a pin among the pins, a running app among
        // the running apps — and never the overflow item's slot, nor the divider's.
        var (first, last) = DragRange();
        if (last < first)
        {
            return Math.Max(0, first);
        }

        if (_slotOffsets.Length != _items.Count)
        {
            var resting = (int)Math.Floor(
                (localX - RestingBarLeft() - Metrics.PaddingX) / Metrics.Pitch);

            return Math.Clamp(resting, first, last);
        }

        for (var slot = last; slot > first; slot--)
        {
            if (localX >= _iconsLeft + _slotOffsets[slot])
            {
                return slot;
            }
        }

        return first;
    }

    /// <summary>What the label says over a running app dragged in among the pins, to be pinned there; set by the dock's window, in its language.</summary>
    public string? KeepLabel { get; set; }

    /// <summary>The dragged running app's visual while it shows it is to be pinned, or null.</summary>
    private DockItemVisual? _keepCue;

    /// <summary>
    /// Shows, or stops showing, that letting go will pin the running app being dragged: while its
    /// slot is among the pins, it is drawn as its icon — what it will be on the dock — rather than
    /// its window, and labelled <see cref="KeepLabel"/>. Asked for on 2026-12-01.
    /// </summary>
    private void ShowKeepCue(bool show)
    {
        var visual = show && _dragIndex >= 0 && _dragIndex < _items.Count ? _items[_dragIndex] : null;
        if (ReferenceEquals(visual, _keepCue))
        {
            return;
        }

        _keepCue?.SetKeep(false);
        _keepCue = visual;
        visual?.SetKeep(true);

        // Faded by the frame loop, the live window under it with it; the label changes at once.
        _iconsGrowing = true;
        EnsureRendering();
        NoteLiveBoxes();
        InvalidateVisual();
    }

    /// <summary>
    /// The id of a pin about to arrive from a running app let go among the pins, whose item comes
    /// with the pin it was let go with and fades it off; null for none.
    /// </summary>
    private string? _pinFadeId;

    /// <summary>Says that the pin <paramref name="id"/>, about to arrive, was a running app let go among the pins.</summary>
    public void FadePinOn(string? id) => _pinFadeId = id;

    /// <summary>Where the running apps that are not pinned start in the row; the row's length when there are none.</summary>
    private int FirstUnpinnedIndex()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Item is { IsUnpinned: true, IsSeparator: false } && !_items[i].IsGhost)
            {
                return i;
            }
        }

        return _items.Count;
    }

    /// <summary>Whether the item being dragged is a running app that is not pinned.</summary>
    private bool IsDraggingUnpinned =>
        _dragIndex >= 0 && _dragIndex < _items.Count && _items[_dragIndex].Item is { IsUnpinned: true };

    /// <summary>
    /// Whether a running app that is not pinned may be dragged in among the pins, to be pinned
    /// where it is let go — not while the dock's contents are locked.
    /// </summary>
    public bool KeepEnabled { get; set; } = true;

    /// <summary>
    /// The first and last slots the dragged item may be let go in: the pins' for a pin; for a
    /// running app that is not pinned, the running apps' — after the divider, before any overflow
    /// item — and the pins' as well while it may be pinned that way (<see cref="KeepEnabled"/>).
    /// </summary>
    private (int First, int Last) DragRange()
    {
        if (!IsDraggingUnpinned)
        {
            return (0, MovableCount - 1);
        }

        var first = -1;
        var last = -1;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Item is { IsUnpinned: true, IsSeparator: false } && !_items[i].IsGhost)
            {
                first = first < 0 ? i : first;
                last = i;
            }
        }

        return (KeepEnabled && first >= 0 ? 0 : first, last);
    }

    /// <summary>
    /// Ends a drag: moving the icon to whatever slot it was let go over, dropping it back where
    /// it came from when it was let go clear of the dock but not far enough, or taking it off the
    /// dock when it was far enough that <i>Remove</i> showed.
    /// </summary>
    /// <remarks>
    /// Taking it off was here once, as letting go anywhere clear of the bar, and was taken away:
    /// it fired on a drag that wandered rather than on one that meant it. It came back on
    /// 2026-11-20 as the macOS dock does it, which a slip of the hand does not do — see
    /// <see cref="DragOff"/>. It does not ask: taking
    /// it that far, with <i>Remove</i> showing, is the asking.
    /// </remarks>
    private bool EndDrag()
    {
        var from = _dragIndex;
        var to = _dragTarget;
        var into = _intoGroup;
        var armed = _dragOff.State == DragOffState.Armed;

        // Let go over a group's middle: into the group, and the row closes over the gap.
        if (!armed && into >= 0 && into < _items.Count && from >= 0 && from < _items.Count && from != into)
        {
            var visual = _items[from];
            var group = _items[into].Item;

            EndDragOff();
            _dragging = false;
            _dragIndex = -1;
            _dragTarget = -1;
            SetIntoGroup(-1);
            ResetDisplayOrder();
            SettleSlots();
            visual.Opacity = 1;

            DroppedIntoGroup?.Invoke(this, (visual.Item, group));
            return true;
        }

        if (armed && from >= 0 && from < _items.Count)
        {
            var visual = _items[from];

            // Quietly: the icon stays hidden, and nothing is announced, so it does not flash
            // back into its slot before the row closes over it.
            _dragOff.Reset();
            _dragOffShown = DragOffState.OnBar;
            _dragging = false;
            _dragIndex = -1;
            _dragTarget = -1;
            SetIntoGroup(-1);
            ResetDisplayOrder();
            SettleSlots();

            DraggedOff?.Invoke(this, visual.Item);

            // Gone from the row by now, which rebuilt as the removal was saved — or, if it was
            // not, still there, and it must not stay invisible.
            visual.Opacity = 1;
            return true;
        }

        // Let go off the dock, short of Remove's distance: home to the gap it left, as the macOS
        // dock flies it, still hidden in its slot until the flight lands.
        if (_dragOff.State == DragOffState.Lifted && from >= 0 && from < _items.Count)
        {
            Land();
            _landing = _items[from];
            _dragOff.Reset();
            _dragOffShown = DragOffState.OnBar;
            _dragging = false;
            _dragIndex = -1;
            _dragTarget = -1;
            ResetDisplayOrder();
            SettleSlots();

            DroppedBack?.Invoke(this, _landing.Item);
            return true;
        }

        EndDragOff();
        _dragging = false;
        _dragIndex = -1;
        _dragTarget = -1;
        SetIntoGroup(-1);

        if (from < 0 || from >= _items.Count)
        {
            return false;
        }

        // The row goes back to one icon per slot — including the dragged one, which slides
        // from wherever it was let go into the slot it earned.
        ResetDisplayOrder();
        SettleSlots();

        if (to != from && to >= 0)
        {
            Reordered?.Invoke(this, (from, to));
        }

        // Either way the gesture is spent, and the press that started it must not also
        // count as a click.
        return true;
    }

    /// <summary>Starts the wave and the per-frame cursor poll that sustains it.</summary>
    private void BeginGesture()
    {
        EnsureRendering();
        TrackCursor();
        StartRamp(1, WaveRamp.EnterRate);
    }

    private void EnsureRendering()
    {
        if (_renderingHooked)
        {
            return;
        }

        _lastFrame = TimeSpan.Zero;
        PaceFrames();
        CompositionTarget.Rendering += OnRendering;
        _renderingHooked = true;
    }

    /// <summary>
    /// Pulses an icon twice to acknowledge that a launch actually started.
    /// </summary>
    /// <remarks>
    /// Rides the same per-frame tick as the wave rather than owning a timer, and holds
    /// that tick open while it runs — a flash usually fires as the pointer is leaving,
    /// so the wave's own ramp cannot be relied on to keep the loop alive.
    /// </remarks>
    public void FlashItem(DockItem item)
    {
        // Reduce-motion covers this too: it is motion, and it is not load-bearing.
        if (!MagnificationEnabled)
        {
            return;
        }

        var index = _items.FindIndex(visual => ReferenceEquals(visual.Item, item));
        if (index < 0)
        {
            return;
        }

        _flashIndex = index;
        _flashElapsedMs = 0;
        EnsureRendering();
    }

    /// <summary>Advances the flash, shaped as two humps of a sine.</summary>
    private void AdvanceFlash(double deltaMs)
    {
        if (_flashIndex < 0)
        {
            return;
        }

        _flashElapsedMs += deltaMs;
        var t = Math.Min(_flashElapsedMs / FlashDurationMs, 1);

        // Two humps: |sin| over a full turn peaks twice and lands back on zero.
        var intensity = t >= 1 ? 0 : Math.Abs(Math.Sin(t * Math.PI * 2));

        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].FlashIntensity = i == _flashIndex ? intensity : 0;
        }

        if (t >= 1)
        {
            _flashIndex = -1;
        }
    }

    private void EndGesture() => StartRamp(0, WaveRamp.LeaveRate);

    /// <summary>The time the loop's first frame stands for: one of the frames it works on.</summary>
    private double FirstFrameMs()
    {
        var frame = Math.Max(_frameIntervalMs, _refreshMs);
        return double.IsFinite(frame) && frame > 0 ? Math.Min(frame, 50) : 1000.0 / 60;
    }

    private void UnhookRendering()
    {
        if (!_renderingHooked)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _renderingHooked = false;
    }

    /// <summary>
    /// Ramps the wave's amplitude only. The pointer keeps updating independently, so moving
    /// the cursor during the entry ramp neither restarts nor stalls the animation. A new target
    /// keeps the speed the amplitude already has (<see cref="WaveRamp"/>), so turning round
    /// part-way is a slowing and a turn rather than a jump.
    /// </summary>
    private void StartRamp(double target, double rate)
    {
        if (Math.Abs(_progress - target) < 0.0001 && Math.Abs(_rampVelocity) < 0.0001)
        {
            _rampRunning = false;
            _progress = target;
            _rampVelocity = 0;
            _rampTo = target;
            return;
        }

        _rampTo = target;
        _rampRate = rate;
        _rampRunning = true;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args)
        {
            return;
        }

        // The first frame after the loop is hooked is given a frame's time, not none: given none,
        // it drew nothing new, and WPF raised the next one 20 to 30 ms on (recorded 2026-11-28,
        // 120 Hz) — so the wave's first visible step was a quarter of its whole entry. Drawing
        // something on it keeps WPF on the display's frames from the start.
        var deltaMs = _lastFrame == TimeSpan.Zero
            ? FirstFrameMs()
            : (args.RenderingTime - _lastFrame).TotalMilliseconds;

        // Under a cap, a frame that comes too soon after the last one worked on is let go by,
        // and the next one advances by the whole time since — see FramePacing.
        if (_lastFrame != TimeSpan.Zero && FramePacing.Skips(deltaMs, _frameIntervalMs, _refreshMs))
        {
            return;
        }

        _lastFrame = args.RenderingTime;
        var workStarted = ArtDock.Services.WaveTrace.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        System.Threading.Interlocked.Increment(ref ArtDock.Services.Bench.FramesRun);
        ArtDock.Services.Bench.NoteFrame(deltaMs);

        // First, while the shape is still the one the last frame drew.
        _frame++;
        AnnounceDrawnBar();

        // The cursor watch may not get a turn at all while frames are being drawn: see Polled.
        RaisePolled();

        _inFrame = true;
        try
        {
            TrackCursor();

            // After TrackCursor, which would otherwise put the real pointer back.
            AdvanceSweep(deltaMs);

            // After both, so a handover either of them has just started still draws this frame
            // at the position it is taking the wave from.
            AdvanceHandover(deltaMs);

            AdvanceRamp(deltaMs);
            AdvanceFlash(deltaMs);
            AdvanceLabelFade(deltaMs);
            AdvancePills(deltaMs);
            AdvanceIcons(deltaMs);
            ApplyWave();
            NoteLiveBoxes();

            // Last, once it is known whether this frame drew anything.
            KeepPace();
        }
        finally
        {
            _inFrame = false;
        }

        if (ArtDock.Services.WaveTrace.On)
        {
            ArtDock.Services.WaveTrace.Note(
                args.RenderingTime.TotalMilliseconds, deltaMs, _progress, _rampTo, _barLeft, _barWidth,
                System.Diagnostics.Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds, _tracedRenderMs,
                new ArtDock.Services.WaveTrace.Wave(
                    WaveCentre, _handoverLag, _driver.ToString(),
                    TryGetLocalCursor(out var traced) ? traced.X - RestingBarLeft() : null,
                    _hoveredIndex, HeldFor, _steadyCentre));
            _tracedRenderMs = 0;
        }

        // Once the wave is flat, the pointer has gone and nothing is animating, there is
        // nothing left to do; the cursor watch takes over until it comes back — once the last
        // shape drawn has been announced, which takes a frame after it.
        if (!_rampRunning && _progress <= 0 && _pointer is null && _flashIndex < 0 && !_labelFading
            && !_pillsMoving && !_dragging && _focusIndex < 0 && !_slotsMoving && !_iconsGrowing
            && !BarIsResizing && !_sweeping && _announceAt is null && !_themeMorphing && !_weatherFading
            && !ArtDock.Services.Bench.KeepLoop
            && !(TryGetLocalCursor(out var near) && IsNearDock(near)))
        {
            UnhookRendering();
        }
    }

    /// <summary>Reads the cursor in this control's coordinates.</summary>
    private bool TryGetLocalCursor(out Point local)
    {
        local = default;
        if (PresentationSource.FromVisual(this) is null || !NativeMethods.GetCursorPos(out var cursor))
        {
            return false;
        }

        _screenCursor = cursor;
        local = PointFromScreen(new Point(cursor.X, cursor.Y));
        return true;
    }

    /// <summary>Reads the cursor and either updates the wave's position or ends the gesture.</summary>
    private void TrackCursor()
    {
        // Frozen, the wave stays exactly as it stands — neither following the pointer nor lying
        // down for a preview — and the pointer is not read.
        if (FreezeWave)
        {
            return;
        }

        // A drop preview holds the dock flat. Sizes changing under the pointer would move
        // the very slot boundaries the drop is aiming at — the same reason a reorder drag
        // suppresses the wave. So does any drag bringing something new onto the dock, preview
        // or not: over a group it has none, and a wave standing there was flattened in one
        // frame when the preview came, the dock jumping as the pointer moved off the group.
        // Eased down where it stands, as when the pointer leaves, rather than dropped — the
        // centre is let go only once there is nothing left of it.
        if (_ghostItems.Count > 0 || DragHovering)
        {
            if (_progress <= 0.001)
            {
                ReleaseWaveCentre();
            }

            UpdateHovered(local: null);
            if (_rampTo > 0)
            {
                EndGesture();
            }

            return;
        }

        // While an item is held for a menu or an edit dialog, the wave is parked on it and
        // the real cursor is ignored — otherwise moving the mouse to reach the dialog would
        // drag it away. The settings dialog's preview is the opposite case: it is there to
        // be looked at, so a pointer arriving on the dock takes it over.
        if (_focusIndex >= 0 && !_focusIsPreview)
        {
            return;
        }

        if (!TryGetLocalCursor(out var local))
        {
            return;
        }

        UpdateDrag(local);

        if (_dragging && _dragOff.IsLifted)
        {
            // The icon has left the dock, and the dock settles flat behind it with the gap it
            // left — nothing on it is being pointed at.
            if (_rampTo > 0)
            {
                EndGesture();
            }

            return;
        }

        if (_dragging)
        {
            // The wave stays up: a dock that flattens the moment you start moving an icon
            // reads as though the drag broke it, and the magnified neighbours are what make
            // the gap the icon is about to drop into legible. The slot the drop aims at is
            // read from the same geometry — see SlotAt — so the two agree.
            //
            // Hover is deliberately left alone. It still names the icon being dragged, whose
            // label therefore travels with it, and re-testing it against a cursor that is
            // holding an icon would only ever answer with that same icon anyway.
            SetWaveCentre(local.X - RestingBarLeft(), WaveDriver.Pointer);
            if (_rampTo < 1)
            {
                StartRamp(1, WaveRamp.EnterRate);
            }

            return;
        }

        if (IsPointingAtDock(local))
        {
            // Whoever is actually pointing at the dock outranks the demonstration.
            _sweepYielded = true;

            // Hovered first, from the icons as they are drawn: whether the pointer is still on
            // the previews' icon decides where the wave goes.
            UpdateHovered(local);
            if (SteadyIndex() >= 0)
            {
                // Frozen afresh whenever the hold starts again: kept from an earlier one, the wave
                // could stand where the icon is no longer under the pointer, and hand the wave to
                // the neighbour and back on every frame.
                if (!_steadyHeld)
                {
                    _steadyCentre = null;
                }

                _steadyHeld = true;
                SetWaveCentre(SteadyCentre(local.X - RestingBarLeft()), WaveDriver.Parked);
            }
            else
            {
                _steadyHeld = false;
                SetWaveCentre(local.X - RestingBarLeft(), WaveDriver.Pointer);
            }

            if (_rampTo < 1)
            {
                StartRamp(1, WaveRamp.EnterRate);
            }

            return;
        }

        UpdateHovered(local: null);

        // The window previews are open and the pointer has gone up to them: the wave stays on
        // their item, under them, with the demonstration standing aside as it does for the
        // pointer. Before the settings dialog's preview, which takes the wave back afterwards.
        if (PreviewsIndex is var held and >= 0)
        {
            _sweepYielded |= _sweeping;

            // Where it was frozen as they opened, if it was; the icon's middle otherwise.
            SetWaveCentre(
                _steadyFor == HeldFor && _steadyCentre is { } frozen ? frozen : _layout.RestingCentre(held),
                WaveDriver.Parked);
            if (_rampTo < 1)
            {
                StartRamp(1, WaveRamp.EnterRate);
            }

            return;
        }

        // Neither on the previews' icon nor on the way up to them: the next hold freezes afresh.
        _steadyHeld = false;

        if (_sweeping && PreviewedItem is null)
        {
            // Nobody is pointing at it, so the demonstration takes over again — picking up
            // at the point the pointer left it rather than jumping back to its own phase.
            if (_sweepYielded)
            {
                ResumeSweepFrom(WaveCentre);
                _sweepYielded = false;
            }

            if (_rampTo < 1)
            {
                StartRamp(1, WaveRamp.EnterRate);
            }

            return;
        }

        // A preview that is not sweeping goes back to holding its icon: the item the dialog has
        // selected, or the middle one.
        if (_focusIsPreview)
        {
            // The sweep stands aside for a selected item as it does for the pointer, and
            // picks up from it in the same way once the selection goes.
            _sweepYielded |= _sweeping;

            PinFocusPointer();
            return;
        }

        if (_rampTo > 0)
        {
            EndGesture();
        }
        else if (!_rampRunning && _progress <= 0)
        {
            ReleaseWaveCentre();
        }
    }

    /// <summary>Finds the icon under the cursor, using the live (magnified) geometry.</summary>
    private void UpdateHovered(Point? local)
    {
        var found = local is { } point ? IndexAt(point) : -1;

        if (found == _hoveredIndex)
        {
            return;
        }

        _hoveredIndex = found;
        InvalidateVisual();
    }

    /// <summary>The icon drawn at a point in this control's coordinates; -1 for none.</summary>
    private int IndexAt(Point point)
    {
        var iconBottom = BarBottom - Metrics.PaddingY;
        var barTop = BarBottom - Metrics.BarHeight;

        for (var i = 0; i < _items.Count; i++)
        {
            // Including the slide, so an icon still easing into a slot is picked up
            // where it is drawn rather than where it is heading.
            var left = _iconsLeft + _offsets[i] + SlotShift(i);
            if (point.X < left || point.X > left + _sizes[i])
            {
                continue;
            }

            // An icon's column runs the full height of the bar, not just the glyph's own
            // box: the padding strip below it — where the running indicator sits — is part
            // of the target, otherwise the bottom edge of the dock is a dead zone. Above
            // the bar, the reachable area is however far the icon is currently magnified.
            var top = Math.Min(barTop, iconBottom - _sizes[i]);
            return point.Y >= top && point.Y <= BarBottom ? i : -1;
        }

        return -1;
    }

    /// <summary>
    /// The item drawn at a point in this control's coordinates, or null if there is none
    /// there.
    /// </summary>
    /// <remarks>
    /// Asked of the geometry as it is drawn, wave and all, and never of
    /// <see cref="HoveredItem"/>, which can be out of date — see <see cref="ItemUnderCursor"/>.
    /// </remarks>
    public DockItem? ItemAt(Point local) =>
        IndexAt(local) is var index and >= 0 && !_items[index].IsGhost ? _items[index].Item : null;

    /// <summary>The item drawn under the cursor at this moment, or null if there is none.</summary>
    /// <remarks>
    /// <para>
    /// For a click that has to name the item it landed on — the right-click menu — at a moment
    /// when <see cref="HoveredItem"/> can still be naming another. Hover stops following the
    /// cursor while an item is held for a menu (<see cref="TrackCursor"/>), and the right-click
    /// that closes one icon's menu over another icon arrives before the hold is let go — the
    /// menu's <c>Closed</c> comes later — and before a frame has looked at the cursor again.
    /// Asking the hover gave the new menu the old icon, opened over the new one.
    /// </para>
    /// <para>
    /// Not asked whether the pointer is on the dock: the click that asks came to the dock's
    /// window, which is hit-tested by what it has drawn.
    /// </para>
    /// </remarks>
    public DockItem? ItemUnderCursor() =>
        TryGetLocalCursor(out var local) ? ItemAt(local) : null;

    /// <summary>
    /// Where an item is drawn at this moment — magnified, if the wave has it — in this element's
    /// coordinates; null when the dock does not have it.
    /// </summary>
    /// <remarks>
    /// For a menu opened from the keyboard, which is put where a right-click on the item would
    /// have put it.
    /// </remarks>
    public Rect? ItemBounds(DockItem item)
    {
        var index = _items.FindIndex(visual => ReferenceEquals(visual.Item, item));
        if (index < 0)
        {
            index = _items.FindIndex(visual => !visual.IsGhost && visual.Item.Id == item.Id);
        }

        if (index < 0 || index >= _sizes.Length)
        {
            return null;
        }

        var size = _sizes[index];
        return new Rect(
            _iconsLeft + _offsets[index] + SlotShift(index),
            BarBottom - Metrics.PaddingY - size,
            size,
            size);
    }

    /// <summary>
    /// The area that keeps the wave alive: the bar at this frame's amplitude, widened by
    /// half a gap, and extended upward by however far icons currently overflow it.
    /// </summary>
    /// <remarks>
    /// The horizontal half comes from <see cref="DockLayout.HoverSpan"/>, which takes the
    /// amplitude but not the pointer: a zone measured from the live bar moves whenever the
    /// wave moves, and near the ends that let the wave and a stationary pointer chase each
    /// other. See <see cref="DockLayout.HoverSpan"/> for what that looked like.
    /// </remarks>
    private bool IsInsideHoverZone(Point local)
    {
        // What is cut off at the display's side is not there to point at: a pointer on the
        // display next door is on that display.
        if (!IsOnScreen(local.X))
        {
            return false;
        }

        if (_items.Count == 0)
        {
            // The empty bar is a target like any other — it is what a drop or a right-click
            // has to land on to refill the dock, and what auto-hide has to count as "over
            // the dock" so an emptied one can still be revealed and kept out.
            var empty = BarRect;
            var edge = Metrics.Gap / 2;

            return local.X >= empty.Left - edge
                && local.X <= empty.Right + edge
                && local.Y >= empty.Top
                && local.Y <= ActualHeight;
        }

        // While the bar is opening or closing over a change of contents this runs a slot
        // ahead of it for a few frames, which is the safe direction: a zone that lagged the
        // bar would drop the pointer part-way through the animation.
        var (left, right) = _layout.HoverSpan(_items.Count, WaveAmplitude, RestingBarLeft());

        return local.X >= left
            && local.X <= right
            && local.Y >= HoverTop
            // Down to the window's edge rather than the bar's: the strip the shadow falls
            // into still reads as "on the dock" to anyone moving the pointer there.
            && local.Y <= ActualHeight;
    }

    /// <summary>
    /// The top of the space that counts as "on the dock", in this element's coordinates: the
    /// bar's top raised by as far as a fully magnified icon reaches above it.
    /// </summary>
    /// <remarks>
    /// Fixed for the metrics, not for the wave, so a window placed above it — the window
    /// previews — never meets an icon however the wave moves. Anything of ours reaching below it
    /// would cover the dock's own space, and the dock counts its own windows as covering it.
    /// </remarks>
    public double HoverTop =>
        BarBottom - Metrics.BarHeight - Math.Max(0, Metrics.MaxSize - Metrics.BaseSize);

    /// <summary>
    /// The line the window previews stand above, in this element's coordinates: the top of the
    /// tallest label over a fully magnified icon, so the label of the item whose previews are open
    /// shows under them (asked for on 2026-11-20). The label's own top, not the top of the room
    /// the window keeps for it, which has a floor of its own and stood the previews too high.
    /// </summary>
    public double PreviewFloor =>
        Math.Min(HoverTop, BarBottom - Metrics.PaddingY - Metrics.MaxSize - TooltipGap - _labelHeight);

    /// <summary>
    /// The top of a fully magnified icon, in this element's coordinates: what stands right above a
    /// held item whose label is not showing — an open group.
    /// </summary>
    public double HeldIconTop => BarBottom - Metrics.PaddingY - Metrics.MaxSize;

    /// <summary>The foot of every icon, magnified or not, in this element's coordinates.</summary>
    public double IconFoot => BarBottom - Metrics.PaddingY;

    /// <summary>The ids of the items not drawn, their slots kept empty.</summary>
    /// <remarks>
    /// More than one at a time: an open group closing into its icon while the group beside it
    /// opens out of its own, both lifted off the dock for a moment (asked for on 2026-11-30).
    /// </remarks>
    private readonly HashSet<string> _hiddenItemIds = [];

    /// <summary>
    /// Leaves an item's slot empty, or fills it again: an open group, which is its icon lifted off
    /// the dock until it closes back into it.
    /// </summary>
    public void HideItem(string id, bool hidden = true)
    {
        if (!(hidden ? _hiddenItemIds.Add(id) : _hiddenItemIds.Remove(id)))
        {
            return;
        }

        ArtDock.Services.WaveTrace.Event($"{(hidden ? "lift" : "land")} {id}");

        ApplyHiddenItem();

        // The label is the bar's to draw, not the icon's (DrawTooltipFor): drawn again, so the
        // pointer still on the group's place as it closes has the group's name back under it —
        // left as it was, the name stayed off until the pointer went on to another icon.
        InvalidateVisual();
    }

    /// <summary>How much of each item's shadow the dock draws, 0 to 1, where that is less than all of it.</summary>
    private readonly Dictionary<string, double> _shadowAmounts = [];

    /// <summary>
    /// Has the dock draw only that much of an item's shadow, 0 to 1 — all of it at 1. An open
    /// group's icon's: its shadow passes to the group's card as the icon lifts off the dock, and
    /// back as the card lands (<see cref="DockItemVisual.ShadowAmount"/>).
    /// </summary>
    public void ShadowOf(string id, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        if (amount >= 1 ? !_shadowAmounts.Remove(id) : _shadowAmounts.TryGetValue(id, out var was) && was == amount)
        {
            return;
        }

        if (amount < 1)
        {
            _shadowAmounts[id] = amount;
        }

        ApplyHiddenItem();
    }

    private void ApplyHiddenItem()
    {
        foreach (var visual in _items)
        {
            if (visual.IsGhost)
            {
                continue;
            }

            visual.IsLifted = _hiddenItemIds.Contains(visual.Item.Id);
            visual.ShadowAmount = _shadowAmounts.TryGetValue(visual.Item.Id, out var amount) ? amount : 1;
        }
    }

    /// <summary>The tallest label's bubble, padding included, as <see cref="RefreshTooltipReserve"/> last measured it.</summary>
    private double _labelHeight;

    /// <summary>
    /// Where an item's middle is drawn while the wave is parked on it, in this element's
    /// coordinates; null when the dock does not have it.
    /// </summary>
    public double? HeldCentreX(DockItem item)
    {
        var index = IndexOfItem(item);
        return index < 0 ? null : RestingBarLeft() + _layout.HeldCentre(_items.Count, index);
    }

    /// <summary>
    /// How far to either side of where it rests the wave can carry an item, at the most: half of
    /// what the wave adds to the row (<see cref="DockLayout.WaveReach"/>).
    /// </summary>
    public double WaveReach => MagnificationEnabled ? _layout.WaveReach : 0;

    /// <summary>
    /// Where an item's middle is at rest — the wave flat — in this element's coordinates; null
    /// when the dock does not have it.
    /// </summary>
    public double? RestingCentreX(DockItem item)
    {
        var index = IndexOfItem(item);
        return index < 0 ? null : RestingBarLeft() + _layout.RestingCentre(index);
    }

    private int IndexOfItem(DockItem item)
    {
        var index = _items.FindIndex(visual => ReferenceEquals(visual.Item, item));
        return index >= 0 ? index : _items.FindIndex(visual => !visual.IsGhost && visual.Item.Id == item.Id);
    }

    private void AdvanceRamp(double deltaMs)
    {
        if (!_rampRunning)
        {
            return;
        }

        if (WaveRamp.Step(ref _progress, ref _rampVelocity, _rampTo, _rampRate, deltaMs))
        {
            _rampRunning = false;
            if (_rampTo <= 0)
            {
                ReleaseWaveCentre();
            }
        }
    }

    /// <summary>Recomputes this frame's sizes and positions from the current pointer state.</summary>
    /// <summary>True when this frame's geometry matches what is already on screen.</summary>
    private bool SizesUnchanged()
    {
        if (_paintedSizes.Length != _sizes.Length)
        {
            return false;
        }

        for (var i = 0; i < _sizes.Length; i++)
        {
            if (Math.Abs(_paintedSizes[i] - _sizes[i]) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    private void RecomputeGeometry()
    {
        var amplitude = WaveAmplitude;

        // Computed for slots rather than for items, so the wave describes the row as it is
        // drawn. The two orders are the same except during a reorder drag, and it is the
        // drawn one that has to magnify — the pointer is over a position, not over an entry
        // in a list.
        _slotSizes = _layout.Sizes(_items.Count, WaveCentre, amplitude);

        _slotOffsets = _layout.Offsets(_slotSizes);

        // The bar wraps whatever the icons occupy right now, so it follows them as the
        // wave moves instead of snapping to one width on entry and sitting there. Kept as its
        // two parts, the row and what the wave adds to it, because they are placed
        // differently — see below.
        var resting = _layout.RestingWidth(_items.Count);
        var lift = _layout.BarWidth(_slotSizes) - resting;

        // A slot that has just appeared is not paid for all at once. The wave's own
        // contribution stays instant — the bar has to keep wrapping the icons exactly as it
        // passes — but the slot itself is worth a pitch, and that is taken off in proportion
        // to how far the bar still has to grow. Everything else follows from it: the bar is
        // placed by what it is drawn as, and the icons are laid out from its left edge, so
        // the icons already in the dock drift apart with it instead of jumping half a pitch
        // the instant a preview appears.
        if (BarIsResizing)
        {
            resting -= (BarSlotTarget - _barSlots) * Metrics.Pitch;
        }

        // The row is anchored where the dock has been put along its edge, and grows away from
        // the end it is nearest; the wave grows about the row's middle wherever that is. On a
        // centred dock the two come to the same thing, which is the bar as it always was.
        //
        // Where the row comes to rest, its ends are moved onto whole device pixels, and they
        // keep that much of a nudge all the while the bar eases and the wave passes: so the
        // resting bar's ends are sharp, and nothing steps on the way there. The icons take the
        // mean of the two, which keeps the room at each end of the bar within half a pixel of
        // the other.
        RefreshPixelScale(relayout: false);
        var settled = _layout.RestingWidth(_items.Count);
        var (nudgeLeft, nudgeRight) = PixelNudge(RowLeft(settled), settled);
        var left = RowLeft(resting) - (lift / 2);
        _barWidth = resting + lift + (nudgeRight - nudgeLeft);
        _barLeft = left + nudgeLeft;
        _iconsLeft = left + ((nudgeLeft + nudgeRight) / 2);

        if (_sizes.Length != _items.Count)
        {
            _sizes = new double[_items.Count];
            _offsets = new double[_items.Count];
        }

        for (var i = 0; i < _items.Count; i++)
        {
            var slot = Math.Clamp(DisplaySlot(i), 0, _items.Count - 1);
            _sizes[i] = _slotSizes[slot];
            _offsets[i] = _slotOffsets[slot];
        }

        // Noted from here rather than from ApplyWave, which only runs while something is
        // animating. Removing an item from the settings dialog with the pointer away from the
        // dock changes the bar without a frame of the wave being run, and the acrylic sheet
        // behind it was left at the old size until something else woke the dock up.
        NoteBarShape();
    }

    /// <summary>
    /// Gives every icon the slot a drop right now would put it in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The display order changes at once; the slide toward it is the ordinary slot
    /// animation, which now measures itself against the new slot and so starts one slot out
    /// and eases in. Icons therefore make room by moving rather than by teleporting.
    /// </para>
    /// <para>
    /// The wave keeps running through all of this. It is computed from the pointer alone,
    /// never from the drag's own target, so the slot boundaries this aims at cannot be
    /// moved by the answer it produces.
    /// </para>
    /// </remarks>
    private void AssignDragSlots()
    {
        var count = _items.Count;
        if (_dragIndex < 0 || _dragIndex >= count)
        {
            return;
        }

        // Display order: the dragged item lifted out and put back at its target slot.
        var order = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            if (i != _dragIndex)
            {
                order.Add(i);
            }
        }

        order.Insert(Math.Clamp(_dragTarget, 0, order.Count), _dragIndex);

        if (_displaySlots.Length != count)
        {
            _displaySlots = new int[count];
        }

        for (var slot = 0; slot < order.Count; slot++)
        {
            var item = order[slot];
            _displaySlots[item] = slot;

            // The dragged one is placed against the cursor instead, once the wave for this
            // frame is known — see PinDraggedToCursor.
            if (item != _dragIndex)
            {
                _items[item].MoveToSlot(slot);
            }
        }
    }

    /// <summary>Puts the dragged icon under the cursor, whatever the wave is doing around it.</summary>
    /// <remarks>
    /// Solved against the position <see cref="ApplyWaveTransforms"/> is about to derive, so
    /// the icon sits centred on the pointer rather than merely near it. Doing that needs the
    /// frame's sizes, which is why this runs after the geometry rather than with the rest of
    /// the slot assignment.
    /// </remarks>
    private void PinDraggedToCursor(Point local)
    {
        var index = _dragIndex;
        if (index < 0 || index >= _items.Count || index >= _sizes.Length)
        {
            return;
        }

        var slot = DisplaySlot(index);

        // Off the dock it is carried by a window of its own, and the hidden one in the row
        // goes home to the gap it left, ready to be shown there if it comes back.
        if (_dragOff.IsLifted)
        {
            _items[index].MoveToSlot(slot);
            return;
        }

        var pitch = Metrics.Pitch;
        if (pitch <= 0)
        {
            _items[index].SnapToSlot(slot);
            return;
        }

        var size = _sizes[index];

        // Where the slot alone would put the icon's left edge, and where the pointer wants it.
        var resting = _iconsLeft + _offsets[index];
        var wanted = _layout.ClampIconToBar(local.X - (size / 2), size, _barLeft, _barWidth);

        // Snapped rather than eased: it tracks the cursor exactly instead of lagging it —
        // within the bar, which ClampIconToBar is what keeps it inside.
        _items[index].SnapToSlot(slot + ((wanted - resting) / pitch));
    }

    private void ApplyWave()
    {
        if (_items.Count == 0)
        {
            // No wave to compute, but the empty bar still has a shape, and the acrylic sheet
            // behind it follows whatever is announced from here. NoteBarShape notes
            // nothing for an unchanged rectangle, so this costs nothing on the frames where it
            // has settled.
            NoteBarShape();
            return;
        }

        var dragCursor = default(Point);
        var dragging = _dragging && TryGetLocalCursor(out dragCursor);
        if (dragging)
        {
            AssignDragSlots();
        }

        RecomputeGeometry();

        if (dragging)
        {
            PinDraggedToCursor(dragCursor);
        }

        // A held wave produces the same geometry every frame; there is nothing to repaint.
        // The flash, the slot slide and an arriving icon's growth all move without the sizes
        // changing, so any of them forces a frame — as does a live drag, whose icon tracks
        // the cursor by snapping to it rather than by easing, and so never registers as a
        // slide in progress.
        if (!_dragging && _flashIndex < 0 && !_slotsMoving && !_iconsGrowing && !BarIsResizing
            && SizesUnchanged())
        {
            return;
        }

        _paintedSizes = (double[])_sizes.Clone();
        ApplyWaveTransforms();
        InvalidateVisual();
        _framePainted = true;
        System.Threading.Interlocked.Increment(ref ArtDock.Services.Bench.FramesPainted);
    }

    /// <summary>
    /// The bar as this control has drawn it: its shape as of the last frame rendered, in this
    /// element's coordinates. <see cref="Rect.Empty"/> until it has been drawn once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not <see cref="BarRect"/>, which is the shape being computed for the frame to come, and
    /// is on the screen only once WPF has rendered that frame and handed it over. What follows
    /// the bar from another window — the acrylic sheet, which draws the bar while the blur is on
    /// — has to follow this instead, or it runs ahead of the icons.
    /// </para>
    /// <para>
    /// Measured frame by frame: the sheet's changes reach the screen about a frame after they
    /// are made, straight from this thread through the compositor; this window's reach it two
    /// or three frames after the frame that computed them, through WPF's render thread and
    /// <c>UpdateLayeredWindow</c>. A sheet told of a shape as soon as it was computed drew the
    /// bar a frame or two ahead of its own icons — the end icon's margin inside the bar swung
    /// from 10 to 25 pixels while a slot opened, where it holds at 17 or 18 when one window
    /// draws both. Told of it at the start of the frame after the one that drew it, the sheet's
    /// shorter road makes up the difference.
    /// </para>
    /// </remarks>
    public Rect RenderedBarRect { get; private set; } = Rect.Empty;

    /// <summary>
    /// The corner radius that went with <see cref="RenderedBarRect"/>.
    /// </summary>
    /// <remarks>
    /// Part of the shape, and not implied by the rectangle: turning the roundness slider
    /// changes what the bar looks like without moving a single edge of it. Left out, the
    /// sheet behind the bar kept whatever corners it had until something else happened to
    /// resize the dock.
    /// </remarks>
    public double RenderedBarRadius { get; private set; } = -1;

    /// <summary>The corners' shape that went with <see cref="RenderedBarRect"/>, for the same reason.</summary>
    public BarCorners RenderedBarCorners { get; private set; }

    /// <summary>Frames of the render loop so far, counted as each begins.</summary>
    private long _frame;

    /// <summary>True while a frame of the render loop is being computed.</summary>
    private bool _inFrame;

    /// <summary>
    /// The frame at whose start the bar's latest change will have been drawn, and can be
    /// announced; null while nothing is waiting to be.
    /// </summary>
    private long? _announceAt;

    /// <summary>
    /// The shape last noted, so a frame that computes the same shape again notes nothing — the
    /// geometry is recomputed on every frame of the wave, most of them changing nothing, and a
    /// note keeps the render loop running.
    /// </summary>
    private (Rect Rect, double Radius, BarCorners Corners) _noted = (Rect.Empty, -1, default);

    /// <summary>
    /// Notes that the bar has changed shape, to be announced once it has been drawn — see
    /// <see cref="RenderedBarRect"/>.
    /// </summary>
    private void NoteBarShape()
    {
        var rect = BarRect;
        var radius = Metrics.BarRadius;
        var corners = Metrics.Corners;
        if (corners == _noted.Corners && SameShape(rect, radius, _noted.Rect, _noted.Radius))
        {
            return;
        }

        _noted = (rect, radius, corners);

        // Nothing follows the bar, so there is nothing to keep in step: the shape is taken as
        // drawn at once, and no frame is run to announce it.
        if (BarRectChanged is null)
        {
            (RenderedBarRect, RenderedBarRadius, RenderedBarCorners) = (rect, radius, corners);
            return;
        }

        // A change made while a frame is being computed is drawn with that frame; one made
        // between frames — a settings change, a rebuild, a layout — with the next. Either way it
        // is announced as the frame after that begins. (Announcing the second kind a frame
        // sooner was tried, measured, and left a size slider's steps less well matched.)
        var drawnIn = _inFrame ? _frame : _frame + 1;
        _announceAt = Math.Max(_announceAt ?? 0, drawnIn + 1);
        EnsureRendering();
    }

    /// <summary>
    /// At the start of a frame, before it changes anything: tells whatever follows the bar the
    /// shape the frames before this one drew — by any amount worth drawing.
    /// </summary>
    /// <remarks>
    /// Any amount: it used to take half a DIP to count, which was fine for a sheet hidden under
    /// a bar drawn here. With the blur on the sheet draws the bar itself, and a bar that moved
    /// in half-DIP steps would visibly step where the wave drifts it by less than a pixel a
    /// frame — and come to rest up to half a DIP from where the icons say it is, the last small
    /// move never being announced.
    /// </remarks>
    private void AnnounceDrawnBar()
    {
        if (_announceAt is not { } at || _frame < at)
        {
            return;
        }

        _announceAt = null;

        // The running apps' live windows, drawn as the icons were, on the same schedule as the bar.
        if (!SameBoxes(_notedLive, RenderedLiveBoxes))
        {
            RenderedLiveBoxes = _notedLive;
            LiveBoxesChanged?.Invoke(this, EventArgs.Empty);
        }

        var handedOver = RenderedDrawsBar != DrawsBar;
        RenderedDrawsBar = DrawsBar;

        var rect = BarRect;
        var radius = Metrics.BarRadius;
        var corners = Metrics.Corners;
        if (!handedOver && corners == RenderedBarCorners && SameShape(rect, radius, RenderedBarRect, RenderedBarRadius))
        {
            return;
        }

        (RenderedBarRect, RenderedBarRadius, RenderedBarCorners) = (rect, radius, corners);
        BarRectChanged?.Invoke(this, rect);
    }

    /// <summary>
    /// Raised, as <see cref="BarRectChanged"/> is, once the frames that drew them are on the screen,
    /// when the boxes the running apps' live windows go in have changed (<see cref="RenderedLiveBoxes"/>).
    /// </summary>
    public event EventHandler? LiveBoxesChanged;

    /// <summary>
    /// Where each item showing its window live (<see cref="DockItem.LiveWindowSize"/>) has it, by the
    /// item's id, in this element's units, as drawn — announced as <see cref="RenderedBarRect"/> is,
    /// so the windows Windows draws on the sheet keep to the icons the dock draws over them.
    /// </summary>
    public IReadOnlyDictionary<string, (Rect Box, double Opacity)> RenderedLiveBoxes { get; private set; } = NoBoxes;

    private static readonly Dictionary<string, (Rect Box, double Opacity)> NoBoxes = new(StringComparer.Ordinal);

    /// <summary>The live boxes last noted, waiting to be announced once drawn.</summary>
    private IReadOnlyDictionary<string, (Rect Box, double Opacity)> _notedLive = NoBoxes;

    /// <summary>
    /// Notes where the live windows go as the icons stand now, to be announced once drawn — see
    /// <see cref="NoteBarShape"/>, which this keeps step with.
    /// </summary>
    private void NoteLiveBoxes()
    {
        Dictionary<string, (Rect Box, double Opacity)>? boxes = null;
        foreach (var visual in _items)
        {
            if (visual.LiveBox() is { } box)
            {
                (boxes ??= new Dictionary<string, (Rect Box, double Opacity)>(StringComparer.Ordinal))[visual.Item.Id] = box;
            }
        }

        var noted = (IReadOnlyDictionary<string, (Rect Box, double Opacity)>?)boxes ?? NoBoxes;
        if (SameBoxes(noted, _notedLive))
        {
            return;
        }

        _notedLive = noted;
        if (LiveBoxesChanged is null)
        {
            RenderedLiveBoxes = noted;
            return;
        }

        var drawnIn = _inFrame ? _frame : _frame + 1;
        _announceAt = Math.Max(_announceAt ?? 0, drawnIn + 1);
        EnsureRendering();
    }

    /// <summary>The same boxes for the same items, to a hundredth of a DIP, at the same opacity to a step of 255.</summary>
    private static bool SameBoxes(
        IReadOnlyDictionary<string, (Rect Box, double Opacity)> a, IReadOnlyDictionary<string, (Rect Box, double Opacity)> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        foreach (var (id, box) in a)
        {
            if (!b.TryGetValue(id, out var other) || !SameShape(box.Box, 0, other.Box, 0)
                || Math.Abs(box.Opacity - other.Opacity) * 255 >= 0.5)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The same shape, to a hundredth of a DIP — which is to say, drawn the same.</summary>
    private static bool SameShape(Rect a, double aRadius, Rect b, double bRadius) =>
        !a.IsEmpty && !b.IsEmpty
        && Math.Abs(aRadius - bRadius) < 0.01
        && Math.Abs(a.X - b.X) < 0.01
        && Math.Abs(a.Y - b.Y) < 0.01
        && Math.Abs(a.Width - b.Width) < 0.01
        && Math.Abs(a.Height - b.Height) < 0.01;


    // ---- rendering -----------------------------------------------------------

    /// <summary>The time <see cref="OnRender"/> took since the last frame traced: see <see cref="ArtDock.Services.WaveTrace"/>.</summary>
    private double _tracedRenderMs;

    protected override void OnRender(DrawingContext drawingContext)
    {
        var started = ArtDock.Services.WaveTrace.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        try
        {
            Render(drawingContext);
        }
        finally
        {
            if (ArtDock.Services.WaveTrace.On)
            {
                _tracedRenderMs += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
        }
    }

    private void Render(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (_items.Count == 0)
        {
            // The bar and nothing else: there are no icons to indicate, and no label or drop
            // notice to put over them. Painting it is what keeps an emptied dock visible,
            // right-clickable and droppable — see EmptyBarWidth.
            DrawBar(drawingContext);
            return;
        }

        DrawBar(drawingContext);
        DrawRunningIndicators(drawingContext);

        // A refusal outranks a label: the pointer is over an icon whose name the user is
        // not asking for, and two bubbles at once would sit on top of each other.
        if (!DrawDropNotice(drawingContext))
        {
            DrawTooltip(drawingContext);
        }
        else
        {
            HideLabelNow();
        }
    }

    /// <summary>
    /// The width of the bar when nothing is pinned: one empty slot.
    /// </summary>
    /// <remarks>
    /// An emptied dock used to draw nothing at all, and that did not merely look like an
    /// absent dock — it was one. This window is <c>AllowsTransparency</c>, so Windows
    /// hit-tests it by the per-pixel alpha of what has been painted. With no bar there were
    /// no opaque pixels anywhere, every click went straight through to whatever was behind,
    /// and the dock's own right-click menu — which <see cref="DockWindow.ShowMenuFor"/>
    /// describes as the only way to add anything back to an emptied dock — could not be
    /// reached at all. Nor could a drop land. The tray icon was the only way out.
    /// One slot is what <see cref="SizedCount"/> already keeps the window wide enough for,
    /// so an empty bar costs no extra room.
    /// </remarks>
    private double EmptyBarWidth => _layout.SteadyBarWidth(1, 0);

    /// <summary>The bar as it is currently drawn, in this element's coordinates.</summary>
    /// <remarks>
    /// Derived rather than read back from the eased geometry while the dock is empty:
    /// <see cref="RecomputeGeometry"/> does not run without icons, so nothing would have left
    /// <c>_barWidth</c> correct and the last non-empty width would linger.
    /// </remarks>
    public Rect BarRect
    {
        get
        {
            var top = BarTop;
            var height = BarBottom - top;
            if (_items.Count > 0)
            {
                return new Rect(_barLeft, top, _barWidth, height);
            }

            var width = EmptyBarWidth;
            var left = RowLeft(width);
            var (nudgeLeft, nudgeRight) = PixelNudge(left, width);
            return new Rect(left + nudgeLeft, top, width + (nudgeRight - nudgeLeft), height);
        }
    }

    /// <summary>
    /// The bar as it is at rest — no wave, and no slot still easing open — in this element's
    /// coordinates.
    /// </summary>
    /// <remarks>
    /// What the edge that brings the dock up, and a lift's look at what covers it, are measured
    /// from: where the dock will come up, which a bar breathing with the wave is not.
    /// </remarks>
    public Rect RestingBarRect
    {
        get
        {
            var width = _items.Count > 0 ? _layout.RestingWidth(_items.Count) : EmptyBarWidth;
            var top = BarTop;
            return new Rect(RowLeft(width), top, width, BarBottom - top);
        }
    }

    /// <summary>
    /// The widest the bar ever gets, in this element's coordinates.
    /// </summary>
    /// <remarks>
    /// The envelope the window is sized around, with room beside it for the shadow: the
    /// acrylic sheet is the same size as the window and draws the bar and its shadow while the
    /// blur is on, so anything of either outside the window would be cut off. It used to be the
    /// sheet's own size, when the sheet only blurred and the bar was drawn here.
    /// </remarks>
    public Rect MaxBarRect
    {
        get
        {
            // The same envelope the window is sized for, and never narrower than the bar is
            // drawn at this instant, which matters while the bar is closing over an icon that
            // has gone: the drawn width outlives the count by a few frames.
            var slots = Math.Max(SizedCount, (int)Math.Ceiling(_barSlots));
            var resting = _layout.RestingWidth(slots);
            var width = _layout.SteadyBarWidth(slots, 1);

            // The widest row, grown about its middle the way the wave grows the live bar —
            // which puts every bar this dock can draw inside it, wherever the row is anchored.
            var top = BarTop;
            return new Rect(
                RowLeft(resting) - ((width - resting) / 2),
                top,
                width,
                BarBottom - top);
        }
    }

    private void DrawBar(DrawingContext drawingContext)
    {
        var radius = Metrics.BarRadius;
        var bar = BarRect;

        if (!DrawsBar)
        {
            DrawStandIn(drawingContext, bar, radius);
            return;
        }

        if (CastsShadow)
        {
            DrawShadow(drawingContext, bar, radius, ShadowStrength);
        }

        // The fill to the bar's edge, and the rim over it, inset by half the pen so it lands
        // inside the bar's bounds. Not the one inset shape filled and stroked, as it was: that
        // stopped the fill at the rim's middle, so the rim's outer half lay on the desktop — on a
        // white one, a light line round a dark bar.
        drawingContext.DrawGeometry(FillFor(bar.Size), pen: null, BarOutline.Geometry(bar, radius, Metrics.Corners));

        var pen = RimPen();
        var inset = pen.Thickness / 2;
        var bounds = new Rect(
            bar.X + inset, bar.Y + inset,
            Math.Max(0, bar.Width - pen.Thickness), Math.Max(0, bar.Height - pen.Thickness));
        drawingContext.DrawGeometry(brush: null, pen, BarOutline.Geometry(bounds, radius, Metrics.Corners));
    }

    /// <summary>The rim's pen at the scale the dock is drawn at, made when either has changed.</summary>
    private Pen? _rimPen;

    /// <summary>
    /// The rim's pen: a whole number of device pixels wide (<see cref="BarOutline.RimWidth"/>),
    /// and a DIP wide where there are no pixels to count.
    /// </summary>
    private Pen RimPen()
    {
        if (_rimPen is { } made)
        {
            return made;
        }

        var width = _pixelScale > 0 ? BarOutline.RimWidth(_pixelScale) / _pixelScale : 1;
        var pen = new Pen(Frozen(BarRim), width);
        pen.Freeze();
        return _rimPen = pen;
    }

    /// <summary>
    /// Paints, invisibly, what the bar and its shadow cover, while the sheet behind the dock
    /// draws them — so they go on taking clicks and drops exactly where they did when they
    /// were drawn here. See <see cref="DrawsBar"/>.
    /// </summary>
    /// <remarks>
    /// The shadow's footprint included, because it always was the dock's: every ring of it is
    /// painted, faint as it is, so a right-click in the strip below the bar opened the dock's
    /// menu, and a drop there landed. One figure per pass, filled as a union, so nowhere is
    /// painted twice and nowhere reaches more than the one step of alpha.
    /// </remarks>
    private void DrawStandIn(DrawingContext drawingContext, Rect bar, double radius)
    {
        var area = new GeometryGroup { FillRule = FillRule.Nonzero };
        area.Children.Add(BarOutline.Geometry(bar, radius, Metrics.Corners));

        if (CastsShadow)
        {
            var (caster, castRadius) = BarOutline.RoundedInside(bar, radius, Metrics.Corners);
            for (var pass = 0; pass < BarShadow.Passes.Count; pass++)
            {
                var ring = BarShadow.Outermost(caster, castRadius, pass);
                area.Children.Add(new RectangleGeometry(ring.Bounds, ring.Radius, ring.Radius));
            }
        }

        area.Freeze();
        drawingContext.PushClip(new RectangleGeometry(Rect.Inflate(bar, StandInReach, StandInReach)));
        drawingContext.DrawGeometry(StandInBrush, pen: null, area);
        drawingContext.Pop();
    }

    /// <summary>
    /// Approximates a soft drop shadow with a stack of concentric rounded rectangles whose
    /// alpha accumulates towards the bar — see <see cref="BarShadow"/> for its shape.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A real <c>DropShadowEffect</c> would have to hang off a live element and blur it again
    /// every frame the bar changes width, which is every frame of a wave. A stack of cheap
    /// rounded rectangles costs nothing to redraw.
    /// </para>
    /// <para>
    /// The bar itself is clipped out, because a shadow is not visible through the object
    /// casting it; without that, the accumulated black sits behind a translucent bar and dirties
    /// its colour. The sheet, when it draws the shadow, gets the same effect for nothing: the
    /// blur it lays over the bar is opaque.
    /// </para>
    /// <para>
    /// The strength is an opacity over the rings together rather than a fainter brush on each:
    /// the rings are a few steps of alpha apiece, and a fraction of a step on every one of them
    /// is lost to rounding in the window's eight bits, where the whole stack faded at once is
    /// rounded only the one time.
    /// </para>
    /// </remarks>
    private void DrawShadow(DrawingContext drawingContext, Rect bar, double radius, double strength)
    {
        // Even-odd over two figures punches the bar out of the region: the standard donut,
        // and far cheaper per frame than a boolean geometry combine.
        var region = new GeometryGroup { FillRule = FillRule.EvenOdd };
        region.Children.Add(new RectangleGeometry(Rect.Inflate(bar, BarShadow.Reach, BarShadow.Reach)));
        region.Children.Add(BarOutline.Geometry(bar, radius, Metrics.Corners));
        region.Freeze();

        drawingContext.PushClip(region);
        drawingContext.PushOpacity(BarShadow.Opacity(strength));

        Span<BarShadow.Ring> rings = stackalloc BarShadow.Ring[BarShadow.RingCount];
        var (caster, castRadius) = BarOutline.RoundedInside(bar, radius, Metrics.Corners);
        caster = BarShadow.CastFrom(caster, _pixelScale > 0 ? 1 / _pixelScale : 1);
        BarShadow.Rings(caster, castRadius, scale: 1, rings);

        for (var i = 0; i < rings.Length; i++)
        {
            var ring = rings[i];
            drawingContext.DrawRoundedRectangle(
                ShadowBrushes[i], pen: null, ring.Bounds, ring.Radius, ring.Radius);
        }

        drawingContext.Pop();
        drawingContext.Pop();
    }

    /// <summary>
    /// Draws the dot under each running app. Deliberately painted here rather than inside the
    /// icon: the dots are a fixed size and must not grow with the wave.
    /// </summary>
    private void DrawRunningIndicators(DrawingContext drawingContext)
    {
        var y = BarBottom - (Metrics.PaddingY / 2) - DotLift;

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i].Item;
            // Not under an icon pulled off the dock: the dot is the icon's, and goes with it. Nor
            // under a running app shown by its window live, which says it is open as a Mac's
            // window tiles do, with no dot (asked for on 2026-12-01).
            if ((!item.IsRunning && !item.IsClosing) || item.LiveWindowSize is not null
                || (_dragging && _dragOff.IsLifted && i == _dragIndex))
            {
                continue;
            }

            var centreX = _iconsLeft + _offsets[i] + (_sizes[i] / 2) + SlotShift(i);
            DrawDot(drawingContext, new Point(centreX, y), item, _items[i].Pill);
        }
    }

    /// <summary>
    /// How long the dot is drawn out to under the app in front, fill only, in DIPs: the dot's
    /// height, and about the length of the pill Windows' taskbar draws under the app in front.
    /// </summary>
    private const double PillLength = 16;

    /// <summary>
    /// How far a dot reaches from its centre, rim and all, in DIPs: what anything drawing one
    /// elsewhere — the overflow item's menu — must leave room for.
    /// </summary>
    public const double DotReach = DotRadius + DotRim;

    /// <summary>
    /// Draws an item's dot at <paramref name="centre"/>: running, running as administrator, or
    /// closing — or nothing, for an item that is none of them. The one place a dot's look is
    /// decided, for the bar's and for the overflow item's menu (<c>Views.RunningDot</c>).
    /// </summary>
    /// <param name="pill">
    /// How far a running dot is drawn out into the pill under the app in front, 0 to 1, eased
    /// here: it grows out to both sides of the centre, keeping its height and its rounded ends.
    /// </param>
    public static void DrawDot(DrawingContext drawingContext, Point centre, DockItem item, double pill = 0)
    {
        if (!item.IsRunning)
        {
            if (item.IsClosing)
            {
                DrawClosingDot(drawingContext, centre);
            }

            return;
        }

        // The rim's pen is centred on its circle, so the circle sits half a rim outside the
        // fill: the fill shows at its full radius, and the rim lies wholly outside it.
        var elevated = item.IsElevated;
        var fill = elevated ? ElevatedDotBrush : DotBrush;
        var rim = elevated ? ElevatedDotRimPen : DotRimPen;
        var radius = DotRadius + (DotRim / 2);
        if (pill <= 0)
        {
            drawingContext.DrawEllipse(fill, rim, centre, radius, radius);
            return;
        }

        var t = Math.Min(pill, 1);
        var eased = t * t * (3 - (2 * t));
        var halfLength = radius + ((PillLength - (2 * DotRadius)) / 2 * eased);
        drawingContext.DrawRoundedRectangle(
            fill,
            rim,
            new Rect(centre.X - halfLength, centre.Y - radius, halfLength * 2, radius * 2),
            radius,
            radius);
    }

    /// <summary>
    /// The dot of an app that is closing — its windows gone, its process not yet: the running
    /// dot's size and rim, hollowed. A white ring between a dark rim outside and a fine one
    /// inside, so the hole reads on a pale bar as the dot does.
    /// </summary>
    private static void DrawClosingDot(DrawingContext drawingContext, Point centre)
    {
        drawingContext.DrawEllipse(null, DotRimPen, centre, DotRadius + (DotRim / 2), DotRadius + (DotRim / 2));
        drawingContext.DrawEllipse(null, ClosingRingPen, centre, DotRadius - 0.5, DotRadius - 0.5);
        drawingContext.DrawEllipse(null, ClosingInnerRimPen, centre, DotRadius - 1.25, DotRadius - 1.25);
    }

    /// <summary>
    /// Draws the reason a hovering drag is being refused, centred over the bar.
    /// </summary>
    /// <remarks>
    /// Placed at the top of the tooltip reserve rather than above an icon, because the icons
    /// under a hovering drag are magnified and there is no one of them the message belongs
    /// to. A message too long for the window is ellipsised; the dock is as wide as its
    /// contents make it, and a narrow one still has to say something.
    /// </remarks>
    /// <returns>True when there was a notice to draw.</returns>
    private bool DrawDropNotice(DrawingContext drawingContext)
    {
        if (_dropNotice is null)
        {
            return false;
        }

        var text = NoticeLayout(_dropNotice);

        var width = text.Width + (TooltipPadX * 2);
        var height = text.Height + (TooltipPadY * 2);

        // Over the bar, not the middle of the window: the two part company once the dock has
        // been moved along its edge, and further still while the settings dialog is holding
        // the window wide.
        var bar = BarRect;
        var left = BubbleLeft(bar.X + (bar.Width / 2), width);

        drawingContext.DrawRoundedRectangle(
            TooltipFill, pen: null, new Rect(left, 2, width, height), 7, 7);
        drawingContext.DrawText(text, new Point(left + TooltipPadX, 2 + TooltipPadY));
        return true;
    }

    /// <summary>Lays the notice out, once per message, per scale and per lettering.</summary>
    private FormattedText NoticeLayout(string notice)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_dropNoticeLayout is { } cached && Math.Abs(_dropNoticeDpi - pixelsPerDip) < 0.0001)
        {
            return cached;
        }

        var layout = new FormattedText(
            notice,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            LabelTypeface(),
            LabelEmSize,
            TooltipText,
            pixelsPerDip)
        {
            // One line, cut short with an ellipsis rather than allowed to spill out of a
            // narrow dock's window — which clips its own content.
            MaxTextWidth = Math.Max(1, ActualWidth - (TooltipPadX * 2) - 8),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

        _dropNoticeLayout = layout;
        _dropNoticeDpi = pixelsPerDip;
        return layout;
    }

    /// <summary>How long a label takes to come up over an icon, and to go from it.</summary>
    private const double LabelFadeInMs = 120;

    private const double LabelFadeOutMs = 160;

    /// <summary>
    /// The icon whose label is drawn, or is fading off it, and the name it shows in place of the
    /// item's own (<see cref="_labelPreview"/>), if any. Held by the icon rather than its place
    /// in the row, so a label fading as the row is rebuilt goes with its icon or not at all.
    /// </summary>
    private DockItemVisual? _labelVisual;

    private string? _labelText;

    /// <summary>How far up the label is, 0 to 1, and where it is heading.</summary>
    private double _labelOpacity;

    private double _labelTarget;

    /// <summary>Whether the label is on its way up or down (<see cref="AdvanceLabelFade"/>).</summary>
    private bool _labelFading;

    /// <summary>
    /// The item to be labelled now, with the name to show in place of its own; -1 for none.
    /// </summary>
    private (int Index, string? Text) WantedLabel()
    {
        // A running app dragged in among the pins says what letting go will do.
        if (_keepCue is { } keeping && _items.IndexOf(keeping) is var kept and >= 0 && KeepLabel is { Length: > 0 } keep)
        {
            return (kept, keep);
        }

        // A held item outranks the pointer: its label stays up whether or not anything is
        // hovered, so it can be judged while a menu or dialog has focus. The settings
        // preview holds none: it lets a hovered label through like any other, and labels its
        // own item only as a hovered one would be.
        if (_focusIndex >= 0 && !_focusIsPreview)
        {
            return _focusShowsLabel && _focusIndex < _items.Count && !IsHiddenItem(_focusIndex)
                ? (_focusIndex, _labelPreview)
                : (-1, null);
        }

        // The item selected in the settings dialog is labelled as a hovered one would be, for
        // as long as the wave is parked on it: a pointer on the dock takes the wave, and the
        // label goes with it. The item whose window previews are open keeps its label while the
        // pointer is up on them: they stand above it (PreviewFloor). Until 2026-11-20 they stood
        // where it would, and it gave way.
        var held = PreviewsIndex;
        var labelled = _hoveredIndex >= 0 ? _hoveredIndex
            : held >= 0 ? held
            : PreviewedItem is not null && _driver == WaveDriver.Parked ? _focusIndex
            : -1;

        // An item not drawn — an open group, lifted off the dock — has no label either: the open
        // group shows its name.
        return labelled < 0 || labelled >= _items.Count || _progress < 0.5 || IsHiddenItem(labelled)
            ? (-1, null)
            : (labelled, null);
    }

    private bool IsHiddenItem(int index) =>
        !_items[index].IsGhost && _hiddenItemIds.Contains(_items[index].Item.Id);

    /// <summary>
    /// Draws the label of the item wanted (<see cref="WantedLabel"/>), faded up as it comes and
    /// down as it goes. From one icon to the next it moves at once, as bright as it was: only a
    /// label coming up from nothing, or going to nothing, fades.
    /// </summary>
    private void DrawTooltip(DrawingContext drawingContext)
    {
        var (wanted, text) = WantedLabel();
        if (wanted >= 0)
        {
            _labelVisual = _items[wanted];
            _labelText = text;
            FadeLabel(1);
        }
        else
        {
            FadeLabel(0);
        }

        var index = _labelVisual is { } visual ? _items.IndexOf(visual) : -1;

        // An icon pulled off the dock is labelled by the window carrying it, if at all — at once,
        // not left fading over the gap it left.
        if (index < 0 || (_dragging && _dragOff.IsLifted && index == _dragIndex))
        {
            HideLabelNow();
            return;
        }

        if (_labelOpacity <= 0)
        {
            return;
        }

        var opacity = _labelOpacity * _labelOpacity * (3 - (2 * _labelOpacity));
        drawingContext.PushOpacity(opacity);
        DrawTooltipFor(drawingContext, index, _labelText);
        drawingContext.Pop();
    }

    /// <summary>Sets the label heading up, for 1, or down, for 0, from wherever it stands.</summary>
    private void FadeLabel(double target)
    {
        if (target == _labelTarget && (_labelFading || _labelOpacity == target))
        {
            return;
        }

        _labelTarget = target;

        // Drawn with no window to draw it in — into a picture — there are no frames to fade over.
        if (PresentationSource.FromVisual(this) is null)
        {
            _labelOpacity = target;
            _labelFading = false;
            return;
        }

        _labelFading = _labelOpacity != target;
        if (_labelFading)
        {
            EnsureRendering();
        }
    }

    /// <summary>Takes the label down at once: for a bubble of another kind in its place, or its icon gone.</summary>
    private void HideLabelNow()
    {
        _labelVisual = null;
        _labelText = null;
        _labelOpacity = 0;
        _labelTarget = 0;
        _labelFading = false;
    }

    /// <summary>One frame of the label's fade, drawn again for it.</summary>
    private void AdvanceLabelFade(double deltaMs)
    {
        if (!_labelFading)
        {
            return;
        }

        _labelOpacity = _labelTarget > _labelOpacity
            ? Math.Min(_labelTarget, _labelOpacity + (deltaMs / LabelFadeInMs))
            : Math.Max(_labelTarget, _labelOpacity - (deltaMs / LabelFadeOutMs));
        if (_labelOpacity == _labelTarget)
        {
            _labelFading = false;
            if (_labelTarget <= 0)
            {
                _labelVisual = null;
                _labelText = null;
            }
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Draws one item's label bubble above it, with <paramref name="label"/> in place of its own
    /// name when one is given.
    /// </summary>
    private void DrawTooltipFor(DrawingContext drawingContext, int index, string? label = null)
    {
        if (index < 0 || index >= _sizes.Length || index >= _items.Count
            || _items[index].Item.IsSeparator)
        {
            return;
        }

        label ??= _items[index].Item.Label;
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        var text = GetTooltipLayout(label);

        // Above the icon or the bar, whichever is higher: an icon at its own size, with
        // magnification off, stands inside the bar, and a label the gap above it sat on the
        // bar's top edge.
        var iconTop = Math.Min(BarBottom - Metrics.PaddingY - _sizes[index], BarBottom - Metrics.BarHeight);
        var centreX = _iconsLeft + _offsets[index] + (_sizes[index] / 2) + SlotShift(index);

        var width = text.Width + (TooltipPadX * 2);
        var height = text.Height + (TooltipPadY * 2);

        // Keep the bubble inside the window, and on the screen, even for a long name on an end
        // icon.
        var left = BubbleLeft(centreX, width);

        // The reserve above the bar is sized to fit this, so the clamp should never bite;
        // it is here because the window clips its own content, and a label losing its top
        // edge is worse than one sitting a little closer to its icon.
        var top = Math.Max(2, iconTop - height - TooltipGap);

        drawingContext.DrawRoundedRectangle(
            TooltipFill, pen: null, new Rect(left, top, width, height), 7, 7);
        drawingContext.DrawText(text, new Point(left + TooltipPadX, top + TooltipPadY));
    }

    /// <summary>
    /// Re-measures how much headroom the labels in the dock need, including whatever name is
    /// currently being previewed.
    /// </summary>
    /// <returns>True when the reserve changed, which means the window has to grow or shrink.</returns>
    private bool RefreshTooltipReserve()
    {
        var tallest = 0d;
        foreach (var visual in _items)
        {
            // Previews are never labelled, so their names must not push the window
            // taller for the length of a drag.
            if (visual.IsGhost
                || visual.Item.IsSeparator
                || string.IsNullOrWhiteSpace(visual.Item.Label))
            {
                continue;
            }

            tallest = Math.Max(tallest, GetTooltipLayout(visual.Item.Label).Height);
        }

        if (_labelPreview is { Length: > 0 } preview)
        {
            tallest = Math.Max(tallest, GetTooltipLayout(preview).Height);
        }

        _labelHeight = tallest + (TooltipPadY * 2);

        // The bubble, the gap under it, and a couple of pixels so it is not flush against
        // the window edge the content is clipped to.
        var reserve = Math.Max(
            MinTooltipReserve, tallest + (TooltipPadY * 2) + TooltipGap + 2);

        if (Math.Abs(reserve - _tooltipReserve) < 0.5)
        {
            return false;
        }

        _tooltipReserve = reserve;
        return true;
    }

    /// <summary>The labels' typeface, when the settings do not choose one.</summary>
    /// <remarks>
    /// Internal rather than private so the settings dialog's Icons page can say what the
    /// dock's own lettering is. Two copies of these numbers would drift, and the page has to
    /// show what the dock is about to do.
    /// </remarks>
    internal const string DefaultTooltipFont = "Segoe UI";

    /// <summary>The labels' size, when the settings do not choose one.</summary>
    internal const double DefaultTooltipSize = 14;

    /// <summary>
    /// The labels' emphasis, when the settings do not choose one.
    /// </summary>
    /// <remarks>
    /// Bold, because a label is read against whatever happens to be behind the dock — a
    /// desktop, a document, a video — and at label sizes over a translucent bubble the
    /// regular weight is the first thing to lose. <c>Regular</c> remains available as an
    /// explicit choice for anyone who wants it.
    /// </remarks>
    internal const string DefaultTooltipStyle = "Bold";

    /// <summary>
    /// Lays a label out, reusing the previous result while nothing about it has changed.
    /// </summary>
    /// <remarks>
    /// Keyed by the text and the scale. Not by the lettering, which is one for the whole dock:
    /// a change of it empties the cache instead — see <see cref="SetLabelFont"/>.
    /// </remarks>
    private FormattedText GetTooltipLayout(string label)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var signature = label + '\u001f' + pixelsPerDip.ToString(CultureInfo.InvariantCulture);

        if (_tooltipLayouts.TryGetValue(signature, out var cached))
        {
            return cached;
        }

        // Typing a name into the item editor walks through a new label per keystroke, so the
        // cache is emptied rather than allowed to accumulate one layout per name tried.
        if (_tooltipLayouts.Count > 64)
        {
            _tooltipLayouts.Clear();
        }

        var layout = new FormattedText(
            label,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            LabelTypeface(),
            LabelEmSize,
            TooltipText,
            pixelsPerDip);

        _tooltipLayouts[signature] = layout;
        return layout;
    }

    /// <summary>The labels' lettering as drawn, for a label drawn anywhere else in the dock's manner.</summary>
    internal (Typeface Typeface, double Size) LabelLettering => (LabelTypeface(), LabelEmSize);

    /// <summary>The labels' size as drawn, kept within what the bubble can hold.</summary>
    private double LabelEmSize => Math.Clamp(_labelSize ?? DefaultTooltipSize, 6, 48);

    /// <summary>The labels' typeface, from the lettering the settings chose and the dock's own.</summary>
    private Typeface LabelTypeface()
    {
        var family = new FontFamily(_labelFamily ?? DefaultTooltipFont);

        // A dock whose lettering was never chosen takes the dock's own emphasis rather than the
        // typeface's, which is what makes the default something other than regular.
        var style = _labelEmphasis ?? DefaultTooltipStyle;

        var italic = style is "Italic" or "BoldItalic";
        var bold = style is "Bold" or "BoldItalic";

        return new Typeface(
            family,
            italic ? FontStyles.Italic : FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal,
            FontStretches.Normal);
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
