using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ArtDock.Localization;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// The apps a file on the dock is set to open with (<see cref="PinnedAppSetting.OpenWith"/>), as
/// round buttons on a half circle over its icon — the first at the left — to choose which opens it.
/// </summary>
/// <remarks>
/// <para>
/// A WPF popup hung off <see cref="MenuHost"/>, as an open group is, for the reason a menu is: the
/// dock never takes the foreground, and a popup that is not in the foreground's window is not told
/// of a click outside it. It closes as a menu does — a click anywhere else, Escape, or a choice.
/// </para>
/// <para>
/// The buttons come out of the icon and go back into it: each starts on the icon's middle, small
/// and clear, and eases out to its place on the arc, a little after the one before; closing, they
/// all ease back in and fade. At once under reduced motion. The arc is centred on the icon and
/// wide enough to clear it, so no button covers the file it opens.
/// </para>
/// <para>
/// A name over the arc says which app the pointer, or the keys, are on: one line of text per app,
/// stacked, so the label is as wide as the widest from the start and one name cross-fades into the
/// next rather than the label changing size under it.
/// </para>
/// </remarks>
public sealed class OpenWithFan
{
    /// <summary>Each button's side, in DIPs.</summary>
    public const double ButtonSize = 52;

    /// <summary>The app's icon on its button, in DIPs.</summary>
    private const double IconSize = 32;

    /// <summary>The clear room between the file's icon and the buttons round it, in DIPs.</summary>
    private const double Gap = 10;

    /// <summary>How far apart the buttons stand on the arc, in degrees round it: three take the middle two thirds of the half, and more stand closer (<see cref="SpreadFor"/>).</summary>
    public const double SpreadDegrees = 60;

    /// <summary>
    /// How much wider than tall the arc is: an oval's top half, the buttons at the sides further
    /// out than the one at the top is up. Asked for on 2026-12-05, in place of a half circle.
    /// </summary>
    public const double Oval = 1.4;

    /// <summary>Room round everything for the buttons' shadows, in DIPs.</summary>
    private const double ShadowRoom = 14;

    /// <summary>The name's label: its height, the gap under it, and the most it is wide, in DIPs.</summary>
    private const double CaptionHeight = 28;

    private const double CaptionGap = 8;

    private const double CaptionMostWidth = 260;

    /// <summary>How long the buttons take to fly out of the icon's middle, each, easing to a stop.</summary>
    public const double OpenMs = 320;

    /// <summary>How long after the one before each button sets out.</summary>
    private const double StaggerMs = 30;

    /// <summary>How much of its way out a button takes to come in, from clear: it is seen flying, not arriving.</summary>
    private const double ShowBy = 0.35;

    /// <summary>How long the buttons take to fly back into the icon's middle.</summary>
    public const double CloseMs = 200;

    /// <summary>How much of its way back a button has gone before it starts to fade.</summary>
    private const double FadeFrom = 0.4;

    /// <summary>How the name fades in, and out, as one gives way to another — as the dock's labels do.</summary>
    private const double NameInMs = 120;

    private const double NameOutMs = 160;

    /// <summary>How small a button is on the icon's middle, before it has come out.</summary>
    private const double StartScale = 0.3;

    /// <summary>The way out: CSS's ease-out cubic, fast off the icon and settling into place.</summary>
    private static readonly SplineEase OutPace = new(new KeySpline(0.33, 1, 0.68, 1));

    /// <summary>The way back: its ease-in, gathering speed into the icon.</summary>
    private static readonly SplineEase BackPace = new(new KeySpline(0.32, 0, 0.67, 0));

    private readonly Popup _popup;

    private readonly bool _animate;

    private readonly IReadOnlyList<OpenWithApp> _apps;

    private readonly List<Button> _buttons = [];

    /// <summary>Each button's place on the arc, from the arc's middle, in DIPs.</summary>
    private readonly IReadOnlyList<Vector> _offsets;

    /// <summary>The label's lines: <em>Open with</em> first, then one per app.</summary>
    private readonly List<TextBlock> _names = [];

    private readonly Border _caption;

    /// <summary>The line showing, by its place in <see cref="_names"/>.</summary>
    private int _named;

    /// <summary>The button the pointer is on, or −1.</summary>
    private int _hovered = -1;

    /// <summary>Whether the keys have been used, after which the name follows the keyboard's button too.</summary>
    private bool _keysUsed;

    private bool _closing;

    /// <param name="apps">The apps, in order, with their icons: two to four.</param>
    /// <param name="iconSize">The side of the file's icon on the dock as it is held, in DIPs: the arc clears it.</param>
    /// <param name="animate">Whether the buttons come out of the icon and go back, or simply appear and go.</param>
    /// <param name="fromKeys">Whether it was opened from the keyboard, when the name follows the keyboard's button from the start.</param>
    /// <param name="floor">How far below the icon's middle the bar's top is, in DIPs: the buttons stand clear above it (<see cref="Arrange"/>).</param>
    public OpenWithFan(
        IReadOnlyList<(OpenWithApp App, ImageSource? Icon)> apps,
        double iconSize,
        bool animate,
        bool fromKeys = false,
        double floor = double.PositiveInfinity)
    {
        _apps = [.. apps.Select(entry => entry.App)];
        _animate = animate;
        _keysUsed = fromKeys;

        _offsets = Arrange(apps.Count, iconSize, floor);

        // The frame: the arc's middle on the icon's, the buttons round it, the name over them.
        var half = (ButtonSize / 2) + ShadowRoom;
        var reach = _offsets.Count == 0 ? 0 : _offsets.Max(offset => Math.Abs(offset.X));
        var width = Math.Max(2 * (reach + half), CaptionMostWidth + (2 * ShadowRoom));
        var buttonsTop = _offsets.Count == 0 ? 0 : _offsets.Min(offset => offset.Y) - (ButtonSize / 2);
        var buttonsBottom = _offsets.Count == 0 ? 0 : _offsets.Max(offset => offset.Y) + (ButtonSize / 2);

        // Down over the whole of the icon, so a click on it is a click on the fan (below).
        BelowMiddle = Math.Max(buttonsBottom, iconSize / 2) + ShadowRoom;
        var top = buttonsTop - CaptionGap - CaptionHeight - ShadowRoom;
        var middle = new Point(width / 2, -top);

        var stage = new Canvas { Width = width, Height = BelowMiddle - top };

        // The file's own icon, under the fan, takes a click as the fan's: it folds the fan back into
        // it, as a second click on an open group's icon closes it. Alpha 1, not clear: a see-through
        // window lets the pointer through wherever it is wholly clear.
        var onIcon = new Ellipse
        {
            Width = iconSize,
            Height = iconSize,
            Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
        };
        Canvas.SetLeft(onIcon, middle.X - (iconSize / 2));
        Canvas.SetTop(onIcon, middle.Y - (iconSize / 2));
        onIcon.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        stage.Children.Add(onIcon);

        // The name, over the arc, as wide as its widest line.
        var lines = new Grid();
        AddName(lines, Localizer.Get("OpenWith.Title"));
        foreach (var app in _apps)
        {
            AddName(lines, app.Name);
        }

        _names[0].Opacity = 1;
        _caption = new Border
        {
            Height = CaptionHeight,
            MaxWidth = CaptionMostWidth,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(CaptionHeight / 2),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = lines,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 10, ShadowDepth = 1.5, Direction = 270, Opacity = 0.18
            }
        };
        _caption.SetResourceReference(Border.BackgroundProperty, "ContextMenuBackground");
        _caption.SetResourceReference(Border.BorderBrushProperty, "ContextMenuBorderBrush");
        var captionRow = new Grid { Width = width, Children = { _caption } };
        Canvas.SetTop(captionRow, middle.Y + buttonsTop - CaptionGap - CaptionHeight);
        stage.Children.Add(captionRow);

        for (var i = 0; i < apps.Count; i++)
        {
            var button = MakeButton(i, apps[i].App, apps[i].Icon);
            Canvas.SetLeft(button, middle.X + _offsets[i].X - (ButtonSize / 2));
            Canvas.SetTop(button, middle.Y + _offsets[i].Y - (ButtonSize / 2));
            stage.Children.Add(button);
            _buttons.Add(button);

            // On the icon's middle, small and clear, from the first frame drawn: the popup can be
            // drawn once before it says it is open.
            if (animate)
            {
                var (move, scale) = Transforms(button);
                move.X = -_offsets[i].X;
                move.Y = -_offsets[i].Y;
                scale.ScaleX = scale.ScaleY = StartScale;
                button.Opacity = 0;
            }
        }

        if (animate)
        {
            _caption.Opacity = 0;
        }

        stage.PreviewKeyDown += OnKey;

        // A popup is a tree of its own and inherits nothing from the windows around it, so it is
        // given the language's reading direction here, as a menu is (MenuHost).
        stage.FlowDirection = Localizer.FlowDirection;
        AutomationProperties.SetName(stage, Localizer.Get("OpenWith.Title"));

        _popup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.None,
            Child = stage
        };

        _popup.Opened += (_, _) =>
        {
            UnfoldOnceShown();
            _popup.Dispatcher.InvokeAsync(
                () =>
                {
                    if (_buttons.Count > 0)
                    {
                        _buttons[0].Focus();
                    }

                    ShowName();
                },
                System.Windows.Threading.DispatcherPriority.Input);
        };
        _popup.Closed += (_, _) =>
        {
            StopWaiting();
            Closed?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>How far the fan reaches below the middle of the file's icon, in DIPs: where its foot is placed.</summary>
    public double BelowMiddle { get; }

    /// <summary>The popup, for <see cref="MenuHost.ShowPopup"/> to place.</summary>
    public Popup Popup => _popup;

    /// <summary>Whether it is on screen.</summary>
    public bool IsOpen => _popup.IsOpen;

    /// <summary>Raised with the app chosen, once the fan has started to fold away.</summary>
    public event EventHandler<OpenWithApp>? Chosen;

    /// <summary>Raised once it has gone, however it went.</summary>
    public event EventHandler? Closed;

    /// <summary>
    /// Where each of <paramref name="count"/> buttons stands from the icon's middle, on the top of
    /// an oval <paramref name="radius"/> high and <see cref="Oval"/> times that to either side,
    /// the first at the left: <paramref name="spread"/> degrees apart round it about straight up —
    /// or, by default, as far apart as <see cref="SpreadFor"/> has them. Up is negative, as on the
    /// screen.
    /// </summary>
    public static IReadOnlyList<Vector> Offsets(int count, double radius, double? spread = null) =>
        Around(count, radius * Oval, radius, spread ?? SpreadFor(count));

    /// <summary>
    /// How far apart <paramref name="count"/> buttons stand round the oval, in degrees, with nothing
    /// in their way: <see cref="SpreadDegrees"/>, or closer for more than three, so the ones at the
    /// sides take no more of the half than three do — four at 60 would stand level with the icon's
    /// middle, on the bar.
    /// </summary>
    public static double SpreadFor(int count) =>
        count < 3 ? SpreadDegrees : Math.Min(SpreadDegrees, 2 * SpreadDegrees / (count - 1));

    /// <summary>
    /// Where each of <paramref name="count"/> buttons stands from the middle of an icon of side
    /// <paramref name="iconSize"/>: on the oval, <see cref="SpreadFor"/> apart — or, where the
    /// ones at the sides would come down onto the bar, whose top is <paramref name="floor"/> from
    /// the icon's middle (down is positive), closer together round it, so they stand clear above
    /// it, <see cref="FloorGap"/> up, and still on the oval. Never so close two touch: where the
    /// angles leave them closer, the oval is made larger till they are not (<see cref="LeastSpread"/>).
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-12-05: three at their 60 degrees put the two at the sides half on the dock.
    /// </remarks>
    public static IReadOnlyList<Vector> Arrange(int count, double iconSize, double floor = double.PositiveInfinity)
    {
        var spread = SpreadFor(count);
        var radius = RadiusFor(iconSize, count, spread);
        if (count > 1 && double.IsFinite(floor))
        {
            // The lowest a button can stand on an oval this high and keep its foot clear of the bar.
            var lift = ((ButtonSize / 2) + FloorGap - floor) / radius;
            var lowest = lift >= 1 ? 90 : Math.Asin(Math.Max(-1, lift)) * 180 / Math.PI;
            var outermost = 90 - (spread * (count - 1) / 2);
            if (outermost < lowest)
            {
                // Closer round the oval, to stand the ones at the sides that high — but never so
                // close two touch; then as high as those angles need to clear the icon, and higher
                // still, where they are as close as they may be, till the sides clear the bar. The
                // oval only grows, so buttons apart on it as it was are further apart on it now.
                spread = Math.Max(2 * (90 - lowest) / (count - 1), LeastSpread(count, radius));
                var side = (90 - (spread * (count - 1) / 2)) * Math.PI / 180;
                radius = Math.Max(
                    radius,
                    Math.Max(RadiusFor(iconSize, count, spread), ((ButtonSize / 2) + FloorGap - floor) / Math.Sin(side)));
            }
        }

        // Too close even so — many buttons round a small icon: the oval grows, as their room does.
        var closest = Closest(count, radius, spread);
        if (closest < ButtonSize + ButtonGap)
        {
            radius *= (ButtonSize + ButtonGap) / closest;
        }

        return Offsets(count, radius, spread);
    }

    /// <summary>The clear room the buttons keep above the bar, in DIPs.</summary>
    public const double FloorGap = 6;

    /// <summary>The clear room the buttons keep between each other, in DIPs.</summary>
    public const double ButtonGap = 4;

    /// <summary>The distance between the closest two of <paramref name="count"/> buttons <paramref name="spread"/> apart on an oval <paramref name="radius"/> high; infinite for one.</summary>
    private static double Closest(int count, double radius, double spread)
    {
        if (count < 2)
        {
            return double.PositiveInfinity;
        }

        var offsets = Offsets(count, radius, spread);
        return Enumerable.Range(1, count - 1).Min(i => (offsets[i] - offsets[i - 1]).Length);
    }

    /// <summary>
    /// The closest <paramref name="count"/> buttons can stand round an oval <paramref name="radius"/>
    /// high, in degrees, and keep <see cref="ButtonGap"/> between each other — no further apart than
    /// <see cref="SpreadFor"/>, beyond which the oval grows instead (<see cref="Arrange"/>): found by
    /// halving, the space between them growing as they are spread.
    /// </summary>
    public static double LeastSpread(int count, double radius)
    {
        if (count < 2)
        {
            return 0;
        }

        double low = 0, high = SpreadFor(count);
        if (Closest(count, radius, high) < ButtonSize + ButtonGap)
        {
            return high;
        }

        for (var step = 0; step < 30; step++)
        {
            var middle = (low + high) / 2;
            if (Closest(count, radius, middle) >= ButtonSize + ButtonGap)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;
    }

    private static IReadOnlyList<Vector> Around(int count, double across, double up, double spread)
    {
        var first = 90 + (spread * (count - 1) / 2);
        return
        [
            .. Enumerable.Range(0, Math.Max(0, count)).Select(i =>
            {
                var angle = (first - (spread * i)) * Math.PI / 180;
                return new Vector(across * Math.Cos(angle), -up * Math.Sin(angle));
            })
        ];
    }

    /// <summary>
    /// How high the oval reaches above the middle of an icon of side <paramref name="iconSize"/>,
    /// for <paramref name="count"/> buttons <paramref name="spread"/> degrees apart (by default
    /// <see cref="SpreadFor"/>): on a circle that high, each would stand past where the line out to
    /// it leaves the icon, by <see cref="Gap"/> and half a button — and the oval, as high and wider,
    /// only takes the ones at the sides further off. So none covers the icon.
    /// </summary>
    public static double RadiusFor(double iconSize, int count, double? spread = null)
    {
        var half = iconSize / 2;
        var leaves = Around(count, 1, 1, spread ?? SpreadFor(count))
            .Select(unit => half / Math.Max(Math.Abs(unit.X), Math.Abs(unit.Y)))
            .DefaultIfEmpty(half)
            .Max();

        return leaves + Gap + (ButtonSize / 2);
    }

    /// <summary>Folds the buttons back into the icon, and goes; at once under reduced motion.</summary>
    public void Close()
    {
        if (_closing || !_popup.IsOpen)
        {
            return;
        }

        _closing = true;
        if (!_animate)
        {
            _popup.IsOpen = false;
            return;
        }

        // Back into the icon's middle the way they came, seen most of the way and fading at the end.
        StopWaiting();
        var duration = TimeSpan.FromMilliseconds(CloseMs);
        var fadeFrom = TimeSpan.FromMilliseconds(CloseMs * FadeFrom);
        var fade = TimeSpan.FromMilliseconds(CloseMs * (1 - FadeFrom));
        for (var i = 0; i < _buttons.Count; i++)
        {
            var (move, scale) = Transforms(_buttons[i]);
            Animate(move, TranslateTransform.XProperty, -_offsets[i].X, duration, TimeSpan.Zero, BackPace);
            Animate(move, TranslateTransform.YProperty, -_offsets[i].Y, duration, TimeSpan.Zero, BackPace);
            Animate(scale, ScaleTransform.ScaleXProperty, StartScale, duration, TimeSpan.Zero, BackPace);
            Animate(scale, ScaleTransform.ScaleYProperty, StartScale, duration, TimeSpan.Zero, BackPace);
            Animate(_buttons[i], UIElement.OpacityProperty, 0, fade, fadeFrom, null);
        }

        var gone = new DoubleAnimation(0, duration) { EasingFunction = Smooth.Value };
        gone.Completed += (_, _) => _popup.IsOpen = false;
        _caption.BeginAnimation(UIElement.OpacityProperty, gone);
    }

    /// <summary>Takes it down at once.</summary>
    public void CloseNow()
    {
        _closing = true;
        _popup.IsOpen = false;
    }

    private void Choose(int index)
    {
        if (_closing || index < 0 || index >= _apps.Count)
        {
            return;
        }

        var app = _apps[index];
        Close();

        // Once the click is over, as a menu's entry runs once its menu has gone.
        _popup.Dispatcher.BeginInvoke(() => Chosen?.Invoke(this, app));
    }

    /// <summary>
    /// Waits for the fan to be on the screen, and then flies the buttons out (<see cref="Unfold"/>):
    /// a popup's window comes up a frame or more after it says it is open, and started at once,
    /// the first part of the way — the part off the icon — went by before any of it was seen.
    /// </summary>
    private void UnfoldOnceShown()
    {
        if (!_animate || _waiting)
        {
            return;
        }

        _waiting = true;
        _framesShown = 0;
        _frames = new Interop.DisplayFrames();
        CompositionTarget.Rendering += CountFrame;
    }

    /// <summary>Set while waiting for the fan to be on the screen.</summary>
    private bool _waiting;

    private int _framesShown;

    private Interop.DisplayFrames? _frames;

    /// <summary>The display's frames to wait: one for WPF to draw the fan, one for it to be shown.</summary>
    private const int FramesToShow = 2;

    private void CountFrame(object? sender, EventArgs e)
    {
        if (_frames?.IsNewFrame() != true || ++_framesShown < FramesToShow)
        {
            return;
        }

        StopWaiting();
        if (!_closing && _popup.IsOpen)
        {
            Unfold();
        }
    }

    private void StopWaiting()
    {
        if (_waiting)
        {
            _waiting = false;
            CompositionTarget.Rendering -= CountFrame;
        }
    }

    /// <summary>
    /// Flies the buttons out of the icon's middle to their places on the oval, each a little after
    /// the one before: small and clear on the icon, growing to their size on the way, and seen for
    /// most of it — they come in over its first part (<see cref="ShowBy"/>) — so they are seen to
    /// fly, not to arrive.
    /// </summary>
    private void Unfold()
    {
        var duration = TimeSpan.FromMilliseconds(OpenMs);
        var show = TimeSpan.FromMilliseconds(OpenMs * ShowBy);
        for (var i = 0; i < _buttons.Count; i++)
        {
            var (move, scale) = Transforms(_buttons[i]);
            var delay = TimeSpan.FromMilliseconds(StaggerMs * i);
            AnimateFrom(move, TranslateTransform.XProperty, -_offsets[i].X, 0, duration, delay, OutPace);
            AnimateFrom(move, TranslateTransform.YProperty, -_offsets[i].Y, 0, duration, delay, OutPace);
            AnimateFrom(scale, ScaleTransform.ScaleXProperty, StartScale, 1, duration, delay, OutPace);
            AnimateFrom(scale, ScaleTransform.ScaleYProperty, StartScale, 1, duration, delay, OutPace);
            AnimateFrom(_buttons[i], UIElement.OpacityProperty, 0, 1, show, delay, null);
        }

        // The name once the buttons are most of the way out, as the dock's labels fade in.
        AnimateFrom(
            _caption, UIElement.OpacityProperty, 0, 1, TimeSpan.FromMilliseconds(NameInMs),
            TimeSpan.FromMilliseconds(OpenMs * ShowBy), Smooth.Value);
    }

    private static (TranslateTransform Move, ScaleTransform Scale) Transforms(UIElement button)
    {
        var group = (TransformGroup)button.RenderTransform;
        return ((TranslateTransform)group.Children[1], (ScaleTransform)group.Children[0]);
    }

    private static void Animate(
        Animatable target, DependencyProperty property, double to, TimeSpan duration, TimeSpan delay, IEasingFunction? ease) =>
        target.BeginAnimation(property, new DoubleAnimation(to, duration) { BeginTime = delay, EasingFunction = ease });

    private static void Animate(
        UIElement target, DependencyProperty property, double to, TimeSpan duration, TimeSpan delay, IEasingFunction? ease) =>
        target.BeginAnimation(property, new DoubleAnimation(to, duration) { BeginTime = delay, EasingFunction = ease });

    /// <summary>
    /// The same, from a value the property holds until the delay is up: an animation waiting to
    /// begin leaves its property as it was, which would show the button in its place, whole, first.
    /// </summary>
    private static void AnimateFrom(
        Animatable target, DependencyProperty property, double from, double to, TimeSpan duration, TimeSpan delay, IEasingFunction? ease)
    {
        target.SetValue(property, from);
        target.BeginAnimation(property, new DoubleAnimation(from, to, duration) { BeginTime = delay, EasingFunction = ease });
    }

    private static void AnimateFrom(
        UIElement target, DependencyProperty property, double from, double to, TimeSpan duration, TimeSpan delay, IEasingFunction? ease)
    {
        target.SetValue(property, from);
        target.BeginAnimation(property, new DoubleAnimation(from, to, duration) { BeginTime = delay, EasingFunction = ease });
    }

    private Button MakeButton(int index, OpenWithApp app, ImageSource? icon)
    {
        FrameworkElement face;
        if (icon is not null)
        {
            var image = new Image { Source = icon, Width = IconSize, Height = IconSize };

            // Shrunk from twice the size or more; the default filter does that by skipping pixels.
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            face = image;
        }
        else
        {
            // No icon to be had: the symbol the menus give apps.
            var glyph = MenuIcons.Glyph(MenuGlyph.Apps);
            glyph.FontSize = 20;
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            face = glyph;
        }

        var button = new Button
        {
            Template = ButtonTemplate.Value,
            FocusVisualStyle = FocusRing.Value,
            Width = ButtonSize,
            Height = ButtonSize,
            Content = face,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup
            {
                Children = { new ScaleTransform(1, 1), new TranslateTransform(0, 0) }
            }
        };
        AutomationProperties.SetName(button, app.Name);

        button.Click += (_, _) => Choose(index);
        button.MouseEnter += (_, _) =>
        {
            _hovered = index;
            ShowName();
        };
        button.MouseLeave += (_, _) =>
        {
            if (_hovered == index)
            {
                _hovered = -1;
                ShowName();
            }
        };
        button.GotKeyboardFocus += (_, _) => ShowName();
        return button;
    }

    private void AddName(Grid lines, string text)
    {
        var line = new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = 0
        };
        line.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        lines.Children.Add(line);
        _names.Add(line);
    }

    /// <summary>
    /// Names the app the pointer is on — or, once the keys are used, the one they are on — or says
    /// <em>Open with</em>, cross-fading from the name shown before.
    /// </summary>
    private void ShowName()
    {
        var focused = _keysUsed ? _buttons.FindIndex(button => button.IsKeyboardFocused) : -1;
        var app = _hovered >= 0 ? _hovered : focused;
        var line = app + 1;
        if (line == _named)
        {
            return;
        }

        var instant = !_animate;
        Fade(_names[_named], 0, instant ? 0 : NameOutMs);
        Fade(_names[line], 1, instant ? 0 : NameInMs);
        _named = line;
    }

    private static void Fade(UIElement line, double to, double ms)
    {
        if (ms <= 0)
        {
            line.BeginAnimation(UIElement.OpacityProperty, null);
            line.Opacity = to;
            return;
        }

        line.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Smooth.Value });
    }

    /// <summary>The keys: along the arc with the arrows, a number for its app, Enter or Space to open, Escape to go.</summary>
    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var at = _buttons.FindIndex(button => button.IsKeyboardFocused);
        var backwards = Localizer.FlowDirection == FlowDirection.RightToLeft;
        switch (key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                return;
            case Key.Left or Key.Up:
            case Key.Right or Key.Down:
            {
                e.Handled = true;
                _keysUsed = true;
                var step = key is Key.Left or Key.Up ? -1 : 1;
                if (backwards && key is Key.Left or Key.Right)
                {
                    step = -step;
                }

                var to = at < 0 ? 0 : Math.Clamp(at + step, 0, _buttons.Count - 1);
                _buttons[to].Focus();
                ShowName();
                return;
            }
            case Key.Enter or Key.Space when at >= 0:
                e.Handled = true;
                Choose(at);
                return;
        }

        if (key is >= Key.D1 and <= Key.D9)
        {
            e.Handled = true;
            Choose(key - Key.D1);
        }
        else if (key is >= Key.NumPad1 and <= Key.NumPad9)
        {
            e.Handled = true;
            Choose(key - Key.NumPad1);
        }
    }

    /// <summary>The labels' smoothstep, as the dock fades its own.</summary>
    private static readonly Lazy<IEasingFunction> Smooth = new(() => new SmoothStep());

    private sealed class SmoothStep : IEasingFunction
    {
        public double Ease(double t) => t * t * (3 - (2 * t));
    }

    /// <summary>A cubic Bézier's pace, as CSS gives one, for an animation's easing.</summary>
    private sealed class SplineEase(KeySpline spline) : IEasingFunction
    {
        public double Ease(double t) => spline.GetSplineProgress(t);
    }

    /// <summary>
    /// A button: a disc in a menu's ground and rim with a soft shadow, the app's icon on it, lit in
    /// the theme's subtle fills under the pointer and while pressed, as a flyout's entries are.
    /// </summary>
    private static readonly Lazy<ControlTemplate> ButtonTemplate = new(() => (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate
            xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            TargetType="Button">
            <Grid>
                <Ellipse
                    Fill="{DynamicResource ContextMenuBackground}"
                    Stroke="{DynamicResource ContextMenuBorderBrush}"
                    StrokeThickness="1">
                    <Ellipse.Effect>
                        <DropShadowEffect BlurRadius="12" ShadowDepth="2" Direction="270" Opacity="0.22" />
                    </Ellipse.Effect>
                </Ellipse>
                <Ellipse x:Name="Face" Margin="1" Fill="Transparent" />
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
            </Grid>
            <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Face" Property="Fill" Value="{DynamicResource SubtleFillColorSecondaryBrush}" />
                </Trigger>
                <Trigger Property="IsPressed" Value="True">
                    <Setter TargetName="Face" Property="Fill" Value="{DynamicResource SubtleFillColorTertiaryBrush}" />
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """));

    /// <summary>The keys' ring, round the disc rather than the square the theme draws — only once the keys are used, as WPF draws any.</summary>
    private static readonly Lazy<Style> FocusRing = new(() => (Style)XamlReader.Parse("""
        <Style
            xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Setter Property="Control.Template">
                <Setter.Value>
                    <ControlTemplate>
                        <Ellipse Margin="-3" Stroke="{DynamicResource FocusStrokeColorOuterBrush}" StrokeThickness="2" />
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """));
}
