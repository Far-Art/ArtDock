using System.IO;
using ArtDock.Interop;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The Items page's <em>Export as shortcuts</em> (<see cref="ShortcutExport"/>): a folder named
/// after the dock, a shortcut per item in the dock's order, and a folder per group.
/// </summary>
public sealed class ShortcutExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ArtDockShortcutExport_" + Guid.NewGuid().ToString("N"));

    public ShortcutExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static List<PinnedAppSetting> Dock() =>
    [
        new() { Id = "a", Label = "Notepad", TargetPath = @"C:\Windows\notepad.exe", RunAsAdministrator = true },
        new() { Id = "s", Label = "Separator", IsSeparator = true },
        new() { Id = "start", Label = "Start", TargetPath = DockCommands.StartTarget },
        new()
        {
            Id = "g", Label = "Work: 2026", TargetPath = DockCommands.GroupTarget,
            Items =
            [
                new() { Id = "x", Label = "Downloads", TargetPath = "shell:Downloads" },
                new() { Id = "y", Label = "Calculator", Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" },
                new() { Id = "z", Label = "Site", TargetPath = "https://example.com" }
            ]
        }
    ];

    [Fact]
    public void ThePlan_KeepsTheDocksOrder_AndAGroupIsAFolder()
    {
        var plan = ShortcutExport.Plan(Dock());

        Assert.Equal(
            ["01 Notepad.lnk", "02 Work_ 2026", @"02 Work_ 2026\01 Downloads.lnk", @"02 Work_ 2026\02 Calculator.lnk", @"02 Work_ 2026\03 Site.url"],
            plan.Select(entry => entry.Path));
        Assert.Equal(ShortcutKind.Folder, plan[1].Kind);
        Assert.True(plan[0].RunAsAdministrator);

        // A Store app and a shell place open through File Explorer.
        Assert.EndsWith("explorer.exe", plan[2].Target, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("shell:Downloads", plan[2].Arguments);
        Assert.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", plan[3].Arguments);
        Assert.Equal("https://example.com", plan[4].Target);
    }

    [Fact]
    public void AnExport_NeverWritesIntoAFolderThatIsThere()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ShortcutExport.DockName));
        Assert.Equal(
            Path.Combine(_dir, ShortcutExport.DockName + " (2)"),
            ShortcutExport.FreeFolder(_dir, ShortcutExport.DockName, Directory.Exists));
    }

    [Fact]
    public void AnExport_WritesShortcutsThatOpenTheItems() => OnStaThread(() =>
    {
        var folder = ShortcutExport.Write(Dock(), _dir);

        Assert.Equal(Path.Combine(_dir, ShortcutExport.DockName), folder);
        var notepad = Path.Combine(folder, "01 Notepad.lnk");
        Assert.True(File.Exists(notepad));
        Assert.Equal(@"C:\Windows\notepad.exe", ShellLink.ResolveTarget(notepad), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(folder, "02 Work_ 2026", "03 Site.url")));
        Assert.True(File.Exists(Path.Combine(folder, "02 Work_ 2026", "02 Calculator.lnk")));
    });

    private static void OnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
