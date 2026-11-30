using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ArtDock.Controls;

/// <summary>
/// A vertical stack whose children slide to their new places instead of jumping to them.
/// </summary>
/// <remarks>
/// <para>
/// For the pinned list, which reorders under the pointer while a row is being dragged. A row
/// that simply appeared in its new place would leave the reader to work out what had moved;
/// sliding says it. The dock does the same thing for the same reason — see
/// <see cref="DockItemVisual.MoveToSlot"/> — driving its slide from the render loop it is
/// already running, where this can hand the work to the animation system instead.
/// </para>
/// <para>
/// The slide is a render transform over a settled layout: every child is arranged at its real
/// place, and only its drawing is offset. That matters for more than tidiness — the drag
/// works out which row the pointer is over from arranged positions, so a row half way through
/// a slide must not move the answer.
/// </para>
/// <para>
/// A row that comes into a list already shown — a group's items as it opens, an item just added,
/// a row a search brings back — unfolds from under the row above it, sliding down to its place
/// as it fades in, so a group opening reads as the group letting out what it holds. Not the rows
/// of a list being shown for the first time, which are simply there. Neither the slides nor the
/// unfolding happen while Windows' animations are off.
/// </para>
/// </remarks>
internal sealed class AnimatedRowPanel : Panel
{
    /// <summary>
    /// How long a row takes to reach its new place.
    /// </summary>
    /// <remarks>
    /// Short enough to keep up with a pointer crossing rows quickly, long enough to be seen
    /// as movement rather than as a jump.
    /// </remarks>
    public const double SlideMs = 160;

    /// <summary>
    /// How long a group takes to open or close: the rows below moving to make room or to close
    /// it, and its items unfolding or folding away — the folding the settings dialog's own
    /// (<c>SettingsWindow.Fold</c>), since the rows it folds are still in the list until it is done.
    /// </summary>
    /// <remarks>
    /// Longer, and eased at both ends, where <see cref="SlideMs"/> is quick and eased out: that
    /// one keeps up with a pointer, and on a group opening it was over in a few frames — done
    /// before it was seen, which read as no animation at all.
    /// </remarks>
    public const double OpenCloseMs = 280;

    /// <summary>Until when the rows move at <see cref="OpenCloseMs"/>; see <see cref="Unhurry"/>.</summary>
    private DateTime _unhurriedUntil;

    /// <summary>Until when the rows take their new places without moving to them; see <see cref="Settle"/>.</summary>
    private DateTime _settlingUntil;

    /// <summary>Where each child was last arranged, so a change can be animated from it.</summary>
    private readonly Dictionary<UIElement, double> _arrangedAt = [];

    /// <summary>Whether the panel has been arranged with rows in it, after which a new row is one that has come in.</summary>
    private bool _settled;

    /// <summary>Whether to move anything at all: not while Windows' animations are off.</summary>
    private static bool Animates => SystemParameters.ClientAreaAnimation;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Height is whatever the rows want; width is the panel's, so a row fills it and can
        // be grabbed anywhere along its length.
        var forChild = new Size(availableSize.Width, double.PositiveInfinity);

        var widest = 0d;
        var total = 0d;

        foreach (UIElement child in InternalChildren)
        {
            child.Measure(forChild);
            widest = Math.Max(widest, child.DesiredSize.Width);
            total += child.DesiredSize.Height;
        }

        return new Size(double.IsInfinity(availableSize.Width) ? widest : availableSize.Width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0d;

        // Where the nearest row above that was already here now stands: what a new row unfolds
        // from. The top of the list for one with none above it.
        var from = 0d;

        foreach (UIElement child in InternalChildren)
        {
            var height = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, finalSize.Width, height));

            if (_arrangedAt.ContainsKey(child))
            {
                SlideFromPrevious(child, y);
                from = y;
            }
            else
            {
                _arrangedAt[child] = y;
                if (_settled)
                {
                    Unfold(child, from - y);
                }
            }

            y += height;
        }

        ForgetDepartedChildren();
        _settled |= InternalChildren.Count > 0;

        return finalSize;
    }

    /// <summary>
    /// Has the rows move at a group's pace (<see cref="OpenCloseMs"/>) for the layout the change
    /// about to be made brings — a group opening or closing — and at <see cref="SlideMs"/> again
    /// after it.
    /// </summary>
    public void Unhurry() => _unhurriedUntil = DateTime.UtcNow.AddMilliseconds(100);

    /// <summary>
    /// Has the rows take the places the change about to be made gives them without sliding there:
    /// for a change whose movement has been drawn already — a group folded shut, its rows below
    /// already moved up to where they now belong.
    /// </summary>
    public void Settle() => _settlingUntil = DateTime.UtcNow.AddMilliseconds(100);

    /// <summary>How long, and how eased, a row's move is now.</summary>
    private (TimeSpan Duration, IEasingFunction Ease) Motion() =>
        DateTime.UtcNow < _unhurriedUntil
            ? (TimeSpan.FromMilliseconds(OpenCloseMs), new CubicEase { EasingMode = EasingMode.EaseInOut })
            : (TimeSpan.FromMilliseconds(SlideMs), new CubicEase { EasingMode = EasingMode.EaseOut });

    /// <summary>Starts a child sliding from where it used to be to where it now is.</summary>
    private void SlideFromPrevious(UIElement child, double arrangedAt)
    {
        var known = _arrangedAt.TryGetValue(child, out var previous);
        _arrangedAt[child] = arrangedAt;

        if (!known || Math.Abs(previous - arrangedAt) < 0.5 || !Animates || DateTime.UtcNow < _settlingUntil)
        {
            return;
        }

        if (child.RenderTransform is not TranslateTransform slide || slide.IsFrozen)
        {
            slide = new TranslateTransform();
            child.RenderTransform = slide;
        }

        // From the old position to none at all. Stated outright rather than left to the
        // property's current value, which a previous slide may still be holding.
        var (duration, ease) = Motion();
        slide.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(previous - arrangedAt, 0, duration) { EasingFunction = ease });
    }

    /// <summary>
    /// Brings a row that has just come in down from under the row above it, fading in — the
    /// fade let go of once it is done (<see cref="FillBehavior.Stop"/>), so whatever the row's
    /// style says of its opacity, a dragged row's dimming, holds again.
    /// </summary>
    private void Unfold(UIElement child, double offset)
    {
        if (!Animates)
        {
            return;
        }

        if (child.RenderTransform is not TranslateTransform slide || slide.IsFrozen)
        {
            slide = new TranslateTransform();
            child.RenderTransform = slide;
        }

        // Under the rows already there while it moves, so it comes out from beneath the row
        // above rather than being drawn across it.
        SetZIndex(child, -1);

        var (duration, ease) = Motion();
        var down = new DoubleAnimation(offset, 0, duration) { EasingFunction = ease };
        down.Completed += (_, _) => child.ClearValue(ZIndexProperty);
        slide.BeginAnimation(TranslateTransform.YProperty, down);
        child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private void ForgetDepartedChildren()
    {
        if (_arrangedAt.Count <= InternalChildren.Count)
        {
            return;
        }

        var live = new HashSet<UIElement>();
        foreach (UIElement child in InternalChildren)
        {
            live.Add(child);
        }

        foreach (var gone in _arrangedAt.Keys.Where(child => !live.Contains(child)).ToList())
        {
            _arrangedAt.Remove(gone);
        }
    }
}
