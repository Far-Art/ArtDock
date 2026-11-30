using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ArtDock.Interop;

/// <summary>
/// Hears a registry key's values change: one key, its event, and the pool's wait on it.
/// </summary>
/// <remarks>
/// <para>
/// <c>RegNotifyChangeKeyValue</c>, rather than a timer: nothing is read until something is
/// written. A registration is good for one change, so it is made again before anything is read
/// — a change landing between the two is then either in what is read or signalled again.
/// <c>REG_NOTIFY_THREAD_AGNOSTIC</c>, because it is made again on a pool thread, which may be
/// gone by the time anything changes, and without it a registration goes with the thread that
/// made it.
/// </para>
/// <para>
/// The notice says only that a value under the key changed, not which. What is told of it is
/// told on a pool thread.
/// </para>
/// </remarks>
internal sealed class RegistryKeyWatch : IDisposable
{
    private readonly RegistryKey _key;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Action _changed;
    private readonly RegisteredWaitHandle _wait;
    private volatile bool _disposed;

    private RegistryKeyWatch(RegistryKey key, Action changed)
    {
        _key = key;
        _changed = changed;
        Arm();
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _signal, (_, _) => OnSignalled(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// Watches the key at <paramref name="path"/> under <paramref name="root"/>, calling
    /// <paramref name="changed"/> on a pool thread whenever a value of it changes. Null when the
    /// key can be neither opened nor made, or will not be watched.
    /// </summary>
    /// <param name="create">
    /// Whether a missing key is made, empty, so there is something to watch: as Windows makes
    /// the startup-approved key at the first switch in Task Manager, which changes nothing.
    /// </param>
    public static RegistryKeyWatch? Start(RegistryKey root, string path, Action changed, bool create = false)
    {
        RegistryKey? key = null;
        try
        {
            key = root.OpenSubKey(path) ?? (create ? root.CreateSubKey(path, writable: false) : null);
            return key is null ? null : new RegistryKeyWatch(key, changed);
        }
        catch (Exception e) when (e is Win32Exception or UnauthorizedAccessException
            or System.Security.SecurityException or IOException)
        {
            key?.Dispose();
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;

        // The wait first, and until a callback under way has finished: closing the key
        // signals the event, and must find nobody left to answer it.
        using (var unregistered = new ManualResetEvent(false))
        {
            if (_wait.Unregister(unregistered))
            {
                unregistered.WaitOne();
            }
        }

        _key.Dispose();
        _signal.Dispose();
    }

    private const int RegNotifyChangeLastSet = 0x0000_0004;
    private const int RegNotifyThreadAgnostic = 0x1000_0000;

    private void Arm()
    {
        var error = RegNotifyChangeKeyValue(
            _key.Handle,
            watchSubtree: false,
            RegNotifyChangeLastSet | RegNotifyThreadAgnostic,
            _signal.SafeWaitHandle,
            asynchronous: true);

        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    private void OnSignalled()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Arm();
        }
        catch (Win32Exception)
        {
            // This change is still told; only the ones after it go unheard.
        }

        _changed();
    }

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle key,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
        int notifyFilter,
        SafeWaitHandle eventHandle,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
