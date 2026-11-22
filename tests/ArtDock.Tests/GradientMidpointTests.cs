using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Holds the gradient's midpoint — where along the bar its colours meet half and half — to what
/// the slider promises: halfway is the even fade there always was, it stays off the ends, and it
/// is kept with a look.
/// </summary>
public class GradientMidpointTests
{
    [Fact]
    public void ANewDock_AndAFileWithoutIt_FadeEvenly()
    {
        Assert.Null(new DockSettings().BarGradientMidpoint);
        Assert.Equal(0.5, new DockSettings().GradientMidpoint);
    }

    [Theory]
    [InlineData(0.0, BarPalette.MidpointMin)]
    [InlineData(-3.0, BarPalette.MidpointMin)]
    [InlineData(1.0, BarPalette.MidpointMax)]
    [InlineData(0.3, 0.3)]
    [InlineData(double.NaN, BarPalette.DefaultMidpoint)]
    public void TheMidpoint_StaysOffTheEnds(double stored, double expected)
    {
        Assert.Equal(expected, new DockSettings { BarGradientMidpoint = stored }.GradientMidpoint);
    }

    /// <summary>
    /// The colour put at the midpoint is the one an even two-colour fade has halfway, opacity and
    /// all — so a bar left at the middle looks exactly as it did before the slider.
    /// </summary>
    [Fact]
    public void Halfway_IsWhatAnEvenFadeHasThere()
    {
        var start = Color.FromArgb(200, 0x10, 0x20, 0x30);
        var end = Color.FromArgb(50, 0xFF, 0x88, 0x00);

        Assert.Equal(Color.FromArgb(125, 0x88, 0x54, 0x18), BarPalette.Midway(start, end));
    }

    [Fact]
    public void TheBar_TakesTheMidpoint_AndAMoveOfItAloneIsAChange() => OnStaThread(() =>
    {
        var bar = new DockBar(new DockMetrics());

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal, 0.8, 0.3);
        Assert.Equal(0.3, bar.BarGradient?.Midpoint);

        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal, 0.8, 0.7);
        Assert.Equal(0.7, bar.BarGradient?.Midpoint);

        // Not told, it is halfway.
        bar.SetBarAppearance("#102030", 0.8, "#FF8800", BarPalette.GradientDirection.Horizontal);
        Assert.Equal(BarPalette.DefaultMidpoint, bar.BarGradient?.Midpoint);
    });

    [Fact]
    public void APreset_KeepsIt()
    {
        var preset = AppearancePreset.Of(new DockSettings { BarGradient = true, BarGradientMidpoint = 0.25 });
        var other = new DockSettings { BarGradientMidpoint = 0.9 };
        preset.ApplyTo(other);

        Assert.Equal(0.25, preset.GradientMidpoint);
        Assert.Equal(0.25, other.GradientMidpoint);
    }

    /// <summary>A look saved before the slider faded evenly, and comes back so.</summary>
    [Fact]
    public void ALookSavedBefore_FadesEvenly()
    {
        var preset = new AppearancePreset { Color = "#102030", Gradient = true, GradientColor = "#FF8800", Opacity = 0.6 };
        var other = new DockSettings { BarGradientMidpoint = 0.9 };
        preset.ApplyTo(other);

        Assert.Equal(BarPalette.DefaultMidpoint, other.GradientMidpoint);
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
