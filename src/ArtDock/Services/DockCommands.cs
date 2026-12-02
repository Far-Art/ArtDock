using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Interop;

namespace ArtDock.Services;

/// <summary>
/// Pins that do something rather than open something.
/// </summary>
/// <remarks>
/// <para>
/// Every other pin names a target and hands it to the shell. A few of the things a dock
/// most wants are not targets at all: the Start menu has no path, no AUMID and no entry in
/// the shell namespace, so there is nothing for <c>ShellExecute</c> to open — it is asked
/// for by posting the taskbar the command its own button sends. Show Desktop, Lock and Task
/// View are the same shape of problem, and this is where each would go.
/// </para>
/// <para>
/// Carried in <see cref="PinnedAppSetting.TargetPath"/> under a scheme of this
/// application's own, rather than in a new field, and deliberately: the settings file grows
/// no property, so a file written by this build still reads on an older one — where the pin
/// degrades to a target the shell cannot resolve, which is a broken icon rather than a
/// refusal to load. It costs one prefix check on two paths that already switch on what the
/// target is.
/// </para>
/// <para>
/// A command carries no icon from the shell either — every candidate was tried, and
/// <c>shell:AppsFolder</c>, <c>imageres.dll</c> and the Start menu's own package all answer
/// with a generic folder, document or window. So the image ships with the application.
/// </para>
/// </remarks>
public static class DockCommands
{
    /// <summary>The scheme that marks a target as a command rather than something to open.</summary>
    /// <remarks>
    /// Named after the application so it cannot collide with a real one. <c>ShellExecute</c>
    /// would fail on it, which is why nothing must reach the shell without being asked about
    /// here first.
    /// </remarks>
    private const string Scheme = "artdock:";

    /// <summary>Target for the entry that opens the Start menu.</summary>
    public const string StartTarget = Scheme + "start";

    /// <summary>Target for the entry that opens Task View, where the desktops are switched.</summary>
    public const string TaskViewTarget = Scheme + "taskview";

    /// <summary>
    /// The shell's name for Task View — the <em>Switch between windows</em> item, which opens it as
    /// the taskbar's button does, with no keys sent.
    /// </summary>
    private const string TaskViewShellName = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

    /// <summary>
    /// Target for the entry that switches Windows between light and dark mode, and shows which it
    /// is in — see <see cref="ThemeSwitch"/>.
    /// </summary>
    public const string ThemeTarget = Scheme + "theme";

    /// <summary>
    /// Target for the entry that shows the weather now, as the taskbar's Widgets button does, and
    /// opens the Widgets board — see <see cref="WeatherService"/>.
    /// </summary>
    public const string WeatherTarget = Scheme + "weather";

    /// <summary>What opens the Widgets board.</summary>
    private const string WidgetsUri = "ms-widgetboard:";

    /// <summary>Whether a target is the weather's — see <see cref="WeatherTarget"/>.</summary>
    public static bool IsWeather(string? target) =>
        string.Equals(target?.Trim(), WeatherTarget, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What the weather item is called: the weather now, as the taskbar writes it, <c>14°C Cloudy</c>;
    /// that the weather is not available; or just the item's name before the first look.
    /// </summary>
    public static string WeatherLabel => WeatherService.Current is { } now
        ? now.Caption is { Length: > 0 } caption
            ? Localization.Localizer.Format("Command.Weather.Now", now.DegreesWithUnit, caption)
            : now.DegreesWithUnit
        : Localization.Localizer.Get(WeatherService.Unavailable ? "Command.Weather.Unavailable" : "Preset.Weather");

    /// <summary>Whether a pin's name and picture are its own, kept up by the dock, so the item editor has nothing to act on.</summary>
    public static bool IsLive(string? target) => IsThemeSwitch(target) || IsWeather(target);

    /// <summary>Whether a target is the light and dark switch — see <see cref="ThemeTarget"/>.</summary>
    public static bool IsThemeSwitch(string? target) =>
        string.Equals(target?.Trim(), ThemeTarget, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the light and dark switch is called: the mode Windows is in now.</summary>
    public static string ThemeLabel =>
        Localization.Localizer.Get(ThemeSwitch.IsDark ? "Command.Theme.Dark" : "Command.Theme.Light");

    /// <summary>
    /// Target for a group of the dock's own: an item holding items, which a click opens above
    /// itself (<see cref="PinnedAppSetting.Items"/>). Never run — the dock opens it.
    /// </summary>
    public const string GroupTarget = Scheme + "group";

    /// <summary>Whether a target is a group of the dock's own — see <see cref="GroupTarget"/>.</summary>
    public static bool IsGroup(string? target) =>
        string.Equals(target?.Trim(), GroupTarget, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a target is Task View's — see <see cref="TaskViewTarget"/>.</summary>
    public static bool IsTaskView(string? target) =>
        string.Equals(target?.Trim(), TaskViewTarget, StringComparison.OrdinalIgnoreCase);

    /// <summary>The dock's own program, by file name, whichever copy of it a pin names.</summary>
    private const string ThisDockProgram = "ArtDock.exe";

    /// <summary>
    /// Whether a pin opens ArtDock itself: its program, a shortcut to it, or the installed copy's
    /// app id. Clicked, such a pin opens the dock's settings, since the dock is running already
    /// and a second copy would only say so.
    /// </summary>
    /// <remarks>
    /// By file name rather than full path, as any copy started hands itself to the one running.
    /// </remarks>
    public static bool IsThisDock(string? target, string? aumid)
    {
        if (aumid is { Length: > 0 })
        {
            return AppUpdater.InstallId.Length > 0
                && string.Equals(aumid.Trim(), "velopack." + AppUpdater.InstallId, StringComparison.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var opens = PinnedAppsService.ResolveLinkTarget(target.Trim()) ?? target.Trim();
        var expanded = Environment.ExpandEnvironmentVariables(opens);
        return Path.IsPathFullyQualified(expanded)
            && string.Equals(Path.GetFileName(expanded), ThisDockProgram, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a target is one of these rather than something to open.</summary>
    public static bool IsCommand(string? target) =>
        target is { Length: > 0 }
        && target.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs a command, or answers false for anything that is not one.
    /// </summary>
    /// <returns>
    /// True when the command was recognised and carried out. A target under this scheme that
    /// nothing here knows — a settings file from a later build, hand-edited, or simply
    /// mistyped — answers false and is left alone rather than guessed at.
    /// </returns>
    public static bool Run(string? target)
    {
        if (string.Equals(target, TaskViewTarget, StringComparison.OrdinalIgnoreCase))
        {
            return OpenTaskView();
        }

        if (IsThemeSwitch(target))
        {
            return ThemeSwitch.Toggle();
        }

        if (IsWeather(target))
        {
            return Open(WidgetsUri);
        }

        if (!string.Equals(target, StartTarget, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        return taskbar != 0
            && NativeMethods.PostMessage(
                taskbar, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_TASKLIST, 0);
    }

    private static bool OpenTaskView() => Open(TaskViewShellName);

    private static bool Open(string name)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = name, UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// The image for a command, or null for anything that is not one.
    /// </summary>
    /// <remarks>
    /// Read once and frozen, like everything else the dock draws — and cached here rather
    /// than relying on the caller's cache, because that one is keyed by target and this is
    /// the same image whoever asks. The mark is deliberately larger than the 128px the shell
    /// is asked for elsewhere: an icon at the dock's largest size, on a 150% display, is
    /// close to 360px, and the one image that does not come from the shell may as well not
    /// be the one that softens.
    /// </remarks>
    public static ImageSource? IconFor(string? target) =>
        string.Equals(target, StartTarget, StringComparison.OrdinalIgnoreCase)
            ? StartMark.Value
            : string.Equals(target, TaskViewTarget, StringComparison.OrdinalIgnoreCase)
                ? TaskViewMark.Value
                : IsGroup(target)
                    ? GroupArt.Empty
                    : IsThemeSwitch(target)
                        ? ThemeArt.For(ThemeSwitch.IsDark)
                        : IsWeather(target)
                            ? WeatherArt.For(WeatherService.Shown)
                            : null;

    private static readonly Lazy<ImageSource?> StartMark = new(() => Load("start.png"));

    private static readonly Lazy<ImageSource?> TaskViewMark = new(() => Load("taskview.png"));

    private static ImageSource? Load(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri($"pack://application:,,,/Assets/icons/{file}");
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or UriFormatException or NotSupportedException)
        {
            // A missing or unreadable resource leaves the dock drawing its fallback glyph,
            // which is what it does for any icon the shell will not give it either.
            return null;
        }
    }
}
