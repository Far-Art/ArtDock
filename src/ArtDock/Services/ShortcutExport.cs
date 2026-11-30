using System.IO;
using ArtDock.Interop;

namespace ArtDock.Services;

/// <summary>What a file of an export is: a folder, a shortcut, or a web address.</summary>
public enum ShortcutKind
{
    Folder,
    Link,
    Url
}

/// <summary>
/// One file of an export, by its path inside the export's folder.
/// </summary>
/// <param name="Path">Where it goes, relative to the export's folder.</param>
/// <param name="Target">What a shortcut opens, or a web address; null for a folder.</param>
/// <param name="Arguments">What the shortcut passes to its target.</param>
/// <param name="Icon">An icon of the item's own, where a shortcut can show it.</param>
/// <param name="RunAsAdministrator">Whether the shortcut asks to run as administrator.</param>
public sealed record ShortcutEntry(
    string Path,
    ShortcutKind Kind,
    string? Target = null,
    string? Arguments = null,
    string? Icon = null,
    bool RunAsAdministrator = false);

/// <summary>
/// The dock's items as a folder of shortcuts — the Items page's <em>Export as shortcuts</em>:
/// one shortcut for each item, in the dock's order, and a folder for each group holding its
/// items' shortcuts.
/// </summary>
/// <remarks>
/// <para>
/// Each name starts with the item's place, <c>01</c>, <c>02</c> and on, since File Explorer
/// lists by name and the point of the folder is the dock's arrangement. Separators have nothing
/// to open and are left out, as is the dock's own Start: a shortcut to it would open nothing
/// but the dock. A Store app, a shell place and a folder the shell names are opened through
/// File Explorer, which is how Windows' own shortcuts to them work; a web address becomes an
/// internet shortcut.
/// </para>
/// <para>
/// The folder is named after the dock. There is one dock, so one name; when there are more
/// (TODO-v2 item 1), each exports under its own. An export never writes into a folder that is
/// there already — a second one gets a number.
/// </para>
/// </remarks>
public static class ShortcutExport
{
    /// <summary>The export's folder name: the dock's.</summary>
    public const string DockName = "ArtDock";

    /// <summary>What goes where, in the order it is written — every folder before what is in it.</summary>
    public static List<ShortcutEntry> Plan(IEnumerable<PinnedAppSetting> pins)
    {
        var entries = new List<ShortcutEntry>();
        AddAll(entries, pins.Where(Exported).ToList(), "");
        return entries;
    }

    /// <summary>The first of <c>name</c>, <c>name (2)</c> and on that is not taken in a folder.</summary>
    public static string FreeFolder(string parent, string name, Func<string, bool> taken)
    {
        var path = System.IO.Path.Combine(parent, name);
        for (var number = 2; taken(path); number++)
        {
            path = System.IO.Path.Combine(parent, $"{name} ({number})");
        }

        return path;
    }

    /// <summary>
    /// Writes the dock's items into a new folder under <paramref name="parent"/>, and returns it.
    /// </summary>
    /// <exception cref="IOException">A file could not be written; what was written stays.</exception>
    public static string Write(IEnumerable<PinnedAppSetting> pins, string parent)
    {
        var root = FreeFolder(parent, DockName, path => Directory.Exists(path) || File.Exists(path));
        Directory.CreateDirectory(root);

        foreach (var entry in Plan(pins))
        {
            var path = System.IO.Path.Combine(root, entry.Path);
            switch (entry.Kind)
            {
                case ShortcutKind.Folder:
                    Directory.CreateDirectory(path);
                    break;
                case ShortcutKind.Url:
                    File.WriteAllText(path, $"[InternetShortcut]\r\nURL={entry.Target}\r\n");
                    break;
                default:
                    ShortcutFiles.Create(path, entry.Target!, entry.Arguments, entry.Icon, entry.RunAsAdministrator);
                    break;
            }
        }

        return root;
    }

    /// <summary>A name Windows takes for a file: the item's, less what a file name cannot hold.</summary>
    public static string FileName(string? label)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var name = new string([.. (label ?? "").Select(c => invalid.Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        return name.Length == 0 ? "Item" : name;
    }

    private static void AddAll(List<ShortcutEntry> entries, IReadOnlyList<PinnedAppSetting> pins, string folder)
    {
        var width = Math.Max(2, pins.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        for (var i = 0; i < pins.Count; i++)
        {
            var pin = pins[i];
            var name = $"{(i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0')} {FileName(pin.Label)}";
            var path = System.IO.Path.Combine(folder, name);

            if (pin.IsGroup)
            {
                entries.Add(new ShortcutEntry(path, ShortcutKind.Folder));
                AddAll(entries, PinnedAppsService.GroupContents(pin).Where(Exported).ToList(), path);
                continue;
            }

            entries.Add(Entry(pin, path));
        }
    }

    private static bool Exported(PinnedAppSetting pin) =>
        !pin.IsSeparator && (pin.IsGroup || pin.Aumid is { Length: > 0 }
            || (pin.TargetPath is { Length: > 0 } target && !DockCommands.IsCommand(target)));

    private static ShortcutEntry Entry(PinnedAppSetting pin, string path)
    {
        var icon = pin.IconPath is { Length: > 0 } own && IsIconFile(own) ? own : null;

        if (pin.Aumid is { Length: > 0 } aumid)
        {
            return new ShortcutEntry(path + ".lnk", ShortcutKind.Link, Explorer, @"shell:AppsFolder\" + aumid.Trim(), icon);
        }

        var target = pin.TargetPath!.Trim();
        if (target.Contains("://", StringComparison.Ordinal))
        {
            return new ShortcutEntry(path + ".url", ShortcutKind.Url, target);
        }

        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return new ShortcutEntry(path + ".lnk", ShortcutKind.Link, Explorer, target, icon);
        }

        return new ShortcutEntry(path + ".lnk", ShortcutKind.Link, target, null, icon, pin.RunAsAdministrator);
    }

    /// <summary>Whether a shortcut can take its icon from the file: an icon, or a program or library holding one.</summary>
    private static bool IsIconFile(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".ico" or ".exe" or ".dll";

    private static string Explorer => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
