using System.Windows.Threading;
using ArtDock.Dock;
using ArtDock.Interop;

namespace ArtDock.Services;

/// <summary>
/// Tracks which applications currently have windows open, and which window to raise when one
/// of them is clicked in the dock.
/// </summary>
/// <remarks>
/// <para>
/// Driven by <c>SetWinEventHook</c> rather than a polling timer: window churn is bursty and
/// mostly absent, so a timer would either lag behind the user or burn CPU all day for
/// nothing. The hook fires on the dock's UI thread, whose message loop pumps it.
/// </para>
/// <para>
/// Events are debounced before a rescan. Opening a single app can raise dozens of
/// <c>EVENT_OBJECT_CREATE</c>s in a few milliseconds, and each rescan enumerates every
/// top-level window on the desktop.
/// </para>
/// <para>
/// A folder is lit by the File Explorer windows showing it, in any of their tabs, not by every
/// window of <c>explorer.exe</c>, which every folder window is — see <c>DockItem.RunningTarget</c>.
/// Which folders each window's tabs show is Explorer's to say (<see cref="ExplorerWindows.Tabs"/>),
/// and is asked after every rescan that finds a window of Explorer's, on a thread of its own:
/// the question crosses into Explorer's process, and a window of Explorer's that hangs must not
/// hang the dock with it. Going to another folder or tab makes and destroys no window, but it
/// does change the window's title, so an Explorer window's change of name is heard as well.
/// </para>
/// <para>
/// A window is known by its program's path and by Windows' name for its app
/// (<see cref="AppIds"/>), which is what a Store app's pin is matched by: its program is in a
/// package, or is a host that every such app shares. A document is lit by the windows whose title
/// names it (<see cref="DocumentWindows"/>), so a title's change is heard from every window in the
/// census — but the dock is told only when that changes a document's answer, not every title's,
/// or a console's spinner would have it look again several times a second.
/// </para>
/// </remarks>
public sealed class RunningAppsService : IDisposable
{
    /// <summary>The class of a File Explorer window, whose change of title may be a change of folder.</summary>
    private const string ExplorerWindowClass = "CabinetWClass";

    /// <summary>The program every File Explorer window belongs to, by file name.</summary>
    private const string ExplorerFileName = "explorer.exe";

    /// <summary>Every window in the census, in its order: front to back.</summary>
    private List<OpenWindow> _census = [];

    /// <summary>
    /// The windows of each running app no pin stands for, by its key, as the dock last counted
    /// them (<see cref="SetUnpinned"/>) — what such an app's <see cref="RunningTarget.Unpinned"/> finds.
    /// </summary>
    private IReadOnlyDictionary<string, IReadOnlyList<nint>> _unpinned = new Dictionary<string, IReadOnlyList<nint>>();

    /// <summary>The census's windows' titles, as last read: what a document is found by.</summary>
    private Dictionary<nint, string> _titles = [];

    /// <summary>
    /// The documents the dock has asked about, so a change of title is told of only when it
    /// changes one of their answers.
    /// </summary>
    private readonly HashSet<RunningTarget> _documents = [];

    /// <summary>
    /// Reads the titles again once a window's has changed. Started by the first change and not
    /// restarted by the rest, so a title changing all the time is read a few times a second —
    /// a debounce, restarted by every change, would never read it at all.
    /// </summary>
    private readonly DispatcherTimer _titleWatch = new(DispatcherPriority.Normal)
    {
        Interval = TimeSpan.FromMilliseconds(150)
    };

    /// <summary>Open windows keyed by their process's full image path.</summary>
    private readonly Dictionary<string, List<nint>> _windowsByPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The same windows keyed by executable file name alone.
    /// </summary>
    /// <remarks>
    /// Several apps that ship with Windows 11 are launcher stubs: pinning
    /// <c>C:\Windows\System32\notepad.exe</c> starts a process whose image path is
    /// <c>...\WindowsApps\Microsoft.WindowsNotepad_...\Notepad\Notepad.exe</c>, so matching on
    /// the full path alone never lights up the indicator. File names still line up across that
    /// redirection, which is what makes this a useful second key.
    /// </remarks>
    private readonly Dictionary<string, List<nint>> _windowsByFileName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// File Explorer's windows by the folders their tabs show, keyed by the shell's name for the
    /// folder (<see cref="ShellNames.FolderName"/>), in the census's order.
    /// </summary>
    private Dictionary<string, List<nint>> _windowsByFolder = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What Explorer last said its windows' tabs show.</summary>
    private IReadOnlyList<ExplorerTab> _tabs = [];

    /// <summary>
    /// Set to have Explorer's folders read again. Set while a reading is under way, it comes to
    /// one more reading, however many times it was set.
    /// </summary>
    private readonly AutoResetEvent _foldersWanted = new(false);

    private readonly DispatcherTimer _debounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(150)
    };

    /// <summary>
    /// The processes that own each program's windows, by image path, as of the last census —
    /// what is still running under a program when its windows have all gone.
    /// </summary>
    private Dictionary<string, HashSet<uint>> _processesByPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The programs whose last window has gone and whose process has not: see <see cref="ClosingPrograms{T}"/>.</summary>
    private readonly ClosingPrograms<nint> _closing = new(WindowsApi.HasExited, process => WindowsApi.CloseHandle(process));

    /// <summary>
    /// Looks at the closing programs ten times a second, while there are any. Not at Background
    /// priority, which the frame loop starves while the pointer is on the dock — and the pointer
    /// is on the dock, having just clicked.
    /// </summary>
    private readonly DispatcherTimer _closingWatch = new(DispatcherPriority.Normal)
    {
        Interval = TimeSpan.FromMilliseconds(100)
    };

    /// <summary>Held as a field so the GC cannot collect the delegate the hook still calls.</summary>
    private readonly WindowsApi.WinEventProc _hookCallback;

    private readonly List<nint> _hooks = [];

    /// <summary>
    /// Hears Explorer's settings change, for the one the census follows: whether the taskbar shows
    /// every desktop's windows (<see cref="VirtualDesktops.TaskbarShowsAllDesktops"/>), as last read.
    /// </summary>
    private RegistryKeyWatch? _taskbarSetting;

    private volatile bool _allDesktops;
    private readonly Dictionary<RunningTarget, int> _cycleIndex = [];

    /// <summary>When each open window was first seen, for <see cref="WindowsOf"/>.</summary>
    private readonly Dictionary<nint, long> _firstSeen = [];

    private long _nextSeen;

    /// <summary>
    /// The window in front, as last heard, and the window at the end of its chain of owners — the
    /// one in the census when the one in front is a dialog of it. Another program's only: the
    /// dock's own windows taking the foreground are not heard, and leave it as it was.
    /// </summary>
    private nint _foreground;

    private nint _foregroundRoot;

    /// <summary>Volatile, being read on the thread that reads Explorer's folders as well.</summary>
    private volatile bool _disposed;

    public RunningAppsService()
    {
        _hookCallback = OnWinEvent;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Rescan();
        };

        _titleWatch.Tick += (_, _) =>
        {
            _titleWatch.Stop();
            if (ReadTitles())
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };

        _closingWatch.Tick += (_, _) =>
        {
            var ended = _closing.Check(DateTime.UtcNow);
            if (!_closing.Any)
            {
                _closingWatch.Stop();
            }

            if (ended)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>Raised after the set of running applications changes, or the window in front does.</summary>
    public event EventHandler? Changed;

    /// <summary>Begins watching, and takes a first census of what is already open.</summary>
    public void Start()
    {
        var dock = Dispatcher.CurrentDispatcher;
        var reader = new Thread(() => ReadFolders(dock))
        {
            IsBackground = true,
            Name = "ArtDock folders"
        };

        // The shell's own apartment, as the dock's thread is.
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();

        Hook(WindowsApi.EVENT_SYSTEM_FOREGROUND, WindowsApi.EVENT_SYSTEM_FOREGROUND);
        Hook(WindowsApi.EVENT_OBJECT_CREATE, WindowsApi.EVENT_OBJECT_DESTROY);
        Hook(WindowsApi.EVENT_OBJECT_NAMECHANGE, WindowsApi.EVENT_OBJECT_NAMECHANGE);

        // The key holds many of Explorer's settings: a census only when this one has changed.
        _allDesktops = VirtualDesktops.TaskbarShowsAllDesktops();
        _taskbarSetting = RegistryKeyWatch.Start(
            Microsoft.Win32.Registry.CurrentUser,
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
            () =>
            {
                var all = VirtualDesktops.TaskbarShowsAllDesktops();
                if (all == _allDesktops)
                {
                    return;
                }

                _allDesktops = all;
                dock.BeginInvoke(() =>
                {
                    if (!_disposed)
                    {
                        _debounce.Stop();
                        _debounce.Start();
                    }
                });
            });

        var foreground = WindowsApi.GetForegroundWindow();
        if (foreground != 0
            && WindowsApi.GetWindowThreadProcessId(foreground, out var processId) != 0
            && processId != Environment.ProcessId)
        {
            NoteForeground(foreground);
        }

        Rescan();
    }

    /// <summary>
    /// True when the window in front is one of <paramref name="target"/>'s open windows, or a
    /// dialog of one.
    /// </summary>
    public bool IsForeground(RunningTarget? target)
    {
        if (_foreground == 0)
        {
            return false;
        }

        var windows = FindWindows(target);
        return IndexOf(windows, _foreground) >= 0 || IndexOf(windows, _foregroundRoot) >= 0;
    }

    /// <summary>Notes the window in front.</summary>
    /// <returns>Whether it is not the one noted before.</returns>
    private bool NoteForeground(nint window)
    {
        if (window == _foreground)
        {
            return false;
        }

        _foreground = window;
        _foregroundRoot = NativeMethods.GetAncestor(window, NativeMethods.GA_ROOTOWNER);
        return true;
    }

    /// <summary>True when <paramref name="target"/>, as <c>DockItem.RunningTarget</c> gives it, has at least one open window.</summary>
    public bool IsRunning(RunningTarget? target) => FindWindows(target).Count > 0;

    /// <summary>
    /// True when the program <paramref name="target"/> goes by is closing: its windows have gone
    /// and its process has not, yet. See <see cref="ClosingPrograms{T}"/>.
    /// </summary>
    public bool IsClosing(RunningTarget? target) => _closing.Find(target?.Program) is not null;

    /// <summary>
    /// Runs <paramref name="then"/> once the program <paramref name="target"/> goes by has
    /// finished closing, if it is closing.
    /// </summary>
    /// <returns>True when it was held to wait; false, and nothing run, when it is not closing.</returns>
    public bool WhenClosed(RunningTarget? target, Action then) => _closing.WhenClosed(target?.Program, then);

    /// <summary>
    /// True when any open window of <paramref name="target"/> belongs to a program running as
    /// administrator — above the dock's integrity level (<see cref="WindowsApi.IsElevated"/>).
    /// </summary>
    /// <remarks>
    /// Asked of the windows as they stand rather than kept with the census: a process's level is
    /// read from its token, a few calls per window, and only for the pins that are running.
    /// </remarks>
    public bool IsElevated(RunningTarget? target) => FindWindows(target).Any(WindowsApi.IsElevated);

    /// <summary>
    /// The open windows of a pinned target, in the order they were first seen — the order the
    /// window previews show them in, which does not change as the user moves between them.
    /// </summary>
    /// <remarks>A copy: the census replaces its lists, but a caller may hold this one.</remarks>
    public IReadOnlyList<nint> WindowsOf(RunningTarget? target) =>
        WindowOrder.Arrange(FindWindows(target), _firstSeen);

    /// <summary>
    /// Windows' name for the app a pinned target's open windows belong to (<see cref="AppIds"/>),
    /// from the first of them that carries one, or null — what its jump list is filed under.
    /// </summary>
    public string? AppIdOf(RunningTarget? target)
    {
        var windows = FindWindows(target);
        return windows.Count == 0
            ? null
            : _census.FirstOrDefault(window => window.AppId is { Length: > 0 } && windows.Contains(window.Window)).AppId;
    }

    /// <summary>
    /// Open windows for a pinned target: for a folder, the File Explorer windows showing it; for
    /// a document, the windows whose title names it; for anything else, its program's and its
    /// app's. Its program's are an exact image-path match if there is one, otherwise a match on
    /// executable file name to cover Windows' launcher stubs.
    /// </summary>
    private IReadOnlyList<nint> FindWindows(RunningTarget? target)
    {
        if (target is null)
        {
            return [];
        }

        if (target.Unpinned is { } key)
        {
            return _unpinned.TryGetValue(key, out var counted) ? counted : [];
        }

        if (target.Folder is { } folder)
        {
            return _windowsByFolder.TryGetValue(folder, out var showing) ? showing : [];
        }

        if (target.Document is not null)
        {
            _documents.Add(target);
            return [.. _census.Where(window => Shows(window, target, _titles)).Select(window => window.Window)];
        }

        IReadOnlyList<nint> program = target.Program is not { Length: > 0 } path ? []
            : _windowsByPath.TryGetValue(path, out var exact) ? exact
            : _windowsByFileName.TryGetValue(System.IO.Path.GetFileName(path), out var byName) ? byName
            : [];

        if (target.AppId is not { Length: > 0 } appId)
        {
            return program;
        }

        // In the census's order, the program's windows and the app's together, each once.
        return
        [
            .. _census
                .Where(window => string.Equals(window.AppId, appId, StringComparison.OrdinalIgnoreCase)
                    || program.Contains(window.Window))
                .Select(window => window.Window)
        ];
    }

    /// <summary>Whether a window in the census shows a document, by the titles given.</summary>
    private static bool Shows(OpenWindow window, RunningTarget document, Dictionary<nint, string> titles) =>
        titles.TryGetValue(window.Window, out var title)
        && DocumentWindows.Shows(title, document.Document, byItsApp: IsItsApp(window, document));

    /// <summary>Whether a window belongs to the app that opens a document, by the app's name or by its program.</summary>
    private static bool IsItsApp(OpenWindow window, RunningTarget document) =>
        (document.AppId is { Length: > 0 } appId && string.Equals(window.AppId, appId, StringComparison.OrdinalIgnoreCase))
        || (document.Program is { Length: > 0 } program && string.Equals(window.Path, program, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The window to raise for this app. Repeat calls cycle through its windows, so clicking
    /// a multi-window app in the dock walks them rather than re-raising the same one.
    /// </summary>
    public nint NextWindow(RunningTarget? target)
    {
        var windows = FindWindows(target);
        if (windows.Count == 0)
        {
            return 0;
        }

        var key = target!;
        _cycleIndex.TryGetValue(key, out var index);

        // A second click on an app that is already in front moves to its next window.
        var foreground = WindowsApi.GetForegroundWindow();
        if (IndexOf(windows, foreground) >= 0)
        {
            index = (IndexOf(windows, foreground) + 1) % windows.Count;
        }
        else if (index >= windows.Count)
        {
            index = 0;
        }

        _cycleIndex[key] = index;
        return windows[index];
    }

    private static int IndexOf(IReadOnlyList<nint> windows, nint target)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i] == target)
            {
                return i;
            }
        }

        return -1;
    }

    private void Hook(uint min, uint max)
    {
        var handle = WindowsApi.SetWinEventHook(
            min,
            max,
            0,
            _hookCallback,
            idProcess: 0,
            idThread: 0,
            WindowsApi.WINEVENT_OUTOFCONTEXT | WindowsApi.WINEVENT_SKIPOWNPROCESS);

        if (handle != 0)
        {
            _hooks.Add(handle);
        }
    }

    private void OnWinEvent(
        nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Only top-level window events matter; the rest is control-level accessibility noise.
        if (idObject != WindowsApi.OBJID_WINDOW || hwnd == 0)
        {
            return;
        }

        // The pill under the app in front follows the foreground at once, not after the
        // debounce: a window already in the census needs no census to be found in front. One
        // that is not is found by the rescan after it, which tells the dock again.
        if (eventType == WindowsApi.EVENT_SYSTEM_FOREGROUND && NoteForeground(hwnd))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        // Titles change all the time, everywhere. A File Explorer window's says that it may have
        // gone to another folder, or another tab; any other in the census's, that it may show
        // another document — which wants the titles read again, not a census.
        if (eventType == WindowsApi.EVENT_OBJECT_NAMECHANGE)
        {
            if (idChild != WindowsApi.CHILDID_SELF)
            {
                return;
            }

            if (WindowsApi.GetWindowClass(hwnd) != ExplorerWindowClass)
            {
                if (_titles.ContainsKey(hwnd) && !_titleWatch.IsEnabled)
                {
                    _titleWatch.Start();
                }

                return;
            }
        }

        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Every open window a user would call one, front to back, as of the last census.</summary>
    public IReadOnlyList<OpenWindow> Census => _census;

    /// <summary>
    /// Says which windows each running app no pin stands for has, by its key — the windows a
    /// target with that <see cref="RunningTarget.Unpinned"/> key finds.
    /// </summary>
    public void SetUnpinned(IReadOnlyDictionary<string, IReadOnlyList<nint>> windows) => _unpinned = windows;

    /// <summary>
    /// The programs that have a window open right now, by their full path.
    /// </summary>
    /// <remarks>
    /// Taken afresh rather than from a running watch: the settings dialog asks once, when it
    /// offers the programs that are open, and it has no dock of its own to ask.
    /// </remarks>
    public static IReadOnlyList<string> WithWindows() =>
        [.. TakeCensus().Select(window => window.Path).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The apps that have a window open right now, front to back: each one's program, and its
    /// app ID if it has one. An app with several windows is listed once.
    /// </summary>
    /// <remarks>Taken afresh, as <see cref="WithWindows"/> is: for the <em>Add from taskbar</em> list.</remarks>
    public static IReadOnlyList<(string Path, string? AppId)> OpenApps() =>
    [
        .. TakeCensus()
            .DistinctBy(window => window.AppId ?? window.Path, StringComparer.OrdinalIgnoreCase)
            .Select(window => (window.Path, window.AppId))
    ];

    /// <summary>Every open window a user would call one, front to back.</summary>
    private static List<OpenWindow> TakeCensus()
    {
        var census = new List<OpenWindow>();

        // Every desktop's windows when the taskbar shows them all, as it is set to in Windows.
        var allDesktops = VirtualDesktops.TaskbarShowsAllDesktops();

        WindowsApi.EnumWindows(
            (hwnd, _) =>
            {
                if (!WindowsApi.IsAltTabWindow(hwnd) && !VirtualDesktops.CountsElsewhere(hwnd, allDesktops))
                {
                    return true;
                }

                WindowsApi.GetWindowThreadProcessId(hwnd, out var processId);
                if (processId == 0 || WindowsApi.TryGetProcessPath(processId) is not { } path)
                {
                    return true;
                }

                census.Add(new OpenWindow(hwnd, path, AppIds.OfWindow(hwnd, processId)));
                return true;
            },
            0);

        return census;
    }

    /// <summary>Rebuilds the window census from scratch.</summary>
    private void Rescan()
    {
        var census = TakeCensus();
        _nextSeen = WindowOrder.Note(_firstSeen, [.. census.Select(window => window.Window)], _nextSeen);

        var fresh = new Dictionary<string, List<nint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in census)
        {
            if (!fresh.TryGetValue(window.Path, out var windows))
            {
                windows = [];
                fresh[window.Path] = windows;
            }

            windows.Add(window.Window);
        }

        // A window may be given its app's name after it is made, so that changes the census too.
        var changed = !SameAsBefore(fresh) || !SameApps(census, _census);
        _census = census;
        if (ReadTitles())
        {
            changed = true;
        }

        if (changed)
        {
            _windowsByPath.Clear();
            _windowsByFileName.Clear();
            foreach (var (path, windows) in fresh)
            {
                _windowsByPath[path] = windows;

                var fileName = System.IO.Path.GetFileName(path);
                if (_windowsByFileName.TryGetValue(fileName, out var sameName))
                {
                    sameName.AddRange(windows);
                }
                else
                {
                    _windowsByFileName[fileName] = [.. windows];
                }
            }
        }

        var closing = NoteClosing(fresh);

        // Asked whenever anything has changed — or has not, as far as the census can tell, when
        // a window went to another folder. A window just closed goes from its folder at once,
        // and one just opened joins its folder when Explorer has said which it is.
        if (_windowsByFileName.ContainsKey(ExplorerFileName))
        {
            _foldersWanted.Set();
        }
        else
        {
            _tabs = [];
        }

        if (SortFolders() || changed || closing)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reads the census's windows' titles again.</summary>
    /// <returns>Whether that changes which windows show any document the dock has asked about.</returns>
    private bool ReadTitles()
    {
        var titles = new Dictionary<nint, string>(_census.Count);
        foreach (var window in _census)
        {
            titles[window.Window] = WindowsApi.GetWindowTitle(window.Window);
        }

        var old = _titles;
        _titles = titles;
        return _documents.Any(document => _census.Any(window =>
            Shows(window, document, old) != Shows(window, document, titles)));
    }

    /// <summary>Whether every window of a census has the app it had in the one before.</summary>
    private static bool SameApps(List<OpenWindow> fresh, List<OpenWindow> old)
    {
        var apps = new Dictionary<nint, string?>(old.Count);
        foreach (var window in old)
        {
            apps[window.Window] = window.AppId;
        }

        return fresh.All(window => apps.TryGetValue(window.Window, out var appId)
            && string.Equals(appId, window.AppId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Hands the closing programs what this census shows: a program that had windows and has
    /// none, with its processes as they were, and every program that has windows now.
    /// </summary>
    /// <remarks>
    /// Not File Explorer: its process is the shell's, and never exits, so the last folder window
    /// closed would hold the File Explorer pin as closing for the whole of the limit.
    /// </remarks>
    /// <returns>True when what is closing changed.</returns>
    private bool NoteClosing(Dictionary<string, List<nint>> fresh)
    {
        var lost = _processesByPath
            .Where(entry => !fresh.ContainsKey(entry.Key)
                && !System.IO.Path.GetFileName(entry.Key).Equals(ExplorerFileName, StringComparison.OrdinalIgnoreCase))
            .Select(entry => (entry.Key, (IReadOnlyList<nint>)[.. entry.Value.Select(WindowsApi.OpenToWatch).Where(process => process != 0)]))
            .ToList();

        _processesByPath = fresh.ToDictionary(
            entry => entry.Key,
            entry => entry.Value
                .Select(window => WindowsApi.GetWindowThreadProcessId(window, out var processId) == 0 ? 0u : processId)
                .Where(processId => processId != 0)
                .ToHashSet(),
            StringComparer.OrdinalIgnoreCase);

        var changed = _closing.Note(lost, fresh.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), DateTime.UtcNow);
        if (_closing.Any)
        {
            _closingWatch.Start();
        }

        return changed;
    }

    /// <summary>
    /// Reads which folders Explorer's windows' tabs show, whenever it is asked to, and hands
    /// the answer to the dock's thread — never on the dock's thread: see the remarks above.
    /// </summary>
    /// <remarks>
    /// Anything thrown loses that reading and no more: an
    /// exception on a background thread would take the dock down with it.
    /// </remarks>
    private void ReadFolders(Dispatcher dock)
    {
        while (true)
        {
            _foldersWanted.WaitOne();
            if (_disposed)
            {
                return;
            }

            try
            {
                var tabs = ExplorerWindows.Tabs();
                dock.BeginInvoke(() => OnTabsRead(tabs));
            }
            catch (Exception)
            {
                // See the remarks: the dots keep what they last showed until the next reading.
            }
        }
    }

    private void OnTabsRead(IReadOnlyList<ExplorerTab> tabs)
    {
        if (_disposed)
        {
            return;
        }

        _tabs = tabs;
        if (SortFolders())
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The tab of <paramref name="window"/> showing a folder pin's folder, as Explorer last said —
    /// the one in front, if that is one — or null for anything else.
    /// </summary>
    /// <param name="window">A window of the pin's, as <see cref="NextWindow"/> gives one.</param>
    /// <param name="target">The pin's running target: a folder's, or anything else's, which has no tabs.</param>
    public ExplorerTab? TabShowing(nint window, RunningTarget? target)
    {
        var folder = target?.Folder;
        ExplorerTab? showing = null;
        foreach (var tab in _tabs)
        {
            if (folder is null || tab.Window != window || !string.Equals(tab.Folder, folder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ExplorerWindows.IsInFront(tab))
            {
                return tab;
            }

            showing ??= tab;
        }

        return showing;
    }

    /// <summary>
    /// Puts Explorer's windows in the census under the folders Explorer last said their tabs show.
    /// </summary>
    /// <returns>Whether any folder's windows are not what they were.</returns>
    private bool SortFolders()
    {
        var explorer = _windowsByFileName.TryGetValue(ExplorerFileName, out var windows) ? windows : [];
        var sorted = WindowsByFolder(explorer, _tabs);
        if (SameWindows(sorted, _windowsByFolder))
        {
            return false;
        }

        _windowsByFolder = sorted;
        return true;
    }

    /// <summary>
    /// The windows showing each folder, in any of their tabs: those of <paramref name="windows"/>,
    /// in their order, that a tab of <paramref name="tabs"/> is in — keyed by the folder, in any
    /// case, and each window under a folder once, however many of its tabs show it.
    /// </summary>
    /// <remarks>
    /// The census's windows, not Explorer's answer, decide which windows there are: an answer
    /// read before a window closed still names it, and one of Explorer's own dialogs — a copy's
    /// progress, say — is in the census and shows no folder.
    /// </remarks>
    public static Dictionary<string, List<nint>> WindowsByFolder(
        IReadOnlyList<nint> windows, IReadOnlyList<ExplorerTab> tabs)
    {
        var byFolder = new Dictionary<string, List<nint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in windows)
        {
            foreach (var tab in tabs)
            {
                if (tab.Window != window)
                {
                    continue;
                }

                if (!byFolder.TryGetValue(tab.Folder, out var showing))
                {
                    showing = [];
                    byFolder[tab.Folder] = showing;
                }

                if (!showing.Contains(window))
                {
                    showing.Add(window);
                }
            }
        }

        return byFolder;
    }

    private static bool SameWindows(Dictionary<string, List<nint>> fresh, Dictionary<string, List<nint>> old) =>
        fresh.Count == old.Count
        && fresh.All(entry => old.TryGetValue(entry.Key, out var existing) && existing.SequenceEqual(entry.Value));

    /// <summary>
    /// Compares the new census with the old one so an unchanged desktop does not repaint the
    /// dock. Window handles are compared, not just counts — closing one window and opening
    /// another between two scans would otherwise look like nothing happened.
    /// </summary>
    private bool SameAsBefore(Dictionary<string, List<nint>> fresh)
    {
        if (fresh.Count != _windowsByPath.Count)
        {
            return false;
        }

        foreach (var (path, windows) in fresh)
        {
            if (!_windowsByPath.TryGetValue(path, out var existing)
                || existing.Count != windows.Count
                || !existing.SequenceEqual(windows))
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _taskbarSetting?.Dispose();
        _taskbarSetting = null;
        _debounce.Stop();
        _titleWatch.Stop();
        _closingWatch.Stop();
        _closing.Clear();

        // Wakes the reading thread to see it is over. The event is not disposed: the thread may
        // be inside a reading still, and waits on it once more after one.
        _foldersWanted.Set();

        foreach (var hook in _hooks)
        {
            WindowsApi.UnhookWinEvent(hook);
        }

        _hooks.Clear();
    }
}
