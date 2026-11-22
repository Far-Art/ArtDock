using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the gradient's end to an opacity of its own: painted at it, read as the start's where a
/// file or a preset has none, and mixed with grey by it on a solid bar.
/// </summary>
public class GradientOpacityTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public GradientOpacityTests() => Directory.CreateDirectory(_dir);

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
    public void AFileWithoutIt_GivesTheEndTheStartsOpacity()
    {
        var settings = Read("""{ "BarOpacity": 0.7, "BarGradient": true }""");

        Assert.Null(settings.BarGradientOpacity);
        Assert.Equal(0.7, settings.GradientOpacity);
        Assert.Equal(0.7, settings.GradientAlpha);
    }

    [Fact]
    public void TheEnd_HasItsOwn_AndASolidBarIsSolidAtBothEnds()
    {
        var settings = new DockSettings { BarOpacity = 0.8, BarGradientOpacity = 0.3 };
        Assert.Equal(0.3, settings.GradientAlpha);

        settings.NoGpu = true;
        Assert.Equal(1, settings.GradientAlpha);

        // Mixed with grey by its own opacity, as the start is by the start's.
        Assert.Equal(
            BarPalette.ToHex(BarPalette.Over(Colors.White, 0.3, BarPalette.Underlay)),
            settings.BarPaint("#FFFFFF", settings.GradientOpacity));
    }

    [Fact]
    public void TheBar_PaintsEachEndAtItsOwnOpacity() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal, 0.2);

        Assert.Equal(Color.FromArgb((byte)(0.8 * 255), 0x10, 0x20, 0x30), bar.BarFill);
        Assert.Equal(Color.FromArgb((byte)(0.2 * 255), 0xFF, 0x88, 0x00), bar.BarGradient?.End);

        // Only the end's opacity changing is a change too.
        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal, 0.6);
        Assert.Equal((byte)(0.6 * 255), bar.BarGradient?.End.A);
    });

    /// <summary>
    /// The opacity goes to nothing, but what the dock paints never does: its window is hit-tested
    /// by alpha, and a bar of none would let every click on it through. One step is invisible.
    /// </summary>
    [Fact]
    public void AWhollyClearBar_StillPaintsOneStep_AtEachEnd() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0, "#FF8800", BarPalette.GradientDirection.Horizontal, 0);

        Assert.Equal(1, bar.BarFill.A);
        Assert.Equal((byte)1, bar.BarGradient?.End.A);
    });

    /// <summary>One colour fading to itself, less opaque, is a gradient: of opacity alone.</summary>
    [Fact]
    public void OneColour_FadingOut_IsStillAGradient() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#102030", BarPalette.GradientDirection.Horizontal, 0.1);

        Assert.NotNull(bar.BarGradient);
    });

    [Fact]
    public void APreset_KeepsTheEndsOpacity()
    {
        var look = new DockSettings { BarGradient = true, BarOpacity = 0.8, BarGradientOpacity = 0.25 };
        var preset = AppearancePreset.Of(look);

        var other = new DockSettings { BarOpacity = 0.5 };
        preset.ApplyTo(other);

        Assert.Equal(0.25, preset.GradientOpacity);
        Assert.Equal(0.25, other.GradientOpacity);
    }

    /// <summary>
    /// A look saved before the end had an opacity of its own had the start's at both ends, and
    /// comes back so — not with whatever the end was set to since.
    /// </summary>
    [Fact]
    public void ALookSavedBefore_PutsTheStartsOpacityAtTheEnd()
    {
        var preset = new AppearancePreset { Color = "#102030", Gradient = true, GradientColor = "#FF8800", Opacity = 0.6, Blur = false };

        var other = new DockSettings { BarOpacity = 0.9, BarGradientOpacity = 0.1 };
        preset.ApplyTo(other);

        Assert.Equal(0.6, other.GradientOpacity);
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
