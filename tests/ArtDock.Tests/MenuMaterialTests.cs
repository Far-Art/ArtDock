using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ArtDock.Dock;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Holds a menu's material to the theme the menu is in and to Windows' own values for it, and
/// the reading of how much of a menu shows, which its sheet follows.
/// </summary>
/// <remarks>
/// What a menu looks like on the screen — the material under it, cut to its shape, arriving
/// with it — is for the eye. What can be held here is which material it is given, and what the
/// sheet is told of a menu that is fading.
/// </remarks>
public class MenuMaterialTests
{
    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure?.Throw();
    }

    [Fact]
    public void AMenuOnADarkGround_GetsTheDarkMaterial_AndOnALightOneTheLight()
    {
        Assert.Equal(TaskbarMaterial.Flyout(light: false), MenuMaterial.MaterialFor(Color.FromRgb(0x2C, 0x2C, 0x2C)));
        Assert.Equal(TaskbarMaterial.Flyout(light: true), MenuMaterial.MaterialFor(Color.FromRgb(0xF9, 0xF9, 0xF9)));
    }

    /// <summary>
    /// A menu on the material keeps a ground no pixel of which is wholly clear: Windows passes the
    /// mouse through such a pixel of a see-through window, and a clear ground had the pointer
    /// falling through a menu everywhere but on its words. Rendered, as WPF draws such a window,
    /// so rounding cannot have taken the trace to nothing. The ground's alpha is the same whatever
    /// the theme's colour, so one theme's will do.
    /// </summary>
    [Fact]
    public void AMenusGroundOnTheMaterial_LeavesNoPixelClear() => OnStaThread(() =>
    {
        var ground = MenuMaterial.GroundOnMaterial(Color.FromRgb(0x2C, 0x2C, 0x2C));
        var border = new Border { Width = 8, Height = 8, Background = ground };
        border.Measure(new Size(8, 8));
        border.Arrange(new Rect(0, 0, 8, 8));

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(8, 8, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(border);
        var pixels = new byte[8 * 8 * 4];
        bitmap.CopyPixels(pixels, 8 * 4, 0);

        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
        {
            Assert.InRange(pixels[alpha], (byte)1, (byte)2);
        }
    });

    /// <summary>
    /// A menu is faded in and out by what it stands in, not by its own border: the sheet under
    /// it is told how much shows through all of it, or it stands whole while the menu fades —
    /// which was seen, as the menus jumping as they opened.
    /// </summary>
    [Fact]
    public void HowMuchOfAMenuShows_IsItsOwnOpacity_AndThatOfAllItStandsIn() => OnStaThread(() =>
    {
        var border = new Border();
        var inner = new Grid { Children = { border } };
        var root = new Grid { Children = { inner } };

        Assert.Equal(1, MenuMaterial.Shown(border));

        root.Opacity = 0.5;
        Assert.Equal(0.5, MenuMaterial.Shown(border), 6);

        inner.Opacity = 0.5;
        border.Opacity = 0.8;
        Assert.Equal(0.2, MenuMaterial.Shown(border), 6);

        root.Opacity = 0;
        Assert.Equal(0, MenuMaterial.Shown(border));
    });

    /// <summary>How dark a shadow is at a point, 0 to 1, at full strength: every ring over it, stacked.</summary>
    private static double ShadeAt(BarShadow.Profile shadow, System.Windows.Rect shape, System.Windows.Point at)
    {
        var rings = new BarShadow.Ring[shadow.RingCount];
        shadow.Rings(shape, 8, 1, rings);

        var clear = 1.0;
        foreach (var ring in rings)
        {
            if (ring.Bounds.Contains(at))
            {
                clear *= 1 - (ring.Alpha / 255.0);
            }
        }

        return (1 - clear) * BarShadow.CardStrongest;
    }

    /// <summary>
    /// A menu's shadow goes all round it. The bar's, made to fall below a wide low bar, left a
    /// menu with next to none at its sides — reported as no shadow at all.
    /// </summary>
    [Fact]
    public void AMenusShadow_ShowsAtItsSides_WhereTheBarsHardlyDoes()
    {
        var menu = new System.Windows.Rect(100, 100, 180, 120);
        var beside = new System.Windows.Point(menu.Left - 1, menu.Top + (menu.Height / 2));
        var below = new System.Windows.Point(menu.Left + (menu.Width / 2), menu.Bottom + 1);
        var above = new System.Windows.Point(menu.Left + (menu.Width / 2), menu.Top - 1);

        Assert.InRange(ShadeAt(BarShadow.Menu, menu, beside), 0.18, 0.4);
        Assert.True(
            ShadeAt(BarShadow.Menu, menu, beside) > 1.8 * ShadeAt(BarShadow.Bar, menu, beside),
            "a menu's shadow is no stronger at its sides than the bar's would be");

        // Lit from above, as the bar is: more below than beside, less above.
        Assert.True(ShadeAt(BarShadow.Menu, menu, below) > ShadeAt(BarShadow.Menu, menu, beside));
        Assert.True(ShadeAt(BarShadow.Menu, menu, above) < ShadeAt(BarShadow.Menu, menu, beside));

        // And gone within a few of its blur's widths, not a haze across the desktop.
        Assert.True(BarShadow.Menu.Reach < BarShadow.Bar.Reach);
    }

    /// <summary>
    /// Windows' published values for the acrylic behind its menus. Nearly all of the tint's
    /// lightness and little of its hue: what is behind shows as colour, not as light and dark.
    /// </summary>
    [Fact]
    public void TheMenusMaterial_IsWindowsOwn()
    {
        var dark = TaskbarMaterial.Flyout(light: false);
        Assert.Equal(Color.FromRgb(0x2C, 0x2C, 0x2C), dark.Tint);
        Assert.Equal(0.15, dark.TintOpacity);
        Assert.Equal(0.96, dark.LuminosityOpacity);
        Assert.False(dark.Opaque);

        var light = TaskbarMaterial.Flyout(light: true);
        Assert.Equal(Color.FromRgb(0xFC, 0xFC, 0xFC), light.Tint);
        Assert.Equal(0, light.TintOpacity);
        Assert.Equal(0.85, light.LuminosityOpacity);
        Assert.False(light.Opaque);
    }
}
