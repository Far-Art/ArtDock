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
/// </remarks>
public sealed class PinnedFileWatch : IDisposable
{
    private readonly Action<string> _changed;
    private readonly Dictionary<string, FileSystemWatcher> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The files watched for, replaced whole, so the system's threads read one set or the next.</summary>
    private volatile HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="changed">Told the path of a watched file that changed, on a thread of the system's.</param>
    public PinnedFileWatch(Action<string> changed) => _changed = changed;

    /// <summary>The folders watched now, for the tests.</summary>
    public IReadOnlyCollection<string> Folders => _folders.Keys;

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
        foreach (var gone in _folders.Keys.Where(folder => !folders.Contains(folder)).ToList())
        {
            _folders[gone].Dispose();
            _folders.Remove(gone);
        }

        foreach (var folder in folders.Where(folder => !_folders.ContainsKey(folder)))
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
                };
                watcher.Changed += (_, e) => Heard(e.FullPath);
                watcher.Created += (_, e) => Heard(e.FullPath);

                // An app that saves by writing a new file and renaming it over the old.
                watcher.Renamed += (_, e) => Heard(e.FullPath);
                watcher.EnableRaisingEvents = true;
                _folders[folder] = watcher;
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Not watchable: its files are drawn again when the items are next read.
            }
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
        foreach (var watcher in _folders.Values)
        {
            watcher.Dispose();
        }

        _folders.Clear();
        _files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
