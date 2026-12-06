using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ArtDock.Dock;
using ArtDock.Interop;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// Puts the app's context menus on the acrylic Windows' own menus have: a blur of what is
/// behind them, at the menu's own lightness.
/// </summary>
/// <remarks>
/// <para>
/// Asked for on 2026-11-28. A menu's window is a see-through WPF one, and nothing composes a
/// material behind one of those — the reason the bar's blur and the open group's are sheets of
/// their own, straight under the window they are for (<see cref="BackdropWindow"/>). A menu
/// gets the same: a sheet under its window, cut to the menu's own rounded shape, drawing the
/// material, and the menu's plain ground taken away so the sheet shows. Its rim and
/// everything on it stay the theme's.
/// </para>
/// <para>
/// Its shadow is the sheet's too. The theme casts a menu's shadow from what the menu has
/// drawn, and with its ground taken away that is the lettering and the rim: no shadow to
/// speak of, reported the day the rest was done, and a smudge under each entry. So the
/// theme's shadow is taken off with the ground, and the sheet draws one round the shape, as it
/// does round the bar — in a shape of a menu's own (<see cref="BarShadow.Menu"/>), close to
/// what the theme cast: the bar's, made to fall below a wide low bar, left a menu with next to
/// none at its sides.
/// </para>
/// <para>
/// The material took three tries the same day, each seen on the screen. Mica, which was asked
/// for by name — the wallpaper under the theme's tint, as the dialogs have — was missed for
/// what it leaves out: nothing of what is under the menu shows in it. The open group's recipe,
/// a bare blur under the menu's ground part see-through, showed it, but lighter than the
/// menus on Windows' taskbar, and for a frame or two as a pale plate with nothing on it: the
/// sheet reaches the screen before WPF's drawing does, and the tint was WPF's. So the sheet
/// draws the whole of it, tint and all, by the recipe Windows' own menus are made with
/// (<see cref="TaskbarMaterial.Flyout"/>) — what arrives first is then the menu's ground as it
/// will stay.
/// </para>
/// <para>
/// And the sheet follows the menu, frame by frame, for as long as the menu is up
/// (<see cref="Follow"/>). A menu does not appear where it stands: the theme slides it in and
/// fades it, and fades it out again as it closes. A sheet drawn once, where the menu would
/// come to rest, stood there whole from the first frame with the menu still arriving on it,
/// and stayed whole while the menu faded away — reported as the menus jumping, and as the
/// wrong size and place as they appear. What the sheet is given each frame is where the
/// menu's border is drawn just then and how much of it shows, read off the menu itself, so
/// whatever the theme does to it the sheet does too.
/// </para>
/// <para>
/// Done from outside, by class handlers, for every menu and every submenu in the app — the
/// dock's, the tray's, the open group's, the dialogs' — so none of them has to ask. Where the
/// blur is not to be had the menu keeps the theme's ground: under <c>No GPU</c>, with Windows'
/// transparency effects off, under a contrast theme, and on a machine whose compositor will
/// not make the sheet.
/// </para>
/// </remarks>
public static class MenuMaterial
{
    /// <summary>The theme's ground for a menu, by its resource key: read for whether the theme is the dark one.</summary>
    private const string GroundKey = "ContextMenuBackground";

    /// <summary>
    /// A menu that is up on the material: what its sheet needs each frame, and what of the
    /// theme's was taken off it, to be put back as it closes.
    /// </summary>
    private sealed record Covered(
        Border Border, BackdropWindow Sheet, nint Window, NativeMethods.NativeRect Display, double Scale,
        IReadOnlyList<UIElement> Unshadowed);

    /// <summary>The sheets not under a menu just now, kept: making one takes long enough to see.</summary>
    private static readonly Stack<BackdropWindow> Spare = new();

    /// <summary>The menus up on the material, by the menu or the item whose submenu it is.</summary>
    private static readonly Dictionary<object, Covered> Up = [];

    /// <summary>True while the sheets are following their menus by WPF's frames.</summary>
    private static bool _following;

    /// <summary>True once a sheet could not be made, after which none is tried.</summary>
    private static bool _unavailable;

    /// <summary>Has every menu opened from here on come up on the material. Once, at the start.</summary>
    public static void Register()
    {
        EventManager.RegisterClassHandler(
            typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(OnMenuOpened));
        EventManager.RegisterClassHandler(
            typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler(OnMenuClosed));
        EventManager.RegisterClassHandler(
            typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler(OnSubmenuOpened));
        EventManager.RegisterClassHandler(
            typeof(MenuItem), MenuItem.SubmenuClosedEvent, new RoutedEventHandler(OnSubmenuClosed));
    }

    /// <summary>
    /// Whether menus are on the material as things stand: not while the app draws without the
    /// graphics card, nor while Windows has its own transparency off or a contrast theme on.
    /// </summary>
    public static bool Wanted =>
        !_unavailable && !SoftwareRendering.IsOn && TransparencyEffects.Enabled && !SystemParameters.HighContrast;

    /// <summary>
    /// The material for a menu whose ground the theme paints in <paramref name="themes"/>:
    /// Windows' acrylic for the light theme or the dark, whichever that ground is.
    /// </summary>
    public static TaskbarMaterial MaterialFor(Color themes) =>
        TaskbarMaterial.Flyout(light: BarPalette.Lightness(themes) > 0.5);

    /// <summary>
    /// How much of an element shows, 0 to 1, as it is drawn just now: its own opacity and that
    /// of everything it stands in — a menu fading in or out is faded by its window's root.
    /// </summary>
    public static double Shown(Visual element)
    {
        var shown = 1.0;
        for (DependencyObject? at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement drawn)
            {
                shown *= drawn.Opacity;
            }
        }

        return Math.Clamp(shown, 0, 1);
    }

    private static void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || Cover(menu, menu, "Border"))
        {
            return;
        }

        // Not laid out yet: once it is.
        menu.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (menu.IsOpen)
            {
                Cover(menu, menu, "Border");
            }
        });
    }

    private static void OnMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            Uncover(menu);
        }
    }

    private static void OnSubmenuOpened(object sender, RoutedEventArgs e)
    {
        // The event bubbles up through every item above the one whose submenu opened.
        if (sender is MenuItem item && ReferenceEquals(e.OriginalSource, item))
        {
            // Once the submenu's window is up and laid out, which it is not yet.
            item.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (item.IsSubmenuOpen)
                {
                    Cover(item, item, "SubmenuBorder");
                }
            });
        }
    }

    private static void OnSubmenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && ReferenceEquals(e.OriginalSource, item))
        {
            Uncover(item);
        }
    }

    /// <summary>
    /// Puts a sheet under a menu that has just opened, and takes the menu's own ground away —
    /// or leaves the menu as the theme made it, where the material is not to be had.
    /// </summary>
    /// <param name="key">What the sheet is kept under: the menu, or the item whose submenu it is.</param>
    /// <param name="owner">The control whose template holds the menu's border.</param>
    /// <param name="borderName">The border's name in the theme's template.</param>
    /// <returns>False when the menu is not on the screen and laid out yet, and it is worth asking again.</returns>
    /// <summary>
    /// The ground a menu keeps on the material: the theme's, as faint as a pixel can be and
    /// still be the menu's to Windows rather than clear through to what is behind it.
    /// </summary>
    public static SolidColorBrush GroundOnMaterial(Color themes)
    {
        var faint = new SolidColorBrush(Color.FromArgb(1, themes.R, themes.G, themes.B));
        faint.Freeze();
        return faint;
    }

    private static bool Cover(object key, Control owner, string borderName)
    {
        if (owner.Template?.FindName(borderName, owner) is not Border border
            || PresentationSource.FromVisual(border) is not HwndSource { CompositionTarget: { } target } source
            || border.ActualWidth <= 0 || border.ActualHeight <= 0)
        {
            return false;
        }

        if (Up.ContainsKey(key))
        {
            return true;
        }

        if (!Wanted
            || border.TryFindResource(GroundKey) is not SolidColorBrush themes
            || MonitorDpi.DisplayOfWindow(source.Handle) is not { } display
            || Sheet() is not { } sheet)
        {
            // The theme's own ground, in case this menu had the material the last time it opened.
            border.ClearValue(Border.BackgroundProperty);
            return true;
        }

        // The sheet's window is the whole display, as the open group's is, so it is placed once
        // and only the shape in it is the menu's; straight under the menu's own window. A pixel
        // short of the display all round, not to be taken for a full-screen program.
        display = BackdropWindow.ShortOfFullScreen(display);
        var covered = new Covered(
            border, sheet, source.Handle, display, target.TransformToDevice.M11, ThemesShadows(border));
        sheet.Material = MaterialFor(themes.Color);

        // The menu's owner's, as the menu is, so the two are moved together and never apart: a
        // submenu coming up lifts the menu's owner and all it has (BackdropWindow.SetOwner).
        sheet.SetOwner(WindowsApi.GetWindow(source.Handle, WindowsApi.GW_OWNER));
        sheet.Cover(display.Left, display.Top, display.Right - display.Left, display.Bottom - display.Top, source.Handle);
        Follow(covered);

        if (!sheet.DrawsMaterial)
        {
            // This compositor will not build the material: the theme's ground, and no sheet.
            sheet.Hide();
            sheet.SetOwner(0);
            Spare.Push(sheet);
            border.ClearValue(Border.BackgroundProperty);
            return true;
        }

        // The sheet first, the ground after: it reaches the screen sooner than WPF's drawing
        // does, so the menu is never seen with neither. Not quite clear, though: a menu's window
        // is a see-through one, and Windows hands the mouse to whatever is behind any pixel of it
        // left wholly clear. A clear ground left the menu there only where its lettering was, so
        // an entry lit and went out as the pointer crossed its words, and a click between them
        // went to the desktop and closed the menu (reported 2026-11-28). The faintest trace of the
        // theme's own ground keeps every pixel the menu's, and shows nothing on the material.
        border.Background = GroundOnMaterial(themes.Color);

        // And the theme's shadow, which without the ground is the lettering's. The sheet casts
        // the menu's.
        foreach (var element in covered.Unshadowed)
        {
            element.Effect = null;
        }

        Up[key] = covered;
        if (!_following)
        {
            _following = true;
            CompositionTarget.Rendering += OnRendering;
        }

        return true;
    }

    private static void Uncover(object key)
    {
        if (!Up.Remove(key, out var covered))
        {
            return;
        }

        // Nobody's again before it is kept: Windows destroys what a window owns with it, and the
        // dialog the menu was from may close next.
        covered.Sheet.Hide();
        covered.Sheet.SetOwner(0);
        if (covered.Sheet.IsAlive)
        {
            Spare.Push(covered.Sheet);
        }
        else
        {
            covered.Sheet.Dispose();
        }

        // The menu as the theme made it, for the next time it opens: it may not be on the
        // material then.
        covered.Border.ClearValue(Border.BackgroundProperty);
        foreach (var element in covered.Unshadowed)
        {
            element.ClearValue(UIElement.EffectProperty);
        }

        // Nothing is asked of WPF's frames with no menu up: a handler there keeps it drawing.
        if (Up.Count == 0 && _following)
        {
            _following = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        foreach (var covered in Up.Values)
        {
            Follow(covered);
        }
    }

    /// <summary>
    /// Draws a menu's sheet where the menu's border is drawn just now, and as much of it as
    /// shows: its place with whatever is moving it, cut off where its window ends as the menu
    /// itself is, and its opacity with whatever is fading it.
    /// </summary>
    private static void Follow(Covered covered)
    {
        var border = covered.Border;
        if (ScreenSpace.ToScreen(border, new Point(0, 0)) is not { } near
            || ScreenSpace.ToScreen(border, new Point(border.ActualWidth, border.ActualHeight)) is not { } far
            || !NativeMethods.GetWindowRect(covered.Window, out var window))
        {
            // Its window gone from under it: nothing of the sheet, until the menu says it has closed.
            covered.Sheet.DrawSheet(0, 0, 0, 0, 0, covered.Scale, 0);
            return;
        }

        var shown = new Rect(near, far);
        shown.Intersect(new Rect(window.Left, window.Top, window.Right - window.Left, window.Bottom - window.Top));
        if (shown.IsEmpty)
        {
            covered.Sheet.DrawSheet(0, 0, 0, 0, 0, covered.Scale, 0);
            return;
        }

        // Still straight under its menu: a menu is restacked with the window it belongs to, and
        // the sheet is not (BackdropWindow.KeepUnder). Asked every frame; a call only when moved.
        covered.Sheet.KeepUnder(covered.Window);

        covered.Sheet.DrawSheet(
            shown.Left - covered.Display.Left, shown.Top - covered.Display.Top, shown.Width, shown.Height,
            border.CornerRadius.TopLeft * covered.Scale, covered.Scale, Shown(border));
    }

    /// <summary>
    /// What the theme casts a menu's shadow from: the border, or whatever it stands in, up to
    /// the root of the menu's window.
    /// </summary>
    private static IReadOnlyList<UIElement> ThemesShadows(Visual border)
    {
        var found = new List<UIElement>();
        for (DependencyObject? at = border; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is UIElement { Effect: DropShadowEffect } casting)
            {
                found.Add(casting);
            }
        }

        return found;
    }

    /// <summary>A sheet for a menu: a spare one, or a new one; null where none can be made.</summary>
    private static BackdropWindow? Sheet()
    {
        // Not one gone with an owner it was lent to, should one ever be.
        while (Spare.TryPop(out var spare))
        {
            if (spare.IsAlive)
            {
                return spare;
            }

            spare.Dispose();
        }

        try
        {
            // No wash: the material is the whole of it. And the menu's shadow round it, whole.
            var sheet = new BackdropWindow(Colors.Transparent, shadow: true, shadowAs: BarShadow.Menu);
            sheet.SetShadowStrength(BarShadow.CardStrongest / BarShadow.Strongest);
            if (sheet.DrawsBar)
            {
                return sheet;
            }

            sheet.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No window to be had.
        }

        _unavailable = true;
        return null;
    }
}
