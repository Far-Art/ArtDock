using System.Collections.Concurrent;
using System.Windows.Threading;

namespace ArtDock.Services;

/// <summary>
/// What a running app no pin stands for is shown as on the dock, and pinned as by
/// <em>Keep in dock</em>: the pin <em>Add from taskbar</em> would make of it
/// (<see cref="TaskbarPins.OpenPin"/>) — a Store app by its app ID, a program by the Start
/// menu's shortcut to it, under the Start menu's name.
/// </summary>
/// <remarks>
/// <para>
/// Worked out on a thread of its own: finding the Start menu's shortcut reads every shortcut
/// there through the shell, which is too slow for the dock's thread, and an app the dock has
/// just seen open can wait a moment to appear. The shortcuts are read once and again only
/// after a while, so an app installed since is found by its shortcut too.
/// </para>
/// <para>
/// Each app is asked about once for as long as it runs; the answer, null included — the dock
/// itself, a Store app's frame that does not say whose it is — is kept until
/// <see cref="Forget"/> lets it go with the app.
/// </para>
/// </remarks>
public sealed class RunningAppPins : IDisposable
{
    /// <summary>How long the Start menu's shortcuts are trusted before they are read again.</summary>
    private static readonly TimeSpan ShortcutsAge = TimeSpan.FromMinutes(2);

    private readonly Dispatcher _dock;
    private readonly BlockingCollection<(string Key, string Path, string? AppId)> _asked = new();
    private readonly ConcurrentDictionary<string, PinnedAppSetting?> _found = new(StringComparer.Ordinal);

    /// <summary>The apps asked about and not yet forgotten, so each is asked once; the dock's thread's alone.</summary>
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);

    public RunningAppPins(Dispatcher dock)
    {
        _dock = dock;
        var worker = new Thread(Work)
        {
            IsBackground = true,
            Name = "ArtDock running apps"
        };

        // The shell's own apartment, for reading its shortcuts.
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    /// <summary>Raised on the dock's thread when an app asked about has been worked out.</summary>
    public event EventHandler? Found;

    /// <summary>
    /// The pin for an app, once it has been worked out: true with the pin, or with null for an app
    /// that is not one to show. False while it is still being worked out — asked for here, the
    /// first time.
    /// </summary>
    public bool TryGet(string key, string path, string? appId, out PinnedAppSetting? pin)
    {
        if (_found.TryGetValue(key, out pin))
        {
            return true;
        }

        if (!_asked.IsAddingCompleted && _pending.Add(key))
        {
            _asked.Add((key, path, appId));
        }

        return false;
    }

    /// <summary>Lets go of what is known of the apps no longer running, so one that comes back is worked out afresh.</summary>
    public void Forget(IReadOnlySet<string> running)
    {
        foreach (var key in _pending.Where(key => !running.Contains(key) && _found.ContainsKey(key)).ToList())
        {
            _pending.Remove(key);
            _found.TryRemove(key, out _);
        }
    }

    private void Work()
    {
        IReadOnlyList<TaskbarPins.StartShortcut>? shortcuts = null;
        var read = DateTime.MinValue;
        try
        {
            foreach (var (key, path, appId) in _asked.GetConsumingEnumerable())
            {
                PinnedAppSetting? pin = null;
                try
                {
                    var start = new Lazy<IReadOnlyList<TaskbarPins.StartShortcut>>(() =>
                    {
                        if (shortcuts is null || DateTime.UtcNow - read > ShortcutsAge)
                        {
                            shortcuts = TaskbarPins.StartShortcuts();
                            read = DateTime.UtcNow;
                        }

                        return shortcuts;
                    });

                    pin = TaskbarPins.OpenPin(path, appId, start);
                }
                catch (Exception)
                {
                    // An app that cannot be worked out is not shown; an exception here would take
                    // the dock down with it.
                }

                _found[key] = pin;
                _dock.BeginInvoke(() => Found?.Invoke(this, EventArgs.Empty));
            }
        }
        catch (ObjectDisposedException)
        {
            // Closed as the dock went.
        }
    }

    public void Dispose() => _asked.CompleteAdding();
}
