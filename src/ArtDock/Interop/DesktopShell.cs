using System.Runtime.InteropServices;

namespace ArtDock.Interop;

/// <summary>
/// Going to, making and closing virtual desktops as Task View does, without a key pressed or the
/// screen taken anywhere first — through the shell's own interface for them, when this build of
/// Windows has the one written here.
/// </summary>
/// <remarks>
/// <para>
/// <b>Not documented, and kept to what can be checked.</b> <c>IVirtualDesktopManagerInternal</c> is
/// Explorer's, reached through the immersive shell's service provider. Microsoft gives it a new ID
/// whenever its methods change, and the one here is Windows 11 24H2's, which build 26300 still
/// registers, with its proxy. Asked for by that ID, a build that has changed it answers with
/// nothing, and the dock goes on with Windows' keys (<see cref="VirtualDesktops"/>). Which method
/// is where was read off probes on 2026-12-01, against the registry: the count, the current
/// desktop and a desktop found by its ID all came back as Explorer writes them, the last desktop
/// active — the slot after the animated switch — came back a desktop, and the animated switch took
/// the desktop on the screen. Nothing past those is called.
/// </para>
/// <para>
/// Any failure — Explorer restarted under it, a desktop gone — is answered false, and the
/// interface asked for again next time.
/// </para>
/// </remarks>
internal static class DesktopShell
{
    private static readonly Guid ImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid ManagerService = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");

    [ThreadStatic]
    private static IVirtualDesktopManagerInternal? _manager;

    /// <summary>
    /// Goes to a desktop by its ID, with Windows' slide — the one its keys and Task View give;
    /// the plain switch has none. False when it could not, and nothing was done.
    /// </summary>
    public static bool Switch(Guid id) =>
        Use(manager =>
        {
            var target = id;
            manager.SwitchDesktopWithAnimation(manager.FindDesktop(ref target));
        });

    /// <summary>Makes a new desktop, at the end, and slides to it — as Win+Ctrl+D does. False when it could not.</summary>
    public static bool CreateAndSwitch() =>
        Use(manager => manager.SwitchDesktopWithAnimation(manager.CreateDesktop()));

    /// <summary>
    /// Closes a desktop, its windows moved to <paramref name="fallback"/> — and the screen too, if
    /// it was the one on it — as Task View's close button does. False when it could not.
    /// </summary>
    public static bool Remove(Guid id, Guid fallback) =>
        id != fallback
        && Use(manager =>
        {
            var closing = id;
            var receiving = fallback;
            manager.RemoveDesktop(manager.FindDesktop(ref closing), manager.FindDesktop(ref receiving));
        });

    private static bool Use(Action<IVirtualDesktopManagerInternal> act)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (Manager() is not { } manager)
            {
                return false;
            }

            try
            {
                act(manager);
                return true;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or NullReferenceException)
            {
                // Explorer restarted, or the desktop is gone: asked for afresh once, then given up.
                _manager = null;
            }
        }

        return false;
    }

    private static IVirtualDesktopManagerInternal? Manager()
    {
        if (_manager is not null)
        {
            return _manager;
        }

        try
        {
            if (Type.GetTypeFromCLSID(ImmersiveShell) is not { } type
                || Activator.CreateInstance(type) is not IServiceProvider shell)
            {
                return null;
            }

            var service = ManagerService;
            var iid = typeof(IVirtualDesktopManagerInternal).GUID;
            _manager = shell.QueryService(ref service, ref iid) as IVirtualDesktopManagerInternal;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            _manager = null;
        }

        return _manager;
    }

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid service, ref Guid riid);
    }

    /// <summary>A desktop, as the shell hands it over: only passed back to it here.</summary>
    [ComImport]
    [Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktop
    {
        void IsViewVisible();

        Guid GetId();
    }

    /// <summary>Windows 11 24H2's, in its order up to <see cref="GetLastActiveDesktop"/>; the methods not called are placeholders that keep their places.</summary>
    [ComImport]
    [Guid("53F5CA0B-158F-4124-900C-057158060B27")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManagerInternal
    {
        int GetCount();

        void MoveViewToDesktop();

        void CanViewMoveDesktops();

        IVirtualDesktop GetCurrentDesktop();

        void GetDesktops();

        void GetAdjacentDesktop();

        void SwitchDesktop(IVirtualDesktop desktop);

        void SwitchDesktopAndMoveForegroundView();

        IVirtualDesktop CreateDesktop();

        void MoveDesktop();

        void RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);

        IVirtualDesktop FindDesktop(ref Guid id);

        void GetDesktopSwitchIncludeExcludeViews();

        void SetDesktopName();

        void SetDesktopWallpaper();

        void UpdateWallpaperPathForAllDesktops();

        void CopyDesktopState();

        void CreateRemoteDesktop();

        void SwitchRemoteDesktop();

        void SwitchDesktopWithAnimation(IVirtualDesktop desktop);

        /// <summary>Not called: here as the slot the probe checked the layout by.</summary>
        void GetLastActiveDesktop(out IVirtualDesktop desktop);
    }
}
