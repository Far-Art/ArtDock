using System.Runtime.InteropServices;

namespace ArtDock.Interop;

/// <summary>
/// Hears Windows say that file associations have changed — a default app chosen for a type of
/// file in Settings, an app installed or removed — so the dock can draw its files' icons again.
/// </summary>
/// <remarks>
/// <para>
/// A file's icon is its default app's for its type, and the dock reads icons once a session and
/// keeps them, so a default changed in Settings showed on the dock only after a restart (found
/// 2026-12-01). Whatever changes an association announces it with <c>SHCNE_ASSOCCHANGED</c>,
/// which is how Explorer knows to draw its own icons again; the dock listens for the same,
/// through <c>SHChangeNotifyRegister</c>, as <see cref="RecycleBinWatch"/> does for the bin.
/// </para>
/// <para>
/// Registered for every item, as the event is about none in particular. It comes rarely and
/// often in a burst, so the dock gathers a burst into one redraw.
/// </para>
/// </remarks>
public sealed class AssociationWatch : IDisposable
{
    private const int ShcneAssocChanged = 0x0800_0000;

    /// <summary>Events raised through <c>SHChangeNotify</c>, which is how the change is announced.</summary>
    private const int ShcnrfShellLevel = 0x0002;

    /// <summary>Delivered in shared memory, to be locked and unlocked by the recipient.</summary>
    private const int ShcnrfNewDelivery = 0x8000;

    private uint _registration;

    private AssociationWatch(uint registration) => _registration = registration;

    /// <summary>Asks the shell to post <paramref name="message"/> to <paramref name="hwnd"/> whenever an association changes.</summary>
    /// <returns>Null when the shell will not register the window: the dock then keeps its icons until it is restarted, as before.</returns>
    public static AssociationWatch? Start(nint hwnd, int message)
    {
        // No item: the event is the whole system's.
        var entry = new ChangeNotifyEntry { Pidl = 0, Recursive = true };
        var registration = SHChangeNotifyRegister(
            hwnd, ShcnrfShellLevel | ShcnrfNewDelivery, ShcneAssocChanged, (uint)message, 1, ref entry);
        return registration == 0 ? null : new AssociationWatch(registration);
    }

    /// <summary>Takes one of the watch's messages, so the shell can free it.</summary>
    public static void Take(nint wParam, nint lParam)
    {
        var notification = SHChangeNotification_Lock(wParam, (uint)lParam, out _, out _);
        if (notification != 0)
        {
            SHChangeNotification_Unlock(notification);
        }
    }

    public void Dispose()
    {
        if (_registration != 0)
        {
            SHChangeNotifyDeregister(_registration);
            _registration = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ChangeNotifyEntry
    {
        public nint Pidl;

        [MarshalAs(UnmanagedType.Bool)]
        public bool Recursive;
    }

    [DllImport("shell32.dll")]
    private static extern uint SHChangeNotifyRegister(
        nint hwnd, int fSources, int fEvents, uint wMsg, int cEntries, ref ChangeNotifyEntry pshcne);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotifyDeregister(uint ulID);

    [DllImport("shell32.dll")]
    private static extern nint SHChangeNotification_Lock(
        nint hChange, uint dwProcId, out nint pppidl, out int plEvent);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotification_Unlock(nint hLock);
}
