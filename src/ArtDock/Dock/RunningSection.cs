namespace ArtDock.Dock;

/// <summary>Which running apps the dock shows after its pins (<c>DockSettings.ShowRunningApps</c>).</summary>
public enum RunningAppsScope
{
    /// <summary>Every app with a window open, on whichever display.</summary>
    AllDisplays,

    /// <summary>Only the apps with a window on the dock's own display.</summary>
    DockDisplay
}

/// <summary>An open window, as the census knows it: its handle, its program's full path, and its app's name if it has one.</summary>
public readonly record struct OpenWindow(nint Window, string Path, string? AppId);

/// <summary>A running app no pin stands for: what it is known by, and its windows, front to back.</summary>
/// <param name="Key">What tells it from every other app: its app ID, or else its program's path.</param>
/// <param name="Path">The program of its first window.</param>
/// <param name="AppId">Its app ID, if its windows carry one.</param>
/// <param name="Windows">Its windows the dock counts, in the census's order.</param>
public sealed record RunningApp(string Key, string Path, string? AppId, IReadOnlyList<nint> Windows);

/// <summary>
/// The running apps the dock shows after its pins, worked out from the census: pure, so it can be
/// tested without a desktop.
/// </summary>
/// <remarks>
/// An app is the census's windows that no pin claims — a pin claims the windows that light its dot
/// — grouped as Windows groups them on the taskbar: by app ID where a window carries one, and by
/// program otherwise. So File Explorer is shown for its windows on folders no pin shows, and only
/// for those, and a pinned program with a window open is never shown twice.
/// </remarks>
public static class RunningSection
{
    /// <summary>What an app is known by: its app ID, or else its program's path, in lower case.</summary>
    public static string KeyOf(string path, string? appId) =>
        (appId is { Length: > 0 } ? "app:" + appId : "path:" + path).ToLowerInvariant();

    /// <summary>The census's windows no pin claims, grouped by app, each app where its first window is.</summary>
    /// <param name="census">Every open window, front to back.</param>
    /// <param name="claimed">The windows the pins stand for.</param>
    /// <param name="counts">Whether a window counts at all: not the dock's own, and on its display when only those are shown.</param>
    public static List<RunningApp> Unclaimed(
        IReadOnlyList<OpenWindow> census, IReadOnlySet<nint> claimed, Func<OpenWindow, bool> counts)
    {
        var apps = new List<RunningApp>();
        var byKey = new Dictionary<string, (RunningApp App, List<nint> Windows)>(StringComparer.Ordinal);
        foreach (var window in census)
        {
            if (claimed.Contains(window.Window) || !counts(window))
            {
                continue;
            }

            var key = KeyOf(window.Path, window.AppId);
            if (!byKey.TryGetValue(key, out var entry))
            {
                var windows = new List<nint>();
                entry = (new RunningApp(key, window.Path, window.AppId, windows), windows);
                byKey[key] = entry;
                apps.Add(entry.App);
            }

            entry.Windows.Add(window.Window);
        }

        return apps;
    }

    /// <summary>
    /// The order to show running apps in: those already shown where they were, and the ones new
    /// since at the end, as they come in <paramref name="current"/> — so an app does not jump
    /// along the dock whenever another is brought to the front.
    /// </summary>
    public static List<string> Order(IReadOnlyList<string> shown, IEnumerable<string> current)
    {
        var now = current.ToList();
        var present = now.ToHashSet(StringComparer.Ordinal);
        var order = shown.Where(present.Contains).ToList();
        var kept = order.ToHashSet(StringComparer.Ordinal);
        order.AddRange(now.Where(kept.Add));
        return order;
    }
}
