using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace ArtDock.Services;

/// <summary>
/// Windows' light and dark mode, as the theme item (<see cref="DockCommands.ThemeTarget"/>) shows
/// and switches it — and how far its picture is from the sun to the moon just now.
/// </summary>
/// <remarks>
/// <para>
/// Windows keeps the mode in two values under <c>Personalize</c>: <c>AppsUseLightTheme</c> for
/// apps and <c>SystemUsesLightTheme</c> for the taskbar and Start. Its own Settings writes both
/// and announces the change by a broadcast <c>WM_SETTINGCHANGE</c> (<c>ImmersiveColorSet</c>);
/// <see cref="Toggle"/> does the same. The item shows the apps' mode, which is what
/// <see cref="AppTheme"/> follows too, and sets both, so a mixed setting comes out whole.
/// </para>
/// <para>
/// The picture's place is kept by the clock rather than stepped by a frame loop, so every dock
/// that shows the item reads the same place, and none moves it twice as fast by stepping it too.
/// </para>
/// </remarks>
public static class ThemeSwitch
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>How long the picture takes from the sun to the moon, or back, in milliseconds.</summary>
    public const double MorphMs = 520;

    private static bool? _dark;

    /// <summary>Where the picture set out from, 0 for the sun to 1 for the moon.</summary>
    private static double _from;

    /// <summary>When it set out, by <see cref="Stopwatch"/>; 0 for at rest.</summary>
    private static long _startedAt;

    /// <summary>Whether Windows' apps are in dark mode, as last read.</summary>
    public static bool IsDark => _dark ??= Read();

    /// <summary>
    /// Raised, on the caller's thread, when the mode has changed — switched by the item, or found
    /// changed by <see cref="Refresh"/>.
    /// </summary>
    public static event EventHandler? Changed;

    /// <summary>Where the picture is heading: 0 for light, 1 for dark.</summary>
    private static double Target => IsDark ? 1 : 0;

    /// <summary>True while the picture is still on its way to the mode.</summary>
    public static bool IsMorphing => _startedAt != 0 && Elapsed() < Span();

    /// <summary>
    /// Where the picture is now, 0 for the sun to 1 for the moon, before easing — or where it is
    /// heading, when <paramref name="instant"/>, for reduced motion.
    /// </summary>
    public static double Phase(bool instant = false)
    {
        if (instant || _startedAt == 0)
        {
            return Target;
        }

        var span = Span();
        if (span <= 0)
        {
            return Target;
        }

        var done = Math.Clamp(Elapsed() / span, 0, 1);
        return _from + ((Target - _from) * done);
    }

    /// <summary>
    /// Switches Windows to the other mode, apps and system both, and sets the picture on its way.
    /// </summary>
    /// <returns>False when the mode could not be written.</returns>
    public static bool Toggle() => Write(!IsDark);

    /// <summary>
    /// Switches Windows to dark mode or light, apps and system both, unless it is in it already —
    /// as <see cref="ThemeScheduler"/> does at the times it is set to.
    /// </summary>
    /// <returns>False when the mode could not be written.</returns>
    public static bool Set(bool dark)
    {
        Refresh();
        return dark == IsDark || Write(dark);
    }

    private static bool Write(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey, writable: true);
            var light = dark ? 0 : 1;
            key.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }

        Become(dark);

        // Off the dock's thread: every top-level window is sent it, and one that is slow to
        // answer would hold the dock's frames up for as long.
        _ = Task.Run(Announce);
        return true;
    }

    /// <summary>Reads the mode again, and sets the picture on its way if it has changed.</summary>
    public static void Refresh()
    {
        var dark = Read();
        if (dark != IsDark)
        {
            Become(dark);
        }
    }

    private static void Become(bool dark)
    {
        // From wherever the picture is, so a second click part-way turns it round.
        _from = Phase();
        _dark = dark;
        _startedAt = Stopwatch.GetTimestamp();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>How long the way from <see cref="_from"/> takes, at the full morph's pace.</summary>
    private static double Span() => MorphMs * Math.Abs(Target - _from);

    private static double Elapsed() => Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;

    private static bool Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);

            // Missing means light, which is what a machine that has never been switched shows.
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Tells every window the colours have changed, as Windows' Settings does.</summary>
    private static void Announce() =>
        Interop.NativeMethods.SendMessageTimeout(
            Interop.NativeMethods.HWND_BROADCAST,
            (uint)Interop.NativeMethods.WM_SETTINGCHANGE,
            0,
            "ImmersiveColorSet",
            Interop.NativeMethods.SMTO_ABORTIFHUNG,
            5000,
            out _);
}
