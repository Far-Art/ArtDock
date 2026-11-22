using System.Text.Json.Serialization;
using ArtDock.Dock;

namespace ArtDock.Services;

/// <summary>
/// A look for the bar the user has kept, to put back with one click: its colour, its gradient,
/// its opacity and its blur.
/// </summary>
/// <remarks>
/// <para>
/// Each part but the colour may be missing, and a missing part is left as it is when the preset
/// is applied: a colour saved before presets held the whole look — in
/// <see cref="DockSettings.CustomColors"/>, which every older dock wrote — comes back as a
/// preset of its colour alone, and does what it always did.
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

    /// <summary>Which way the gradient runs, by name, as <see cref="DockSettings.BarGradientDirection"/>.</summary>
    public string? GradientDirection { get; set; }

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

    /// <summary>A preset of a colour alone, as a saved colour from before presets is read.</summary>
    public static AppearancePreset OfColor(string color) => new() { Color = color };

    /// <summary>The look the settings have, whole, as the dialog saves it.</summary>
    public static AppearancePreset Of(DockSettings settings) => new()
    {
        Color = settings.ExactBarColor,
        Gradient = settings.BarGradient,
        GradientColor = settings.ExactBarGradientColor,
        GradientDirection = settings.GradientDirection.ToString(),

        // To the slider's own step, so the same look saved twice is the same preset.
        Opacity = Math.Round(Math.Clamp(settings.BarOpacity, 0, 1), 2),
        GradientOpacity = Math.Round(settings.GradientOpacity, 2),
        GradientMidpoint = Math.Round(settings.GradientMidpoint, 2),
        Blur = settings.BlurBackground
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

        if (Gradient is { } gradient)
        {
            settings.BarGradient = gradient;
        }

        if (GradientColor is { } end)
        {
            SetColor(end, hex => settings.BarGradientColor = hex, oklch => settings.BarGradientColorOklch = oklch);
        }

        if (GradientDirection is { } direction)
        {
            settings.BarGradientDirection = direction;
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
    }

    /// <summary>A copy that shares nothing with this one.</summary>
    public AppearancePreset Copy() => this with { };

    private static void SetColor(string color, Action<string> hex, Action<string?> oklch)
    {
        hex(BarPalette.ToHex(BarPalette.Parse(color)));
        oklch(BarPalette.TryParseOklch(color, out _) ? color : null);
    }
}
