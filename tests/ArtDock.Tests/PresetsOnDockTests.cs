using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers <see cref="DockPresets.OnDock"/>, which greys the Add menus' presets the dock has
/// already, and <see cref="DockCommands.IsThisDock"/>, which sends a pin of ArtDock itself to its
/// settings.
/// </summary>
public class PresetsOnDockTests
{
    [Fact]
    public void AnEmptyDock_HasNoPresets()
    {
        Assert.Empty(DockPresets.OnDock([]));
    }

    [Fact]
    public void ThePresetsOnTheDock_AreFoundByWhatTheyOpen()
    {
        var onDock = DockPresets.OnDock(
        [
            DockPresets.Create("start")!,
            DockPresets.Create("recyclebin")!,
            DockPresets.Create("settings")!,
            DockPresets.Create("theme")!,
            new PinnedAppSetting { Id = "x", Label = "Renamed", TargetPath = DockPresets.DownloadsTarget }
        ]);

        Assert.Equal(
            ["downloads", "recyclebin", "settings", "start", "theme"],
            onDock.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void GroupsSeparatorsAndTheAskingEntries_AreNeverOnTheDock()
    {
        var onDock = DockPresets.OnDock([DockPresets.CreateGroup(), DockPresets.CreateSeparator()]);

        Assert.DoesNotContain(DockPresets.GroupKey, onDock);
        Assert.DoesNotContain(DockPresets.SeparatorKey, onDock);
        Assert.DoesNotContain(DockPresets.BrowseKey, onDock);
    }

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\ArtDock\current\ArtDock.exe", true)]
    [InlineData(@"E:\Builds\artdock.EXE", true)]
    [InlineData(@"C:\Windows\explorer.exe", false)]
    [InlineData("ArtDock.exe", false)]
    [InlineData(DockCommands.StartTarget, false)]
    [InlineData(null, false)]
    public void ThisDock_IsKnownByItsProgram(string? target, bool expected)
    {
        Assert.Equal(expected, DockCommands.IsThisDock(target, null));
    }

    [Fact]
    public void ThisDock_IsKnownByTheInstalledCopysAppId()
    {
        Assert.Equal(AppUpdater.InstallId.Length > 0, DockCommands.IsThisDock(null, "velopack." + AppUpdater.InstallId));
        Assert.False(DockCommands.IsThisDock(null, DockPresets.SettingsAumid));
    }
}
