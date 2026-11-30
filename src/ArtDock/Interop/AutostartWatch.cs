using Microsoft.Win32;

namespace ArtDock.Interop;

/// <summary>
/// Hears the dock's autostart entry change, wherever the change was made — Task Manager, the
/// Settings app's startup page, another copy of the dock.
/// </summary>
/// <remarks>
/// <para>
/// For the settings dialog, whose checkbox reads the registry when it opens and would
/// otherwise go on showing that while the user switches the dock off in Windows beside it.
/// Asked for on 2026-10-01.
/// </para>
/// <para>
/// A <see cref="RegistryKeyWatch"/> on each of the two keys <see cref="Autostart"/> reads, rather
/// than a timer: nothing is read until something is written.
/// </para>
/// <para>
/// The notice says only that a value under the key changed — any program's, under Run.
/// <see cref="Changed"/> is raised for all of them; the dialog reads the dock's entry, and
/// changes nothing when it reads as it did.
/// </para>
/// </remarks>
public sealed class AutostartWatch : IDisposable
{
    private readonly RegistryKeyWatch[] _watches;

    /// <summary>Watches the dock's entry under <see cref="Registry.CurrentUser"/>.</summary>
    public AutostartWatch() : this(Registry.CurrentUser)
    {
    }

    /// <summary>
    /// Watches the two keys under <paramref name="root"/>, which is <c>HKCU</c> but for the
    /// tests. A key that cannot be watched is left out; the other is still heard.
    /// </summary>
    public AutostartWatch(RegistryKey root)
    {
        _watches =
        [
            .. new[] { Autostart.RunKeyPath, Autostart.ApprovedKeyPath }
                .Select(path => RegistryKeyWatch.Start(root, path, OnChanged, create: true))
                .OfType<RegistryKeyWatch>()
        ];
    }

    /// <summary>Raised on a pool thread when either key changes.</summary>
    public event EventHandler? Changed;

    public void Dispose()
    {
        foreach (var watch in _watches)
        {
            watch.Dispose();
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
