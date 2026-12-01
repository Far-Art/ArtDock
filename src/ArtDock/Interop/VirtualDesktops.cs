using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using ArtDock.Dock;
using Microsoft.Win32;

namespace ArtDock.Interop;

/// <summary>One of Windows' virtual desktops, as the Task View item's previews show it.</summary>
/// <param name="Id">Windows' own ID for it.</param>
/// <param name="Name">The name it was given, or <c>Desktop</c> and its number.</param>
/// <param name="Wallpaper">The picture behind it, if one is known.</param>
/// <param name="IsCurrent">Whether it is the desktop on the screen now.</param>
internal sealed record VirtualDesktop(Guid Id, string Name, string? Wallpaper, bool IsCurrent);

/// <summary>
/// Windows' virtual desktops: which there are, which is on the screen, which windows are on each,
/// and going from one to another.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is read is what Windows writes and documents.</b> The list, the current one, their
/// names and wallpapers are Explorer's, under <c>HKCU\…\Explorer\VirtualDesktops</c>; which
/// desktop a window is on is <c>IVirtualDesktopManager</c>'s, the one documented interface there
/// is. A desktop that was never made has no list written: one desktop, the current, and every
/// window on it.
/// </para>
/// <para>
/// <b>Going to a desktop is the shell's own interface where this Windows has it</b>
/// (<see cref="DesktopShell"/>), and otherwise Windows' own keys, Win+Ctrl and an arrow, Win+Ctrl+D
/// for a new one and Win+Ctrl+F4 to close one — as a fallback, since Windows documents no way for
/// a program to switch, make or close desktops. Bringing forward a window on another desktop takes
/// Windows there too, which is how a desktop with windows is gone to without the interface — see
/// <see cref="Views.WindowPreviews"/>. While the keys are being sent, the dock's own Win+Ctrl hold
/// looks away (<see cref="SendingKeys"/>).
/// </para>
/// </remarks>
internal static class VirtualDesktops
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    private const uint DwmCloakedShell = 0x2;

    private static readonly Guid ManagerClass = new("aa509086-5ca9-4c25-8f95-589d3c07b48a");

    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    /// <summary>One per thread: it is an apartment object, and Explorer's folders are read on a thread of their own.</summary>
    [ThreadStatic]
    private static IVirtualDesktopManager? _manager;

    [ThreadStatic]
    private static bool _managerFailed;

    /// <summary>When the dock last sent Windows' desktop keys, in <see cref="Environment.TickCount64"/>.</summary>
    private static long _sentAt = long.MinValue / 2;

    /// <summary>
    /// How long after sending the keys the dock's Win+Ctrl hold looks away: the keys are down for
    /// no time at all, but Windows reads them a moment later.
    /// </summary>
    private const int SendingMs = 400;

    /// <summary>Whether the dock has just sent Win+Ctrl keys of its own, which its Win+Ctrl hold should not take as the user's.</summary>
    public static bool SendingKeys => Environment.TickCount64 - _sentAt < SendingMs;

    /// <summary>The desktops, left to right as Task View shows them; never empty.</summary>
    public static IReadOnlyList<VirtualDesktop> List()
    {
        byte[]? ids = null;
        byte[]? current = null;
        var names = new Dictionary<Guid, (string? Name, string? Wallpaper)>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            ids = key?.GetValue("VirtualDesktopIDs") as byte[];
            current = key?.GetValue("CurrentVirtualDesktop") as byte[];
            foreach (var id in DesktopOrder.ParseIds(ids))
            {
                using var desktop = key?.OpenSubKey($@"Desktops\{id:B}");
                names[id] = (desktop?.GetValue("Name") as string, desktop?.GetValue("Wallpaper") as string);
            }
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            // Read as none written: the one desktop there always is.
        }

        var list = DesktopOrder.ParseIds(ids);
        var currentId = current is { Length: 16 } ? new Guid(current) : Guid.Empty;
        if (list.Count == 0)
        {
            return [new VirtualDesktop(Guid.Empty, DesktopOrder.NameFor(null, 1), SystemWallpaper(), IsCurrent: true)];
        }

        if (!list.Contains(currentId))
        {
            currentId = list[0];
        }

        var desktops = new List<VirtualDesktop>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var (name, wallpaper) = names.GetValueOrDefault(list[i]);
            desktops.Add(new VirtualDesktop(
                list[i],
                DesktopOrder.NameFor(name, i + 1),
                string.IsNullOrWhiteSpace(wallpaper) ? SystemWallpaper() : wallpaper,
                list[i] == currentId));
        }

        return desktops;
    }

    /// <summary>
    /// The windows on each desktop that a user would call open — not minimized, on the display
    /// <paramref name="screen"/> — front to back, with where each is on the screen.
    /// </summary>
    /// <param name="desktops">The desktops, as <see cref="List"/> gives them.</param>
    /// <param name="screen">The display, in physical pixels.</param>
    public static Dictionary<Guid, List<DesktopWindow>> WindowsOn(IReadOnlyList<VirtualDesktop> desktops, Int32Rect screen)
    {
        var byDesktop = desktops.ToDictionary(desktop => desktop.Id, _ => new List<DesktopWindow>());
        var current = desktops.FirstOrDefault(desktop => desktop.IsCurrent)?.Id ?? Guid.Empty;
        var manager = Manager();

        WindowsApi.EnumWindows(
            (hwnd, _) =>
            {
                if (!IsDesktopWindow(hwnd, out var cloaked)
                    || !NativeMethods.GetWindowRect(hwnd, out var rect)
                    || rect.Right <= screen.X || rect.Left >= screen.X + screen.Width
                    || rect.Bottom <= screen.Y || rect.Top >= screen.Y + screen.Height)
                {
                    return true;
                }

                var desktop = current;
                if (manager is not null && current != Guid.Empty)
                {
                    try
                    {
                        if (manager.GetWindowDesktopId(hwnd, out var id) != 0 || id == Guid.Empty)
                        {
                            return true;
                        }

                        desktop = id;
                    }
                    catch (Exception e) when (e is COMException or InvalidCastException)
                    {
                        return true;
                    }
                }

                // A window hidden on the desktop on the screen is a suspended app, not a window
                // on another desktop.
                if ((desktop == current && cloaked != 0) || !byDesktop.TryGetValue(desktop, out var windows))
                {
                    return true;
                }

                windows.Add(new DesktopWindow(hwnd, new Int32Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top)));
                return true;
            },
            0);

        return byDesktop;
    }

    /// <summary>
    /// Whether the taskbar shows the windows of every desktop rather than of the one on the
    /// screen: Settings' <em>Multitasking</em> › <em>Desktops</em>, <em>On the taskbar, show all
    /// open windows</em>. Windows writes 0 for every desktop, and leaves it unwritten — this desktop
    /// only — until it is changed.
    /// </summary>
    public static bool TaskbarShowsAllDesktops()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
            return key?.GetValue("VirtualDesktopTaskbarFilter") is int filter && filter == 0;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a window counts as open though it cannot be seen: one on another desktop, while
    /// the taskbar shows every desktop's windows (<see cref="TaskbarShowsAllDesktops"/>). Minimized
    /// or not, as on the taskbar.
    /// </summary>
    /// <remarks>
    /// The shell hides another desktop's windows by cloaking them, as it hides a suspended app's;
    /// which it is, Windows says by whether the window is on the desktop on the screen.
    /// </remarks>
    public static bool CountsElsewhere(nint hwnd, bool allDesktops) =>
        allDesktops
        && IsDesktopWindow(hwnd, out var cloaked, minimized: true)
        && cloaked == DwmCloakedShell
        && Manager() is { } manager
        && IsOnAnother(manager, hwnd);

    private static bool IsOnAnother(IVirtualDesktopManager manager, nint hwnd)
    {
        try
        {
            return manager.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCurrent) == 0 && onCurrent == 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return false;
        }
    }

    /// <summary>
    /// Goes <paramref name="steps"/> desktops right, or left when negative, as Win+Ctrl and the
    /// arrows do — Windows' own slide for each.
    /// </summary>
    public static bool Step(int steps) =>
        steps == 0 || Send(DesktopKeys.Step(steps));

    /// <summary>Closes the desktop on the screen, as Win+Ctrl+F4 does: its windows go to the one beside it, and so does the screen.</summary>
    public static bool CloseCurrent() => Send(DesktopKeys.Close());

    /// <summary>Makes a new desktop and goes to it, as Win+Ctrl+D does.</summary>
    public static bool CreateNew() => Send(DesktopKeys.New());

    /// <summary>
    /// Whether a window counts on a desktop: shown, unowned, not a tool window, not minimized unless asked,
    /// and hidden — if at all — only by the shell, which is how another desktop's windows are.
    /// </summary>
    private static bool IsDesktopWindow(nint hwnd, out uint cloaked, bool minimized = false)
    {
        cloaked = 0;
        if (!WindowsApi.IsWindowVisible(hwnd) || WindowsApi.GetWindow(hwnd, WindowsApi.GW_OWNER) != 0
            || (!minimized && WindowsApi.IsIconic(hwnd)))
        {
            return false;
        }

        var exStyle = (uint)WindowsApi.GetWindowLongPtr(hwnd, WindowsApi.GWL_EXSTYLE);
        if ((exStyle & WindowsApi.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        if (WindowsApi.DwmGetWindowAttribute(hwnd, WindowsApi.DWMWA_CLOAKED, out var value, sizeof(int)) == 0)
        {
            cloaked = (uint)value;
        }

        return cloaked is 0 or DwmCloakedShell;
    }

    private static IVirtualDesktopManager? Manager()
    {
        if (_manager is not null || _managerFailed)
        {
            return _manager;
        }

        try
        {
            _manager = Type.GetTypeFromCLSID(ManagerClass) is { } type ? Activator.CreateInstance(type) as IVirtualDesktopManager : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            _manager = null;
        }

        _managerFailed = _manager is null;
        return _manager;
    }

    /// <summary>The wallpaper on the screen, for a desktop given none of its own.</summary>
    private static string? SystemWallpaper()
    {
        var buffer = new StringBuilder(MaxPath);
        return SystemParametersInfo(SpiGetDeskWallpaper, MaxPath, buffer, 0) && buffer.Length > 0
            ? buffer.ToString()
            : null;
    }

    private static bool Send(IReadOnlyList<(ushort Key, bool Up)> keys)
    {
        var inputs = new Input[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            inputs[i] = new Input
            {
                Type = InputKeyboard,
                Keyboard = new KeyboardInput
                {
                    VirtualKey = keys[i].Key,
                    Flags = (DesktopKeys.IsExtended(keys[i].Key) ? KeyEventExtended : 0) | (keys[i].Up ? KeyEventUp : 0)
                }
            };
        }

        _sentAt = Environment.TickCount64;
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    private const int MaxPath = 260;
    private const uint SpiGetDeskWallpaper = 0x0073;
    private const uint InputKeyboard = 1;
    private const uint KeyEventExtended = 0x0001;
    private const uint KeyEventUp = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, StringBuilder value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public KeyboardInput Keyboard;

        // The union's largest member is the mouse's: the keyboard's is padded out to it.
        private readonly long _padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [ComImport]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, out int onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
    }
}
