using System.Windows;
using ArtDock.Localization;
using ArtDock.Services;
using ArtDock.Views;

namespace ArtDock;

/// <summary>
/// Application entry point. Owns the settings store, the dock window and the tray icon, and
/// keeps the app alive when no window is open — closing the settings dialog must not exit.
/// </summary>
public partial class App : Application
{
    private SettingsStore? _settings;
    private DockWindow? _dockWindow;
    private SettingsWindow? _settingsWindow;
    private AlreadyRunningWindow? _alreadyRunning;
    private TrayIcon? _tray;
    private MenuHost? _menus;
    private MemoryTrim? _memoryTrim;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WaveTrace.WatchDispatcher(Dispatcher);

        // The dock has no main window in the usual sense; it lives in the tray.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // A launch at sign-in, from the task or from the Run entry, goes at once unless the entry
        // is on and this copy's: the task cannot be switched off in Windows, and the entry can.
        // Tidying the task on the way out, so that a dock switched off there stops being started
        // at all.
        var request = SingleInstance.RequestOf(e.Args);
        if (request == LaunchRequest.SignIn && !Interop.Autostart.StartsThisCopy())
        {
            Interop.Autostart.Refresh();
            Shutdown();
            return;
        }

        // Before anything is created. A second dock would overlap the first on the same
        // screen edge, add a second identical tray icon, and race it for the settings file.
        if (!SingleInstance.TryClaim())
        {
            // Reported rather than acted on: whether this launch wants an answer depends on
            // whether the dock can be seen, and only the copy already running knows that. Not
            // a launch at sign-in, though, which is the Run entry arriving after the task has
            // started the dock — and which nobody asked anything of.
            if (request != LaunchRequest.SignIn)
            {
                SingleInstance.NotifyExisting(request);
            }

            Shutdown();
            return;
        }

        Interop.Autostart.RemoveLegacyEntry();

        _settings = new SettingsStore();
        var settings = _settings.Load();
        var firstRun = !_settings.LoadedFromDisk;

        // A dock starting for the first time where WPF finds nothing to draw with starts with
        // No GPU on, and says so once it is up — see ShowNoGpuNotice. Only then: a dock that
        // has settings has an owner who has seen the checkbox, and is left as they have it.
        var noGpuAdopted = settings.AdoptNoGpu(firstRun, SoftwareRendering.HardwareMissing);

        // Before any window exists, so that none is ever given a Direct3D device to give back.
        SoftwareRendering.Apply(settings.NoGpu || Bench.Software);

        ApplyTheme(settings);

        // Gives the theme's drop-down lists and tooltips room for their shadows, which it cuts off.
        PopupShadows.Register();

        // And has every dialog opened under No GPU come up on the theme's plain background.
        WindowMaterial.Register();

        // And every menu on the material the dialogs sit on.
        MenuMaterial.Register();

        // Before any window or menu exists, so that everything is built in the right language
        // rather than built in English and then changed.
        Localizer.Apply(settings.Language);

        // A fresh install has no pin list; seed one — Start, This PC, the user folder,
        // Downloads, Settings and, past a separator, the Recycle Bin — and write it out, so
        // what the dock shows is immediately editable in the settings dialog. After the
        // language, so the labels are in it.
        //
        // Only when there was no settings file at all. Seeding whenever the list happened to
        // be empty was fine while nothing could empty it deliberately, but the Items page's
        // Clear all can — and the stock apps reappearing on the next launch made clearing
        // look like it had not worked.
        //
        // Written out as well when No GPU was turned on just now, which is as much a part of
        // what this dock starts with as its pins are.
        if (firstRun && (new PinnedAppsService().SeedIfEmpty(settings) || noGpuAdopted))
        {
            _settings.Save(settings);
        }

        // Starting at sign-in is the default, and the checkbox reads the Run key rather than
        // the file, so the first run is what makes it true. Only when there is no entry at
        // all: one that is there already belongs to another copy of the dock, and is left to
        // it — as is one turned off in Task Manager, which is why this is not IsEnabled.
        if (firstRun && settings.RunAtLogin && !Interop.Autostart.IsRegistered())
        {
            Interop.Autostart.Register();
        }

        // One owner for every context menu in the app; see MenuHost for why they need one.
        _menus = new MenuHost();

        _dockWindow = new DockWindow(_settings, _menus);
        _dockWindow.SettingsRequested += (_, _) => ShowSettings();
        _dockWindow.AutomationsRequested += (_, _) => ShowSettings(dialog => dialog.ShowAutomations());

        // The hotkey that hides or shows the dock does what the tray's entry does.
        _dockWindow.ShowHideRequested += (_, _) => ToggleDock();

        // Which hotkeys another program has is said on the settings dialog's Hotkeys page.
        _dockWindow.TakenHotkeysChanged += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true } && _dockWindow is { } dock)
            {
                _settingsWindow.ShowTakenHotkeys(dock.TakenHotkeys);
            }
        };

        // A thumbnail the dock draws arrives after the icon shown meanwhile, on the thread that
        // drew it: the dock and the dialog's list both swap it in.
        PinnedAppsService.ThumbnailDrawn += path => Dispatcher.BeginInvoke(() =>
        {
            _dockWindow?.RefreshThumbnail(path);
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshRowsShowing(path);
            }
        });

        // What is asked about a pin on a share is read behind the dock's back, and arrives the
        // same way: the dock reads its items again, and the dialog's list its icons.
        SlowPaths.Shared.Read += () => Dispatcher.BeginInvoke(() =>
        {
            _dockWindow?.NoteSlowPathsRead();
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshRowsShowing(null);
            }
        });

        // Nor on file associations: a default app changed shows in its list's icons too.
        _dockWindow.AssociationsChanged += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshRowsShowing(null);
            }
        };

        // The dialog has no watch on the bin of its own; the dock's tells its list as well.
        _dockWindow.RecycleBinIconChanged += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshRecycleBinRows();
            }
        };

        // Nor on light and dark mode, which the switch's row shows.
        ThemeSwitch.Changed += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshThemeRows();
            }
        };

        // Light and dark by the clock, from now and whenever the schedule is saved.
        ThemeScheduler.Apply(settings);
        _settings.Changed += (_, updated) => Dispatcher.Invoke(() => ThemeScheduler.Apply(updated));

        // Nor on the weather, which the weather item's row shows.
        WeatherService.Changed += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true })
            {
                _settingsWindow.RefreshWeatherRows();
            }
        };

        // And whether it has had to shrink to stay on its display, under the dock's size.
        _dockWindow.FitChanged += (_, _) =>
        {
            if (_settingsWindow is { IsLoaded: true } && _dockWindow is { } dock)
            {
                _settingsWindow.ShowFit(dock.Fit);
            }
        };
        _dockWindow.Show();

        if (Bench.On)
        {
            StartBench(_dockWindow);
        }

        // Now that there is a dock to ask about, a later launch has somewhere to be sent — and
        // the uninstaller somewhere to ask for the dock to go, which it does the way Exit does.
        SingleInstance.Listen(OnRelaunched, () => ShowSettings(), Quit, ToggleDock, () => _dockWindow?.ToggleKeyboard());

        _tray = new TrayIcon(_menus);
        _tray.SettingsRequested += (_, _) => ShowSettings();
        _tray.ToggleRequested += (_, _) => ToggleDock();
        _tray.ExitRequested += (_, _) => Quit();
        _tray.FeedbackRequested += (_, _) => ShowFeedback(null);

        // Hide dock or Show dock acts on where the dock is, so it is worded from there, whatever
        // moved it — auto-hide, a window in front filling the display, a dialog or the keyboard
        // holding it up — and not only after the entry itself. From the start as well: a dock
        // started behind a maximized window is on its way out before there is a tray to tell.
        _tray.SetDockShown(_dockWindow.IsDockShown);
        _dockWindow.DockShownChanged += (_, _) =>
        {
            if (_dockWindow is { } dock)
            {
                _tray?.SetDockShown(dock.IsDockShown);
            }
        };

        // Gives back what a dialog, a menu or a run of the wave leaves behind, once the dock
        // has gone quiet again. Without it the dock holds its busiest moment indefinitely.
        _memoryTrim = new MemoryTrim();

        // The sign-in task brought into line with the entry — made for a copy that has had the
        // entry since before there was a task, gone for one switched off in Windows. Once the dock
        // is up and off its thread: it asks Task Scheduler, and nothing on screen waits for it.
        Dispatcher.BeginInvoke(
            () => Task.Run(Interop.Autostart.Refresh), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // And the Start menu's shortcuts read, on a thread of their own, before a drag out of
        // Start or a look at the taskbar's pins wants them — either would read them on this one.
        Dispatcher.BeginInvoke(
            StartMenuIndex.Shared.Warm, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // Lets a shortcut open the dialog straight away, rather than making the tray icon
        // the only route to it.
        if (request == LaunchRequest.Settings)
        {
            ShowSettings();
        }

        // And take the keyboard, once the dock is up to be used from it. --toggle asks nothing
        // of a dock that has only just started: showing it is what starting it does.
        if (request == LaunchRequest.Keyboard)
        {
            Dispatcher.BeginInvoke(
                () => _dockWindow?.ToggleKeyboard(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        if (firstRun)
        {
            // Once the dock is up and drawn, so that what the notices describe is there to be
            // seen behind them. One after the other from one call: a message box runs the
            // dispatcher while it waits, and two queued apart would come up on top of each other.
            Dispatcher.BeginInvoke(
                () =>
                {
                    if (noGpuAdopted)
                    {
                        ShowNoGpuNotice();
                    }

                    OfferTaskbarPins();
                },
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else if (!Bench.On)
        {
            // Once the dock is up, like the first run's notices; never on a measuring run,
            // which nobody is watching.
            Dispatcher.BeginInvoke(OfferCrashReport, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>
    /// Opens the feedback dialog, over the settings dialog when that is open — it is topmost,
    /// and would otherwise cover it.
    /// </summary>
    private void ShowFeedback(CrashRecord? crash)
    {
        if (_settings is { } store)
        {
            FeedbackWindow.Open(store.Current, _settingsWindow is { IsLoaded: true } ? _settingsWindow : null, crash);
        }
    }

    /// <summary>
    /// After a crash, asks once whether to report it, and opens the feedback dialog with the
    /// crash attached on a yes (<see cref="CrashLog"/>).
    /// </summary>
    /// <remarks>
    /// Asked once whatever the answer: the crash is marked as offered before the question, so a
    /// dock that goes down again with the box up does not ask about the same one twice. It is
    /// still there afterwards, for the dialog to offer on a bug report.
    /// </remarks>
    private void OfferCrashReport()
    {
        if (CrashLog.Default.Pending() is not { } crash)
        {
            return;
        }

        CrashLog.Default.MarkSeen(crash);

        var answer = MessageBox.Show(
            Localizer.Format("Crash.Offer", crash.When.ToString("g", Localizer.Culture)),
            "ArtDock",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.Yes);

        if (answer == MessageBoxResult.Yes)
        {
            ShowFeedback(crash);
        }
    }

    /// <summary>
    /// Asks a new dock's owner whether to add what is pinned to Windows' taskbar, and adds it on
    /// a yes — after the places, before the Recycle Bin (<see cref="TaskbarPins.IntoNewDock"/>).
    /// The taskbar keeps its pins either way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// "On installation" is a first run, as for No GPU: Velopack's install hook has seconds and no
    /// window, so the question is asked by the first dock to start with no settings file. A
    /// reinstall that kept its settings is not asked again; the Items page's <em>Add from
    /// taskbar</em> is there for it, and for anyone who said no.
    /// </para>
    /// <para>
    /// Not while the settings dialog is open — a first launch with <c>--settings</c> — since the
    /// dialog holds a copy of the pins of its own and its Save would put back the list without them.
    /// </para>
    /// </remarks>
    private void OfferTaskbarPins()
    {
        if (_settings is not { } store || _settingsWindow is { IsLoaded: true })
        {
            return;
        }

        var found = TaskbarPins.Find(store.Current.PinnedApps);
        if (found.Pins.Count == 0)
        {
            return;
        }

        var names = string.Join("\n", found.Pins.Select(pin => "•  " + pin.Label));
        var answer = MessageBox.Show(
            Localizer.Format("FirstRun.TaskbarPins", names),
            "ArtDock",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.Yes);

        if (answer != MessageBoxResult.Yes || _settingsWindow is { IsLoaded: true })
        {
            return;
        }

        var updated = store.Current.Clone();
        updated.PinnedApps = TaskbarPins.IntoNewDock(updated.PinnedApps, found.Pins);
        store.Save(updated);
    }

    /// <summary>
    /// Says that the dock has turned No GPU on by itself, and where to turn it off.
    /// </summary>
    /// <remarks>
    /// The one time the dock decides it: a first run, with no hardware to draw with. A dock that
    /// came up solid and unblurred with nothing said would look broken to anyone who had seen it
    /// elsewhere, and the checkbox that explains it is three clicks away on a page nobody opens
    /// first. Windows' own message box rather than a window of the dock's: it is the one thing
    /// here that costs a machine with no graphics card nothing to draw.
    /// </remarks>
    private static void ShowNoGpuNotice() =>
        MessageBox.Show(
            Localizer.Get("FirstRun.NoGpu"),
            "ArtDock",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

    /// <summary>
    /// ArtDock was launched again while this copy is running.
    /// </summary>
    /// <remarks>
    /// Always answered, so running the exe again never looks like a launch that failed: a
    /// notice says ArtDock is already running, and where the dock is — or, when it cannot be
    /// seen, why not and how to get it back. The dock is lifted above whatever covers it as
    /// well, since a dock buried under a maximised window is out of sight in a way the notice
    /// cannot detect. It used to open the settings dialog instead, which answered a question
    /// nobody had asked.
    /// </remarks>
    private void OnRelaunched()
    {
        if (_dockWindow is not { } dock)
        {
            return;
        }

        var presence = dock.Presence;

        // One notice however many times the exe is run, brought up to date: the dock may
        // have come or gone since it opened.
        if (_alreadyRunning is { } open)
        {
            open.SetPresence(presence);
            open.Activate();
            dock.Raise();
            return;
        }

        var notice = new AlreadyRunningWindow(presence);
        notice.ShowDockRequested += (_, _) =>
        {
            if (!dock.IsDockShown)
            {
                ToggleDock();
            }
        };
        notice.ExitRequested += (_, _) => Quit();
        notice.Closed += (_, _) => _alreadyRunning = null;

        // After the notice's own Loaded, which takes the foreground: until this process holds
        // it, Windows will not lift the dock over the window that does.
        notice.Loaded += (_, _) => dock.Raise();

        _alreadyRunning = notice;
        notice.Show();
    }

    /// <summary>
    /// Puts the dialogs on the chosen appearance.
    /// </summary>
    /// <remarks>
    /// <see cref="ThemeMode"/> is WPF's own switch into the Fluent theme's light or dark
    /// resources, and <c>ThemeMode.System</c> follows Windows without this app having to
    /// watch for the change. Set on the application rather than per window, so every dialog
    /// agrees.
    /// </remarks>
    private void ApplyTheme(DockSettings settings)
    {
        // Only on a real change. Assigning ThemeMode re-merges the Fluent dictionaries, and
        // this runs on every tick of every slider in the settings dialog — doing that work
        // sixty times a drag made the whole dialog, and the dock preview with it, crawl.
        var mode = AppTheme.Resolve(settings.Theme);
        if (ThemeMode != mode)
        {
            ThemeMode = mode;

            // A title bar off the material is painted in the theme's plain colour.
            WindowMaterial.ApplyCaptionsToOpen();

            // A change of theme puts every window back on the backdrop, as the theme does for a
            // new one, so under No GPU they are taken off it again.
            if (SoftwareRendering.IsOn)
            {
                WindowMaterial.ApplyToOpen(solid: true);
            }
        }
    }

    /// <summary>
    /// Draws the dock with or without a graphics card, as <see cref="DockSettings.NoGpu"/> says:
    /// the render mode, and with it what the open dialogs sit on.
    /// </summary>
    /// <remarks>
    /// Only on a change, like the theme: this runs on every tick of every slider. After the
    /// theme has been applied, since the dialogs' title bars are matched to it here.
    /// </remarks>
    private static void ApplyRendering(DockSettings settings)
    {
        if (SoftwareRendering.Apply(settings.NoGpu || Bench.Software))
        {
            WindowMaterial.ApplyToOpen(solid: settings.NoGpu);
        }
    }

    /// <param name="turnTo">What to do to the dialog before it comes forward, such as open one of its pages.</param>
    private void ShowSettings(Action<SettingsWindow>? turnTo = null)
    {
        if (_settings is null)
        {
            return;
        }

        if (_settingsWindow is { IsLoaded: true })
        {
            turnTo?.Invoke(_settingsWindow);
            _settingsWindow.BringToFront();
            return;
        }

        // Hold the dock on screen for as long as the dialog is open: tuning the dock's
        // appearance while it keeps sliding away is not workable.
        // Hold the dock out and hold the wave up: the appearance sliders all describe the
        // magnified state, so a dock sitting flat at rest shows none of their effect.
        _settingsWindow = new SettingsWindow(_settings);

        // Changes go straight to the dock so they can be seen, but nothing is written until
        // Save. ApplySettings skips the expensive contents rebuild when only geometry moved,
        // so this stays cheap enough to run on every tick of a slider.
        _settingsWindow.Previewed += (_, updated) =>
        {
            // The theme, the language and how the dock is drawn are previewed like everything
            // else, so picking one shows it before Save rather than after. All are cheap when
            // unchanged, which they are on every tick of every slider.
            ApplyTheme(updated);
            Localizer.Apply(updated.Language);
            ApplyRendering(updated);
            _dockWindow?.ApplySettings(updated);
        };

        // Editing an item from the Items page holds that item's label open on the dock, the
        // way the dock's own menu does. The dialog cannot reach the dock itself, so the
        // routing lives here. Letting go puts back the demonstration the dialog was showing
        // before the editor opened, which the dock does by itself while the dialog is open.
        _settingsWindow.ItemBeingEdited += (_, item) => _dockWindow?.HoldItemLabel(item);

        // And selecting a row there holds that item up on the dock, as if pointed at, so the
        // row and the icon it describes are seen to be the same thing.
        _settingsWindow.ItemSelected += (_, id) => _dockWindow?.PreviewItem(id);

        _settingsWindow.ItemLabelPreviewed += (_, label) => _dockWindow?.PreviewItemLabel(label);
        _settingsWindow.ItemLookPreviewed += (_, preview) => _dockWindow?.PreviewItemLook(preview.Id, preview.UseIcon, preview.Mark, preview.HideDriveSpace, preview.HideDriveLetter);
        _settingsWindow.ItemLookPreviewEnded += (_, id) => _dockWindow?.EndItemLookPreview(id);

        // While a box on the Hotkeys page records, the dock lets its hotkeys go, or pressing
        // the one being changed would fire it rather than reach the box.
        _settingsWindow.HotkeyRecording += (_, recording) => _dockWindow?.SetHotkeyRecording(recording);

        // And the page says which of them another program has — asked afresh, since one may
        // have been let go of since the dock started.
        if (_dockWindow is { } dock)
        {
            dock.RetryHotkeys();
            _settingsWindow.ShowTakenHotkeys(dock.TakenHotkeys);
            _settingsWindow.ShowFit(dock.Fit);
        }

        // The Items page adds no more than the dock has room for on its display.
        _settingsWindow.RoomFor = count => _dockWindow?.RoomFor(count) ?? int.MaxValue;

        _settingsWindow.ExitRequested += (_, _) => Quit();

        _dockWindow?.HoldRevealed(true);
        _dockWindow?.PreviewMagnification(true);

        var dialog = _settingsWindow;
        _settingsWindow.Closed += (_, _) =>
        {
            // Cancelled, or closed with the X: put the dock back the way it was found.
            // Everything shown since it opened was a preview over unsaved values — except
            // which page was open, which is where the user was rather than something they
            // were editing, and is kept either way, as is the dialog's size.
            if (!dialog.Saved && _settings is { } store)
            {
                var restored = store.Current.Clone();
                restored.SettingsPage = dialog.SelectedPage;
                restored.SettingsWidth = Math.Round(dialog.KeptSize.Width);
                restored.SettingsHeight = Math.Round(dialog.KeptSize.Height);

                ApplyTheme(restored);
                Localizer.Apply(restored.Language);
                ApplyRendering(restored);

                // Saving is what puts the dock back: the store raises Changed, and
                // ApplySettings rebuilds from the values as they were before the preview.
                store.Save(restored);
            }

            // A box closed while it was recording says nothing more, and the hotkeys in force —
            // the ones just put back, if this was a cancel — are taken up again.
            _dockWindow?.SetHotkeyRecording(false);

            _settingsWindow = null;
            _dockWindow?.PreviewMagnification(false);
            _dockWindow?.HoldRevealed(false);
        };

        turnTo?.Invoke(_settingsWindow);
        _settingsWindow.Show();

        // Explicitly, because this is not always a foreground process asking: a second
        // launch with --settings is another process, and the tray icon is a background
        // window too.
        _settingsWindow.Activate();
    }

    /// <summary>Runs a measuring pass (<see cref="Bench"/>): a warm-up, the measured stretch, then quits.</summary>
    private void StartBench(DockWindow dock)
    {
        dock.StartBench();

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Bench.WarmupSeconds) };
        var measuring = false;
        timer.Tick += (_, _) =>
        {
            if (!measuring)
            {
                measuring = true;
                Bench.Begin();
                timer.Interval = TimeSpan.FromSeconds(Bench.Seconds);
                return;
            }

            timer.Stop();
            Bench.End(dock.IsDockShown);
            Quit();
        };
        timer.Start();
    }

    /// <summary>
    /// Exits the application, from the tray menu or from the settings dialog's About page.
    /// </summary>
    /// <remarks>
    /// The dialog is closed first, while the dock is still there. Closing it unsaved is a
    /// cancel, and a cancel talks to the dock: it puts the preview back and releases the dock's
    /// holds. <see cref="Application.Shutdown()"/> would close it too, but it closes windows in
    /// the order they were created — the dock before the dialog — so the cancel would land on a
    /// dock that had already gone. With the blur on, that is an unhandled exception on the way
    /// out.
    /// </remarks>
    private void Quit()
    {
        _settingsWindow?.Close();
        Shutdown();
    }

    /// <summary>
    /// Windows signing out or shutting down, which WPF answers with a
    /// <see cref="Application.Shutdown()"/> of its own — so the dialog goes first here too,
    /// for the reason in <see cref="Quit"/>.
    /// </summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);

        if (!e.Cancel)
        {
            _settingsWindow?.Close();
        }
    }

    private void ToggleDock()
    {
        if (_dockWindow is null)
        {
            return;
        }

        // The tray's entry is reworded by the dock's DockShownChanged, as for any other move.
        _dockWindow.ToggleVisibility();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        WaveTrace.Flush();
        _memoryTrim?.Dispose();
        _tray?.Dispose();
        _menus?.Close();
        SingleInstance.Release();
        base.OnExit(e);
    }
}
