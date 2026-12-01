using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the running apps shown after the pins: the census's windows no pin claims, grouped as
/// the taskbar groups them, and kept in the order they came onto the dock.
/// </summary>
public class RunningSectionTests
{
    private const string Notepad = @"C:\Program Files\WindowsApps\Notepad\Notepad.exe";
    private const string Explorer = @"C:\Windows\explorer.exe";
    private const string Host = @"C:\Windows\System32\ApplicationFrameHost.exe";

    private static readonly IReadOnlySet<nint> NoneClaimed = new HashSet<nint>();

    [Fact]
    public void AnAppsWindows_AreOneApp_WhereItsFirstWindowIs()
    {
        var census = new List<OpenWindow>
        {
            new(1, Notepad, null),
            new(2, Explorer, "Microsoft.Windows.Explorer"),
            new(3, Notepad, null)
        };

        var apps = RunningSection.Unclaimed(census, NoneClaimed, _ => true);

        Assert.Equal(2, apps.Count);
        Assert.Equal([1, 3], apps[0].Windows);
        Assert.Equal([2], apps[1].Windows);
    }

    [Fact]
    public void AnAppId_TellsApps_ThatShareAProgram()
    {
        // Two Store apps in the frame host every such app shares.
        var census = new List<OpenWindow>
        {
            new(1, Host, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            new(2, Host, "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App")
        };

        Assert.Equal(2, RunningSection.Unclaimed(census, NoneClaimed, _ => true).Count);
    }

    [Fact]
    public void WindowsAPinClaims_AreNotShownAgain()
    {
        // A folder pin claims the Explorer window showing its folder; the other is File Explorer's.
        var census = new List<OpenWindow>
        {
            new(1, Explorer, "Microsoft.Windows.Explorer"),
            new(2, Explorer, "Microsoft.Windows.Explorer"),
            new(3, Notepad, null)
        };

        var apps = RunningSection.Unclaimed(census, new HashSet<nint> { 1, 3 }, _ => true);

        var app = Assert.Single(apps);
        Assert.Equal([2], app.Windows);
    }

    [Fact]
    public void AWindowThatDoesNotCount_IsLeftOut()
    {
        // Only the dock's display counting, a window on the other is not shown.
        var census = new List<OpenWindow> { new(1, Notepad, null), new(2, Explorer, null) };

        var app = Assert.Single(RunningSection.Unclaimed(census, NoneClaimed, window => window.Window != 2));
        Assert.Equal(Notepad, app.Path);
    }

    [Fact]
    public void TheKey_IsTheAppId_OrElseTheProgram_InAnyCase()
    {
        Assert.Equal(RunningSection.KeyOf(Notepad, null), RunningSection.KeyOf(Notepad.ToUpperInvariant(), null));
        Assert.Equal(RunningSection.KeyOf(Host, "App!One"), RunningSection.KeyOf(Explorer, "app!one"));
        Assert.NotEqual(RunningSection.KeyOf(Host, null), RunningSection.KeyOf(Host, "App!One"));
    }

    [Fact]
    public void TheOrder_KeepsTheShown_AndPutsTheNewAtTheEnd()
    {
        // The census comes front to back, so bringing b forward must not move it along the dock.
        Assert.Equal(["a", "b", "d"], RunningSection.Order(["a", "b", "c"], ["d", "b", "a"]));
        Assert.Equal(["x", "y"], RunningSection.Order([], ["x", "y"]));
        Assert.Empty(RunningSection.Order(["a"], []));
    }

    [Fact]
    public void RunningApps_AreShownByDefault_FromEveryDisplay()
    {
        var settings = new DockSettings();

        Assert.True(settings.ShowRunningApps);
        Assert.Equal(RunningAppsScope.AllDisplays, settings.RunningAppsScope);
    }

    [Theory]
    [InlineData("DockDisplay", RunningAppsScope.DockDisplay)]
    [InlineData("dockdisplay", RunningAppsScope.DockDisplay)]
    [InlineData("Elsewhere", RunningAppsScope.AllDisplays)]
    [InlineData("7", RunningAppsScope.AllDisplays)]
    public void TheScope_IsReadByName_AndAnythingElseIsEveryDisplay(string stored, RunningAppsScope expected) =>
        Assert.Equal(expected, new DockSettings { RunningAppsShown = stored }.RunningAppsScope);
}
