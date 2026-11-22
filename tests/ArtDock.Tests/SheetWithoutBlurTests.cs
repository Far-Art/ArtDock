using System.IO;
using System.Runtime.ExceptionServices;
using ArtDock.Services;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Holds the sheet to drawing the bar with the blur off: the compositor blends a gradient at the
/// precision the display composes in, where WPF draws it in eight bits.
/// </summary>
public class SheetWithoutBlurTests
{
    /// <summary>
    /// A real sheet, never shown and never placed — made where it is made, off every display — so
    /// nothing appears on anyone's screen.
    /// </summary>
    [Fact]
    public void TheSheet_CanLeaveItsBlurOff_AndPutItBack() => OnStaThread(() =>
    {
        using var sheet = new BackdropWindow();

        // A machine without composition gets the fallback, which only blurs, and says so.
        if (!sheet.DrawsBar)
        {
            Assert.False(sheet.ShowBlur(false));
            return;
        }

        Assert.True(sheet.ShowBlur(false));
        Assert.True(sheet.ShowBlur(false));
        Assert.True(sheet.ShowBlur(true));
        Assert.True(sheet.ShowBlur(false));
    });

    /// <summary>
    /// Read from the source, as <see cref="NoGpuTests"/> reads it: the dock wants the sheet with
    /// the blur off as well, and draws the bar itself only under No GPU.
    /// </summary>
    [Fact]
    public void TheDockWindow_WantsTheSheet_WithOrWithoutTheBlur_ButNotUnderNoGpu()
    {
        var source = File.ReadAllText(Path.Combine(FindSourceRoot(), "Views", "DockWindow.xaml.cs"));

        Assert.Contains("ApplyBackdrop(settings." + nameof(DockSettings.Blurs), source);
        Assert.Contains("settings." + nameof(DockSettings.NoGpu) + ")", source);
        Assert.Contains("_sheetWanted = blur || !noGpu;", source);
        Assert.Contains(".ShowBlur(blur)", source);
    }

    private static string FindSourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArtDock.sln")))
            {
                return Path.Combine(dir.FullName, "src", "ArtDock");
            }
        }

        throw new InvalidOperationException("Could not find the repository from the test's output folder.");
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
