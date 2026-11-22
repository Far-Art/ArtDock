using System.IO;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the Appearance page's presets to their promises: a look saved whole comes back whole, a
/// colour saved before presets comes back as that colour alone, and a dock older than presets
/// still sees the colours.
/// </summary>
public class AppearancePresetTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public AppearancePresetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp directory is not worth failing a test run over.
        }

        GC.SuppressFinalize(this);
    }

    private DockSettings Read(string json)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("n") + ".json");
        File.WriteAllText(path, json);
        return SettingsStore.Import(path);
    }

    private static DockSettings ALook() => new()
    {
        BarColor = "#102030",
        BarColorOklch = "oklch(24.123% 0.03456 248.5)",
        BarGradient = true,
        BarGradientColor = "#FF8800",
        BarGradientDirection = nameof(BarPalette.GradientDirection.Vertical),
        BarOpacity = 0.6,
        BlurBackground = true
    };

    [Fact]
    public void ALookSavedWhole_ComesBackWhole()
    {
        var look = ALook();
        look.BarColor = BarPalette.ToHex(BarPalette.Parse(look.BarColorOklch!));
        var preset = AppearancePreset.Of(look);

        var other = new DockSettings { BarColor = "#FFFFFF", BarGradient = false, BarOpacity = 1, BlurBackground = false };
        preset.ApplyTo(other);

        Assert.True(preset.IsWholeLook);
        Assert.Equal(look.ExactBarColor, other.ExactBarColor);
        Assert.Equal("oklch(24.123% 0.03456 248.5)", other.BarColorOklch);
        Assert.True(other.BarGradient);
        Assert.Equal("#FF8800", other.ExactBarGradientColor);
        Assert.Equal(BarPalette.GradientDirection.Vertical, other.GradientDirection);
        Assert.Equal(0.6, other.BarOpacity);
        Assert.True(other.BlurBackground);
    }

    /// <summary>A colour saved before presets held the whole look changes the colour, and nothing else.</summary>
    [Fact]
    public void AColourSavedBefore_ChangesOnlyTheColour()
    {
        var settings = Read("""{ "CustomColors": ["#AABBCC", "#DDEEFF"] }""");

        Assert.Null(settings.AppearancePresets);
        Assert.Equal(2, settings.Presets.Count);
        Assert.False(settings.Presets[0].IsWholeLook);

        var look = ALook();
        settings.Presets[0].ApplyTo(look);

        Assert.Equal("#AABBCC", look.ExactBarColor);
        Assert.Null(look.BarColorOklch);
        Assert.True(look.BarGradient);
        Assert.Equal(0.6, look.BarOpacity);
        Assert.True(look.BlurBackground);
    }

    [Fact]
    public void Presets_AreReadFromTheFile_BeforeTheColoursBesideThem()
    {
        var settings = Read("""
            {
              "CustomColors": ["#AABBCC"],
              "AppearancePresets": [
                { "Color": "#102030", "Gradient": true, "GradientColor": "#FF8800",
                  "GradientDirection": "Vertical", "Opacity": 0.6, "Blur": false }
              ]
            }
            """);

        var preset = Assert.Single(settings.Presets);
        Assert.Equal("#102030", preset.Color);
        Assert.Equal(0.6, preset.Opacity);
        Assert.False(preset.Blur);
    }

    /// <summary>
    /// The colours are written beside the presets, once each, for a dock older than them — which
    /// keeps them, drops the presets it does not know, and so comes back to these colours.
    /// </summary>
    [Fact]
    public void KeepingPresets_WritesTheirColours_ForAnOlderDock()
    {
        var settings = new DockSettings();
        settings.KeepPresets(
        [
            new AppearancePreset { Color = "oklch(62.8% 0.2577 29.23)", Opacity = 0.5 },
            new AppearancePreset { Color = "#FF0000", Opacity = 0.9 },
            AppearancePreset.OfColor("#00FF00")
        ]);

        Assert.Equal(["#FF0000", "#00FF00"], settings.CustomColors);
        Assert.Equal(3, settings.Presets.Count);
    }

    [Fact]
    public void TheSameLook_SavedTwice_IsOnePreset()
    {
        Assert.Equal(AppearancePreset.Of(ALook()), AppearancePreset.Of(ALook()));

        var changed = ALook();
        changed.BarOpacity = 0.7;
        Assert.NotEqual(AppearancePreset.Of(ALook()), AppearancePreset.Of(changed));
    }

    [Fact]
    public void ACopyOfTheSettings_SharesNoPresetWithThem()
    {
        var settings = new DockSettings();
        settings.KeepPresets([AppearancePreset.Of(ALook())]);

        var copy = settings.Clone();
        copy.AppearancePresets![0].Opacity = 0.2;

        Assert.Equal(0.6, settings.AppearancePresets![0].Opacity);
        Assert.Equal(settings.CustomColors, copy.CustomColors);
    }
}
