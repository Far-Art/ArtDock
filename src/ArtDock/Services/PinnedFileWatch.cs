using System.IO;

namespace ArtDock.Services;

/// <summary>
/// Hears the files pinned on the dock change on disk — saved, replaced, written to — so the
/// dock can draw their thumbnails again while it runs, rather than at its next start.
/// </summary>
/// <remarks>
/// <para>
/// One watch a folder, on the folder each pinned file is in, not deeper: Windows reports a
/// folder's changes, not one file's, and a folder can hold several pinned files. What else
/// changes there — a busy Downloads folder — is heard and let go at once, as no pinned file.
/// </para>
/// <para>
/// Told on a thread of the system's, which the caller hands to its own. A folder that cannot be
/// watched — gone, offline, refused — is left unwatched, and its files are redrawn as before,
/// when the dock next reads its items.
/// </para>
/// <para>
/// A folder on a share is taken up, and let go, off the caller's thread
/// (<see cref="SlowPaths.IsSlow(string?)"/>): to watch it is to open it, and a share that does
/// not answer keeps whoever opens it waiting for as long as Windows takes to give up.
/// </para>
/// </remarks>
public sealed class PinnedFileWatch : IDisposable
{
    private readonly Action<string> _changed;
    private readonly Func<string, bool> _isSlow;

    /// <summary>
    /// The folders watched, each with its watch — null while one on a share is still being
    /// taken up. Locked, since such a watch arrives from another thread.
    /// </summary>
    private readonly Dictionary<string, FileSystemWatcher?> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The files watched for, replaced whole, so the system's threads read one set or the next.</summary>
    private volatile HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="changed">Told the path of a watched file that changed, on a thread of the system's.</param>
    /// <param name="isSlow">Which folders are taken up off the caller's thread; null for those on a share or a disc.</param>
    public PinnedFileWatch(Action<string> changed, Func<string, bool>? isSlow = null)
    {
        _changed = changed;
        _isSlow = isSlow ?? SlowPaths.IsSlow;
    }

    /// <summary>The folders watched now — those still being taken up among them — for the tests.</summary>
    public IReadOnlyCollection<string> Folders
    {
        get
        {
            lock (_folders)
            {
                return [.. _folders.Keys];
            }
        }
    }

    /// <summary>
    /// Watches these files, and no others: folders that hold none of them any more are let go,
    /// and new ones taken up. Paths that are not a file's on a drive or a share are passed over.
    /// </summary>
    public void Watch(IEnumerable<string> files)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file is { Length: > 0 } && Path.IsPathFullyQualified(file) && Path.GetDirectoryName(file) is { Length: > 0 })
            {
                wanted.Add(Path.GetFullPath(file));
            }
        }

        _files = wanted;

        var folders = wanted.Select(file => Path.GetDirectoryName(file)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> taken;
        lock (_folders)
        {
            foreach (var gone in _folders.Keys.Where(folder => !folders.Contains(folder)).ToList())
            {
                LetGo(gone, _folders[gone]);
                _folders.Remove(gone);
            }

            taken = [.. folders.Where(folder => !_folders.ContainsKey(folder))];
            foreach (var folder in taken)
            {
                _folders[folder] = null;
            }
        }

        foreach (var folder in taken)
        {
            if (_isSlow(folder))
            {
                Task.Run(() => TakeUp(folder));
            }
            else
            {
                TakeUp(folder);
            }
        }
    }

    /// <summary>Starts a folder's watch, and keeps it if the folder is still wanted once it has started.</summary>
    private void TakeUp(string folder)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            watcher.Changed += (_, e) => Heard(e.FullPath);
            watcher.Created += (_, e) => Heard(e.FullPath);

            // An app that saves by writing a new file and renaming it over the old.
            watcher.Renamed += (_, e) => Heard(e.FullPath);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Not watchable: its files are drawn again when the items are next read.
            watcher?.Dispose();
            watcher = null;
        }

        lock (_folders)
        {
            // Let go, or let go and taken up again, while this was starting: not this one's to keep.
            if (_folders.TryGetValue(folder, out var kept) && kept is null && watcher is not null)
            {
                _folders[folder] = watcher;
                return;
            }

            if (watcher is null && _folders.TryGetValue(folder, out kept) && kept is null)
            {
                _folders.Remove(folder);
            }
        }

        watcher?.Dispose();
    }

    /// <summary>Ends a folder's watch — off this thread for one on a share, which closing may wait on too.</summary>
    private void LetGo(string folder, FileSystemWatcher? watcher)
    {
        if (watcher is null)
        {
            return;
        }

        if (_isSlow(folder))
        {
            Task.Run(watcher.Dispose);
        }
        else
        {
            watcher.Dispose();
        }
    }

    private void Heard(string path)
    {
        if (_files.Contains(path))
        {
            _changed(path);
        }
    }

    public void Dispose()
    {
        lock (_folders)
        {
            foreach (var (folder, watcher) in _folders)
            {
                LetGo(folder, watcher);
            }

            _folders.Clear();
        }

        _files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
