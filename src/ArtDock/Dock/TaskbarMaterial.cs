using System.Windows.Media;

namespace ArtDock.Dock;

/// <summary>
/// What Windows paints the taskbar with: the recipe of its acrylic, and the plain colour it
/// falls back to where there is no transparency.
/// </summary>
/// <remarks>
/// <para>
/// The taskbar's background is not a colour. It is Windows' acrylic — the control's own name
/// for it is <c>AcrylicInAppFillColorBaseBrush</c>, read out of the taskbar's compiled markup —
/// and acrylic is a recipe run on whatever is behind it: that is blurred, its lightness is
/// swapped for the tint's by <see cref="LuminosityOpacity"/> with its own hue kept, the result is
/// pulled towards the tint's hue by <see cref="TintOpacity"/>, and a fine grain goes over the
/// top at <see cref="GrainOpacity"/>. So a wallpaper's colours show through a light taskbar as
/// a pale wash of themselves, which no colour at an opacity can do: that greys them instead.
/// </para>
/// <para>
/// Measured against the taskbar's own pixels on 2026-11-21, in the light theme on a display at
/// 100% and one at 150%: this recipe, run on the wallpaper behind the taskbar, came out within a
/// level of what Windows had drawn, the grain being all of the difference. The blur was the one
/// thing to settle by measuring — it covers only what is behind the bar itself, mirrored at its
/// edges, and it grows with the display's scale. The accent's values were measured the same way
/// on 2026-11-28, in the dark theme with a red accent, and came out within half a level. The
/// dark theme's neutral is Windows' published one for the same brush, and was not measured.
/// </para>
/// </remarks>
/// <param name="Tint">The material's colour.</param>
/// <param name="TintOpacity">How far what is behind is pulled to the tint's hue, 0 to 1.</param>
/// <param name="LuminosityOpacity">How far its lightness is replaced by the tint's, 0 to 1.</param>
/// <param name="Solid">
/// What the taskbar is with Windows' transparency effects off, and so what a bar that cannot
/// have the material is painted.
/// </param>
/// <param name="Opaque">
/// True when the taskbar is a plain colour whatever is behind it: under a contrast theme.
/// </param>
public readonly record struct TaskbarMaterial(
    Color Tint, double TintOpacity, double LuminosityOpacity, Color Solid, bool Opaque = false)
{
    /// <summary>How far the material blurs what is behind it, in DIPs, as a standard deviation.</summary>
    public const double BlurRadius = 30;

    /// <summary>How much of the grain shows over the material, 0 to 1.</summary>
    public const double GrainOpacity = 0.02;

    /// <summary>The taskbar with no accent on it, in the light theme or the dark.</summary>
    public static TaskbarMaterial Neutral(bool light) => light
        ? new(Color.FromRgb(0xF3, 0xF3, 0xF3), 0, 0.9, Color.FromRgb(0xEE, 0xEE, 0xEE))
        : new(Color.FromRgb(0x20, 0x20, 0x20), 0.5, 0.96, Color.FromRgb(0x1C, 0x1C, 0x1C));

    /// <summary>
    /// The taskbar with <i>Show accent color on Start and taskbar</i> on, given the shade of the
    /// accent Windows uses for it: its second darkest in the dark theme, measured.
    /// </summary>
    public static TaskbarMaterial Accent(Color shade) => new(shade, 0.8, 0.8, shade);

    /// <summary>
    /// The acrylic Windows puts behind its own menus and flyouts — the taskbar's jump lists
    /// among them — in the light theme or the dark: <c>AcrylicBackgroundFillColorDefaultBrush</c>,
    /// by Windows' published values for it. The same recipe as the taskbar's with other numbers:
    /// nearly all of the tint's lightness, and almost none of its hue, so what is behind the
    /// menu shows as a blur of its own colours at the menu's own lightness.
    /// </summary>
    /// <remarks>
    /// For the app's menus (<c>Views.MenuMaterial</c>), drawn by a sheet behind each. Not
    /// measured against a menu of Windows' as the taskbar's was against the taskbar.
    /// </remarks>
    public static TaskbarMaterial Flyout(bool light) => light
        ? new(Color.FromRgb(0xFC, 0xFC, 0xFC), 0, 0.85, Color.FromRgb(0xF9, 0xF9, 0xF9))
        : new(Color.FromRgb(0x2C, 0x2C, 0x2C), 0.15, 0.96, Color.FromRgb(0x2C, 0x2C, 0x2C));

    /// <summary>A taskbar that is one colour and nothing else.</summary>
    public static TaskbarMaterial Flat(Color color) => new(color, 1, 1, color, Opaque: true);
}
