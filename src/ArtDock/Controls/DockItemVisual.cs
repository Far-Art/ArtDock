using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ArtDock.Dock;
using ArtDock.Interop;
using ArtDock.Services;

namespace ArtDock.Controls;

/// <summary>
/// One icon in the dock.
///
/// Deliberately a bare <see cref="FrameworkElement"/> rather than a templated control: it is
/// drawn once at its resting size and then magnified purely by a render transform, so there
/// is no template, no layout and no re-raster on any frame of the wave.
/// </summary>
public sealed class DockItemVisual : FrameworkElement
{

    /// <summary>
    /// How far the icon fades at the bottom of a launch pulse.
    /// </summary>
    /// <remarks>
    /// The flash used to be a white plate drawn over the icon, which read as a square
    /// appearing on top of it rather than as the icon reacting. Pulsing the icon's own
    /// opacity leaves nothing on screen that was not already there — the icon itself is
    /// what moves.
    /// </remarks>
    private const double FlashDepth = 0.72;

    private static readonly Brush FallbackBrush = Frozen(Color.FromArgb(0xCC, 0x8A, 0x8F, 0xA8));

    /// <summary>The divider a separator item draws.</summary>
    private static readonly Brush SeparatorBrush = Frozen(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

    /// <summary>
    /// How see-through a drop preview is. Low enough to read as "not there yet", high
    /// enough that the icon is still recognisable — which is the whole point of showing it.
    /// </summary>
    internal const double GhostOpacity = 0.45;

    /// <summary>
    /// Time constant of the slide between slots, in milliseconds.
    /// </summary>
    /// <remarks>
    /// An exponential rather than a fixed-length tween, because a slot can be retargeted
    /// mid-flight — the insertion point of a drag moves while the icons are still settling
    /// — and a tween would have to be restarted, which is what makes re-aimed animations
    /// stutter. Exponential decay simply changes where it is heading.
    /// </remarks>
    private const double SlotEaseMs = 60;

    /// <summary>Below this, in slots, the icon is treated as arrived.</summary>
    private const double SlotEpsilon = 0.001;

    /// <summary>
    /// Time constant of the growth an arriving icon makes, in milliseconds.
    /// </summary>
    /// <remarks>
    /// A shade quicker than the slide the icons either side of it are making, so the slot
    /// finishes opening at about the moment the icon finishes filling it.
    /// </remarks>
    private const double EntryEaseMs = 50;

    /// <summary>Above this, the icon is treated as fully grown.</summary>
    private const double EntryEpsilon = 0.002;

    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _translate = new(0, 0);

    private double _flashIntensity;

    /// <summary>How much of its resting size the icon is currently drawn at, 0 to 1.</summary>
    private double _entryScale = 1;

    /// <summary>How much bigger a group is drawn while an icon dragged over it would go into it.</summary>
    public const double DropTargetGrowth = 1.32;

    /// <summary>
    /// The spring the swell rides, in radians a second: quick enough to answer the pointer, slow
    /// enough to be seen to move — about a fifth of a second to settle.
    /// </summary>
    private const double DropSpring = 30;

    /// <summary>
    /// How damped the spring is on the way out: under 1, so the group overshoots a little and
    /// settles back, as if it had opened to take the icon.
    /// </summary>
    private const double DropOutDamping = 0.55;

    /// <summary>On the way back: critically damped, so it settles without dipping below its size.</summary>
    private const double DropBackDamping = 1;

    /// <summary>The longest step the spring is worked out in, in ms, so a slow frame cannot throw it.</summary>
    private const double DropStepMs = 4;

    /// <summary>The time constant of the change to the open look and back, in ms.</summary>
    private const double OpenEaseMs = 40;

    /// <summary>How much bigger than the wave asks the icon is drawn just now: 1, or on its way to or from <see cref="DropTargetGrowth"/>.</summary>
    private double _dropScale = 1;

    /// <summary>How fast <see cref="_dropScale"/> is changing, per second.</summary>
    private double _dropVelocity;

    /// <summary>How far a group is into its open look (<see cref="GroupArt.Open"/>), 0 to 1.</summary>
    private double _openness;

    public DockItemVisual(DockItem item, double restingSize, bool isGhost = false)
    {
        Item = item;
        IsGhost = isGhost;
        RestingSize = restingSize;
        Pill = WantsPill ? 1 : 0;
        SyncDrive(instant: true);

        if (isGhost)
        {
            // A drop preview, drawn exactly as the real item will be — same icon, same
            // slot, same magnification — only faded, so what the drop is about to produce
            // is visible before it happens.
            Opacity = GhostOpacity;
        }

        // WPF hit-testing does nothing for this control and one active harm. The dock is
        // WS_EX_NOACTIVATE, so WPF routes no mouse input to it at all — clicks are read from
        // the window procedure and the pointer is polled — but an icon that can be hit is an
        // element an OLE drag can be *over*. Splicing a drop preview into the row rebuilds
        // it, and the element under the cursor going away raises DragLeave on the way out,
        // from inside the very handler that added the preview. The drop logic read that as
        // the drag leaving and took the preview down between one mouse move and the next,
        // which put it back: measured on the live dock at five times a second, with the
        // pointer never leaving the window. With nothing under the cursor but the window
        // itself, the only DragLeave left is a real one.
        IsHitTestVisible = false;

        Width = restingSize;
        Height = restingSize;

        // Scale about the bottom centre so icons grow upward out of the bar, the way the
        // macOS Dock does, instead of expanding around their middle.
        RenderTransformOrigin = new Point(0.5, 1);
        RenderTransform = new TransformGroup { Children = { _scale, _translate } };

        // The shell hands back 128px icons that are drawn into roughly a 31-41px box, a 3-4x
        // minification. WPF's default bilinear sampling reads a 2x2 neighbourhood, so at that
        // ratio it simply misses most of the source pixels — edges alias, and because the
        // ratio changes continuously as the icon magnifies, they crawl while the wave moves.
        // Fant resampling averages over the whole footprint instead.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public DockItem Item { get; private set; }

    /// <summary>The slot this icon is heading for, counted from the bar's left.</summary>
    public double TargetSlot { get; private set; }

    /// <summary>Where it is drawn right now, easing toward <see cref="TargetSlot"/>.</summary>
    public double CurrentSlot { get; private set; }

    /// <summary>True while the icon still has ground to cover.</summary>
    public bool IsSlotMoving => Math.Abs(TargetSlot - CurrentSlot) > SlotEpsilon;

    /// <summary>Puts the icon in a slot outright, with nothing to animate.</summary>
    public void SnapToSlot(double slot)
    {
        TargetSlot = slot;
        CurrentSlot = slot;
    }

    /// <summary>Sends the icon to a slot, to be slid into over the next few frames.</summary>
    public void MoveToSlot(double slot) => TargetSlot = slot;

    /// <summary>Advances the slide. Pure state — the caller pushes it onto the transform.</summary>
    /// <returns>True while the icon is still moving, including the frame it arrives on.</returns>
    public bool AdvanceSlot(double deltaMs)
    {
        if (!IsSlotMoving)
        {
            CurrentSlot = TargetSlot;
            return false;
        }

        if (deltaMs > 0)
        {
            CurrentSlot += (TargetSlot - CurrentSlot) * (1 - Math.Exp(-deltaMs / SlotEaseMs));
            if (!IsSlotMoving)
            {
                CurrentSlot = TargetSlot;
            }
        }

        // Deliberately true even on the frame it arrives, so the settled position gets
        // painted once rather than being left a fraction of a pixel out.
        return true;
    }

    /// <summary>
    /// Starts the icon from nothing, so it grows into its slot as the row opens one for it.
    /// </summary>
    /// <remarks>
    /// The scale is anchored at the bottom centre, the same as the wave's, so an arriving
    /// icon rises out of the bar rather than swelling around its middle. Only a drop preview
    /// uses this: everything else in the dock is either already there or replacing something
    /// that was.
    /// </remarks>
    public void BeginEntry() => _entryScale = 0;

    /// <summary>True while the icon is still growing into its slot.</summary>
    public bool IsEntering => _entryScale < 1 - EntryEpsilon;

    /// <summary>How much of its resting size the icon is drawn at while it arrives.</summary>
    public double EntryScale => _entryScale;

    /// <summary>Advances the growth. Same exponential shape, and same reasons, as the slide.</summary>
    /// <returns>True while it is still growing, including the frame it finishes on.</returns>
    public bool AdvanceEntry(double deltaMs)
    {
        if (!IsEntering)
        {
            _entryScale = 1;
            return false;
        }

        if (deltaMs > 0)
        {
            _entryScale += (1 - _entryScale) * (1 - Math.Exp(-deltaMs / EntryEaseMs));
            if (!IsEntering)
            {
                _entryScale = 1;
            }
        }

        return true;
    }

    /// <summary>How long the dot takes to draw out into a pill, or back, in milliseconds.</summary>
    private const double PillMs = 200;

    /// <summary>
    /// How far the dot under the icon is drawn out into a pill, 0 to 1: the way there, at an even
    /// pace, and eased as it is drawn (<see cref="DockBar.DrawDot"/>). 1 while its app has the
    /// window in front (<see cref="DockItem.IsForeground"/>). A new icon starts where its item is.
    /// </summary>
    public double Pill { get; private set; }

    private bool WantsPill => Item is { IsRunning: true, IsForeground: true };

    /// <summary>True while the dot has still to reach the pill or come back from it.</summary>
    public bool IsPillMoving => Pill != (WantsPill ? 1 : 0);

    /// <summary>
    /// Advances the dot toward the pill or back — in one step when <paramref name="instant"/>,
    /// for reduced motion.
    /// </summary>
    /// <returns>True while it is on its way, including the frame it arrives on.</returns>
    public bool AdvancePill(double deltaMs, bool instant)
    {
        var target = WantsPill ? 1.0 : 0.0;
        if (Pill == target)
        {
            return false;
        }

        Pill = instant ? target
            : target > Pill ? Math.Min(target, Pill + (Math.Max(deltaMs, 0) / PillMs))
            : Math.Max(target, Pill - (Math.Max(deltaMs, 0) / PillMs));
        return true;
    }

    /// <summary>
    /// Whether this is the group a dragged icon would go into if let go now. While it is, the
    /// group opens to take it: it grows, with a little spring, and turns from its pale tile to a
    /// dark one with a light rim around what it holds (<see cref="GroupArt.Open"/>). It closes
    /// again once it is not.
    /// </summary>
    public bool IsDropTarget { get; set; }

    /// <summary>How much bigger than the wave asks the icon is drawn just now, 1 at rest.</summary>
    public double DropScale => _dropScale;

    /// <summary>How far into its open look the icon is drawn just now, 0 to 1.</summary>
    public double Openness => _openness;

    /// <summary>
    /// Advances the opening toward what <see cref="IsDropTarget"/> asks for — in one step when
    /// <paramref name="instant"/>, for reduced motion.
    /// </summary>
    /// <returns>True while it is still on its way, including the frame it arrives on.</returns>
    public bool AdvanceDrop(double deltaMs, bool instant)
    {
        var target = IsDropTarget ? DropTargetGrowth : 1;
        var open = IsDropTarget ? 1.0 : 0.0;
        if (Math.Abs(_dropScale - target) < EntryEpsilon && Math.Abs(_dropVelocity) < 0.01
            && Math.Abs(_openness - open) < EntryEpsilon)
        {
            _dropScale = target;
            _dropVelocity = 0;
            SetOpenness(open);
            return false;
        }

        if (instant)
        {
            _dropScale = target;
            _dropVelocity = 0;
            SetOpenness(open);
            return true;
        }

        if (deltaMs > 0)
        {
            // A damped spring, worked out in short steps: pulled toward the target in proportion
            // to how far off it is, and held back in proportion to how fast it is going.
            var damping = IsDropTarget ? DropOutDamping : DropBackDamping;
            for (var left = Math.Min(deltaMs, 100); left > 0; left -= DropStepMs)
            {
                var step = Math.Min(left, DropStepMs) / 1000;
                var pull = (-DropSpring * DropSpring * (_dropScale - target))
                    - (2 * damping * DropSpring * _dropVelocity);
                _dropVelocity += pull * step;
                _dropScale += _dropVelocity * step;
            }

            var eased = _openness + ((open - _openness) * (1 - Math.Exp(-deltaMs / OpenEaseMs)));
            SetOpenness(Math.Abs(eased - open) < EntryEpsilon ? open : eased);
        }

        return true;
    }

    private void SetOpenness(double value)
    {
        if (Math.Abs(_openness - value) < 0.0001)
        {
            return;
        }

        _openness = value;
        InvalidateVisual();
    }

    /// <summary>
    /// Points the visual at a new model without rebuilding it.
    /// </summary>
    /// <remarks>
    /// Settings changes hand the dock freshly built <see cref="DockItem"/>s even when
    /// nothing about an icon changed. Rebinding rather than recreating is what lets a
    /// visual keep its slot animation across a rebuild — and what stops the dock flickering
    /// every time a drop preview moves.
    /// </remarks>
    public void Rebind(DockItem item)
    {
        if (ReferenceEquals(Item, item))
        {
            return;
        }

        Item = item;
        SyncDrive(instant: false);
        InvalidateVisual();
    }

    /// <summary>True when this is a drop preview rather than a pinned item.</summary>
    public bool IsGhost { get; }

    /// <summary>The size this icon is drawn at; magnification is a transform on top of it.</summary>
    public double RestingSize { get; private set; }

    /// <summary>
    /// Resizes the icon in place.
    /// </summary>
    /// <remarks>
    /// Lets a change to icon size re-use the existing visuals instead of discarding and
    /// rebuilding every one of them, which is what made dragging the size slider stutter.
    /// </remarks>
    public void SetRestingSize(double size)
    {
        if (Math.Abs(RestingSize - size) < 0.01)
        {
            return;
        }

        RestingSize = size;
        Width = size;
        Height = size;
        InvalidateVisual();
    }



    /// <summary>
    /// Whether the icon is off the dock: an open group's, which is the open group until that
    /// closes back into it. Lifted, the icon is not drawn — only as much of its shadow as the
    /// dock still has (<see cref="ShadowAmount"/>).
    /// </summary>
    public bool IsLifted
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
    }

    /// <summary>
    /// How much of the icon's shadow is drawn, 0 to 1: all of it, but for an open group's icon
    /// as it leaves the dock and as it comes back.
    /// </summary>
    /// <remarks>
    /// The open group's card is the icon on its way up and down, and draws the icon's shadow
    /// under itself — this very picture — so that nothing of the shadow changes as the one takes
    /// the other's place. While both are there, each draws its share, and the shares pass from
    /// the one to the other. A card with a shadow of another make landed with a fainter one,
    /// which the icon's own then replaced: a shadow that grew once the closing had ended, seen on
    /// 2026-11-21. And the icon's shadow left in the slot for the card to land on showed bare
    /// there, a shadow with nothing casting it, while the card was still on its way.
    /// </remarks>
    public double ShadowAmount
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
    } = 1;

    /// <summary>
    /// Whether the icon casts a shadow — see <see cref="IconShadow"/>.
    /// </summary>
    /// <remarks>
    /// Drawn with the icon rather than by the bar, so the wave magnifies it with the icon and
    /// nothing on another path can put it on screen a frame apart from it. A separator casts
    /// none: it is a rule, not a thing standing on the bar.
    /// </remarks>
    public bool CastsShadow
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
    }

    /// <summary>
    /// The colour laid over the icon, or null for none — see <see cref="IconOverlay"/>. Its
    /// shadow is the icon's own, cast by the outline the overlay keeps.
    /// </summary>
    public IconOverlay? Overlay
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
    }

    /// <summary>A picture as it is drawn here: with the overlay, if there is one.</summary>
    private ImageSource Shown(ImageSource picture) => Overlay?.Over(picture) ?? picture;

    /// <summary>
    /// The number on the icon's corner — the item's place for the hotkeys, 1 to 9 — or null for
    /// none. Up while the Windows key and Ctrl are held; see <see cref="DrawBadge"/>.
    /// </summary>
    public int? Badge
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
    }

    /// <summary>
    /// Launch-flash strength, 0 to 1. Driven by <see cref="DockBar"/> on the same tick
    /// as the wave.
    /// </summary>
    public double FlashIntensity
    {
        get => _flashIntensity;
        set
        {
            if (Math.Abs(_flashIntensity - value) < 0.001)
            {
                return;
            }

            _flashIntensity = value;
            InvalidateVisual();
        }
    }

    /// <summary>Applies one frame of the wave. Pure render state — never triggers layout.</summary>
    /// <remarks>
    /// <para>
    /// A separator is held at its resting size. It is punctuation rather than a target: there
    /// is nothing to see more of, and nothing to click, so growing it only draws the eye to
    /// the one thing in the row that is not an icon.
    /// </para>
    /// <para>
    /// Only the drawing is pinned; the slot still widens with the wave, and the divider stays
    /// centred in it. That is deliberate. The widths are what must sum to a constant for the
    /// bar to spread without changing size — see <see cref="Dock.DockLayout"/> — and taking
    /// one slot out of that sum would set the whole bar breathing as the pointer passed over
    /// it.
    /// </para>
    /// </remarks>
    public void ApplyWave(double magnifiedSize, double deltaX)
    {
        var factor = Item.IsSeparator ? 1 : magnifiedSize / RestingSize;

        // An icon still arriving is drawn at a fraction of whatever the wave asked for, so
        // it grows in under the wave rather than instead of it.
        // A group a dragged icon is over swells on top of both.
        _scale.ScaleX = factor * _entryScale * _dropScale;
        _scale.ScaleY = factor * _entryScale * _dropScale;
        _translate.X = deltaX;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(0, 0, RestingSize, RestingSize);
        var radius = RestingSize * 0.22;

        if (Item.IsSeparator)
        {
            DrawSeparator(drawingContext);
            return;
        }

        if (IsLifted)
        {
            // Off the dock: what the dock still has of its shadow, and nothing else.
            if (ShadowAmount > 0 && CastsShadow && Item.Icon is { } lifted && IconShadow.For(lifted) is { } cast)
            {
                drawingContext.PushOpacity(Math.Min(1, ShadowAmount));
                drawingContext.DrawImage(cast.Image, cast.Around(DrawnBox(lifted)));
                drawingContext.Pop();
            }

            return;
        }

        // The launch pulse and the disabled dimming are both just opacity, so they
        // multiply rather than fighting over the same pixels.
        var opacity = (Item.IsDisabled ? 0.4 : 1) * (1 - (_flashIntensity * FlashDepth));
        var faded = opacity < 0.999;

        if (faded)
        {
            drawingContext.PushOpacity(opacity);
        }

        // A running app shown live: the window is Windows' to draw, in this window, in LiveBox, over
        // whatever is drawn there. So all that is drawn there is a stand-in a pixel short of clear,
        // which the pointer finds as it does an icon (a see-through window is hit-tested by its
        // pixels); the app's icon goes on the corner, clear of the window. Dragged in among the
        // pins, the window fades into the app's icon (KeepShown), and back.
        var keep = KeepShown;
        var live = LiveSize;
        if (live is { } shownLive)
        {
            var box = LiveBoxLocal(shownLive);

            // The window's shadow, as an icon casts one, and fading with the window.
            var shadowShown = ShadowAmount * (1 - keep);
            if (CastsShadow && shadowShown > 0 && IconShadow.ForWindow(box.Size, LiveCorner) is { } shadow)
            {
                drawingContext.PushOpacity(Math.Min(1, shadowShown));
                drawingContext.DrawImage(shadow.Image, shadow.Around(box));
                drawingContext.Pop();
            }

            drawingContext.DrawRoundedRectangle(LiveStandIn, pen: null, box, box.Height * LiveCorner, box.Height * LiveCorner);
            if (keep < 1 && Item.Icon is { } appIcon)
            {
                drawingContext.PushOpacity(1 - keep);
                DrawTypeIcon(drawingContext, appIcon);
                drawingContext.Pop();
            }
        }

        if (live is not null && keep <= 0)
        {
            // The window alone.
        }
        else if (Item.Icon is { } icon)
        {
            var crossing = live is not null;
            if (crossing)
            {
                drawingContext.PushOpacity(keep);
            }

            var drawn = DrawnBox(icon);

            // Under the icon, and inside the same opacity, so it fades with it. The icon goes
            // over it exactly as it is drawn without one.
            if (CastsShadow && ShadowAmount > 0 && IconShadow.For(icon) is { } shadow)
            {
                var whole = ShadowAmount >= 1;
                if (!whole)
                {
                    drawingContext.PushOpacity(ShadowAmount);
                }

                drawingContext.DrawImage(shadow.Image, shadow.Around(drawn));
                if (!whole)
                {
                    drawingContext.Pop();
                }
            }

            // A group opening to take a dragged icon crosses from its own picture to the open
            // one, drawn in the same box.
            if (Item.IsGroup && _openness > 0)
            {
                DrawOpening(drawingContext, icon, drawn);
            }
            else
            {
                drawingContext.DrawImage(Shown(icon), drawn);
            }

            if (_driveShown > 0)
            {
                DrawDriveBar(drawingContext);
            }

            if (_letterShown > 0 && Item.DriveRoot is { Length: > 0 } root)
            {
                var letterShown = Smooth(_letterShown);
                if (letterShown < 1)
                {
                    drawingContext.PushOpacity(letterShown);
                }

                DrawDriveLetter(drawingContext, root[..1]);
                if (letterShown < 1)
                {
                    drawingContext.Pop();
                }
            }

            // Giving way to the bin, which goes in the same corner: faded out as it fades in.
            var typeShown = 1 - Math.Clamp(RemoveBadge, 0, 1);
            if (typeShown > 0 && typeShown < 1)
            {
                drawingContext.PushOpacity(typeShown);
            }

            if (typeShown <= 0)
            {
                // Under the bin.
            }
            else if (Item.OpenWithIcons.Count > 0 && !Item.IsGroup && keep <= 0)
            {
                // The apps it is set to open with, in the type's place: they say what opens it.
                DrawOpenWithIcons(drawingContext, Item.OpenWithIcons);
            }
            else if (Item.TypeIcon is { } mark && !Item.IsGroup && keep <= 0)
            {
                DrawTypeIcon(drawingContext, mark);
            }
            else if (Item.TypeLabel is { Length: > 0 } label && !Item.IsGroup && keep <= 0)
            {
                DrawTypeLabel(drawingContext, label);
            }

            if (typeShown > 0 && typeShown < 1)
            {
                drawingContext.Pop();
            }

            if (crossing)
            {
                drawingContext.Pop();
            }
        }
        else if (live is null)
        {
            // No icon resolved (uninstalled target, or the shell had nothing to give).
            drawingContext.DrawRoundedRectangle(FallbackBrush, pen: null, bounds, radius, radius);
        }

        // The pin that says letting go will pin it, fading in and out — and off an item just
        // pinned that way (StartKeepFade).
        if (keep > 0)
        {
            drawingContext.PushOpacity(keep);
            DrawGlyphBadge(drawingContext, PinGlyph);
            drawingContext.Pop();
        }

        // The bin that says letting go will take it off the dock, in the same corner.
        if (RemoveBadge > 0)
        {
            drawingContext.PushOpacity(RemoveBadge);
            DrawGlyphBadge(drawingContext, RemoveGlyph, danger: true);
            drawingContext.Pop();
        }

        if (faded)
        {
            drawingContext.Pop();
        }

        if (Badge is { } badge)
        {
            DrawBadge(drawingContext, badge);
        }
    }

    /// <summary>The share of the item's box left clear round an icon, at each side.</summary>
    public const double IconInset = 0.08;

    /// <summary>What lies over a live window: clear to the eye, but not to Windows' hit test.</summary>
    private static readonly Brush LiveStandIn = Frozen(Color.FromArgb(1, 0x80, 0x80, 0x80));

    /// <summary>How rounded a live window's stand-in and shadow are, as a share of its height.</summary>
    private const double LiveCorner = 0.06;

    /// <summary>The live window's size, while this item shows one (<see cref="DockItem.LiveWindowSize"/>); null otherwise.</summary>
    private Size? LiveSize =>
        Item.LiveWindowSize is { Width: > 0, Height: > 0 } size && !Item.IsSeparator && !IsGhost ? size : null;

    /// <summary>How long the pin takes to fade in, in milliseconds — as the label does.</summary>
    private const double KeepFadeInMs = 120;

    /// <summary>How long the pin takes to fade out, in milliseconds — as the label does.</summary>
    private const double KeepFadeOutMs = 160;

    /// <summary>How far the item shows it is to be pinned, 0 to 1, as it stands.</summary>
    private double _keep;

    /// <summary>Where <see cref="_keep"/> is heading.</summary>
    private double _keepTarget;

    /// <summary>
    /// Whether the item shows that letting go will pin it — a running app shown by its window,
    /// dragged in among the pins: its window fades into its icon, which is what it will be, and a
    /// pin fades in on its corner (<see cref="SetKeep"/>).
    /// </summary>
    public bool ShowsAsPin => _keepTarget > 0;

    /// <summary>True while the pin, and the window's change to the icon, are still fading.</summary>
    public bool IsKeepFading => _keep != _keepTarget;

    /// <summary>Has the item show that letting go will pin it, or stop showing it — faded, by <see cref="AdvanceKeep"/>.</summary>
    public void SetKeep(bool keep) => _keepTarget = keep ? 1 : 0;

    /// <summary>
    /// Starts an item just pinned by being let go among the pins with the pin it was let go with,
    /// fading off it — the icon it now is was already showing.
    /// </summary>
    public void StartKeepFade()
    {
        _keep = 1;
        _keepTarget = 0;
    }

    /// <summary>One frame of the pin's fade.</summary>
    /// <param name="instant">With motion reduced: there at once.</param>
    /// <returns>Whether it is still fading.</returns>
    public bool AdvanceKeep(double deltaMs, bool instant)
    {
        if (_keep == _keepTarget)
        {
            return false;
        }

        _keep = instant ? _keepTarget
            : _keepTarget > _keep ? Math.Min(_keepTarget, _keep + (deltaMs / KeepFadeInMs))
            : Math.Max(_keepTarget, _keep - (deltaMs / KeepFadeOutMs));
        InvalidateVisual();
        return _keep != _keepTarget;
    }

    /// <summary><see cref="_keep"/> eased in and out, as the label's fade is.</summary>
    private double KeepShown => _keep * _keep * (3 - (2 * _keep));

    /// <summary>
    /// Where the live window goes in the item's own box, at rest: fitted to its shape, as a picture
    /// is, and kept above the app's icon on the corner — Windows draws the window over anything in
    /// its rectangle, the icon included (<see cref="LiveWindowBox"/>).
    /// </summary>
    private Rect LiveBoxLocal(Size live)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        return LiveWindowBox(square, ThumbnailBadge.In(square, TypeIconPlace ?? ThumbnailBadge.Place.Default), live);
    }

    /// <summary>
    /// A window of <paramref name="live"/>'s shape fitted into <paramref name="square"/>, as large as
    /// it fits, across the middle — and as high as it takes for its bottom to stay a gap above
    /// <paramref name="badge"/>: a wide window rises a little, a tall one is made smaller.
    /// </summary>
    public static Rect LiveWindowBox(Rect square, Rect badge, Size live)
    {
        var gap = badge.Height * ThumbnailBadge.Margin;
        var room = Math.Max(1, Math.Min(square.Height, badge.Top - gap - square.Y));
        var scale = Math.Min(square.Width / live.Width, room / live.Height);
        var width = live.Width * scale;
        var height = live.Height * scale;
        var top = Math.Min(square.Y + ((square.Height - height) / 2), square.Y + room - height);
        return new Rect(square.X + ((square.Width - width) / 2), top, width, height);
    }

    /// <summary>
    /// Where the live window goes in the parent's coordinates as this item is drawn now — placed,
    /// magnified about its bottom centre and slid as the wave has it — or null for an item showing none.
    /// </summary>
    /// <remarks>Worked out from the item's own place and transforms, which are set before a layout has run.</remarks>
    public (Rect Box, double Opacity)? LiveBox()
    {
        var opacity = 1 - KeepShown;
        if (LiveSize is not { } live || IsLifted || opacity <= 0)
        {
            return null;
        }

        var box = LiveBoxLocal(live);
        var left = System.Windows.Controls.Canvas.GetLeft(this);
        var top = System.Windows.Controls.Canvas.GetTop(this);
        if (!double.IsFinite(left) || !double.IsFinite(top))
        {
            return null;
        }

        var originX = RestingSize / 2;
        var originY = RestingSize;
        Point Place(Point point) => new(
            left + originX + ((point.X - originX) * _scale.ScaleX) + _translate.X,
            top + originY + ((point.Y - originY) * _scale.ScaleY) + _translate.Y);

        return (new Rect(Place(box.TopLeft), Place(box.BottomRight)), opacity);
    }

    /// <summary>
    /// Where the icon is drawn in the item's box: with a little breathing room, so neighbouring
    /// glyphs do not crowd each other at peak magnification where their boxes sit only a gap apart.
    /// </summary>
    /// <remarks>
    /// A group less so (<see cref="GroupArt.DockInset"/>): its well, faint on a dark bar, read as
    /// smaller than the icons beside it at the same margin.
    /// </remarks>
    private Rect DrawnBox(ImageSource icon)
    {
        var inset = RestingSize * (Item.IsGroup ? GroupArt.DockInset : IconInset);
        return Fit(icon, new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2)));
    }

    /// <summary>
    /// Where this item puts its file's type icon, or null for where the dock puts them
    /// (<see cref="ThumbnailBadge.Place.Default"/>): another only to try one out.
    /// </summary>
    public ThumbnailBadge.Place? TypeIconPlace { get; set; }

    /// <summary>
    /// Draws the file's type icon over its thumbnail (<see cref="DockItem.TypeIcon"/>), placed
    /// against the item's square rather than the picture, so the thumbnail is drawn as it would be
    /// without it, and it may hang off the item — see <see cref="ThumbnailBadge"/>.
    /// </summary>
    /// <remarks>
    /// With the shadow the dock makes for icons, made once a picture and drawn under it
    /// whatever the icons' own shadows are set to: it is what lifts the type icon off a
    /// thumbnail of its own colours.
    /// </remarks>
    private void DrawTypeIcon(DrawingContext drawingContext, ImageSource mark)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var placed = ThumbnailBadge.In(square, TypeIconPlace ?? ThumbnailBadge.Place.Default);

        if (IconShadow.For(mark) is { } shadow)
        {
            drawingContext.DrawImage(shadow.Image, shadow.Around(placed));
        }

        drawingContext.DrawImage(Shown(mark), placed);
    }

    /// <summary>
    /// Draws the icons of the apps a file is set to open with (<see cref="DockItem.OpenWithIcons"/>)
    /// where its type's icon would hang, in place of it — one there, more in a row leftwards from
    /// that corner (<see cref="ThumbnailBadge.AppsIn"/>), the first on top — each with its shadow,
    /// as the type's icon has.
    /// </summary>
    private void DrawOpenWithIcons(DrawingContext drawingContext, IReadOnlyList<ImageSource> icons)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var corner = ThumbnailBadge.In(square, TypeIconPlace ?? ThumbnailBadge.Place.Default);
        var places = ThumbnailBadge.AppsIn(corner, icons.Count, room: corner.Right - square.Left);

        // The last first, so each lies over the one after it and the first is whole.
        for (var i = icons.Count - 1; i >= 0; i--)
        {
            if (IconShadow.For(icons[i]) is { } shadow)
            {
                drawingContext.DrawImage(shadow.Image, shadow.Around(places[i]));
            }

            drawingContext.DrawImage(Shown(icons[i]), places[i]);
        }
    }

    /// <summary>The file-type label's height, as a share of the item's square.</summary>
    public const double TypeLabelHeight = 0.3;

    /// <summary>
    /// Draws a file's type on its item (<see cref="DockItem.TypeLabel"/>) — "PDF" — so a file
    /// shown by an icon like its program's reads as the file: a dark pill with the letters in
    /// white, centred where the type's icon would hang, off the item's bottom-right corner.
    /// </summary>
    /// <remarks>
    /// In the icon's own frame, so the wave magnifies it with the icon. Ringed in half-white, as
    /// the number badge is, so it stands off a dark icon and a dark bar alike.
    /// </remarks>
    private void DrawTypeLabel(DrawingContext drawingContext, string label)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var height = square.Height * TypeLabelHeight;

        var text = new FormattedText(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            BadgeTypeface,
            height * 0.64,
            Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // Centred where the type's icon would sit, so a file shows its type in one place whichever
        // mark it carries.
        var width = Math.Min(square.Width, text.Width + (height * 0.8));
        var spot = ThumbnailBadge.In(square, TypeIconPlace ?? ThumbnailBadge.Place.Default);
        var pill = new Rect(spot.X + ((spot.Width - width) / 2), spot.Y + ((spot.Height - height) / 2), width, height);

        var rim = new Pen(BadgeRimBrush, Math.Max(0.75, height * 0.06));
        rim.Freeze();
        drawingContext.DrawRoundedRectangle(TypeLabelFill, rim, pill, height / 2, height / 2);

        // Centred by its ink, as the badge's number is: capitals have nothing below the line.
        var bounds = text.BuildGeometry(default).Bounds;
        drawingContext.PushClip(new RectangleGeometry(pill));
        drawingContext.DrawText(
            text,
            new Point(pill.X + ((pill.Width - bounds.Width) / 2) - bounds.X, pill.Y + ((pill.Height - bounds.Height) / 2) - bounds.Y));
        drawingContext.Pop();
    }

    /// <summary>The file-type label's fill: a dark grey, nearly solid.</summary>
    private static readonly Brush TypeLabelFill = Frozen(Color.FromArgb(0xEB, 0x3A, 0x3F, 0x45));

    /// <summary>The drive's bar's width and height, as shares of the item's square.</summary>
    public const double DriveBarWidth = 0.8;

    public const double DriveBarHeight = 0.13;

    /// <summary>How long the drive's bar takes to fade in and out, and to fill to a new reading.</summary>
    private const double DriveFadeInMs = 120;

    private const double DriveFadeOutMs = 160;

    private const double DriveFillMs = 160;

    /// <summary>How far the drive's bar is shown, 0 to 1, before easing.</summary>
    private double _driveShown;

    /// <summary>How full the bar is drawn, and the reading it is easing from and to.</summary>
    private double _driveFill;

    private double _driveFrom;

    private double _driveTo = -1;

    /// <summary>How far along its ease the fill is, 0 to 1.</summary>
    private double _driveStep = 1;

    /// <summary>How red the fill is drawn, 0 to 1: a drive nearly full (<see cref="DriveSpace.LowSpaceShare"/>).</summary>
    private double _driveLow;

    private double DriveShownTarget => Item.DriveUsed is null || Item.HideDriveSpace || IsGhost ? 0 : 1;

    private double DriveLowTarget => _driveTo >= DriveSpace.LowSpaceShare ? 1 : 0;

    /// <summary>How far the drive's letter is shown, 0 to 1, before easing.</summary>
    private double _letterShown;

    private double LetterShownTarget => Item.DriveRoot is null || Item.HideDriveLetter || IsGhost ? 0 : 1;

    /// <summary>True while the drive's bar is still fading, filling or changing colour, or its letter fading.</summary>
    public bool IsDriveMoving =>
        _driveShown != DriveShownTarget || _driveStep < 1 || _driveLow != DriveLowTarget
        || _letterShown != LetterShownTarget;

    /// <summary>
    /// Sets the drive's bar on its way to the item's reading (<see cref="DockItem.DriveUsed"/>):
    /// fading in or out, filling from what it shows to what was read — or there at once.
    /// </summary>
    public void SyncDrive(bool instant)
    {
        if (Item.DriveUsed is { } used && Math.Abs(used - _driveTo) > 0.0005)
        {
            // A bar not yet shown comes in at the reading, rather than filling up from nothing.
            var fills = !instant && _driveShown > 0;
            _driveFrom = fills ? _driveFill : used;
            _driveTo = used;
            _driveStep = fills ? 0 : 1;
            _driveFill = fills ? _driveFill : used;
        }

        if (instant)
        {
            _driveShown = DriveShownTarget;
            _letterShown = LetterShownTarget;
            _driveLow = DriveLowTarget;
            _driveStep = 1;
            _driveFill = Math.Max(0, _driveTo);
        }

        InvalidateVisual();
    }

    /// <summary>One frame of the drive's bar's fade, fill and colour.</summary>
    /// <param name="instant">With motion reduced: there at once.</param>
    /// <returns>Whether it is still moving.</returns>
    public bool AdvanceDrive(double deltaMs, bool instant)
    {
        if (!IsDriveMoving)
        {
            return false;
        }

        if (instant)
        {
            SyncDrive(instant: true);
            return false;
        }

        var shown = DriveShownTarget;
        _driveShown = shown > _driveShown
            ? Math.Min(shown, _driveShown + (deltaMs / DriveFadeInMs))
            : Math.Max(shown, _driveShown - (deltaMs / DriveFadeOutMs));

        var letter = LetterShownTarget;
        _letterShown = letter > _letterShown
            ? Math.Min(letter, _letterShown + (deltaMs / DriveFadeInMs))
            : Math.Max(letter, _letterShown - (deltaMs / DriveFadeOutMs));

        _driveStep = Math.Min(1, _driveStep + (deltaMs / DriveFillMs));
        _driveFill = _driveFrom + ((_driveTo - _driveFrom) * Smooth(_driveStep));

        var low = DriveLowTarget;
        _driveLow = low > _driveLow
            ? Math.Min(low, _driveLow + (deltaMs / DriveFillMs))
            : Math.Max(low, _driveLow - (deltaMs / DriveFillMs));

        InvalidateVisual();
        return IsDriveMoving;
    }

    private static double Smooth(double t) => t * t * (3 - (2 * t));

    /// <summary>
    /// Draws how full the drive is (<see cref="DockItem.DriveUsed"/>), as Explorer's This PC does:
    /// a bar across the bottom of the icon, filled in the accent colour, and in red once the drive
    /// is nearly full.
    /// </summary>
    /// <remarks>
    /// In the icon's own frame, so the wave magnifies it with the icon; a dark track ringed in
    /// half-white, as the badges are, so it reads on a light icon and a dark bar alike.
    /// </remarks>
    private void DrawDriveBar(DrawingContext drawingContext)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var height = square.Height * DriveBarHeight;
        var width = square.Width * DriveBarWidth;
        var track = new Rect(square.X + ((square.Width - width) / 2), square.Bottom - height, width, height);

        var shown = Smooth(_driveShown);
        if (shown < 1)
        {
            drawingContext.PushOpacity(shown);
        }

        var rimWidth = Math.Max(0.75, height * 0.12);
        var rim = new Pen(BadgeRimBrush, rimWidth);
        rim.Freeze();
        drawingContext.DrawRoundedRectangle(TypeLabelFill, rim, track, height / 2, height / 2);

        var inner = Rect.Inflate(track, -rimWidth, -rimWidth);
        if (inner is { Width: > 0, Height: > 0 } && _driveFill > 0)
        {
            drawingContext.PushClip(new RectangleGeometry(new Rect(inner.X, inner.Y, inner.Width * Math.Clamp(_driveFill, 0, 1), inner.Height)));
            var radius = inner.Height / 2;
            drawingContext.DrawRoundedRectangle(BadgeColours().Fill, pen: null, inner, radius, radius);
            if (_driveLow > 0)
            {
                drawingContext.PushOpacity(Smooth(_driveLow));
                drawingContext.DrawRoundedRectangle(DriveLowFill, pen: null, inner, radius, radius);
                drawingContext.Pop();
            }

            drawingContext.Pop();
        }

        if (shown < 1)
        {
            drawingContext.Pop();
        }
    }

    /// <summary>
    /// Draws the drive's letter on its item — "C" — in the corner nothing else uses, the top right:
    /// the number badge has the top left, the type and the bin the bottom right.
    /// </summary>
    /// <remarks>Drawn as the file-type label is, a dark pill ringed in half-white, so the two read as one family.</remarks>
    private void DrawDriveLetter(DrawingContext drawingContext, string letter)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var height = square.Height * DriveLetterHeight;

        var text = new FormattedText(
            letter,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            BadgeTypeface,
            height * 0.64,
            Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        var width = Math.Max(height, text.Width + (height * 0.6));
        var pill = new Rect(square.Right - width, square.Y, width, height);

        var rim = new Pen(BadgeRimBrush, Math.Max(0.75, height * 0.06));
        rim.Freeze();
        drawingContext.DrawRoundedRectangle(TypeLabelFill, rim, pill, height / 2, height / 2);

        // Centred by its ink, as the type label's letters are.
        var bounds = text.BuildGeometry(default).Bounds;
        drawingContext.DrawText(
            text,
            new Point(pill.X + ((pill.Width - bounds.Width) / 2) - bounds.X, pill.Y + ((pill.Height - bounds.Height) / 2) - bounds.Y));
    }

    /// <summary>The drive letter's pill's height, as a share of the item's square — the file-type label's.</summary>
    public const double DriveLetterHeight = TypeLabelHeight;

    /// <summary>A nearly full drive's fill: Windows 11's critical red, from its lighter shade down.</summary>
    private static readonly Brush DriveLowFill = FrozenBrush(new LinearGradientBrush(
        Color.FromRgb(0xE8, 0x11, 0x23), Color.FromRgb(0xC4, 0x2B, 0x1C), 90));

    /// <summary>A group's picture part of the way to its open look, the one fading as the other comes.</summary>
    private void DrawOpening(DrawingContext drawingContext, ImageSource icon, Rect drawn)
    {
        if (_openness < 1)
        {
            drawingContext.PushOpacity(1 - _openness);
            drawingContext.DrawImage(Shown(icon), drawn);
            drawingContext.Pop();
        }

        drawingContext.PushOpacity(_openness);
        drawingContext.DrawImage(Shown(GroupArt.Open([.. Item.Children.Select(child => child.Icon)])), drawn);
        drawingContext.Pop();
    }

    /// <summary>
    /// Draws a number on the icon's top-left corner, as Windows 11 draws a badge: a disc in the
    /// accent colour with the number in the colour that reads on it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In the icon's own frame, so the wave magnifies it with the icon and the row's slide carries
    /// it. A little over two-fifths of the icon across, about the size of a badge on the taskbar
    /// at the stock icon size. The top left, where nothing else is drawn: the top right is where
    /// Windows puts an app's own badge, a count of what is waiting. Not faded with the icon, by a
    /// launch's pulse or a missing program's dimming, since it is about the key, not the item.
    /// </para>
    /// <para>
    /// Lifted off the icon rather than stuck on it — asked for on 2026-10-02, after a first look
    /// with a flat disc in a thick white ring: a soft shadow falling a little below it, the accent
    /// a shade lighter at the top than at the bottom, as Windows' accent buttons are, and a thin
    /// rim of half-white that keeps it apart from an icon of the same colour without outlining
    /// it. Set a little out from the corner, into the margin round the icon, so it covers less
    /// of the picture.
    /// </para>
    /// </remarks>
    private void DrawBadge(DrawingContext drawingContext, int number)
    {
        var diameter = RestingSize * 0.42;
        var radius = diameter / 2;
        var centre = new Point(radius - (diameter * 0.12), radius - (diameter * 0.12));
        var (fill, ink) = BadgeColours();

        drawingContext.DrawEllipse(
            BadgeShadow, pen: null, new Point(centre.X, centre.Y + (diameter * 0.08)), radius * 1.22, radius * 1.22);

        var rim = new Pen(BadgeRimBrush, Math.Max(1, diameter * 0.05));
        rim.Freeze();
        drawingContext.DrawEllipse(fill, rim, centre, radius, radius);

        var text = new FormattedText(
            number.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            BadgeTypeface,
            diameter * 0.6,
            ink,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // Centred by its ink rather than by its line, which keeps room above and below for
        // what a digit does not have.
        var bounds = text.BuildGeometry(default).Bounds;
        drawingContext.DrawText(
            text,
            new Point(centre.X - bounds.X - (bounds.Width / 2), centre.Y - bounds.Y - (bounds.Height / 2)));
    }

    /// <summary>
    /// How far the bin that says letting go will remove the item shows, 0 to 1 — on an icon pulled
    /// off the dock far enough that <i>Remove</i> shows. Animatable, so it fades with that. A
    /// file's type icon or label, in the same corner, fades out as it fades in.
    /// </summary>
    public static readonly DependencyProperty RemoveBadgeProperty = DependencyProperty.Register(
        nameof(RemoveBadge),
        typeof(double),
        typeof(DockItemVisual),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <inheritdoc cref="RemoveBadgeProperty"/>
    public double RemoveBadge
    {
        get => (double)GetValue(RemoveBadgeProperty);
        set => SetValue(RemoveBadgeProperty, value);
    }

    /// <summary>The symbol font's <em>Delete</em>, a bin.</summary>
    private const string RemoveGlyph = "";

    /// <summary>
    /// The bin's disc: Windows' red for something that cannot be taken back, a shade lighter at
    /// the top than at the bottom, as the accent badges are.
    /// </summary>
    private static readonly Brush DangerFill = FrozenBrush(new LinearGradientBrush(
        Color.FromRgb(0xD9, 0x3B, 0x2E), Color.FromRgb(0xC4, 0x2B, 0x1C), 90));

    /// <summary>The bin itself, white on the red.</summary>
    private static readonly Brush DangerInk = Frozen(Colors.White);

    /// <summary>
    /// Draws a symbol on the item's corner, where an icon's badge goes, in white on a disc of the
    /// accent colour, as the hotkeys' numbers are drawn: the pin while a running app is dragged in
    /// among the pins (<see cref="ShowsAsPin"/>) — and the bin while letting go will remove it
    /// (<see cref="RemoveBadge"/>), on red rather than the accent.
    /// </summary>
    private void DrawGlyphBadge(DrawingContext drawingContext, string symbol, bool danger = false)
    {
        var inset = RestingSize * IconInset;
        var square = new Rect(inset, inset, RestingSize - (inset * 2), RestingSize - (inset * 2));
        var spot = ThumbnailBadge.In(square, TypeIconPlace ?? ThumbnailBadge.Place.Default);
        var diameter = RestingSize * 0.42;
        var radius = diameter / 2;
        var centre = new Point(spot.X + (spot.Width / 2), spot.Y + (spot.Height / 2));
        var (fill, ink) = danger ? (DangerFill, DangerInk) : BadgeColours();

        drawingContext.DrawEllipse(
            BadgeShadow, pen: null, new Point(centre.X, centre.Y + (diameter * 0.08)), radius * 1.22, radius * 1.22);

        var rim = new Pen(BadgeRimBrush, Math.Max(1, diameter * 0.05));
        rim.Freeze();
        drawingContext.DrawEllipse(fill, rim, centre, radius, radius);

        var glyph = new FormattedText(
            symbol,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            SymbolTypeface,
            diameter * 0.52,
            ink,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        var bounds = glyph.BuildGeometry(default).Bounds;
        if (!bounds.IsEmpty)
        {
            drawingContext.DrawText(
                glyph,
                new Point(centre.X - bounds.X - (bounds.Width / 2), centre.Y - bounds.Y - (bounds.Height / 2)));
        }
    }

    /// <summary>The symbol font's <em>Pin</em>, as the menu's <em>Keep in dock</em> has it.</summary>
    private const string PinGlyph = "\uE718";

    /// <summary>Windows' symbol font, Segoe Fluent Icons, or on Windows 10's fonts the MDL2 set it follows.</summary>
    private static readonly Typeface SymbolTypeface = new(
        new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>The badges' rim: white at about half.</summary>
    private static readonly Brush BadgeRimBrush = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));

    /// <summary>
    /// The badges' shadow: black, softest at its edge, drawn a little larger than the disc so a
    /// ring of it shows — mostly below, where it is set.
    /// </summary>
    private static readonly Brush BadgeShadow = FrozenBrush(new RadialGradientBrush(
        new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x55, 0, 0, 0), 0.7),
            new GradientStop(Color.FromArgb(0x22, 0, 0, 0), 0.86),
            new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1)
        }));

    /// <summary>The badges' numbers: Windows' own face, as heavy as a badge's on the taskbar.</summary>
    private static readonly Typeface BadgeTypeface =
        new(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static (Color Light, Color Dark) _badgeAccent;
    private static Brush? _badgeFill;
    private static Brush? _badgeInk;

    /// <summary>
    /// The badge's fill and the number's colour, from the accent Windows has now: from the accent
    /// itself at the top to its darker shade at the bottom, the shade Windows 11's own controls
    /// fill with on a light theme — and the number white on it, or black, should the accent be so
    /// light that white would not read on its darker shade.
    /// </summary>
    /// <remarks>
    /// Read as a badge is drawn rather than once, so a change of accent shows on the next badges
    /// put up; brushes of the theme's own cannot be frozen, so these are made from the colours.
    /// </remarks>
    private static (Brush Fill, Brush Ink) BadgeColours()
    {
        var accent = (Light: Opaque(SystemColors.AccentColor), Dark: Opaque(SystemColors.AccentColorDark1));
        if (_badgeFill is null || _badgeInk is null || accent != _badgeAccent)
        {
            _badgeAccent = accent;
            _badgeFill = FrozenBrush(new LinearGradientBrush(accent.Light, accent.Dark, 90));

            // By the darker shade, as Windows writes white on it: the default blue's lighter top is
            // just past 0.18, where black has the better contrast by WCAG's measure, and a black
            // number on Windows' own blue reads as a mistake.
            _badgeInk = Frozen(Luminance(accent.Dark) > 0.18 ? Colors.Black : Colors.White);
        }

        return (_badgeFill, _badgeInk);
    }

    private static Color Opaque(Color color) => Color.FromRgb(color.R, color.G, color.B);

    private static Brush FrozenBrush(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>A colour's relative luminance, 0 for black to 1 for white, as WCAG defines it.</summary>
    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
    }

    /// <summary>
    /// The largest rectangle of the image's shape that fits the box, centred in it.
    /// </summary>
    /// <remarks>
    /// An icon is square and fills the box exactly. A picture's thumbnail has the picture's
    /// shape, and so may an image the user chose; both were stretched to a square before,
    /// which squashed a landscape photo flat.
    /// </remarks>
    private static Rect Fit(ImageSource image, Rect box)
    {
        if (image.Width <= 0 || image.Height <= 0 || Math.Abs(image.Width - image.Height) < 0.01)
        {
            return box;
        }

        var scale = Math.Min(box.Width / image.Width, box.Height / image.Height);
        var width = image.Width * scale;
        var height = image.Height * scale;
        return new Rect(box.X + ((box.Width - width) / 2), box.Y + ((box.Height - height) / 2), width, height);
    }

    /// <summary>
    /// Draws a divider: a thin rounded bar down the middle of the slot.
    /// </summary>
    /// <remarks>
    /// Deliberately shorter than the slot, so it reads as a rule between groups rather than
    /// as a wall. It is drawn at the resting size and stays there while the wave passes —
    /// see <see cref="ApplyWave"/> — so the icons either side of it grow around a rule that
    /// holds still.
    /// </remarks>
    private void DrawSeparator(DrawingContext drawingContext)
    {
        var thickness = Math.Max(1.5, RestingSize * 0.055);
        var height = RestingSize * 0.62;

        drawingContext.DrawRoundedRectangle(
            SeparatorBrush,
            pen: null,
            new Rect(
                (RestingSize - thickness) / 2,
                (RestingSize - height) / 2,
                thickness,
                height),
            thickness / 2,
            thickness / 2);
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
