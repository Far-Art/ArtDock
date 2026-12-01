using ArtDock.Services;
using Velopack;

namespace ArtDock;

/// <summary>
/// The entry point, in place of the one WPF generates from <c>App.xaml</c>.
/// </summary>
/// <remarks>
/// Written out so that Velopack sees the process before anything else does. Its setup, updater
/// and uninstaller start this executable with arguments of their own, expect it to do what they
/// ask and exit within seconds, and must never meet a dock — nor the single-instance claim in
/// <see cref="App"/>, which would send them to the dock already running instead. A launch that
/// is none of those returns straight away and carries on as it always has, from a build run
/// out of the source tree too.
/// </remarks>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        // First, so that whatever takes the dock down from here on is written down for the
        // next start to offer as a report. Nothing is caught: see CrashLog.
        CrashLog.Install();

        // Here rather than in AppUpdater, because vpk checks, when it packages a release, that
        // Main is where this call is — and warns about anywhere else.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(AppUpdater.OnInstalled)
            .OnAfterUpdateFastCallback(AppUpdater.OnUpdated)
            .OnBeforeUninstallFastCallback(AppUpdater.OnUninstalling)
            .Run();

        // Windows 11 or nothing — said here for Windows 10, which the setup lets through (see
        // SupportedWindows). After Velopack's launches, so a copy installed there can still be
        // uninstalled.
        if (!SupportedWindows.IsCurrent)
        {
            SupportedWindows.SayUnsupported();
            return;
        }

        // Before anything can be launched, and after Velopack's own launches have gone: what the
        // dock opens gets the user's environment, not whatever shell started the dock.
        // A measuring run is asked for in the environment, which Adopt is about to replace: read first.
        _ = Bench.On;
        _ = WaveTrace.On;

        Interop.SignInEnvironment.Adopt();

        // No InitializeComponent: App.xaml has nothing to load, so WPF generates none.
        new App().Run();
    }
}
