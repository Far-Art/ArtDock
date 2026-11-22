using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the bar's gradient to what the Appearance page offers: off on a new dock, kept apart
/// from the bar's own colour, and painted at the bar's opacity from one colour to the other.
/// </summary>
public class BarGradientTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public BarGradientTests() => Directory.CreateDirectory(_dir);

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

    private static Color Painted(Color color, double opacity) =>
        Color.FromArgb((byte)(opacity * 255), color.R, color.G, color.B);

    [Fact]
    public void ANewDock_IsOneColour()
    {
        var settings = new DockSettings();

        Assert.False(settings.BarGradient);
        Assert.Equal(BarPalette.GradientDirection.Horizontal, settings.GradientDirection);
        Assert.Equal(DockSettings.DefaultBarGradientColor, BarPalette.ToHex(BarPalette.Parse(settings.BarGradientColor)));
    }

    /// <summary>Every settings file from before the gradient: its dock comes up as it was.</summary>
    [Fact]
    public void AFileFromBeforeTheGradient_ReadsAsOff()
    {
        var loaded = Read("""{ "BarColor": "#102030", "BarOpacity": 0.6 }""");

        Assert.False(loaded.BarGradient);
        Assert.Equal(BarPalette.GradientDirection.Horizontal, loaded.GradientDirection);
    }

    [Theory]
    [InlineData("Vertical", BarPalette.GradientDirection.Vertical)]
    [InlineData("vertical", BarPalette.GradientDirection.Vertical)]
    [InlineData("Horizontal", BarPalette.GradientDirection.Horizontal)]
    [InlineData("Diagonal", BarPalette.GradientDirection.Horizontal)]
    [InlineData("7", BarPalette.GradientDirection.Horizontal)]
    [InlineData("", BarPalette.GradientDirection.Horizontal)]
    public void TheDirection_IsReadByName_AndAnythingElseRunsLeftToRight(string stored, BarPalette.GradientDirection expected)
    {
        Assert.Equal(expected, new DockSettings { BarGradientDirection = stored }.GradientDirection);
    }

    [Fact]
    public void AGradient_IsReadFromTheFile_AndSurvivesTheCopy()
    {
        var settings = new DockSettings
        {
            BarGradient = true,
            BarGradientColor = "#FF8800",
            BarGradientDirection = nameof(BarPalette.GradientDirection.Vertical)
        };

        var read = Read("""{ "BarGradient": true, "BarGradientColor": "#FF8800", "BarGradientDirection": "Vertical" }""");

        foreach (var copy in new[] { read, settings.Clone() })
        {
            Assert.True(copy.BarGradient);
            Assert.Equal("#FF8800", copy.BarGradientColor);
            Assert.Equal(BarPalette.GradientDirection.Vertical, copy.GradientDirection);
        }

        // And the dialog's test for unsaved changes sees it.
        Assert.NotEqual(
            SettingsFingerprint.Of(settings, withPins: false),
            SettingsFingerprint.Of(new DockSettings(), withPins: false));
    }

    /// <summary>A solid bar mixes the end with the same grey as the start, so the fade keeps its look.</summary>
    [Fact]
    public void ASolidBar_MixesBothEndsWithGrey()
    {
        var settings = new DockSettings { NoGpu = true, BarOpacity = 0.5, BarGradient = true, BarGradientColor = "#FFFFFF" };

        Assert.Equal(
            BarPalette.ToHex(BarPalette.Over(Colors.White, 0.5, BarPalette.Underlay)),
            settings.BarPaint(settings.BarGradientColor));
    }

    [Fact]
    public void TheAxis_RunsAcrossTheBar_OrDownIt()
    {
        Assert.Equal((new Point(0, 0.5), new Point(1, 0.5)), BarPalette.GradientAxis(BarPalette.GradientDirection.Horizontal));
        Assert.Equal((new Point(0.5, 0), new Point(0.5, 1)), BarPalette.GradientAxis(BarPalette.GradientDirection.Vertical));
    }

    [Fact]
    public void ADockJustMade_HasNoGradient() => OnStaThread(() =>
    {
        Assert.Null(new DockBar(new DockMetrics()).BarGradient);
    });

    [Fact]
    public void ADockToldAGradient_PaintsBothEndsAtTheBarsOpacity_AndGoesBackToOneColour() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Vertical);

        Assert.Equal(Painted(Color.FromRgb(0x10, 0x20, 0x30), 0.8), bar.BarFill);
        Assert.Equal(
            (Painted(Color.FromRgb(0xFF, 0x88, 0x00), 0.8), BarPalette.GradientDirection.Vertical, BarPalette.DefaultMidpoint),
            bar.BarGradient);

        // Only the direction changing is a change too.
        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal);
        Assert.Equal(BarPalette.GradientDirection.Horizontal, bar.BarGradient?.Direction);

        bar.SetBarAppearance("#102030", 0.8);
        Assert.Null(bar.BarGradient);
        Assert.Equal(Painted(Color.FromRgb(0x10, 0x20, 0x30), 0.8), bar.BarFill);
    });

    /// <summary>A fade from a colour to itself is that colour, and is drawn as one.</summary>
    [Fact]
    public void AGradientEndingWhereItStarts_IsOneColour() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#102030", BarPalette.GradientDirection.Horizontal);

        Assert.Null(bar.BarGradient);
    });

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
}
