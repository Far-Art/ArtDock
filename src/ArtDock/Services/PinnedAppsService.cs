using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Dock;
using ArtDock.IconSets;
using ArtDock.Interop;

namespace ArtDock.Services;

/// <summary>
/// Supplies the dock's pinned applications and resolves their icons.
/// </summary>
public sealed class PinnedAppsService
{
    /// <summary>Pixel size icons are extracted at; large enough to stay crisp when magnified.</summary>
    internal const int IconPixelSize = 128;

    /// <summary>
    /// Icons already pulled from the shell, keyed by what was asked for.
    /// </summary>
    /// <remarks>
    /// Extraction is COM work against the shell and easily the most expensive thing that
    /// happens when settings change. Nothing about an icon depends on the dock's geometry,
    /// so re-reading them because a slider moved is pure waste — and it was enough of it to
    /// make the appearance settings feel laggy. Entries are frozen and immutable, so
    /// sharing one across items is safe. Everything is cached except the Recycle Bin, whose
    /// icon changes while it is pinned — see <see cref="LoadIcon"/>.
    /// </remarks>
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The same for an item on a path that may be slow to answer (<see cref="SlowPaths"/>), with
    /// the count of answers it was made at: such an icon is made from answers read behind the
    /// dock's back, and is out of date when any of them changes.
    /// </summary>
    private static readonly Dictionary<string, (long Version, ImageSource? Icon)> SlowIconCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a pin on such a path is drawn as until its own icon is read, or if it cannot be: a document, a folder.</summary>
    private static readonly ConcurrentDictionary<bool, ImageSource?> StandIns = new();

    /// <summary>Where the questions go that may be slow to answer.</summary>
    private static SlowPaths Slow => SlowPaths.Shared;

    /// <summary>
    /// What each pinned shortcut points at, keyed by the shortcut's own path.
    /// </summary>
    /// <remarks>
    /// Cached for the same reason the icons are: resolving a shortcut is COM work against
    /// the shell, and every settings preview rebuilds every item. Misses are cached too — a
    /// shortcut the shell cannot resolve must not be re-asked on every tick of a slider.
    /// </remarks>
    private static readonly Dictionary<string, string?> LinkTargetCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The folder each target opens in File Explorer, if any, keyed by the target.
    /// </summary>
    /// <remarks>
    /// Cached as <see cref="LinkTargetCache"/> is, since the answer is the shell's — and
    /// written for nearly every pin, where that one is written only for shortcuts, so it is
    /// made safe for the tests, which make items on several threads at once.
    /// </remarks>
    private static readonly ConcurrentDictionary<string, string?> ExplorerFolderCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The app ID each pinned shortcut gives, keyed by the shortcut: see <see cref="ShortcutAppId"/>.</summary>
    private static readonly ConcurrentDictionary<string, string?> ShortcutAppIdCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The app and the program that open each type of file, keyed by its extension: see
    /// <see cref="DocumentTarget"/>. A registry read, so asked once, as <see cref="ThumbnailTypes"/> is.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (string? AppId, string? Program)> HandlerCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Files' thumbnails, keyed by the file's path, with when the file was written.
    /// </summary>
    /// <remarks>
    /// Apart from <see cref="IconCache"/> because a thumbnail is of the file's contents, which
    /// change under a pin in a way an application's icon does not: a file being worked on
    /// is re-read the next time the dock rebuilds its items, rather than never.
    /// </remarks>
    private static readonly Dictionary<string, (DateTime Written, ImageSource? Image)> ThumbnailCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Who can show a type of file by its contents, if anyone — a registry read, so asked once.</summary>
    private static readonly Dictionary<string, ThumbnailSource> ThumbnailTypes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Who draws a type of file's thumbnail.</summary>
    private enum ThumbnailSource
    {
        /// <summary>Nobody: it is shown by its icon.</summary>
        None,

        /// <summary>Windows, by a thumbnail handler or as a picture: asked as the dock draws.</summary>
        Shell,

        /// <summary>The dock (<see cref="DrawnThumbnails"/>), on a thread of its own.</summary>
        Dock
    }

    /// <summary>
    /// The thumbnails made off the dock's thread — by the dock, or by Windows where it had none
    /// made — keyed by the file's path, with when the file was written; written by that thread.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (DateTime Written, ImageSource? Image)> DrawnCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The icon of each type of file shown over its thumbnails, keyed by its extension.</summary>
    private static readonly ConcurrentDictionary<string, ImageSource?> BadgeCache = new(StringComparer.OrdinalIgnoreCase);


    /// <summary>Files waiting for the dock to draw their thumbnails, in the order asked; the lock for <see cref="Drawing"/> and <see cref="_drawer"/> too.</summary>
    private static readonly Queue<(string Path, DateTime Written, ThumbnailSource Source, int Attempt)> DrawQueue = new();

    /// <summary>How many more times Windows is asked for a thumbnail it did not give, and how long after.</summary>
    private const int ShellRetries = 2;

    private static readonly TimeSpan ShellRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>The files queued or being drawn, so a file asked for twice is drawn once.</summary>
    private static readonly HashSet<string> Drawing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a thread is drawing what is queued.</summary>
    private static bool _drawer;

    /// <summary>
    /// Raised, on the thread that drew it, when the dock has drawn a file's thumbnail, with the
    /// file's path: whatever showed the file's icon meanwhile reads its icon again.
    /// </summary>
    public static event Action<string>? ThumbnailDrawn;

    /// <summary>Whether Windows can run an extension as administrator — a registry read, so asked once.</summary>
    private static readonly Dictionary<string, bool> RunAsTypes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether Windows can run a Store app as administrator, by its AUMID — asked of the shell's
    /// menu for it (<see cref="ShellVerbs.ItemHasRunAs"/>), which is slow, so asked once, and off
    /// the dock's thread (<see cref="LearnRunAsAdministrator"/>).
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> RunAsApps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Fills an empty pin list with what a new dock starts with — see
    /// <see cref="DockPresets.CreateDefaults"/> — so a fresh install is never an empty bar.
    /// Returns true when it changed anything, which is the caller's cue to persist.
    /// </summary>
    public bool SeedIfEmpty(DockSettings settings)
    {
        if (settings.PinnedApps.Count > 0)
        {
            return false;
        }

        settings.PinnedApps = DockPresets.CreateDefaults();
        return settings.PinnedApps.Count > 0;
    }

    /// <summary>
    /// Builds a pin for a dropped or picked path.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Anything that exists can be pinned: an application, a shortcut, a folder, or a
    /// document, which the shell opens in whatever owns its type — exactly as
    /// double-clicking it would.
    /// </para>
    /// <para>
    /// Documents were deliberately turned away once, the reasoning being that a dock of
    /// documents is not what anyone means by pinning. That was a judgement about what the
    /// user wanted, made on their behalf, and enforced by doing nothing at all when they
    /// dropped one — no icon, no explanation. Nothing else in the dock treats a document
    /// pin differently, either: it launches through the same <c>ShellExecute</c>, it takes
    /// its icon from the same shell call, and the one thing that would be wrong for it — a
    /// running indicator — is ruled out by <see cref="DockItem.RunningTarget"/> rather than
    /// by refusing the pin.
    /// </para>
    /// </remarks>
    /// <returns>
    /// A pin, or <see langword="null"/> when there is nothing at <paramref name="path"/>.
    /// </returns>
    public static PinnedAppSetting? CreatePin(string path, string? fallbackLabel = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var isDirectory = Directory.Exists(path);
        if (!isDirectory && !File.Exists(path))
        {
            return null;
        }

        return new PinnedAppSetting
        {
            Id = Guid.NewGuid().ToString("N"),
            Label = LabelFor(path, isDirectory, fallbackLabel),
            TargetPath = path
        };
    }

    /// <summary>
    /// What to call a pin: a drive as Explorer names it, a folder's own name, an application's
    /// description, and for anything else the file's name.
    /// </summary>
    /// <remarks>
    /// The version resource is asked of executables only. A document has none, so reading it
    /// would be a file opened per pin for an answer that is always absent — and the name
    /// wanted for a document is its own, which is what its window will be titled anyway.
    /// </remarks>
    private static string LabelFor(string path, bool isDirectory, string? fallbackLabel)
    {
        // "Local Disk (C:)", not "C:\".
        if (DriveSpace.RootOf(path) is { } drive)
        {
            return ShellNames.DisplayName(drive) ?? drive;
        }

        if (isDirectory)
        {
            return new DirectoryInfo(path).Name;
        }

        var name = fallbackLabel ?? Path.GetFileNameWithoutExtension(path);
        return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? DescribeApp(path, name)
            : name;
    }

    /// <summary>
    /// A pin for a path the user picked through a file dialog, whether or not it is there.
    /// </summary>
    /// <remarks>
    /// <see cref="CreatePin"/> pins anything that exists, so the two now differ only for a
    /// target the dock cannot see — a disconnected network share, or a file removed between
    /// the picking and the pinning. A deliberate pick answered by nothing at all looks like
    /// a broken button, so this one always produces a pin; a target that is missing shows
    /// the shell's generic icon and fails to launch, which is at least visible.
    /// </remarks>
    public static PinnedAppSetting CreateChosenPin(string path) =>
        CreatePin(path) ?? new PinnedAppSetting
        {
            Id = Guid.NewGuid().ToString("N"),
            Label = Path.GetFileNameWithoutExtension(path),
            TargetPath = path
        };

    /// <summary>
    /// The pins for what the Add menu's <em>Search apps…</em> or <em>Search games…</em> found,
    /// each under the name the search showed it by.
    /// </summary>
    /// <remarks>
    /// That name rather than the one <see cref="CreatePin"/> reads off the program: for an app
    /// it is the Start menu's, which is the name the user knows it by — "Word", not "Microsoft
    /// Word" — and the one they just ticked. A program gone since the search found it is left
    /// out, as a drop of one would be.
    /// </remarks>
    public static List<PinnedAppSetting> CreateFoundPins(IEnumerable<(string Path, string Name)> found)
    {
        var pins = new List<PinnedAppSetting>();
        foreach (var (path, name) in found)
        {
            if (CreatePin(path) is { } pin)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    pin.Label = name;
                }

                pins.Add(pin);
            }
        }

        return pins;
    }

    /// <summary>
    /// Where the pins open, as paths, for a search to show what is on the dock already.
    /// </summary>
    public static IEnumerable<string> TargetPaths(IEnumerable<PinnedAppSetting> pins) =>
        pins
            .Where(pin => !pin.IsSeparator && !string.IsNullOrWhiteSpace(pin.TargetPath))
            .Select(pin => Environment.ExpandEnvironmentVariables(pin.TargetPath!.Trim()));

    /// <summary>
    /// What a pin opening <paramref name="target"/>, or the Store app
    /// <paramref name="aumid"/>, would be called if it were pinned now — which is what the item
    /// editor's <em>Reset</em> puts back. Null when there is nothing to name it from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of what the pin opens rather than kept from when it was made, so it follows a
    /// target that has since been changed, and is in the dock's language as it is now. Each
    /// kind of pin is named as the way it is made names it: a preset as the Add menu does, a
    /// place or a Store app as Explorer shows it, and a file or folder as
    /// <see cref="CreatePin"/> does — or, when it is not there, as
    /// <see cref="CreateChosenPin"/> does.
    /// </para>
    /// <para>
    /// A web address, which only the editor makes, is named for its site. Any other address —
    /// <c>ms-settings:</c>, a command this build does not know — has no name of its own to go
    /// back to, and turning it into one would be a guess.
    /// </para>
    /// </remarks>
    public static string? DefaultLabel(string? target, string? aumid)
    {
        if (DockPresets.PresetLabel(target, aumid) is { } preset)
        {
            return preset;
        }

        if (aumid is { Length: > 0 })
        {
            return ShellNames.DisplayName($@"shell:AppsFolder\{aumid.Trim()}");
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        var path = target.Trim();
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return ShellNames.DisplayName(path);
        }

        var isDirectory = Directory.Exists(path);
        if (isDirectory || File.Exists(path))
        {
            return LabelFor(path, isDirectory, fallbackLabel: null);
        }

        if (Uri.TryCreate(path, UriKind.Absolute, out var address) && !address.IsFile)
        {
            if (address.Scheme is not ("http" or "https") || address.Host.Length == 0)
            {
                return null;
            }

            var site = address.Host;
            return site.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site[4..] : site;
        }

        return Path.GetFileNameWithoutExtension(path) is { Length: > 0 } name ? name : null;
    }

    /// <summary>Projects a stored pin onto the model the dock draws from.</summary>
    public static DockItem ToDockItem(PinnedAppSetting app) => ToDockItem(app, app.Id, unpinned: null);

    /// <summary>
    /// Projects a pin onto the model the dock draws from, under <paramref name="id"/> — for a
    /// running app no pin stands for, which is shown as the pin it would be, with
    /// <paramref name="unpinned"/> saying which windows are its.
    /// </summary>
    public static DockItem ToDockItem(PinnedAppSetting app, string id, RunningTarget? unpinned)
    {
        // A group opens nothing the shell knows, so nothing is asked of it; what it holds is
        // read as the dock's own pins are, less anything a group cannot hold.
        if (app.IsGroup)
        {
            return new DockItem
            {
                Id = app.Id,
                Label = app.Label,
                TargetPath = app.TargetPath,
                IconPath = app.IconPath,
                IsGroup = true,
                Children = [.. GroupContents(app).Select(ToDockItem)]
            };
        }

        var linkTarget = ResolveLinkTarget(app.TargetPath);
        var explorerFolder = ExplorerFolder(app.TargetPath, linkTarget);
        var document = explorerFolder is null && !app.IsSeparator ? DocumentFile(app.TargetPath, linkTarget) : null;

        // A drive keeps its own icon, whatever folder was once drawn for it.
        var drive = app.IsSeparator ? null : DriveSpace.RootOf(linkTarget ?? app.TargetPath);
        var drawsFolder = drive is null;
        return new DockItem
        {
            Id = id,
            Label = app.Label,
            TargetPath = app.TargetPath,
            Aumid = app.Aumid,
            IsUnpinned = unpinned is not null,
            RunningTarget = unpinned,
            IconPath = app.IconPath,
            UseIconNotThumbnail = app.UseIconNotThumbnail,
            FileTypeMark = FileTypeMarks.Parse(app.FileType),
            FolderColor = drawsFolder ? app.FolderColor : null,
            FolderSymbol = drawsFolder ? app.FolderSymbol : null,
            FolderText = drawsFolder ? app.FolderText : null,
            FolderSymbolTone = drawsFolder ? app.FolderSymbolTone : null,
            RunAsAdministrator = app.RunAsAdministrator,
            OpensDocument = document,
            OpenWith = document is null ? [] : [.. (app.OpenWith ?? []).Select(chosen => chosen.Clone())],
            CanRunAsAdministrator = !app.IsSeparator
                && (app.Aumid is { Length: > 0 } aumid
                    ? RunAsApps.TryGetValue(aumid, out var elevates) && elevates
                    : CanRunAsAdministrator(app.TargetPath, linkTarget)),
            LinkTarget = linkTarget,
            ExplorerFolder = explorerFolder,
            DriveRoot = drive,
            HideDriveSpace = app.HideDriveSpace,
            HideDriveLetter = app.HideDriveLetter,
            LaunchedProgram = LaunchedProgram(app.TargetPath, linkTarget),
            AppId = ShortcutAppId(app.TargetPath),
            Document = document is null ? null : DocumentTarget(app.TargetPath, linkTarget),
            IsSeparator = app.IsSeparator
        };
    }

    /// <summary>
    /// What a group holds that it can: never a group, nor a separator — one level deep, as
    /// <see cref="PinnedAppSetting.Items"/> says, whatever a hand-edited file puts there.
    /// </summary>
    public static IEnumerable<PinnedAppSetting> GroupContents(PinnedAppSetting group) =>
        (group.Items ?? []).Where(CanGoInGroup);

    /// <summary>
    /// Whether a pin can be put in a group: anything but a group, a separator, or an item the dock
    /// keeps up to show something — the light and dark switch and the weather
    /// (<see cref="DockCommands.IsLive"/>), which are there to be seen on the dock, not opened from a
    /// group (asked for on 2026-12-08).
    /// </summary>
    public static bool CanGoInGroup(PinnedAppSetting pin) =>
        !pin.IsSeparator && !pin.IsGroup && !DockCommands.IsLive(pin.TargetPath);

    /// <summary>Whether a dock item can be put in a group, by the rule <see cref="CanGoInGroup(PinnedAppSetting)"/> keeps.</summary>
    public static bool CanGoInGroup(DockItem item) =>
        !item.IsSeparator && !item.IsGroup && !item.IsOverflow && !item.IsUnpinned
        && !DockCommands.IsLive(item.ShellTarget);

    /// <summary>
    /// The program a launcher starts, when the pin's program is a launcher named after it:
    /// <c>Battle.net Launcher.exe</c> beside <c>Battle.net.exe</c>. Null for anything else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Such a launcher opens no window of its own — it starts the program and exits — so the
    /// census, which matches by path and then by file name, never found the program under the
    /// pin, and the dot stayed dark however long it ran. Found 2026-10-03 on the Battle.net pin
    /// the games scan had made from Blizzard's own Start menu shortcut, which points at the
    /// launcher and carries no app ID to tie the two together.
    /// </para>
    /// <para>
    /// Narrow on purpose: the name without <c>Launcher</c>, in the same folder, and only if that
    /// file is there. Lighting a pin by any program beside it would light the wrong pin wherever
    /// several share a folder. Read as the pin is read, so the file is looked for once.
    /// </para>
    /// </remarks>
    /// <param name="target">The pin's target.</param>
    /// <param name="linkTarget">Where it points, when it is a shortcut: see <see cref="ResolveLinkTarget"/>.</param>
    public static string? LaunchedProgram(string? target, string? linkTarget)
    {
        if ((linkTarget ?? target) is not { Length: > 0 } program
            || !Path.GetExtension(program).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(program))
        {
            return null;
        }

        const string suffix = "Launcher";
        var name = Path.GetFileNameWithoutExtension(program);
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var stem = name[..^suffix.Length].TrimEnd(' ', '-', '_', '.');
        if (stem.Length == 0 || Path.GetDirectoryName(program) is not { Length: > 0 } folder)
        {
            return null;
        }

        var launched = Path.Combine(folder, stem + ".exe");
        return FileExists(launched) ? launched : null;
    }

    /// <summary>
    /// Whether a file is there — for one on a path that may be slow to answer, as last read
    /// behind the dock's back, and not until it has been (<see cref="SlowPaths"/>).
    /// </summary>
    private static bool FileExists(string path) =>
        SlowPaths.IsSlow(path) ? Slow.Ask("file", path, File.Exists, false) : File.Exists(path);

    /// <summary>Whether a path is a folder's, answered as <see cref="FileExists"/> is.</summary>
    private static bool IsFolder(string path) =>
        SlowPaths.IsSlow(path) ? StampOf(path)?.Folder ?? false : Directory.Exists(path);

    /// <summary>
    /// When a file on a path that may be slow to answer was last written, and whether it is a
    /// folder — the two things asked of the disk before a thumbnail — as last read, or null
    /// until they have been, or for a file that cannot be asked about.
    /// </summary>
    private static (DateTime Written, bool Folder)? StampOf(string path) =>
        Slow.Ask<(DateTime Written, bool Folder)?>("stamp", path, ReadStamp, null);

    /// <summary>What Windows gives as the time a file that is not there was written: the start of 1601.</summary>
    private static readonly DateTime NotThere = DateTime.FromFileTimeUtc(0);

    private static (DateTime Written, bool Folder)? ReadStamp(string path)
    {
        try
        {
            return (File.GetLastWriteTimeUtc(path), Directory.Exists(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The shell's icon for a target — read behind the dock's back, and null until it has been,
    /// for one on a path that may be slow to answer, or a shortcut that points at one.
    /// </summary>
    /// <param name="target">What the shell is asked about.</param>
    /// <param name="opens">Where it points, for a shortcut.</param>
    private static ImageSource? ShellIcon(string target, string? opens = null) =>
        SlowPaths.IsSlow(target) || SlowPaths.IsSlow(opens)
            ? Slow.AskOnce("icon", target, path => ShellIcons.Load(path, IconPixelSize), opens)
            : ShellIcons.Load(target, IconPixelSize);

    /// <summary>
    /// What a pin on a path that may be slow to answer is drawn as while its icon is not known,
    /// and when it cannot be read — the share not there: Windows' plain document, or its folder
    /// for a target with no extension. Windows' own files, so nothing is asked of the path.
    /// </summary>
    private static ImageSource? StandInFor(string target) =>
        StandIns.GetOrAdd(
            Path.GetExtension(Path.TrimEndingDirectorySeparator(target)).Length == 0,
            folder => ShellIcons.LoadFromLocation(
                folder ? @"%SystemRoot%\System32\imageres.dll,-3" : @"%SystemRoot%\System32\imageres.dll,-2",
                IconPixelSize));

    /// <summary>
    /// The app ID a pinned shortcut gives what it starts (<see cref="ShellLink.AppId"/>), or null
    /// for a pin that is not a shortcut, or a shortcut that gives none.
    /// </summary>
    public static string? ShortcutAppId(string? target) =>
        target is not { Length: > 0 } path || !Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? null
        : SlowPaths.IsSlow(path) ? Slow.Ask<string?>("app id", path, ShellLink.AppId, null)
        : ShortcutAppIdCache.GetOrAdd(path, ShellLink.AppId);

    /// <summary>
    /// Which windows are a document pin's: those whose title names the document, among the windows
    /// of the app that opens it — see <see cref="DocumentWindows"/>. Null for a pin that opens no
    /// document: a program, a folder, a command, a web address, or a file that is not there.
    /// </summary>
    /// <remarks>
    /// The app is the shell's for the file's type, by its app ID where it has one and by its
    /// program where the shell will say — Photoshop's <c>.psd</c> has neither, and is known by
    /// its title alone. A shortcut opens what it points at, so it is asked about that.
    /// </remarks>
    /// <param name="target">The pin's target.</param>
    /// <param name="linkTarget">Where it points, when it is a shortcut: see <see cref="ResolveLinkTarget"/>.</param>
    public static RunningTarget? DocumentTarget(string? target, string? linkTarget)
    {
        if (DocumentFile(target, linkTarget) is not { } path)
        {
            return null;
        }

        var (appId, program) = HandlerCache.GetOrAdd(
            Path.GetExtension(path), type => (ShellVerbs.HandlerAppId(type), ShellVerbs.HandlerProgram(type)));

        return new RunningTarget { Document = Path.GetFileName(path), AppId = appId, Program = program };
    }

    /// <summary>
    /// The file a pin opens as a document — the pin's own, or what its shortcut points at — or
    /// null for a pin that opens none: a program, a folder, a command, a web address, a file with
    /// no extension, or one that is not there. The file <see cref="DocumentTarget"/> looks for in
    /// windows' titles, and the one the item editor's <em>Open with</em> apps are given.
    /// </summary>
    /// <param name="target">The pin's target.</param>
    /// <param name="linkTarget">Where it points, when it is a shortcut: see <see cref="ResolveLinkTarget"/>.</param>
    public static string? DocumentFile(string? target, string? linkTarget)
    {
        var opens = string.Equals(Path.GetExtension(target), ".lnk", StringComparison.OrdinalIgnoreCase)
            ? linkTarget
            : target;

        return opens is { Length: > 0 } path
            && !DockCommands.IsCommand(path)
            && Path.IsPathFullyQualified(path)
            && Path.GetExtension(path) is { Length: > 1 } extension
            && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            && FileExists(path)
                ? path
                : null;
    }

    /// <summary>
    /// The folder a pin opens in File Explorer — a folder or a drive, This PC, the Recycle Bin,
    /// a shortcut to a folder — by the shell's own name for it, which is what File Explorer's
    /// windows showing it are found by: see <see cref="DockItem.RunningTarget"/>. Null for a pin
    /// that opens no folder.
    /// </summary>
    /// <param name="target">The pin's target.</param>
    /// <param name="linkTarget">Where it points, when it is a shortcut: see <see cref="ResolveLinkTarget"/>.</param>
    /// <remarks>
    /// A shortcut opens what it points at, so it is asked about that, and one the shell cannot
    /// resolve opens nothing that can be named. An executable and a command are answered
    /// without asking, being the commonest pins and never folders.
    /// </remarks>
    public static string? ExplorerFolder(string? target, string? linkTarget)
    {
        var opens = string.Equals(Path.GetExtension(target), ".lnk", StringComparison.OrdinalIgnoreCase)
            ? linkTarget
            : target;

        return opens is not { Length: > 0 } path
            || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || DockCommands.IsCommand(path) ? null
            : SlowPaths.IsSlow(path) ? Slow.Ask<string?>("folder", path, ShellNames.FolderName, null)
            : ExplorerFolderCache.GetOrAdd(path, ShellNames.FolderName);
    }

    /// <summary>
    /// The executable behind a pinned shortcut, or <see langword="null"/> for anything that
    /// is not one.
    /// </summary>
    /// <remarks>
    /// A <c>.lnk</c> is stored as the shortcut, because that is what carries the arguments,
    /// the working directory and the icon its author chose — but nothing on the desktop runs
    /// under the shortcut's own path, so <see cref="RunningAppsService"/> needs the target to
    /// match against. See <see cref="ShellLink"/>.
    /// </remarks>
    public static string? ResolveLinkTarget(string? target)
    {
        if (target is not { Length: > 0 } path
            || !Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A shortcut that is itself on a share: read behind the dock's back, and not known until it is.
        if (SlowPaths.IsSlow(path))
        {
            return Slow.Ask<string?>("link", path, ShellLink.ResolveTarget, null);
        }

        if (LinkTargetCache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        var resolved = ShellLink.ResolveTarget(path);
        LinkTargetCache[path] = resolved;
        return resolved;
    }

    /// <summary>
    /// What makes two pins the same, for turning away a drop of something already on the
    /// dock. Null for a pin with nothing to compare — a Store app, or a separator.
    /// </summary>
    /// <remarks>
    /// Deliberately the stored target rather than the resolved one: a shortcut and the
    /// executable behind it are different pins on purpose, since the shortcut can carry
    /// arguments, a working directory and an icon the bare executable does not. Anything
    /// that is not a path — the edit dialog takes free text, and a web address is a
    /// legitimate thing to pin — is compared as written.
    /// </remarks>
    public static string? TargetKey(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        var trimmed = target.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return trimmed;
        }

        try
        {
            // So that a folder dropped as C:\Work\ matches one pinned as C:\Work.
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or IOException)
        {
            return trimmed;
        }
    }

    /// <summary>Resolves icons for items that do not have one yet.</summary>
    /// <param name="items">The items.</param>
    /// <param name="iconSet">The set the dock draws from, or null for the apps' own icons.</param>
    public void ResolveIcons(IEnumerable<DockItem> items, IconSet? iconSet = null)
    {
        foreach (var item in items)
        {
            item.Icon ??= LoadIcon(item, iconSet);
        }
    }

    /// <summary>
    /// The icon for an item: the user's chosen image if there is one and it still exists;
    /// otherwise, for a file Windows can show by its contents, its thumbnail; otherwise, for a folder given a colour, the
    /// folder the dock draws; otherwise the icon set's, if a set is in use and has one for it;
    /// otherwise whatever the shell has for the target.
    /// </summary>
    /// <remarks>
    /// The user's own choice beats the set because it is the more particular of the two: it
    /// was made for this one item, and a set is made for everybody's. A picture's thumbnail
    /// sits between them for the same reason — it is this one file, where the most a set can
    /// match a picture by is its type, and would draw every photo on the dock the same. So does
    /// a drawn folder: its colour and symbol were chosen for this one folder. A set with
    /// nothing for an item leaves it its own icon rather than a blank, so a small set is a
    /// usable one.
    /// </remarks>
    public static ImageSource? LoadIcon(DockItem item, IconSet? iconSet = null)
    {
        // Only a thumbnail has one; whatever the item showed before, it shows what it is given now.
        item.TypeIcon = null;
        item.TypeLabel = null;
        item.OpenWithIcons = [];

        if (item.IsGroup)
        {
            return GroupIcon(item, iconSet);
        }

        if (item.IconPath is not { Length: > 0 } && ThumbnailFor(item) is { } thumbnail)
        {
            MarkFileType(item, thumbnail: true);
            return thumbnail;
        }

        MarkFileType(item, thumbnail: false);

        // The set's key carries when its files last changed, so an edited set is not served
        // from what was cached for the old one.
        var key = $"{iconSet?.Key}{item.IconPath}{item.ShellTarget}{item.FolderColor}{item.FolderSymbol}{item.FolderText}{item.FolderSymbolTone}";

        // What the shell is asked about, or the image chosen, may be on a share: such an icon
        // is made from answers read behind the dock's back, kept only for as long as they stand,
        // and drawn as a plain document or folder while its own is not known.
        var slowTarget = SlowPaths.IsSlow(item.ShellTarget) || SlowPaths.IsSlow(item.LinkTarget);
        var slow = slowTarget || SlowPaths.IsSlow(item.IconPath);
        var version = slow ? Slow.Version : 0;
        if (slow)
        {
            if (SlowIconCache.TryGetValue(key, out var made) && made.Version == version)
            {
                return made.Icon ?? (slowTarget ? StandInFor(item.ShellTarget) : null);
            }
        }
        else if (IconCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var icon = item.IconPath is { Length: > 0 } custom ? LoadImageFile(custom) : null;

        // Drawn rather than read, from nothing but the pin's own two settings — so an image
        // chosen for it that has since gone missing falls back to the folder chosen with it.
        icon ??= FolderArt.For(item.FolderColor, item.FolderSymbol, item.FolderText, item.FolderSymbolTone);

        if (icon is null && iconSet is not null)
        {
            icon = iconSet.IconFor(SubjectOf(item, iconSet));
        }

        // A command carries no target the shell could be asked about, so its image ships
        // with the application. Still behind the user's own choice, like every other icon.
        icon ??= DockCommands.IsCommand(item.ShellTarget)
            ? DockCommands.IconFor(item.ShellTarget)
            : DockPresets.IsRecycleBin(item.ShellTarget)
                ? RecycleBinIcon()
                : ShellIcon(item.ShellTarget, item.LinkTarget);

        // Kept with the count of answers it was made at, and a stand-in drawn where the
        // target's own icon is not known, or cannot be read: see above.
        if (slow)
        {
            SlowIconCache[key] = (version, icon);
            return icon ?? (slowTarget ? StandInFor(item.ShellTarget) : null);
        }

        // The Recycle Bin is drawn full or empty and changes between the two by itself, so it
        // is the one icon read afresh every time. A cached copy is wrong from the moment the
        // bin changes — and a bin unpinned, emptied and pinned again would come back wrong,
        // because nothing tells a dock about a pin it does not have. Forgetting the entry on
        // each change was the first answer, and that was the hole in it.
        // The light and dark switch the same: its picture is the mode Windows is in; and the
        // weather, whose picture is the weather now.
        if (!DockPresets.IsRecycleBin(item.ShellTarget) && !DockCommands.IsLive(item.ShellTarget))
        {
            IconCache[key] = icon;
        }

        return icon;
    }

    /// <summary>
    /// The icons of the apps a file is set to open with, in their order — those there is an icon
    /// for — or none, for a file opening as Windows opens it and for anything else
    /// (<see cref="DockItem.OpenWithIcons"/>). Each read once (<see cref="OpenWithApps.IconOf(OpenWithApp, string?)"/>).
    /// </summary>
    private static IReadOnlyList<ImageSource> OpenWithIconsOf(DockItem item) =>
        item.OpensDocument is { } document && item.OpenWith.Count > 0
            ? [.. OpenWithApps.Effective(item.OpenWith, Path.GetExtension(document))
                .Select(app => OpenWithApps.IconOf(app, Path.GetExtension(document))).OfType<ImageSource>()]
            : [];

    /// <summary>
    /// A group's icon: the first four of what it holds, two by two on a tile
    /// (<see cref="GroupArt"/>), and never anything else — an image a hand-edited file names for
    /// it included, as the item editor offers none. Resolves what it holds on the way, so the
    /// group opens with their icons ready.
    /// </summary>
    private static ImageSource? GroupIcon(DockItem group, IconSet? iconSet)
    {
        foreach (var child in group.Children)
        {
            child.Icon ??= LoadIcon(child, iconSet);
        }

        // All of them: the picture draws the first four, and may say how many more there are.
        return GroupArt.For([.. group.Children.Select(child => child.Icon)]);
    }

    /// <summary>
    /// The Recycle Bin, full or empty as it is now: Windows' icon for what the bin holds,
    /// rather than the shell's icon for the bin, which no longer reliably follows it — see
    /// <see cref="RecycleBin.IconLocation"/>. The shell's is the fallback, for a location that
    /// names no icon.
    /// </summary>
    private static ImageSource? RecycleBinIcon() =>
        ShellIcons.LoadFromLocation(RecycleBin.IconLocation(RecycleBin.IsEmpty()), IconPixelSize)
        ?? ShellIcons.Load(DockPresets.RecycleBinTarget, IconPixelSize);

    /// <summary>
    /// Whether a pin's target is a file that can be shown by its contents — a picture, a video, a
    /// document whose type has a thumbnail handler, or one the dock draws itself
    /// (<see cref="DrawnThumbnails"/>) — and so has a thumbnail it could be drawn with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A path on this machine or a share, and nothing else: a web address can end in
    /// <c>.png</c> too, and asking the shell for its thumbnail would be a download on the
    /// thread that draws the dock.
    /// </para>
    /// <para>
    /// Never a shortcut, whose handler hands on whatever its target has: a shortcut stands for
    /// what it starts and keeps that's icon. A folder is ruled out where the thumbnail is read
    /// (<see cref="ThumbnailFor"/>), as telling one needs the disk.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// A file the dock looks into is counted once it has been drawn, unless its type is one known
    /// to carry a thumbnail (<see cref="DrawnThumbnails.Known"/>): a text file is looked into as
    /// well, and should not be offered its icon instead of a thumbnail it does not have.
    /// </remarks>
    /// <summary>
    /// Whether a target is a file the dock would look for a thumbnail of at all — by Windows or
    /// by looking inside — and so one whose changes on disk are worth hearing.
    /// </summary>
    public static bool CouldHaveThumbnail(string? target) => SourceOf(target) != ThumbnailSource.None;

    public static bool HasThumbnail(string? target) => SourceOf(target) switch
    {
        ThumbnailSource.Shell => true,
        ThumbnailSource.Dock => DrawnThumbnails.Known(Path.GetExtension(target!))
            || (DrawnCache.TryGetValue(target!, out var drawn) && drawn.Image is not null),
        _ => false
    };

    /// <summary>
    /// Who draws a target's thumbnail: Windows where it can, so a program that adds thumbnails
    /// for a type — Acrobat's for PDFs, once turned on — is used as Explorer uses it, and the dock
    /// for the rest, by looking inside the file.
    /// </summary>
    private static ThumbnailSource SourceOf(string? target)
    {
        if (target is not { Length: > 0 } path || !Path.IsPathFullyQualified(path))
        {
            return ThumbnailSource.None;
        }

        var extension = Path.GetExtension(path);
        if (!ThumbnailTypes.TryGetValue(extension, out var source))
        {
            source = extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ThumbnailSource.None
                : ShellIcons.IsPictureType(extension) || ShellIcons.HasThumbnailHandler(extension) ? ThumbnailSource.Shell
                : DrawnThumbnails.LooksInside(extension) && !IsProgramType(extension) ? ThumbnailSource.Dock
                : ThumbnailSource.None;
            ThumbnailTypes[extension] = source;
        }

        return source;
    }

    /// <summary>
    /// Whether a target is a program Windows can start as administrator — one whose type has
    /// the shell's <c>runas</c> verb (<see cref="ShellVerbs.HasRunAs"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A shortcut counts by what it points at, and is still what is started, so it keeps its
    /// arguments; one the shell cannot resolve has nothing to say it is a program. A bare name
    /// the shell finds on the <c>PATH</c> — <c>notepad.exe</c> — counts; a web address does
    /// not, whatever it ends in.
    /// </para>
    /// <para>
    /// Not a Store app, which has no path and no type to ask: that is
    /// <see cref="CanRunAppAsAdministrator"/>.
    /// </para>
    /// </remarks>
    /// <param name="target">The pin's target.</param>
    /// <param name="linkTarget">What it points at, for a shortcut; see <see cref="ResolveLinkTarget"/>.</param>
    public static bool CanRunAsAdministrator(string? target, string? linkTarget)
    {
        var program = Path.GetExtension(target ?? string.Empty).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            ? linkTarget
            : target;

        if (program is not { Length: > 0 } path
            || (Uri.TryCreate(path, UriKind.Absolute, out var address) && !address.IsFile))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        if (!RunAsTypes.TryGetValue(extension, out var elevates))
        {
            elevates = ShellVerbs.HasRunAs(extension);
            RunAsTypes[extension] = elevates;
        }

        return elevates;
    }

    /// <summary>
    /// Whether Windows can start a Store app as administrator: whether Start's menu for it has
    /// <em>Run as administrator</em> (<see cref="ShellVerbs.ItemHasRunAs"/>). Asked once per app,
    /// and then known.
    /// </summary>
    /// <remarks>
    /// Asked on the calling thread, which must be STA, at up to a fifth of a second; the item
    /// editor asks it so, for the one app it shows. The dock learns its pins' answers off its
    /// thread instead (<see cref="LearnRunAsAdministrator"/>), and an item made before the answer
    /// is known says no until it is.
    /// </remarks>
    public static bool CanRunAppAsAdministrator(string aumid) =>
        RunAsApps.GetOrAdd(aumid, id => ShellVerbs.ItemHasRunAs($@"shell:AppsFolder\{id}"));

    /// <summary>
    /// Asks, on a thread of its own, whether each of the Store apps among some items can be
    /// started as administrator, for those not yet known, and calls back on that thread with
    /// each app's answer as it comes.
    /// </summary>
    /// <returns>False when there was nothing to ask, and nothing will be called back.</returns>
    public static bool LearnRunAsAdministrator(IEnumerable<DockItem> items, Action<string, bool> learned)
    {
        var asked = items
            .Select(item => item.Aumid)
            .OfType<string>()
            .Where(aumid => aumid.Length > 0 && !RunAsApps.ContainsKey(aumid))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (asked.Count == 0)
        {
            return false;
        }

        var thread = new Thread(() =>
        {
            foreach (var aumid in asked)
            {
                learned(aumid, CanRunAppAsAdministrator(aumid));
            }
        })
        {
            IsBackground = true,
            Name = "Store apps' Run as administrator"
        };

        // The shell's menus are apartment-threaded.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return true;
    }

    /// <summary>
    /// A file's thumbnail, or null for a pin that has none to show (<see cref="HasThumbnail"/>),
    /// one whose user asked for the icon instead, a folder, or a file the shell has no thumbnail for.
    /// </summary>
    /// <remarks>
    /// Only a thumbnail Windows has already made is had at once. Any other is null the first
    /// time it is asked for: it is made on a thread of its own, and <see cref="ThumbnailDrawn"/>
    /// says when it is there to be asked for again.
    /// </remarks>
    public static ImageSource? ThumbnailFor(DockItem item)
    {
        var source = item.UseIconNotThumbnail || item.Aumid is { Length: > 0 }
            ? ThumbnailSource.None
            : SourceOf(item.TargetPath);
        if (source == ThumbnailSource.None)
        {
            return null;
        }

        var path = item.TargetPath!;

        // On a share, the disk is asked behind the dock's back, and there is no thumbnail until
        // it has answered: the file's icon meanwhile, as for one still being made.
        var slow = SlowPaths.IsSlow(path);
        bool? folder = null;
        DateTime written;
        if (slow)
        {
            if (StampOf(path) is not { } stamp)
            {
                return null;
            }

            (written, folder) = stamp;

            // Not there, as far as could be told — a share that does not answer says the same —
            // so there is nothing to draw, and the thread that draws thumbnails is not sent to
            // wait on it. It is asked again as any old answer is, and drawn once it is there.
            if (written == NotThere)
            {
                return null;
            }
        }
        else
        {
            try
            {
                // A file that is not there reads as written in 1601, which is as good a stamp as
                // any: the miss is kept until the file appears.
                written = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        if (ThumbnailCache.TryGetValue(path, out var cached) && cached.Written == written)
        {
            return cached.Image;
        }

        if (DrawnCache.TryGetValue(path, out var drawn) && drawn.Written == written)
        {
            ThumbnailCache[path] = drawn;
            return drawn.Image;
        }

        if (source == ThumbnailSource.Shell)
        {
            // A folder has a thumbnail too, of what it holds, but a folder named like a file
            // keeps the folder's icon. Asked only on a miss, so a pin already read costs nothing more.
            if (folder ?? Directory.Exists(path))
            {
                ThumbnailCache[path] = (written, null);
                return null;
            }

            // What Windows has made already is taken at once, so a dock coming up shows its
            // pictures from the start; what it would have to make is made off this thread —
            // as is every thumbnail of a file on a share, which even to look for is to ask it.
            if (!slow && ShellIcons.LoadCachedThumbnail(path, IconPixelSize) is { } image)
            {
                ThumbnailCache[path] = (written, image);
                return image;
            }
        }

        // Nothing is kept for it yet, so it is asked again once drawn. A folder the dock looks
        // into is turned away by the drawing.
        DrawLater(path, written, source);

        // A file on a share heard to have changed is read again whole, where any other has its
        // picture swapped in place: the one it had stays up until the new one is made.
        return slow && ThumbnailCache.TryGetValue(path, out var old) ? old.Image : null;
    }

    /// <summary>
    /// Queues a file for its thumbnail to be made off the dock's thread — by Windows, or by the
    /// dock — and starts a thread to make what is queued if none is: one at a time, so a dock
    /// of PDFs does not open them all at once, and Windows is not asked for many videos at once,
    /// which it makes one by one and gives up on some of.
    /// </summary>
    private static void DrawLater(string path, DateTime written, ThumbnailSource source, int attempt = 0)
    {
        lock (DrawQueue)
        {
            // A file asked for again while queued, or waiting to be tried again, is not queued twice.
            if (attempt == 0 && !Drawing.Add(path))
            {
                return;
            }

            DrawQueue.Enqueue((path, written, source, attempt));
            if (_drawer)
            {
                return;
            }

            _drawer = true;
        }

        var thread = new Thread(DrawQueued)
        {
            IsBackground = true,
            Name = "Thumbnails the dock draws",
            Priority = ThreadPriority.BelowNormal
        };

        // WPF's images are made on it, and WPF wants an STA thread for them.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// Tells each listener a thumbnail is made, one at a time, so one that throws neither keeps
    /// it from the rest nor — on this thread, where nothing would catch it — takes the dock down.
    /// </summary>
    private static void Announce(string path)
    {
        foreach (var listener in ThumbnailDrawn?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<string>)listener)(path);
            }
            catch (Exception)
            {
                // A listener's own failure is its own: the thumbnail is kept, and asked for again.
            }
        }
    }

    /// <summary>Draws what is queued, and ends when nothing is.</summary>
    private static void DrawQueued()
    {
        while (true)
        {
            (string Path, DateTime Written, ThumbnailSource Source, int Attempt) next;
            lock (DrawQueue)
            {
                if (DrawQueue.Count == 0)
                {
                    _drawer = false;
                    return;
                }

                next = DrawQueue.Dequeue();
            }

            // Where Windows has nothing, the dock looks for itself: a type Windows counts as a
            // picture may have no thumbnail handler — Photoshop registers its files as pictures
            // and, on a machine without its handler, Windows has no thumbnail for them.
            var image = next.Source == ThumbnailSource.Shell
                ? ShellIcons.LoadThumbnail(next.Path, IconPixelSize)
                  ?? (DrawnThumbnails.LooksInside(Path.GetExtension(next.Path)) ? DrawnThumbnails.Draw(next.Path, IconPixelSize) : null)
                : DrawnThumbnails.Draw(next.Path, IconPixelSize);

            // Windows gives up on a thumbnail now and then while it is making others — measured
            // with videos asked for together — and a miss kept would show the icon for the rest
            // of the session. So it is asked again, a little later, before the icon is settled on.
            // What the dock reads itself would read the same again, and is not.
            if (image is null && next.Source == ThumbnailSource.Shell && next.Attempt < ShellRetries)
            {
                var again = next;
                _ = Task.Delay(ShellRetryDelay).ContinueWith(
                    _ => DrawLater(again.Path, again.Written, again.Source, again.Attempt + 1),
                    TaskScheduler.Default);
                continue;
            }

            DrawnCache[next.Path] = (next.Written, image);

            lock (DrawQueue)
            {
                Drawing.Remove(next.Path);
            }

            if (image is not null)
            {
                Announce(next.Path);
            }
        }
    }

    /// <summary>
    /// Sets how a file shows its type, for <see cref="LoadIcon"/>: as chosen for the item, or its
    /// own — what opens it where apps are chosen for it or it has a thumbnail, the badge on a file
    /// shown by its icon. What opens it is the chosen apps' icons, or, with none chosen, the type's
    /// icon. Nothing for what is no plain file (<see cref="TypeLabelOf"/>), unless it has a thumbnail.
    /// </summary>
    /// <remarks>
    /// The apps' icons are the type's icon's place and choice, not a mark of their own, so a mark
    /// chosen in the item editor holds for a file with apps too: drawn whatever was chosen, they had
    /// left the choice doing nothing (reported 2026-12-05).
    /// </remarks>
    private static void MarkFileType(DockItem item, bool thumbnail)
    {
        if (item.IsGroup)
        {
            return;
        }

        var label = TypeLabelOf(item);
        if (!thumbnail && label is null)
        {
            return;
        }

        var chosen = item.FileTypeMark;
        IReadOnlyList<ImageSource> apps = chosen is null or FileTypeMark.Icon ? OpenWithIconsOf(item) : [];
        switch (chosen ?? (apps.Count > 0 || thumbnail ? FileTypeMark.Icon : FileTypeMark.Badge))
        {
            case FileTypeMark.Icon when apps.Count > 0:
                item.OpenWithIcons = apps;
                break;
            case FileTypeMark.Icon:
                item.TypeIcon = DefaultAppIconOf(item.TargetPath!) ?? TypeIconOf(item.TargetPath!);
                break;
            case FileTypeMark.Badge:
                item.TypeLabel = label;
                break;
        }
    }

    /// <summary>
    /// Types that start something rather than open as a document: programs, the scripts Windows
    /// runs as commands, installers and Control Panel items, and shortcuts, which stand for what
    /// they start. Such a pin keeps its own icon, with no type on it and nothing looked for inside.
    /// </summary>
    /// <remarks>
    /// A list rather than Windows' word: whether a type has <em>Run as administrator</em> is no
    /// test of it — a reader can give PDFs the verb, as one on the machine this was written on
    /// does. A script written as text — PowerShell, Python, JavaScript — is a file to read, and
    /// is drawn as one.
    /// </remarks>
    private static readonly HashSet<string> ProgramTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".msi", ".msc", ".cpl", ".bat", ".cmd", ".pif", ".lnk", ".url", ".appref-ms"
    };

    /// <summary>Whether a type of file starts something rather than opens as a document — see <see cref="ProgramTypes"/>.</summary>
    public static bool IsProgramType(string extension) => ProgramTypes.Contains(extension);

    /// <summary>
    /// The label a file shown by its icon carries (<see cref="DockItem.TypeLabel"/>): its
    /// extension in capitals, at most five letters — or null for what is not a plain file.
    /// </summary>
    /// <remarks>
    /// Not for a program, nor a shortcut, which stands for what it starts (<see cref="IsProgramType"/>),
    /// nor a folder, a Store app, a command or
    /// the Recycle Bin; not for an item given an image of its own, whose look was chosen; and not
    /// for a file with no extension, which has nothing to say.
    /// </remarks>
    public static string? TypeLabelOf(DockItem item)
    {
        if (item.IsGroup
            || item.Aumid is { Length: > 0 }
            || item.IconPath is { Length: > 0 }
            || item.FolderColor is { Length: > 0 }
            || item.TargetPath is not { Length: > 0 } path
            || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        var extension = Path.GetExtension(path);
        if (extension.Length < 2 || IsProgramType(extension) || IsFolder(path))
        {
            return null;
        }

        var label = extension[1..].ToUpperInvariant();
        return label.Length > 5 ? label[..5] : label;
    }

    /// <summary>
    /// The icon of the app Windows opens a file's type with — its program's own, as Windows' <em>Open
    /// with</em> list has it — for what opens a file with none chosen (<see cref="FileTypeMark.Icon"/>,
    /// <em>App</em> in the item editor); null where Windows has no app for the type.
    /// </summary>
    /// <remarks>
    /// Not the type's own icon, which is the document an app draws for its files — KMPlayer's
    /// <c>.mkv</c> a page with its logo on it. Beside a file with apps chosen, which shows the apps'
    /// own, the same app was drawn two ways on the dock (reported 2026-12-05).
    /// </remarks>
    private static ImageSource? DefaultAppIconOf(string path) =>
        OpenWithApps.DefaultFor(Path.GetExtension(path)) is { } windows ? OpenWithApps.IconOf(windows) : null;

    /// <summary>
    /// The icon of a file's type, for an item drawn by the file's thumbnail to put over it
    /// (<see cref="DockItem.TypeIcon"/>): read once a type, the shell's for the first file of it met.
    /// </summary>
    private static ImageSource? TypeIconOf(string path)
    {
        var extension = Path.GetExtension(path);
        if (BadgeCache.TryGetValue(extension, out var known))
        {
            return known;
        }

        if (!SlowPaths.IsSlow(path))
        {
            return BadgeCache.GetOrAdd(extension, _ => ShellIcons.Load(path, IconPixelSize));
        }

        // Of a file on a share, kept only once it is read: the next file of the type is asked
        // again rather than given nothing for good.
        var icon = ShellIcon(path);
        if (icon is not null)
        {
            BadgeCache[extension] = icon;
        }

        return icon;
    }

    /// <summary>
    /// What an icon set is told about an item.
    /// </summary>
    /// <remarks>
    /// The two questions that cost something are asked only of a set that would use the
    /// answer: whether the target is a folder is a trip to the filesystem, and whether the
    /// Recycle Bin is empty a shell query of tens of milliseconds — see
    /// <see cref="RecycleBin.IsEmpty"/>. Neither is on the wave's path; both are on the path
    /// of every rebuild of the items, and of every change the shell announces to the bin.
    /// </remarks>
    internal static IconSubject SubjectOf(DockItem item, IconSet iconSet)
    {
        var isFolder = false;
        if (iconSet.MatchesFolders && item.TargetPath is { Length: > 0 } target)
        {
            isFolder = DriveSpace.RootOf(target) is null && IsFolder(target);
        }

        bool? binEmpty = iconSet.MatchesRecycleBinState && DockPresets.IsRecycleBin(item.TargetPath)
            ? RecycleBin.IsEmpty()
            : null;

        return new IconSubject(item.TargetPath, item.LinkTarget, item.Aumid, isFolder, binEmpty);
    }

    /// <summary>
    /// Forgets what has been read from the shell — icons, thumbnails, where shortcuts point and
    /// which targets are folders, and what opens a document — so a changed file on disk is picked up.
    /// </summary>
    public static void ClearIconCache()
    {
        IconCache.Clear();
        SlowIconCache.Clear();
        ThumbnailCache.Clear();
        DrawnCache.Clear();
        BadgeCache.Clear();
        LinkTargetCache.Clear();
        ExplorerFolderCache.Clear();
        ShortcutAppIdCache.Clear();
        HandlerCache.Clear();

        // What is on a share is read again behind the dock's back, and shown as it was meanwhile.
        Slow.ReadAgain();
        OpenWithApps.Forget();
    }

    /// <summary>
    /// Forgets what depends on which app opens which type of file — icons, the types' icons,
    /// Windows' thumbnails, what each type has and opens with — once associations have changed,
    /// so a default app chosen in Settings shows on the dock. Pages the dock drew from files
    /// themselves are kept: nothing about them has changed.
    /// </summary>
    public static void ForgetAssociations()
    {
        IconCache.Clear();
        SlowIconCache.Clear();
        BadgeCache.Clear();
        ThumbnailCache.Clear();
        ThumbnailTypes.Clear();
        RunAsTypes.Clear();
        HandlerCache.Clear();

        // The icons of files on a share are the shell's too, and are read again behind the dock's back.
        Slow.ReadAgain();
        OpenWithApps.Forget();
    }

    /// <summary>
    /// Loads an icon from a file the user picked.
    /// </summary>
    /// <remarks>
    /// Executables, shortcuts and .ico files go through the shell, which knows how to pick
    /// a frame out of them; ordinary images are decoded directly. Decoding is done on load
    /// so the file is not left locked — a dock holding a handle on someone's PNG would stop
    /// them moving or deleting it.
    /// </remarks>
    /// <remarks>
    /// A file on a share is read behind the dock's back (<see cref="SlowPaths"/>), and is null
    /// until it has been.
    /// </remarks>
    public static ImageSource? LoadImageFile(string path) =>
        SlowPaths.IsSlow(path) ? Slow.AskOnce("image", path, ReadImageFile) : ReadImageFile(path);

    private static ImageSource? ReadImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".exe" or ".dll" or ".lnk" or ".ico")
        {
            return ShellIcons.Load(path, IconPixelSize);
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.UriSource = new Uri(path);
            bitmap.DecodePixelWidth = IconPixelSize;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or UriFormatException or ArgumentException)
        {
            // Not an image this machine can decode; fall back to the target's own icon.
            return null;
        }
    }

    /// <summary>
    /// Prefers the executable's own description ("Windows Command Processor") over a
    /// hard-coded name, so the dock is labelled in the user's display language.
    /// </summary>
    private static string DescribeApp(string path, string fallback)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var description = info.FileDescription?.Trim();
            return string.IsNullOrEmpty(description) ? fallback : description;
        }
        catch (FileNotFoundException)
        {
            return fallback;
        }
    }
}
