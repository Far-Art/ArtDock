using System.IO;
using System.Runtime.ExceptionServices;
using ArtDock.Interop;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers pinning an app dragged out of the Start menu: telling an app's name from a place's or
/// a file's, finding the Start menu's shortcut to a desktop program, and what each kind of app
/// is pinned as.
/// </summary>
/// <remarks>
/// The drag itself — the block the shell puts on it, read through to these names — is in
/// <see cref="ShellDropTests"/>. The apps asked for by name here are part of Windows 11:
/// Settings, Control Panel, File Explorer and Command Prompt.
/// </remarks>
public class StartAppsTests
{
    /// <summary>Command Prompt's entry: an ID Windows made up from the program's path.</summary>
    private const string CommandPrompt = @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe";

    private static string Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)]
    [InlineData("Chrome", true)]
    [InlineData(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Notepad++\notepad++.exe", true)]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false)]
    [InlineData(@"C:\Archive.zip\inside.txt", false)]
    [InlineData(@"\\server\share\file.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AnAppsName_IsNeitherAPlacesNorAFiles(string? parsingName, bool expected)
    {
        Assert.Equal(expected, AppsFolder.CouldBeAppId(parsingName));

        var target = StartApps.TargetOf(new ShellIdList.Item(null, parsingName));
        Assert.Equal(expected ? AppsFolder.Prefix + parsingName : null, target);
        Assert.Equal(expected, StartApps.IsApp(target));
    }

    [Fact]
    public void AnItemWithAPath_IsNoApp_WhateverItsName() =>
        Assert.Null(StartApps.TargetOf(new ShellIdList.Item(@"C:\Windows\notepad.exe", "Chrome")));

    [Theory]
    [InlineData(@"shell:AppsFolder\Chrome", "Chrome")]
    [InlineData(@"SHELL:appsfolder\Some.App!App", "Some.App!App")]
    [InlineData(@"shell:AppsFolder\", null)]
    [InlineData("shell:AppsFolder", null)]
    [InlineData(@"C:\Windows\notepad.exe", null)]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", null)]
    [InlineData(null, null)]
    public void TheAppsId_IsReadBackOutOfItsName(string? name, string? expected) =>
        Assert.Equal(expected, AppsFolder.AppIdOf(name));

    [Fact]
    public void TheShortcut_IsTheOneThatGivesTheSameAppId()
    {
        const string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        TaskbarPins.StartShortcut[] start =
        [
            new(@"C:\Start\Google Chrome.lnk", chrome, "Chrome.Profile2"),
            new(@"C:\Start\Browser.lnk", chrome, null),
            new(@"C:\Start\Work.lnk", chrome, "chrome"),
            new(@"C:\Start\Notepad.lnk", @"C:\Windows\notepad.exe", "Chrome")
        ];

        // Not the one named as the app that is another app, nor the one that names none.
        Assert.Equal(@"C:\Start\Work.lnk", StartApps.Shortcut("Google Chrome", chrome.ToUpperInvariant(), "Chrome", start));
    }

    [Fact]
    public void AmongShortcutsThatGiveNoAppId_TheOneNamedAsTheAppComesFirst()
    {
        var cmd = Cmd;
        TaskbarPins.StartShortcut[] start =
        [
            new(@"C:\Start\Developer Prompt.lnk", cmd, null),
            new(@"C:\Start\command prompt.lnk", cmd, null),
            new(@"C:\Start\Other.lnk", cmd, "Other.App")
        ];

        Assert.Equal(@"C:\Start\command prompt.lnk", StartApps.Shortcut("Command Prompt", cmd, CommandPrompt, start));

        // With none named so, the first that opens the program — and never another app's.
        Assert.Equal(@"C:\Start\Developer Prompt.lnk", StartApps.Shortcut("Terminal", cmd, CommandPrompt, start));
        Assert.Null(StartApps.Shortcut("Command Prompt", cmd, CommandPrompt, [start[2]]));
        Assert.Null(StartApps.Shortcut("Command Prompt", @"C:\Windows\notepad.exe", CommandPrompt, start));
    }

    [Fact]
    public void TheShortcut_IsFoundWithoutReadingPastIt()
    {
        // Each shortcut is a file opened through the shell, on a mouse move over the dock.
        var read = 0;
        IEnumerable<TaskbarPins.StartShortcut> Start()
        {
            read++;
            yield return new(@"C:\Start\Tool.lnk", @"C:\Apps\tool.exe", "Tool");
            read++;
            yield return new(@"C:\Start\Else.lnk", @"C:\Apps\else.exe", null);
        }

        Assert.Equal(@"C:\Start\Tool.lnk", StartApps.Shortcut("Tool", @"C:\Apps\tool.exe", "Tool", Start()));
        Assert.Equal(1, read);
    }

    [Fact]
    public void Settings_ControlPanelAndFileExplorer_AreTheAddMenusOwn() => OnStaThread(() =>
    {
        var settings = StartApps.Pin(AppsFolder.NameOf(DockPresets.SettingsAumid));
        Assert.NotNull(settings);
        Assert.Equal(DockPresets.Create("settings")!.Aumid, settings.Aumid);
        Assert.Equal(DockPresets.Create("settings")!.Label, settings.Label);
        Assert.Null(settings.TargetPath);

        var control = StartApps.Pin(AppsFolder.NameOf(DockPresets.ControlPanelAumid));
        Assert.NotNull(control);
        Assert.Equal(DockPresets.Create("control")!.Aumid, control.Aumid);
        Assert.Equal(DockPresets.Create("control")!.Label, control.Label);

        var explorer = StartApps.Pin(AppsFolder.NameOf("Microsoft.Windows.Explorer"));
        Assert.NotNull(explorer);
        Assert.Equal(DockPresets.Create("explorer")!.TargetPath, explorer.TargetPath, ignoreCase: true);
        Assert.Null(explorer.Aumid);
    });

    [Fact]
    public void AnIdStartDoesNotHave_IsNotPinned() => OnStaThread(() =>
    {
        // Pinned, it would be a blank icon that opens nothing: an app uninstalled since, or
        // something else the shell names without a path.
        Assert.Null(StartApps.Pin(AppsFolder.NameOf("ArtDock.Tests.NoSuchApp." + Guid.NewGuid().ToString("N"))));
        Assert.Null(StartApps.Pin(@"C:\Windows\notepad.exe"));
        Assert.Null(AppsFolder.LinkTarget("ArtDock.Tests.NoSuchApp"));
    });

    [Fact]
    public void AStoreApp_SaysNothingOfWhatItOpens_AndADesktopProgramSaysItsProgram() => OnStaThread(() =>
    {
        Assert.Null(AppsFolder.LinkTarget(DockPresets.SettingsAumid));

        if (AppsFolder.DisplayName(CommandPrompt) is null)
        {
            return;
        }

        Assert.Equal(Cmd, AppsFolder.LinkTarget(CommandPrompt), ignoreCase: true);
    });

    [Fact]
    public void ADesktopProgram_IsPinnedByTheStartMenusShortcut_UnderStartsName() => OnStaThread(() =>
    {
        // Left out where this Windows has no such entry, rather than failed.
        if (AppsFolder.DisplayName(CommandPrompt) is not { } name)
        {
            return;
        }

        var pin = StartApps.Pin(AppsFolder.NameOf(CommandPrompt));

        Assert.NotNull(pin);
        Assert.Equal(name, pin.Label);
        Assert.Null(pin.Aumid);
        Assert.Equal(".lnk", Path.GetExtension(pin.TargetPath), ignoreCase: true);
        Assert.Equal(Cmd, ShellLink.ResolveTarget(pin.TargetPath!), ignoreCase: true);
    });

    [Fact]
    public void ADesktopProgramWithNoShortcutToBeFound_IsPinnedAsTheProgram() => OnStaThread(() =>
    {
        if (AppsFolder.DisplayName(CommandPrompt) is not { } name)
        {
            return;
        }

        var pin = StartApps.Pin(AppsFolder.NameOf(CommandPrompt), () => []);

        Assert.NotNull(pin);
        Assert.Equal(name, pin.Label);
        Assert.Null(pin.Aumid);
        Assert.Equal(Cmd, pin.TargetPath, ignoreCase: true);
    });

    [Fact]
    public void WhatIsOnTheDockAlready_IsToldByItsAppId_OrByItsTarget()
    {
        Assert.Equal(DroppedItems.Key(null, "Some.App!App"), DroppedItems.Key(null, " Some.App!App "));
        Assert.NotEqual(DroppedItems.Key(null, "Some.App!App"), DroppedItems.Key("Some.App!App", null));
        Assert.Equal(PinnedAppsService.TargetKey(@"C:\Work\"), DroppedItems.Key(@"C:\Work\", null));
        Assert.Equal(PinnedAppsService.TargetKey(@"C:\Work\"), DroppedItems.Key(@"C:\Work\", ""));
        Assert.Null(DroppedItems.Key(null, null));
    }

    /// <summary>Runs on a thread of the kind the dock reads shortcuts on.</summary>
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
