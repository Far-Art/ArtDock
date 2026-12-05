using System.IO;
using ArtDock.Interop;

namespace ArtDock.Services;

/// <summary>
/// Pins for apps dragged out of the Start menu, or out of a File Explorer window showing
/// <c>shell:AppsFolder</c>: a drop of one onto the dock.
/// </summary>
/// <remarks>
/// <para>
/// Such a drag names the app by its ID and nothing else (<see cref="AppsFolder"/>), so what to
/// pin is worked out here, and comes out as the dock's other ways of adding the same app make
/// it. A Store app is pinned by its app ID, as <em>Add from taskbar</em> pins one. Settings and
/// Control Panel become the Add menu's own, and File Explorer its File Explorer. A desktop
/// program is pinned by the Start menu's shortcut to it, as <em>Search apps…</em> pins it —
/// the shortcut is what carries its arguments, its icon and the app ID its windows are known by —
/// under the name Start shows it by.
/// </para>
/// <para>
/// Start does not say where that shortcut is, only what it opens, so it is looked for: first
/// among the shortcuts named as Start names the app, which is nearly always one file, and only
/// then among all of them. A program with no shortcut to be
/// found is pinned as the program itself, and one with no file at all by its app ID, which
/// opens it as Start does.
/// </para>
/// </remarks>
public static class StartApps
{
    /// <summary>
    /// What a dragged item with no path is called among a drop's targets, when it could be an
    /// app: <c>shell:AppsFolder\</c> and its ID. Null for an item that could not be one.
    /// </summary>
    public static string? TargetOf(ShellIdList.Item item) =>
        item.Path is null && AppsFolder.CouldBeAppId(item.ParsingName)
            ? AppsFolder.NameOf(item.ParsingName!)
            : null;

    /// <summary>Whether one of a drop's targets is an app, as <see cref="TargetOf"/> names one.</summary>
    public static bool IsApp(string? target) => AppsFolder.AppIdOf(target) is not null;

    /// <summary>Builds the pin for an app, named as <see cref="TargetOf"/> names it.</summary>
    /// <param name="target"><c>shell:AppsFolder\</c> and the app's ID.</param>
    /// <param name="shortcuts">
    /// The Start menu's shortcut files, for finding a desktop program's, asked for only if the
    /// app is one. Null looks among the Start menu's own, as <see cref="StartMenuIndex"/> has
    /// read them.
    /// </param>
    /// <returns>A pin, or <see langword="null"/> when Start has no app by that ID.</returns>
    /// <remarks>Asks the shell, and reads shortcuts through it, so call it on an STA thread.</remarks>
    public static PinnedAppSetting? Pin(string target, Func<IEnumerable<string>>? shortcuts = null)
    {
        if (AppsFolder.AppIdOf(target) is not { } appId)
        {
            return null;
        }

        // An ID the folder does not know is no app: something else the shell names without a
        // path, or an app uninstalled since.
        if (AppsFolder.DisplayName(appId) is not { } name)
        {
            return null;
        }

        if (DockPresets.PresetLabel(null, appId) is { } preset)
        {
            return ById(appId, preset);
        }

        if (appId.Equals(FileExplorerAppId, StringComparison.OrdinalIgnoreCase)
            && DockPresets.Create("explorer") is { } explorer)
        {
            explorer.Label = Localization.Localizer.Get("Preset.FileExplorer");
            return explorer;
        }

        if (AppsFolder.LinkTarget(appId) is not { } opens)
        {
            return ById(appId, name);
        }

        if (ShellIdList.IsPlace(opens))
        {
            return DockPresets.CreateFromShellName(opens) ?? ById(appId, name);
        }

        if (!Path.IsPathFullyQualified(opens))
        {
            return ById(appId, name);
        }

        if (Shortcut(name, opens, appId, shortcuts) is { } link)
        {
            return new PinnedAppSetting
            {
                Id = Guid.NewGuid().ToString("N"),
                Label = name,
                TargetPath = link
            };
        }

        if (PinnedAppsService.CreatePin(opens) is { } program)
        {
            program.Label = name;
            return program;
        }

        return ById(appId, name);
    }

    /// <summary>
    /// The shortcut Start's entry stands for, wherever it is, or null when there is none.
    /// </summary>
    /// <remarks>
    /// Among the shortcuts already read (<see cref="StartMenuIndex"/>), which is nearly always,
    /// and costs nothing. Before they have been — a drag in the dock's first moments — the files
    /// are read here as they always were: those named as Start names the app first, nearly
    /// always one file, and only then the rest, which is the best part of a second on the dock's
    /// thread; the reading is asked for meanwhile, for the next drag.
    /// </remarks>
    private static string? Shortcut(string name, string opens, string appId, Func<IEnumerable<string>>? files)
    {
        if (files is null && StartMenuIndex.Shared.Current is { } read)
        {
            return Shortcut(name, opens, appId, read.Where(shortcut => IsNamed(shortcut.Link, name)))
                ?? Shortcut(name, opens, appId, read.Where(shortcut => !IsNamed(shortcut.Link, name)));
        }

        if (files is null)
        {
            StartMenuIndex.Shared.Warm();
        }

        var found = (files ?? InstalledApps.ShortcutFiles)().ToList();
        return Shortcut(name, opens, appId, found.Where(file => IsNamed(file, name)).Select(Read))
            ?? Shortcut(name, opens, appId, found.Where(file => !IsNamed(file, name)).Select(Read));
    }

    /// <summary>
    /// The shortcut Start's entry stands for, among <paramref name="shortcuts"/>, or null when
    /// none of them is it: one that opens the same program, and gives the same app ID or none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A shortcut that gives another app ID is another app, whatever it opens — a browser's
    /// second profile, a web app installed from it. One that gives the same is the entry's
    /// without question, and is taken as soon as it is met. Of those that give none, whose
    /// entries have an ID Windows made up from the program's path, the one named as Start names
    /// the app comes before any other: several shortcuts may open one program — a console, with
    /// different arguments.
    /// </para>
    /// <para>
    /// Read as it is walked, so pass a sequence that reads each shortcut only when it is reached.
    /// </para>
    /// </remarks>
    /// <param name="name">The name Start shows the app under.</param>
    /// <param name="target">The program the entry opens.</param>
    /// <param name="appId">The entry's app ID.</param>
    /// <param name="shortcuts">The shortcuts to look among.</param>
    public static string? Shortcut(
        string name, string target, string appId, IEnumerable<TaskbarPins.StartShortcut> shortcuts)
    {
        string? named = null;
        string? other = null;
        foreach (var shortcut in shortcuts)
        {
            if (!string.Equals(shortcut.Target, target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (shortcut.AppId is null)
            {
                if (IsNamed(shortcut.Link, name))
                {
                    named ??= shortcut.Link;
                }
                else
                {
                    other ??= shortcut.Link;
                }
            }
            else if (shortcut.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase))
            {
                return shortcut.Link;
            }
        }

        return named ?? other;
    }

    /// <summary>File Explorer's app ID, which its entry in Start has.</summary>
    private const string FileExplorerAppId = "Microsoft.Windows.Explorer";

    /// <summary>Whether a shortcut file is named as Start names the app.</summary>
    private static bool IsNamed(string link, string name) =>
        Path.GetFileNameWithoutExtension(link).Equals(name, StringComparison.CurrentCultureIgnoreCase);

    private static TaskbarPins.StartShortcut Read(string link) =>
        new(link, ShellLink.ResolveTarget(link), ShellLink.AppId(link));

    /// <summary>A pin that opens the app by its ID, as a Store app's does.</summary>
    private static PinnedAppSetting ById(string appId, string label) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Label = label,
        Aumid = appId
    };
}
