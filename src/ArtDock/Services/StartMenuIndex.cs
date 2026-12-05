using System.Diagnostics;
using System.IO;

namespace ArtDock.Services;

/// <summary>
/// The Start menu's shortcuts and what each opens, read once and kept: what a taskbar pin, a
/// running app and an app dragged out of Start are matched to a shortcut by.
/// </summary>
/// <remarks>
/// <para>
/// Reading them is a walk of the Start menu and the desktop and two questions of the shell for
/// every shortcut found — measured at 0.6 to 0.7 s for 149 shortcuts — and it used to be made on
/// the dock's thread, at the first drag of a program out of Start and at every look at the
/// taskbar's pins. It is made on a thread of its own now, ahead of being wanted
/// (<see cref="Warm"/>), and whoever wants it is handed the reading already made.
/// </para>
/// <para>
/// The folders are watched, so a reading stands until a shortcut is added, removed or renamed —
/// an app installed, most often — and is then made again, off the caller's thread as before. A
/// folder that cannot be watched leaves the reading trusted for <see cref="UnwatchedAge"/> only.
/// </para>
/// <para>
/// A caller that finds no reading in date makes its own, on its own thread, as every caller
/// once did — or waits for the one under way: the answer is never older than the folders, only
/// sometimes slower.
/// </para>
/// </remarks>
public sealed class StartMenuIndex : IDisposable
{
    /// <summary>How long a reading is trusted where the folders cannot be watched.</summary>
    public static readonly TimeSpan UnwatchedAge = TimeSpan.FromMinutes(2);

    /// <summary>How long after a change the shortcuts are read again: an installer writes several.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    /// <summary>The dock's own: the real Start menu and desktop.</summary>
    public static StartMenuIndex Shared { get; } = new(TaskbarPins.StartShortcuts, InstalledApps.Places());

    private readonly Func<IReadOnlyList<TaskbarPins.StartShortcut>> _read;
    private readonly IReadOnlyList<(string Folder, bool Deep)> _places;
    private readonly object _gate = new();

    /// <summary>Held for the length of a reading; taken before <see cref="_gate"/>, never inside it.</summary>
    private readonly object _reads = new();

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _settle;

    /// <summary>The last reading, the count of changes it was started at, and when it was finished.</summary>
    private IReadOnlyList<TaskbarPins.StartShortcut>? _reading;

    private long _readAt = -1;
    private long _readTime;

    /// <summary>Counts the changes heard: a reading started at another count is out of date.</summary>
    private long _changes;

    private bool _watching;
    private bool _watched;
    private bool _warming;
    private bool _disposed;

    /// <param name="read">Reads every shortcut, on an STA thread: <see cref="TaskbarPins.StartShortcuts"/>.</param>
    /// <param name="places">The folders read, and whether each is read all the way down, to be watched.</param>
    public StartMenuIndex(
        Func<IReadOnlyList<TaskbarPins.StartShortcut>> read, IEnumerable<(string Folder, bool Deep)> places)
    {
        _read = read;
        _places = [.. places];
        _settle = new Timer(_ => Warm());
    }

    /// <summary>The reading in date, or null when there is none: never read here.</summary>
    public IReadOnlyList<TaskbarPins.StartShortcut>? Current
    {
        get
        {
            lock (_gate)
            {
                return _reading is not null
                    && _readAt == _changes
                    && (_watched || Stopwatch.GetElapsedTime(_readTime) < UnwatchedAge)
                        ? _reading
                        : null;
            }
        }
    }

    /// <summary>
    /// The shortcuts: the reading in date, or one made now, on this thread — which must be STA,
    /// as the shell's shortcuts are read.
    /// </summary>
    public IReadOnlyList<TaskbarPins.StartShortcut> Get() => Current ?? Read();

    /// <summary>
    /// Has the shortcuts read on a thread of their own, unless a reading is in date or under way,
    /// and the folders watched from now on. Returns at once.
    /// </summary>
    public void Warm()
    {
        lock (_gate)
        {
            if (_disposed || _warming)
            {
                return;
            }

            _warming = true;
        }

        var thread = new Thread(() =>
        {
            var again = false;
            try
            {
                Watch();
                Read();

                // Changed while it was being read: read once more when the changes have settled.
                again = Current is null;
            }
            catch (Exception)
            {
                // A reading lost is made by whoever next wants it; an exception on a thread of
                // the dock's own would take the dock down with it.
            }
            finally
            {
                lock (_gate)
                {
                    _warming = false;
                    if (again && !_disposed)
                    {
                        _settle.Change(Settle, Timeout.InfiniteTimeSpan);
                    }
                }
            }
        })
        {
            IsBackground = true,
            Name = "ArtDock Start menu",
            Priority = ThreadPriority.BelowNormal
        };

        // The shell's own apartment, for reading its shortcuts.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private IReadOnlyList<TaskbarPins.StartShortcut> Read()
    {
        // One reading at a time: a caller that arrives while one is under way waits for it,
        // which is never longer than making its own, and takes it if it is still in date.
        lock (_reads)
        {
            if (Current is { } made)
            {
                return made;
            }

            long at;
            lock (_gate)
            {
                at = _changes;
            }

            var reading = _read();
            lock (_gate)
            {
                _reading = reading;
                _readAt = at;
                _readTime = Stopwatch.GetTimestamp();
            }

            return reading;
        }
    }

    /// <summary>Watches the folders, once. Any that cannot be leaves the readings to age instead.</summary>
    private void Watch()
    {
        lock (_gate)
        {
            if (_watching || _disposed)
            {
                return;
            }

            _watching = true;
        }

        var watchers = new List<FileSystemWatcher>();
        var all = true;
        foreach (var (folder, deep) in _places)
        {
            // A folder that is not there holds no shortcut, and none can be put in it unseen
            // for longer than the readings age: it counts as not watched.
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = deep,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };
                watcher.Created += (_, _) => Heard();
                watcher.Deleted += (_, _) => Heard();
                watcher.Renamed += (_, _) => Heard();
                watcher.Changed += (_, _) => Heard();

                // Changes missed, by a buffer overrun, are changes all the same.
                watcher.Error += (_, _) => Heard();
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                all = false;
            }
        }

        lock (_gate)
        {
            if (_disposed)
            {
                watchers.ForEach(watcher => watcher.Dispose());
                return;
            }

            _watchers.AddRange(watchers);

            // Only from here: a change made before the watching began is in no reading taken
            // before it, so the count moves on once for the readings already made.
            _changes++;
            _watched = all;
        }
    }

    /// <summary>A change in one of the folders: what was read is out of date, and is read again once the changes settle.</summary>
    private void Heard()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _changes++;
            _settle.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _watchers.ForEach(watcher => watcher.Dispose());
            _watchers.Clear();
        }

        _settle.Dispose();
    }
}
