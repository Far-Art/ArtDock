using System.IO;
using System.Runtime.ExceptionServices;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the gradient's shapes to what the Shape list promises: a line by default, a circle that
/// reaches just to the bar's corners, each kept with a look — and the gradient's Invert switch.
/// </summary>
public class GradientShapeTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public GradientShapeTests() => Directory.CreateDirectory(_dir);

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

    [Fact]
    public void ANewDock_AndAFileWithoutIt_FadeAlongALine()
    {
        Assert.Equal(BarPalette.GradientShape.Linear, new DockSettings().GradientShape);
        Assert.Equal(BarPalette.GradientShape.Linear, Read("""{ "BarGradient": true }""").GradientShape);
    }

    [Theory]
    [InlineData("Circle", BarPalette.GradientShape.Circle)]
    [InlineData("circle", BarPalette.GradientShape.Circle)]
    [InlineData("Conic", BarPalette.GradientShape.Linear)]
    [InlineData("", BarPalette.GradientShape.Linear)]
    public void TheShape_IsReadByName_AndAnythingElseIsALine(string stored, BarPalette.GradientShape expected)
    {
        Assert.Equal(expected, new DockSettings { BarGradientShape = stored }.GradientShape);
    }

    /// <summary>The circle, centred, is round on the screen and passes through the bar's corners — as the line's ends do.</summary>
    [Fact]
    public void TheCircle_IsRound_AndReachesTheCorners()
    {
        const double width = 900, height = 70;
        var (radiusX, radiusY) = BarPalette.GradientRadii(BarPalette.GradientShape.Circle, width, height);

        Assert.Equal(radiusX, radiusY);
        Assert.Equal(1, Math.Pow(width / 2 / radiusX, 2) + Math.Pow(height / 2 / radiusY, 2), 9);
    }

    /// <summary>The ellipse was offered for a day and taken out; what holds it is the circle.</summary>
    [Fact]
    public void AnEllipseSavedThatDay_IsTheCircle()
    {
        Assert.Equal(BarPalette.GradientShape.Circle, new DockSettings { BarGradientShape = "Ellipse" }.GradientShape);
        Assert.Equal(BarPalette.GradientShape.Circle, BarPalette.ShapeOf("ellipse"));
    }

    /// <summary>The circle, like an angled line, is made again as the bar grows; a square line is not.</summary>
    [Fact]
    public void OnlyTheCircleAndAnAngledLine_AreMadeAgainAsTheBarGrows()
    {
        Assert.True(BarPalette.KeepsItsPlace(BarPalette.GradientShape.Linear, 90));
        Assert.False(BarPalette.KeepsItsPlace(BarPalette.GradientShape.Linear, 37));
        Assert.False(BarPalette.KeepsItsPlace(BarPalette.GradientShape.Circle, 0));
    }

    /// <summary>
    /// Inverted, each end is in the other's place, colour and opacity both, and the midpoint is
    /// mirrored so the colours still meet in the same place on the bar.
    /// </summary>
    [Fact]
    public void Inverting_SwapsTheEnds_AndKeepsWhereTheyMeet()
    {
        Assert.Equal(("start", "end", 0.3), BarPalette.Inverted("start", "end", 0.3, inverted: false));

        var (first, last, midpoint) = BarPalette.Inverted("start", "end", 0.3, inverted: true);
        Assert.Equal(("end", "start"), (first, last));
        Assert.Equal(0.7, midpoint, 9);

        // Halfway stays halfway.
        Assert.Equal(0.5, BarPalette.Inverted(1, 2, 0.5, inverted: true).Midpoint, 9);
    }

    [Fact]
    public void ANewDock_IsNotInverted_AndAPresetKeepsIt()
    {
        Assert.False(new DockSettings().BarGradientInverted);

        var preset = AppearancePreset.Of(new DockSettings { BarGradient = true, BarGradientInverted = true });
        var other = new DockSettings();
        preset.ApplyTo(other);
        Assert.True(other.BarGradientInverted);
        Assert.True(other.Clone().BarGradientInverted);

        // A look saved before the switch is not inverted.
        new AppearancePreset { Color = "#102030", Gradient = true, GradientColor = "#FF8800", Opacity = 0.6 }.ApplyTo(other);
        Assert.False(other.BarGradientInverted);
    }

    [Fact]
    public void TheBar_TakesTheShape_AndAChangeOfItAloneIsAChange() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", angle: 0, shape: BarPalette.GradientShape.Circle);
        Assert.Equal(BarPalette.GradientShape.Circle, bar.BarGradient?.Shape);

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", angle: 0, shape: BarPalette.GradientShape.Linear);
        Assert.Equal(BarPalette.GradientShape.Linear, bar.BarGradient?.Shape);
    });

    [Fact]
    public void APreset_KeepsTheShape_AndOneFromBeforeIsALine()
    {
        var preset = AppearancePreset.Of(new DockSettings { BarGradient = true, BarGradientShape = "Circle" });
        var other = new DockSettings { BarGradientShape = "Linear" };
        preset.ApplyTo(other);
        Assert.Equal(BarPalette.GradientShape.Circle, other.GradientShape);

        var before = new AppearancePreset { Color = "#102030", Gradient = true, GradientColor = "#FF8800", Opacity = 0.6 };
        before.ApplyTo(other);
        Assert.Equal(BarPalette.GradientShape.Linear, other.GradientShape);
    }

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
