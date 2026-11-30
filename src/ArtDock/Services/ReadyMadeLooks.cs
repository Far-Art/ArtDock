using ArtDock.Dock;

namespace ArtDock.Services;

/// <summary>A ready-made look: what the Presets section calls it, and the look itself.</summary>
/// <param name="NameKey">The string its tooltip names it by.</param>
public sealed record ReadyMadeLook(string NameKey, AppearancePreset Look);

/// <summary>How loud a row of ready-made looks is meant to be.</summary>
public enum ReadyMadeMood
{
    /// <summary>Low in chroma, as a bar is best kept by default: the muted and soft rows.</summary>
    Quiet,

    /// <summary>Rich colour, held back from the screen's limit: the vivid row.</summary>
    Vivid,

    /// <summary>Colour at the screen's limit, fully opaque, bright fading into deep: the blazing row.</summary>
    Blazing
}

/// <summary>A row of ready-made looks of one mood: four solids, then four gradients.</summary>
/// <param name="NameKey">The string the row is headed by.</param>
/// <param name="Mood">How loud the row is meant to be, which the tests hold its colours to.</param>
public sealed record ReadyMadeSection(string NameKey, ReadyMadeMood Mood, IReadOnlyList<ReadyMadeLook> Looks)
{
    /// <summary>How many of a row's looks are solid colours; the rest are gradients.</summary>
    public const int SolidCount = 4;
}

/// <summary>
/// The looks the Presets section offers ready-made, in four rows by mood — muted, soft, vivid and
/// blazing — each four solid colours and then four gradients.
/// </summary>
/// <remarks>
/// <para>
/// Asked for on 2026-11-30, in place of eight bare colours, so a gradient can be had with a click
/// as a colour can, and then grouped by mood, as asked the same day. Each sets its colours, its
/// gradient and its opacity exactly; the blur is a choice of material, not of colour, and is left
/// as it is.
/// </para>
/// <para>
/// Chosen in OKLCH, where a step of lightness or chroma looks the same size at every hue. The
/// muted row's darks sit a quarter of the way up in lightness and the soft row's lights near the
/// top, both at low chroma: a bar is under every window and behind every icon, over any
/// wallpaper, and a loud one is tiring by the afternoon. The vivid row is rich colour at mid
/// lightness, each kept to four fifths of the most its lightness and hue can have on an sRGB
/// screen. The blazing row is the loudest there is, as the user's own look was when it was asked
/// for: colour at that limit, fully opaque, and fades from a bright colour into a deep one — two
/// of them as that look was, a circle inverted, deep in the middle and blazing at the edges. A
/// gradient runs between
/// neighbouring hues — never across the wheel, which goes muddy in the middle — or, in the sheen
/// and the glow, between two lightnesses of one hue. Tests hold all of it.
/// </para>
/// <para>
/// Each row is eight, as many as the saved looks below them may be
/// (<see cref="DockSettings.MaxCustomColors"/>), so the rows read as one grid.
/// </para>
/// </remarks>
public static class ReadyMadeLooks
{
    /// <summary>How opaque a dark look is: enough to hold its colour over a light window.</summary>
    private const double DarkOpacity = 0.8;

    /// <summary>How opaque a light look is: lighter, so the blur behind it still shows.</summary>
    private const double LightOpacity = 0.65;

    /// <summary>How opaque a vivid look is: its colour is the point, so nearly all of it.</summary>
    private const double VividOpacity = 0.9;

    /// <summary>How opaque a blazing look is: wholly.</summary>
    private const double BlazingOpacity = 1;

    /// <summary>The three rows, in the order the section shows them.</summary>
    public static IReadOnlyList<ReadyMadeSection> Sections { get; } =
    [
        new("Settings.Appearance.ReadyMade.Muted", ReadyMadeMood.Quiet,
        [
            // The stock look, as asked on 2026-11-30: the bar a dock has with Match the taskbar
            // off. Tests hold the two together.
            new("Settings.Appearance.ReadyMade.Graphite", Plain(DockSettings.DefaultBarColorOklch, DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Midnight", Plain("oklch(26% 0.045 265)", DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Plum", Plain("oklch(27% 0.045 320)", DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Pine", Plain("oklch(28% 0.035 170)", DarkOpacity)),

            // A lightness step of about eight hundredths besides the change of hue: at the darks'
            // own step alone the fade all but vanished over a dark desktop.
            new("Settings.Appearance.ReadyMade.Dusk", Fade("oklch(24% 0.05 265)", "oklch(32% 0.06 320)", DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Lagoon", Fade("oklch(33% 0.05 195)", "oklch(24% 0.05 255)", DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Ember", Fade("oklch(33% 0.06 45)", "oklch(24% 0.045 345)", DarkOpacity)),
            new("Settings.Appearance.ReadyMade.Glow", Fade(
                "oklch(38% 0.06 265)", "oklch(20% 0.02 265)", DarkOpacity, shape: BarPalette.GradientShape.Circle))
        ]),
        new("Settings.Appearance.ReadyMade.Soft", ReadyMadeMood.Quiet,
        [
            new("Settings.Appearance.ReadyMade.Mist", Plain("oklch(93% 0.008 260)", LightOpacity)),
            new("Settings.Appearance.ReadyMade.Frost", Plain(DockSettings.FrostBarColor, DockSettings.FrostBarOpacity)),
            new("Settings.Appearance.ReadyMade.Sand", Plain("oklch(92% 0.03 80)", LightOpacity)),
            new("Settings.Appearance.ReadyMade.Blush", Plain("oklch(91% 0.03 10)", LightOpacity)),
            new("Settings.Appearance.ReadyMade.Pastel", Fade(
                DockSettings.FrostBarColor, DockSettings.DefaultBarGradientColor, DockSettings.FrostBarOpacity)),
            new("Settings.Appearance.ReadyMade.Dawn", Fade("oklch(93% 0.035 70)", "oklch(90% 0.04 15)", LightOpacity)),
            new("Settings.Appearance.ReadyMade.Mint", Fade("oklch(93% 0.035 165)", "oklch(91% 0.035 235)", LightOpacity)),
            new("Settings.Appearance.ReadyMade.Sheen", Fade(
                "oklch(97% 0.005 260)", "oklch(86% 0.012 260)", LightOpacity, angle: 90))
        ]),
        new("Settings.Appearance.ReadyMade.Vivid", ReadyMadeMood.Vivid,
        [
            new("Settings.Appearance.ReadyMade.Cobalt", Plain("oklch(52% 0.192 262)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Crimson", Plain("oklch(54% 0.174 22)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Emerald", Plain("oklch(62% 0.116 158)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Amber", Plain("oklch(76% 0.131 70)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Sunset", Fade("oklch(74% 0.145 55)", "oklch(56% 0.179 12)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Ocean", Fade("oklch(70% 0.095 205)", "oklch(48% 0.235 265)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Aurora", Fade("oklch(78% 0.171 150)", "oklch(56% 0.076 200)", VividOpacity)),
            new("Settings.Appearance.ReadyMade.Orchid", Fade("oklch(50% 0.219 295)", "oklch(64% 0.217 345)", VividOpacity))
        ]),
        new("Settings.Appearance.ReadyMade.Blazing", ReadyMadeMood.Blazing,
        [
            new("Settings.Appearance.ReadyMade.NeonRose", Plain("oklch(64% 0.249 10)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Electric", Plain("oklch(58% 0.21 258)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Acid", Plain("oklch(90% 0.221 125)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Tangerine", Plain("oklch(72% 0.181 45)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Magma", Fade(
                "oklch(64% 0.24 25)", "oklch(28% 0.131 320)", BlazingOpacity,
                shape: BarPalette.GradientShape.Circle, midpoint: 0.3, inverted: true)),
            new("Settings.Appearance.ReadyMade.Solar", Fade("oklch(88% 0.177 95)", "oklch(62% 0.243 30)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Toxic", Fade("oklch(88% 0.251 135)", "oklch(40% 0.073 175)", BlazingOpacity)),
            new("Settings.Appearance.ReadyMade.Abyss", Fade(
                "oklch(64% 0.143 240)", "oklch(24% 0.156 268)", BlazingOpacity,
                shape: BarPalette.GradientShape.Circle, midpoint: 0.3, inverted: true))
        ])
    ];

    /// <summary>Every ready-made look, row by row.</summary>
    public static IEnumerable<ReadyMadeLook> All => Sections.SelectMany(section => section.Looks);

    /// <summary>A solid bar of a colour, at an opacity.</summary>
    private static AppearancePreset Plain(string color, double opacity) => new()
    {
        Color = color,
        Gradient = false,
        Opacity = opacity
    };

    /// <summary>
    /// A gradient from one colour to another, both at one opacity, meeting at
    /// <paramref name="midpoint"/>, along a line at <paramref name="angle"/> or out from the middle
    /// as <paramref name="shape"/> has it, the other way round if <paramref name="inverted"/>.
    /// </summary>
    private static AppearancePreset Fade(
        string start,
        string end,
        double opacity,
        double angle = 0,
        BarPalette.GradientShape shape = BarPalette.GradientShape.Linear,
        double midpoint = BarPalette.DefaultMidpoint,
        bool inverted = false) => new()
    {
        Color = start,
        Gradient = true,
        GradientColor = end,
        Opacity = opacity,
        GradientOpacity = opacity,
        GradientMidpoint = midpoint,
        GradientAngle = angle,
        GradientShape = shape.ToString(),
        GradientInverted = inverted
    };
}
