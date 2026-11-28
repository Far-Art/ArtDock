using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ArtDock.Views;

/// <summary>
/// A menu entry that answers the pointer across its whole row, not just its highlight.
/// </summary>
/// <remarks>
/// <para>
/// Reported on 2026-11-28: the pointer on an entry did not always light it, and a click there
/// often did nothing. The Fluent theme draws an entry's highlight inset from the entry's own
/// row, by 4 pixels at the sides and 1 at the top and bottom, and nothing else of the entry is
/// drawn — so nothing else of it is there to the pointer. Between any two entries, and down
/// both sides, the pointer was on the menu itself. WPF took the highlight away there, and the
/// click went to no entry. Measured, that was a sixth of the menu.
/// </para>
/// <para>
/// So an entry is hit anywhere in its row, the gap round its highlight included, and the
/// highlight is drawn as the theme draws it. Rows meet, so the pointer leaves one entry onto
/// the next. What is left over is the menu's own rim, as in Windows' own menus.
/// </para>
/// <para>
/// Styled as a menu entry is: the theme's style is looked up by an element's style key, which
/// is its own type unless told otherwise, and the theme has no style for this one.
/// </para>
/// </remarks>
public class MenuEntry : MenuItem
{
    static MenuEntry() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(MenuEntry), new FrameworkPropertyMetadata(typeof(MenuItem)));

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new Rect(RenderSize).Contains(hitTestParameters.HitPoint)
            ? new PointHitTestResult(this, hitTestParameters.HitPoint)
            : base.HitTestCore(hitTestParameters);
}
