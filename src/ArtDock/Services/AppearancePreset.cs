using System.Text.Json.Serialization;
using ArtDock.Dock;

namespace ArtDock.Services;

/// <summary>
/// A look for the dock the user has kept, to put back with one click: the bar's colour, its
/// gradient, its opacity and its blur, and the colour the icons are recoloured in.
/// </summary>
/// <remarks>
/// <para>
/// Each part but the colour may be missing. A preset of a colour alone — a ready-made colour, or
/// one saved before presets held the whole look, in <see cref="DockSettings.CustomColors"/>,
/// which every older dock wrote — is a bar of that colour: applied, it sets the colour and takes
/// the gradient off, as asked on 2026-11-30, when it had left a gradient running from the new
/// colour into the old end. Its opacity and blur are not a colour's, and are left as they are.
/// </para>
/// <para>
/// A record, so two presets of the same look are equal, and saving a look already kept moves it
/// to the front rather than keeping it twice.
/// </para>
/// </remarks>
public sealed record AppearancePreset
{
    /// <summary>The bar's colour, as <see cref="DockSettings.BarColorOklch"/> writes it, or hex.</summary>
    public string Color { get; set; } = DockSettings.DefaultBarColor;

    /// <summary>Whether the bar fades into <see cref="GradientColor"/>; null to leave it as it is.</summary>
    public bool? Gradient { get; set; }

    /// <summary>The colour the gradient ends in, written as <see cref="Color"/> is; null to leave it.</summary>
    public string? GradientColor { get; set; }

    /// <summary>
    /// Which way the gradient ran, by name, in a preset saved before it ran at any angle; read
    /// where <see cref="GradientAngle"/> is missing.
    /// </summary>
    public string? GradientDirection { get; set; }

    /// <summary>The angle the gradient runs at, in degrees clockwise from left to right; null to leave it.</summary>
    public double? GradientAngle { get; set; }

    /// <summary>
    /// Whether the gradient is painted the other way round; null to leave it — and, in a look
    /// saved before it could be, not.
    /// </summary>
    public bool? GradientInverted { get; set; }

    /// <summary>
    /// The shape the gradient fades in, by name, as <see cref="DockSettings.BarGradientShape"/>;
    /// null to leave it — and, in a look saved before there were shapes, a line.
    /// </summary>
    public string? GradientShape { get; set; }

    /// <summary>The bar's opacity, 0 to 1 — where a gradient starts; null to leave it.</summary>
    public double? Opacity { get; set; }

    /// <summary>
    /// How opaque the gradient's end is, 0 to 1; null to leave it — and, in a preset saved before
    /// the end had an opacity of its own, the end is as opaque as the start.
    /// </summary>
    public double? GradientOpacity { get; set; }

    /// <summary>
    /// Where along the bar the gradient's colours meet, 0 to 1; null to leave it — and, in a
    /// preset saved before it, halfway, as every gradient was then.
    /// </summary>
    public double? GradientMidpoint { get; set; }

    /// <summary>Whether the bar blurs what is behind it; null to leave it.</summary>
    public bool? Blur { get; set; }

    /// <summary>
    /// Whether the icons are recoloured (<see cref="DockSettings.IconColorOverlay"/>); null to leave
    /// it — as a colour alone and a look saved before the overlay do.
    /// </summary>
    public bool? IconOverlay { get; set; }

    /// <summary>The colour the icons are recoloured in, written as <see cref="Color"/> is; null to leave it.</summary>
    public string? IconOverlayColor { get; set; }

    /// <summary>How strongly the icons are recoloured, 0 to 1; null to leave it.</summary>
    public double? IconOverlayStrength { get; set; }

    /// <summary>Whether the icons take the bar's colour rather than <see cref="IconOverlayColor"/>; null to leave it.</summary>
    public bool? IconOverlayFromBar { get; set; }

    /// <summary>A preset of a colour alone, as a saved colour from before presets is read.</summary>
    public static AppearancePreset OfColor(string color) => new() { Color = color };

    /// <summary>The look the settings have, whole, as the dialog saves it.</summary>
    public static AppearancePreset Of(DockSettings settings) => new()
    {
        Color = settings.ExactBarColor,
        Gradient = settings.BarGradient,
        GradientColor = settings.ExactBarGradientColor,
        GradientAngle = Math.Round(settings.GradientAngle),
        GradientShape = settings.GradientShape.ToString(),
        GradientInverted = settings.BarGradientInverted,

        // To the slider's own step, so the same look saved twice is the same preset.
        Opacity = Math.Round(Math.Clamp(settings.BarOpacity, 0, 1), 2),
        GradientOpacity = Math.Round(settings.GradientOpacity, 2),
        GradientMidpoint = Math.Round(settings.GradientMidpoint, 2),
        Blur = settings.BlurBackground,
        // The overlay's colour and strength only while it is on, so a look without one is the
        // same look whatever colour the overlay was left at.
        IconOverlay = settings.IconColorOverlay,
        IconOverlayFromBar = settings.IconColorOverlay ? settings.IconOverlayFromBar : null,
        IconOverlayColor = settings.IconColorOverlay && !settings.IconOverlayFromBar ? settings.ExactIconOverlayColor : null,
        IconOverlayStrength = settings.IconColorOverlay
            ? Math.Round(double.IsFinite(settings.IconOverlayStrength)
                ? Math.Clamp(settings.IconOverlayStrength, 0, 1)
                : Services.IconOverlay.DefaultStrength, 2)
            : null
    };

    /// <summary>Whether the preset carries more than a colour.</summary>
    [JsonIgnore]
    public bool IsWholeLook => Gradient is not null || Opacity is not null || Blur is not null;

    /// <summary>
    /// The settings with this look put on them: each part the preset has, and the rest as they
    /// were. The colours keep their exact form beside the hex older docks read, as the dialog
    /// writes them.
    /// </summary>
    public void ApplyTo(DockSettings settings)
    {
        SetColor(Color, hex => settings.BarColor = hex, oklch => settings.BarColorOklch = oklch);

        // A colour alone is a bar of that colour, with no gradient.
        settings.BarGradient = Gradient ?? false;

        if (GradientColor is { } end)
        {
            SetColor(end, hex => settings.BarGradientColor = hex, oklch => settings.BarGradientColorOklch = oklch);
        }

        if ((GradientShape ?? (IsWholeLook ? nameof(BarPalette.GradientShape.Linear) : null)) is { } shape)
        {
            settings.BarGradientShape = BarPalette.ShapeOf(shape).ToString();
        }

        if ((GradientInverted ?? (IsWholeLook ? false : null)) is { } inverted)
        {
            settings.BarGradientInverted = inverted;
        }

        // The angle, or — for a look saved before there was one — the way it ran then.
        if (GradientAngle is { } angle)
        {
            settings.BarGradientAngle = BarPalette.Angle(angle);
        }
        else if (GradientDirection is { } direction)
        {
            settings.BarGradientAngle = BarPalette.AngleOf(
                Enum.TryParse<BarPalette.GradientDirection>(direction, ignoreCase: true, out var ran)
                    ? ran
                    : BarPalette.GradientDirection.Horizontal);
        }

        if (Opacity is { } opacity)
        {
            settings.BarOpacity = Math.Clamp(opacity, 0, 1);
        }

        if ((GradientMidpoint ?? (IsWholeLook ? BarPalette.DefaultMidpoint : null)) is { } midpoint)
        {
            settings.BarGradientMidpoint = BarPalette.Midpoint(midpoint);
        }

        // Its own, or — for a look saved before the end had one — the start's, as it was then.
        if ((GradientOpacity ?? (IsWholeLook ? Opacity : null)) is { } endOpacity)
        {
            settings.BarGradientOpacity = Math.Clamp(endOpacity, 0, 1);
        }

        if (Blur is { } blur)
        {
            settings.BlurBackground = blur;
        }

        if (IconOverlay is { } overlay)
        {
            settings.IconColorOverlay = overlay;
        }

        if (IconOverlayFromBar is { } fromBar)
        {
            settings.IconOverlayFromBar = fromBar;
        }

        if (IconOverlayColor is { } tint)
        {
            SetColor(tint, hex => settings.IconOverlayColor = hex, oklch => settings.IconOverlayColorOklch = oklch);
        }

        if (IconOverlayStrength is { } strength && double.IsFinite(strength))
        {
            settings.IconOverlayStrength = Math.Clamp(strength, 0, 1);
        }
    }

    /// <summary>A copy that shares nothing with this one.</summary>
    public AppearancePreset Copy() => this with { };

    private static void SetColor(string color, Action<string> hex, Action<string?> oklch)
    {
        hex(BarPalette.ToHex(BarPalette.Parse(color)));
        oklch(BarPalette.TryParseOklch(color, out _) ? color : null);
    }
}
