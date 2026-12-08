using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ArtDock.Controls;
using Microsoft.Win32;
using ArtDock.Dock;
using ArtDock.IconSets;
using ArtDock.Interop;
using ArtDock.Localization;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>Whether the dock can be seen, and if not, why not.</summary>
public enum DockPresence
{
    OnScreen,

    /// <summary>Slid off the edge by auto-hide; the cursor at that edge brings it back.</summary>
    AutoHidden,

    /// <summary>Put away from the tray menu while nothing was hiding it, so only the tray brings it back.</summary>
    HiddenFromTray,

    /// <summary>Shown, but on no display that is connected.</summary>
    OffScreen
}

/// <summary>
/// The floating dock window.
///
/// Transparency, the frameless look and topmost come from WPF window properties in the
/// XAML; this file adds the Win32 traits WPF has no property for (tool window, no
/// activation), sizes the window to fit a fully magnified wave, and parks it on the
/// display's bottom edge.
/// </summary>
public sealed partial class DockWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly PinnedAppsService _pinnedApps = new();
    private readonly RunningAppsService _runningApps = new();
    private readonly DockBar _dock;

    /// <summary>
    /// What the dock shows: the pins that fit on it, and the overflow item after them when some
    /// do not (<see cref="FitToDisplay"/>). What the keys go along, as the pointer does.
    /// </summary>
    private IReadOnlyList<DockItem> _items = [];

    /// <summary>
    /// Every pin, the ones behind the overflow item included — what an item is looked for in by
    /// its id or its place, and what is running is asked of.
    /// </summary>
    private IReadOnlyList<DockItem> _pins = [];

    /// <summary>
    /// The pins, and after them the running apps no pin stands for behind a divider of the
    /// dock's own (<see cref="RefreshRunningApps"/>) — what is fitted to the display, and what
    /// the overflow item holds the end of.
    /// </summary>
    private IReadOnlyList<DockItem> _shelf = [];

    /// <summary>The running apps no pin stands for, as the dock shows them, in their order.</summary>
    private IReadOnlyList<DockItem> _unpinned = [];

    /// <summary>The running apps' items, by their key, kept while they run so each is made once.</summary>
    private readonly Dictionary<string, (DockItem Item, PinnedAppSetting Pin)> _unpinnedItems = new(StringComparer.Ordinal);

    /// <summary>The running apps' keys in the order they are shown, those new since at the end.</summary>
    private List<string> _unpinnedOrder = [];

    /// <summary>Works out what each running app is shown as, off the dock's thread; made with the window.</summary>
    private RunningAppPins? _runningPins;

    /// <summary>
    /// Looks again every two seconds at which window each running app shows and at its shape —
    /// a window resized changes neither the census nor the foreground. A handful of calls.
    /// </summary>
    private readonly DispatcherTimer _liveWatch = new() { Interval = TimeSpan.FromSeconds(2) };

    /// <summary>
    /// Reads again every half a minute how full the drives on the dock are; runs only while one is.
    /// Nothing keeps time by it, so a Background tick held up by the wave costs nothing.
    /// </summary>
    private readonly DispatcherTimer _driveWatch = new() { Interval = TimeSpan.FromSeconds(30) };

    /// <summary>How full each drive on the dock was at the last reading, by its root: null for one that could not be read.</summary>
    private readonly Dictionary<string, double?> _driveUsed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a reading of the drives is under way, off the dock's thread.</summary>
    private bool _readingDrives;

    /// <summary>
    /// The running apps' windows shown live on the dock, by the app's key: each drawn by Windows in
    /// the dock's window, in its item's place — see <see cref="SyncLiveWindows"/>.
    /// </summary>
    private readonly Dictionary<string, DwmThumbnail> _liveWindows = new(StringComparer.Ordinal);

    /// <summary>The divider between the pins and the running apps.</summary>
    private readonly DockItem _unpinnedDivider = new()
    {
        Id = "\u001frunning-divider",
        Label = string.Empty,
        IsSeparator = true,
        IsUnpinned = true
    };

    /// <summary>
    /// The icon set the items are drawn from, or null for their own icons. Looked up when the
    /// items are rebuilt, which a change of set is — see <see cref="SignatureOf"/>.
    /// </summary>
    private IconSet? _iconSet;

    private WindowChrome? _chrome;
    private AutoHideController? _autoHide;
    private BackdropWindow? _backdrop;
    private RecycleBinWatch? _binWatch;
    private AssociationWatch? _associationWatch;

    /// <summary>Hears pinned files change on disk, so their thumbnails are drawn again — see <see cref="RedrawChangedFiles"/>.</summary>
    private PinnedFileWatch? _fileWatch;

    /// <summary>Files heard changing and not yet drawn again.</summary>
    private readonly HashSet<string> _filesChanged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Waits out a save before a changed file is drawn again: an app writes a file in several
    /// goes. Started by the first change and not by the ones after, so a file written all the
    /// while — a log — is still drawn again, at this pace.
    /// </summary>
    private readonly DispatcherTimer _filesSettle = new() { Interval = TimeSpan.FromMilliseconds(800) };

    /// <summary>
    /// Gathers a burst of association changes into one redraw: an app installed, or a default
    /// chosen, can announce several in a row.
    /// </summary>
    private readonly DispatcherTimer _associationsSettle = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>
    /// Gathers the answers about pins on a share, read behind the dock's back and arriving one
    /// by one (<see cref="SlowPaths"/>), into one reading of the items. Started by the first and
    /// not by the ones after, so a share that answers slowly still shows what it has answered.
    /// </summary>
    private readonly DispatcherTimer _slowPathsSettle = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly MenuHost _menus;
    private readonly ForegroundApp _foreground = new();

    /// <summary>
    /// The whole of the display the dock is on, in physical pixels, as it was last placed —
    /// what a program has to cover for the edge to stand down for it.
    /// </summary>
    private Rect _display = Rect.Empty;

    /// <summary>
    /// The usable part of that display, in physical pixels, as it was last placed — what a
    /// maximized window covers.
    /// </summary>
    private Rect _workArea = Rect.Empty;

    /// <summary>How many displays there were when the dock was last placed — see <see cref="KeepOnDisplay"/>.</summary>
    private int _displayCount;

    /// <summary>The previews of a running app's windows, above its icon — see <see cref="WindowPreviews"/>.</summary>
    private WindowPreviews? _previews;

    /// <summary>
    /// Looks, a few times a second, at what is in front of the dock's display — see
    /// <see cref="CheckFront"/>.
    /// </summary>
    /// <remarks>
    /// A quarter of a second: a window going fullscreen or being maximized is not something the
    /// dock has to beat — the maximize animation takes about as long — a change of foreground
    /// is heard at once by the hook besides, and the look is a handful of calls with no program
    /// resolved unless the Exclusions page lists any.
    /// </remarks>
    private readonly DispatcherTimer _frontWatch = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>Held as a field so the collector cannot take the delegate the hook still calls.</summary>
    private readonly WindowsApi.WinEventProc _onForeground;

    /// <summary>The hook that reports a change of foreground, or 0 while there is none.</summary>
    private nint _foregroundHook;

    /// <summary>
    /// The window the dock has stood aside for — put under, and out of the topmost band — while
    /// it fills the dock's display in front; 0 when there is none.
    /// </summary>
    private nint _asideFor;

    /// <summary>
    /// Set once the window has closed, so a late settings preview — the dialog closing after
    /// the dock, on the way out — does not rearrange windows for a dock that is gone.
    /// </summary>
    private bool _closed;

    /// <summary>
    /// What the shell posts to this window when the Recycle Bin's icon may have changed.
    /// </summary>
    private const int WM_RECYCLEBINICON = NativeMethods.WM_APP + 1;

    /// <summary>Posted by <see cref="AssociationWatch"/> when file associations change.</summary>
    private const int WM_ASSOCIATIONSCHANGED = NativeMethods.WM_APP + 2;

    /// <summary>
    /// The settings currently in force, which is not the same as the settings on disk.
    /// </summary>
    /// <remarks>
    /// The settings dialog shows a change by pushing it here without saving it, so anything
    /// that re-applies settings of its own accord — a change of scale, a change of system
    /// colours, the dock asking for more room — has to re-apply <i>these</i> rather than the
    /// stored ones. Reading the stored ones silently reverted whatever was being previewed,
    /// and moving the dock to another display did exactly that in a loop: the move changed
    /// the scale, the scale change re-applied the stored display, and the dock went back to
    /// the one it came from.
    /// </remarks>
    private DockSettings _applied;

    public DockWindow(SettingsStore settings, MenuHost menus)
    {
        InitializeComponent();

        _settings = settings;
        _applied = settings.Current;
        _menus = menus;

        // The open group stays open by itself, to close back into its icon: a click on another
        // window takes the foreground from the menus' window, and that closes it. Not a click on
        // the dock, which takes the foreground too, and is the dock's to answer — on the group's
        // own place, by turning the group round. Answered here as well, the group began to close
        // and the dock's answer turned it back up: the click seemed to do nothing.
        _menus.Deactivated += (_, _) => CloseGroupIfLeft();
        _dock = new DockBar(settings.Current.Metrics);
        _dock.Activated += OnItemActivated;
        _dock.Reordered += OnItemReordered;
        _dock.DragOffChanged += OnDragOffChanged;
        _dock.DraggedOff += OnDraggedOff;
        _dock.DroppedBack += OnDroppedBack;
        _dock.DroppedIntoGroup += OnDroppedIntoGroup;

        // The dock decides how big a window it needs — a drop preview adds a slot, a taller
        // label wants more headroom — and neither is a settings change, so neither reaches
        // ApplySettings.
        _dock.PreferredSizeChanged += (_, _) => SizeToDock(_applied);

        // The acrylic sheet is a separate window, so it has to be told where the bar is
        // every time the bar moves or changes width.
        _dock.BarRectChanged += (_, _) =>
        {
            // The bar changes hands here, as the frame that handed it over reaches the screen:
            // the sheet draws it from the frame the dock stops, and stops as the dock starts.
            _backdrop?.ShowBar(!_dock.RenderedDrawsBar);
            SyncBackdrop();
        };
        LocationChanged += (_, _) => SyncBackdrop();

        // The sheet is the window's twin, so it follows a change of size as well as of place:
        // see BackdropWindow.Follow.
        SizeChanged += (_, _) => SyncBackdrop();

        // Settings are applied from OnSourceInitialized, before the dock has been laid out
        // and while its bar is therefore still nonsense. One sync once the first frame is
        // on screen is what puts the sheet under a bar that actually exists.
        ContentRendered += (_, _) =>
        {
            SyncBackdrop();

            // Showing a window puts it at the top of its band, over whatever is in front —
            // an excluded game included, which is what a dock restarted in the middle of one
            // used to be drawn over until something moved it.
            CheckFront();

            // Once the dock has nothing else to do: so the first group opened opens as quickly as
            // the rest (GroupFlyout.WarmUp).
            Dispatcher.BeginInvoke(
                () => GroupFlyout.WarmUp(blurred: !_applied.SolidBar), DispatcherPriority.ApplicationIdle);
        };
        Root.Children.Add(_dock);

        _frontWatch.Tick += (_, _) =>
        {
            KeepOnDisplay();
            CheckFront();

            // A window moved to another display is not heard by the census.
            if (_displayCount > 1 && _applied is { ShowRunningApps: true, RunningAppsScope: RunningAppsScope.DockDisplay })
            {
                RefreshRunningState();
            }
        };
        _onForeground = (_, _, _, _, _, _, _) =>
        {
            CheckFront(foregroundChanged: true);
            CloseGroupIfLeft();
        };
        _dock.Polled += (_, _) =>
        {
            WatchWinCtrl();
            _previews?.Poll(PreviewsAllowed());

            // As often as the pointer is looked at, since an auto-hiding taskbar slides up over the
            // dock as the pointer reaches the edge, and a window dragged onto the dock goes over it.
            KeepOverTaskbar(thorough: false);
        };

        // A press that has become a drag is moving an icon, not choosing a window.
        _dock.DragStarted += (_, _) => _previews?.Dismiss();

        _runningApps.Changed += OnRunningAppsChanged;
        _settings.Changed += (_, updated) => Dispatcher.Invoke(() => ApplySettings(updated));

        // Resolution changes and a monitor being unplugged shift the display out from under the
        // dock, and the taskbar taking or giving back room shifts the work area; re-applying
        // settings re-anchors it. They are two notifications, not one — see the second.
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Light and dark, the accent on the taskbar and transparency effects, as Windows writes
        // them down — see FollowWindowsColours for why its announcements are not enough.
        _coloursWatch = RegistryKeyWatch.Start(
            Registry.CurrentUser, TaskbarColour.PersonalizeKey, () => Dispatcher.BeginInvoke(FollowWindowsColours));

        // The light and dark switch shows the mode, whichever way it was changed.
        ThemeSwitch.Changed += OnThemeSwitched;

        // And the weather item the weather now.
        WeatherService.Changed += OnWeatherChanged;

        Closed += (_, _) =>
        {
            _closed = true;
            _coloursWatch?.Dispose();
            ThemeSwitch.Changed -= OnThemeSwitched;
            WeatherService.Changed -= OnWeatherChanged;
            WeatherService.Want(false);
            EndKeyboard(giveBack: false);
            _keys?.Close();
            _hotkeys?.Dispose();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _previews?.Dispose();
            _lifted?.Dispose();
            _lifted = null;
            _flying?.Dispose();
            _flying = null;
            _runningApps.Dispose();
            _runningPins?.Dispose();
            _liveWatch.Stop();
            _driveWatch.Stop();
            DropLiveWindows();
            _backdrop?.Dispose();
            _binWatch?.Dispose();
            _associationWatch?.Dispose();
            _associationsSettle.Stop();
            _fileWatch?.Dispose();
            _filesSettle.Stop();
            _slowPathsSettle.Stop();
            _frontWatch.Stop();
            UnhookForeground();
        };
    }

    /// <summary>Raised when the user asks for the settings dialog from the dock's own menu, or by its hotkey.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>Raised when the user asks, from the light and dark switch's menu, for the settings dialog's Automations page.</summary>
    public event EventHandler? AutomationsRequested;

    /// <summary>
    /// Raised when the Recycle Bin's icon has changed by itself — emptied, or given something —
    /// after the dock has redrawn it, so the settings dialog's list can follow.
    /// </summary>
    public event EventHandler? RecycleBinIconChanged;

    /// <summary>True when the dock is on screen rather than hidden at the edge.</summary>
    public bool IsDockShown => _autoHide?.Visibility is not (DockVisibility.Hidden or DockVisibility.Hiding);

    /// <summary>
    /// Raised when <see cref="IsDockShown"/> has changed, whatever changed it — the tray,
    /// auto-hide, a window in front filling the display, a dialog or the keyboard holding the
    /// dock up — as the dock starts to leave or to come back.
    /// </summary>
    public event EventHandler? DockShownChanged;

    /// <summary>What <see cref="IsDockShown"/> was when <see cref="DockShownChanged"/> was last raised.</summary>
    private bool _shownAnnounced = true;

    /// <summary>
    /// True when the dock has settled on screen: shown, and not sliding either way — what it
    /// takes for the dock to answer the pointer and take clicks.
    /// </summary>
    /// <remarks>
    /// Stricter than <see cref="IsDockShown"/>, which counts a dock on its way back as shown —
    /// rightly, for the tray and a second launch, which ask whether the dock is coming or
    /// going. Not so for the pointer: the edge that brought the dock back has the pointer right
    /// under it, and the wave would start while the bar was still rising.
    /// </remarks>
    private bool IsSettled => _autoHide is { Visibility: DockVisibility.Shown };

    /// <summary>Whether the dock can be seen where it stands — what a second launch asks.</summary>
    /// <remarks>
    /// Shown is not the same as seen: a window on no connected display is as good as hidden,
    /// so that is asked of Windows as well. Being covered by other windows is not detected —
    /// a dock that does not float can be buried — which is why a second launch lifts it with
    /// <see cref="Raise"/> whatever this says.
    /// </remarks>
    public DockPresence Presence
    {
        get
        {
            if (_autoHide is { } autoHide && !IsDockShown)
            {
                // With auto-hide on, the tray's Hide is the same slide the timer does, and the
                // edge brings it back either way.
                if (autoHide.IsPutAway)
                {
                    return DockPresence.HiddenFromTray;
                }

                if (autoHide.IsEnabled)
                {
                    return DockPresence.AutoHidden;
                }

                // Away only because a window in front fills the display. The notice this is
                // asked for takes the foreground from that window, and the dock comes back for
                // anything that does not fill the display — so by the time it is read, the dock
                // is where the rest of this looks for it.
            }

            return IsVisible && MonitorDpi.IsOnAnyDisplay(new WindowInteropHelper(this).Handle)
                ? DockPresence.OnScreen
                : DockPresence.OffScreen;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // The HWND only exists from here on, so the ex-style work cannot run any earlier.
        _chrome = new WindowChrome(this);
        _chrome.ApplyDockStyles();

        // So the pointer on a window lying over the dock is that window's, not the dock's — and
        // anywhere at all is someone else's until the dock has settled on screen. The pointer
        // is polled, not delivered, so a dock that still had some of itself on the screen while
        // it counted as hidden waved and labelled its icons under a pointer that was on the
        // taskbar; reported after a wake on 2026-09-30. On its way back it is no different: the
        // pointer that brought it is right there at the edge, and the wave started under a bar
        // still sliding up — asked the same day to wait until the slide has landed.
        // Not by an open group of its own, though: it reaches down over the group's place on the
        // dock, and counted, it switched the wave off while open and on again once it closed.
        var chrome = _chrome;
        _dock.IsCoveredAt = (x, y) => !IsSettled || chrome.IsCoveredAt(x, y, IsGroupWindow);

        // Clicks have to come from the window procedure: the dock is deliberately
        // WS_EX_NOACTIVATE, and WPF does not route mouse input to a non-activating window.
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        source.AddHook(OnWindowMessage);
        _autoHide = new AutoHideController(
            this, _chrome, () => _dock.IsDragging || _dock.IsPointerOverDock(), IsCovered, Raise, HoldAbove, Lower,
            IsFullscreenAppInFront, RestingBarOnScreen)
        {
            MoveTo = SlideTo,
            IsTaskbarComingUp = IsTaskbarComingUp
        };

        _autoHide.VisibilityChanged += (_, _) =>
        {
            // A dock hidden before its window first goes up is not slid away but put away, here
            // (AutoHideController.HasAppeared); one that slid has landed within a pixel of it.
            // First, so that what follows finds the dock where it is.
            KeepHiddenInPlace();

            // Previews over a dock on its way away would be left standing over nothing.
            if (!IsDockShown)
            {
                _previews?.Dismiss();
            }

            // As the dock starts to leave or to come back, not as it lands: IsDockShown counts a
            // dock on its way as where it is going.
            if (IsDockShown != _shownAnnounced)
            {
                _shownAnnounced = IsDockShown;
                DockShownChanged?.Invoke(this, EventArgs.Empty);
            }
        };

        // What is in front is watched for as long as the dock is up, whatever the settings: the
        // dock hides for anything that fills its display. The hook is out of context, so its callback arrives on this thread through the message
        // loop, which is running by the time anything can change the foreground.
        _frontWatch.Start();
        HookForeground();

        // Before the first ApplySettings, which is where the bin's icon is first read: a
        // change landing between the two is then either in that read or announced after it.
        _binWatch = RecycleBinWatch.Start(source.Handle, WM_RECYCLEBINICON);

        // A default app changed in Settings changes the icons of its files.
        _associationWatch = AssociationWatch.Start(source.Handle, WM_ASSOCIATIONSCHANGED);
        _associationsSettle.Tick += (_, _) => RedrawAfterAssociationsChanged();

        // And a pinned file saved changes its thumbnail; watched from the first reading of the
        // items, which ApplySettings does.
        _fileWatch = new PinnedFileWatch(path => Dispatcher.BeginInvoke(() =>
        {
            _filesChanged.Add(path);
            if (!_filesSettle.IsEnabled)
            {
                _filesSettle.Start();
            }
        }));
        _filesSettle.Tick += (_, _) => RedrawChangedFiles();
        _slowPathsSettle.Tick += (_, _) => RedrawAfterSlowPathsRead();

        // Against this window, which is where WM_HOTKEY arrives; registered by ApplySettings.
        _hotkeys = new HotkeyRegistry(source.Handle);
        _hotkeys.TakenChanged += (_, _) => TakenHotkeysChanged?.Invoke(this, EventArgs.Empty);

        // Before the first ApplySettings, which configures them.
        _previews = new WindowPreviews(
            _dock,
            _runningApps,
            id => _items.FirstOrDefault(item => item.Id == id),
            PreviewPlaceFor,
            (hold, lingers) => _autoHide?.HoldRevealed(hold, lingers),
            () => _autoHide?.Hides == true,
            () => [_chrome?.Hwnd ?? 0, _backdrop?.Hwnd ?? 0]);

        ApplySettings(_settings.Current);

        // The window goes up as this returns, where the first ApplySettings has left it: where it
        // hides, for auto-hide or a window in front filling the display, and otherwise where it
        // shows. From here, the dock slides.
        _autoHide.HasAppeared = true;

        // Started after the window exists so the WinEvent hooks land on a thread with a
        // running message loop.
        _runningPins = new RunningAppPins(Dispatcher);
        _runningPins.Found += (_, _) => RefreshRunningState();
        _liveWatch.Tick += (_, _) => SyncLiveWindows();
        _driveWatch.Tick += (_, _) => ReadDrives();
        _dock.LiveBoxesChanged += (_, _) => PlaceLiveWindows();
        _liveWatch.Start();
        _runningApps.Start();
        RefreshRunningState();
    }

    /// <summary>
    /// What the dock's contents depend on. Geometry is deliberately absent: a change to icon
    /// size or gap must not count as a change of contents.
    /// </summary>
    private string? _itemsSignature;

    /// <summary>Applies settings to the live dock; safe to call repeatedly.</summary>
    public void ApplySettings(DockSettings settings)
    {
        _applied = settings;

        var signature = SignatureOf(settings);
        if (signature != _itemsSignature)
        {
            _itemsSignature = signature;
            _iconSet = IconSetLibrary.Installed.Find(settings.IconSet);

            // Before the items are read: a group's picture is drawn as they are.
            GroupArt.Configure(settings.GroupFitsContents);
            _pins = ResolveItems(settings);

            // The drives' bars as last read, so made again they are shown as they were; then read afresh.
            SetDriveReadings();
            ReadDrives();

            // The weather is asked for only while an item shows it.
            WeatherService.Want(_pins.SelectMany(EveryItem).Any(pin => DockCommands.IsWeather(pin.ShellTarget)));

            // Made again with the pins, in the icon set and the language they are made in now, and
            // counted again against them — in place, so the running apps keep their icons on the
            // dock (their ids are the same) rather than going and coming back.
            _unpinnedItems.Clear();
            RefreshRunningApps();
            ComposeShelf();
            _fileWatch?.Watch(_pins.SelectMany(EveryItem)
                .Select(pin => pin.TargetPath)
                .Where(PinnedAppsService.CouldHaveThumbnail)
                .OfType<string>());

            // Fitted to the display, which is what puts them on the dock.
            FitToDisplay(settings);
            RefreshRunningState();
            RefreshOpenGroup();
            NameArrivedGroup();
        }
        else if (settings.ShowRunningApps != _runningShown || settings.RunningAppsScope != _runningScope)
        {
            RefreshRunningState();
        }

        // Not in ApplyAppearance: that path is what a slider drag takes, and this is about
        // what the dock will let you do rather than about how it looks.
        _dock.ReorderEnabled = !settings.LockItemOrder;
        _dock.GroupDropEnabled = !settings.LockItemContents;
        _dock.RemoveEnabled = !settings.LockItemContents;
        _dock.KeepEnabled = !settings.LockItemContents;
        _dock.KeepLabel = Localizer.Get("Menu.KeepInDock");

        // The hotkeys in force, which the settings dialog previews like everything else — so a
        // new one can be tried before Save, and Cancel puts the old one back. Nothing is asked
        // of Windows unless they have changed, which on a slider's tick they have not.
        _hotkeys?.Apply(settings.HotkeysInForce());

        ApplyAppearance(settings);
        ApplyAlwaysOnTop(settings.AlwaysOnTop);

        if (_autoHide is { } autoHide)
        {
            autoHide.HideDelay = TimeSpan.FromMilliseconds(settings.HideDelayMs);
            autoHide.RevealDelay = TimeSpan.FromMilliseconds(settings.RevealDelayMs);
            autoHide.SlideSpeed = settings.SlideSpeed;
            autoHide.SetEnabled(settings.AutoHide);
        }

        // The previews are Windows' look, not the bar's: solid, whatever the dock's own blur.
        _previews?.Configure(
            settings.WindowPreviews,
            settings.PreviewDelayMs,
            settings.HideDelayMs,
            animate: !settings.ReduceMotion && SystemParameters.ClientAreaAnimation);

        // Last, after ApplyAlwaysOnTop has set the band: the list may have changed, and a
        // re-apply for any other reason — a display change, a preview — must leave a dock that
        // is standing aside where it is.
        CheckFront();
    }

    /// <summary>
    /// Applies only the settings that change how the dock looks, not what is in it.
    /// </summary>
    /// <remarks>
    /// This is the path a slider drag takes, so it must stay cheap: it touches geometry, colour
    /// and the labels' lettering and nothing else. Rebuilding the items here — which is what
    /// used to happen — meant re-reading every icon from the shell on each tick.
    /// </remarks>
    public void ApplyAppearance(DockSettings settings)
    {
        // Windows' transparency effects, which make the bar solid as No GPU does. Put on the
        // settings rather than read beside them, so every reading of the blur and the opacity in
        // force below — and the sheet's own, later — has it.
        settings.WindowsTransparency = TransparencyEffects.Enabled && !Bench.SolidBar;

        // The sheet is placed once, after both the row and the window have moved. Moving the
        // dock along its edge re-lays the row out inside the window and moves the window, and
        // the sheet follows each of those on its own — the first time against the other's old
        // position, which parked the blur a whole slider tick away from the bar for as long as
        // DWM took to compose the second.
        _holdBackdrop = true;
        TaskbarMaterial? applying;
        try
        {
            // The icons at the size that fits the display, and as many of them as fit there —
            // which a change of display, of the work area or of the icons' size can each change.
            FitToDisplay(settings);
            _dock.RowAlignment = settings.EdgeAlignment;
            // The colour, the opacity and the blur as they are in force, which No GPU overrides,
            // and not as they are stored underneath it. Matching the taskbar overrides all three
            // as well: the bar is the taskbar's material then, drawn by the sheet, and what the
            // dock paints is only for where there is no sheet to draw it.
            var taskbar = settings.UseTaskbarColor ? TaskbarColour.Material() : (TaskbarMaterial?)null;
            applying = taskbar;
            if (taskbar is { } material)
            {
                var (colour, alpha) = settings.TaskbarPaint(material);
                _dock.SetBarAppearance(colour, alpha);
            }
            else
            {
                // A gradient's end is painted as its start is, each at its own opacity — so a
                // solid bar mixes each with grey by its own — and the two change places when the
                // gradient is inverted.
                (string Color, double Alpha) start = (settings.BarPaint(settings.BarColor), settings.BarAlpha);
                (string Color, double Alpha) end = settings.BarGradient
                    ? (settings.BarPaint(settings.BarGradientColor, settings.GradientOpacity), settings.GradientAlpha)
                    : start;
                var (first, last, midpoint) = BarPalette.Inverted(
                    start, end, settings.GradientMidpoint, settings.BarGradient && settings.BarGradientInverted);
                _dock.SetBarAppearance(
                    first.Color,
                    first.Alpha,
                    settings.BarGradient ? last.Color : null,
                    settings.GradientAngle,
                    last.Alpha,
                    midpoint,
                    settings.GradientShape);
            }

            _dock.IconShadows = settings.CastsIconShadows && !Bench.NoIconShadows;
            _dock.IconOverlay = settings.IconOverlay;
            _dock.IconOverlayFromBar = settings.IconOverlayFromBar;
            // A measuring run sets its own, the full rate included.
            _dock.MaxFrameRate = Bench.On ? Bench.Fps : settings.MaxFrameRate;

            // Before the window is sized: a label in a bigger lettering needs more room above
            // the bar, which is the room SizeToDock gives it.
            _dock.SetLabelFont(settings.LabelFontFamily, settings.LabelFontSize, settings.LabelFontStyle);
            _dock.ShadowStrength = settings.BarShadowStrength;
            ApplyBackdrop(settings.Blurs, sheet: !settings.NoGpu, settings.CastsBarShadow, taskbar);

            if (_previewing)
            {
                _dock.PreviewSweep(settings.PreviewSweep);
            }

            // The system animation setting is honoured on its own; the stored flag is an
            // additional, explicit opt-out.
            _dock.MagnificationEnabled = !settings.ReduceMotion && SystemParameters.ClientAreaAnimation;

            SizeToDock(settings);
        }
        finally
        {
            _holdBackdrop = false;
        }

        SyncBackdrop();

        // Recorded once it is on the bar, not as it is read: a change of Windows' colours is
        // compared with this, and an apply that did not get this far is then tried again.
        _appliedMaterial = applying;
    }

    // ---- fitting the display -------------------------------------------------------------

    /// <summary>How the dock fits its display now — see <see cref="FitToDisplay"/>. Null before it first has.</summary>
    public DockFitResult? Fit { get; private set; }

    /// <summary>Raised when <see cref="Fit"/> has changed: the icons shrunk or grown, or items gone behind the overflow item or come out.</summary>
    public event EventHandler? FitChanged;

    /// <summary>The shelf <see cref="_items"/> was last made from, so a fit that changes nothing leaves the row alone.</summary>
    private IReadOnlyList<DockItem>? _fittedPins;

    /// <summary>The overflow item on the dock now, or null while everything fits.</summary>
    private DockItem? _overflow;

    /// <summary>The item the settings dialog's Items page has selected, by id — see <see cref="PreviewItem"/>.</summary>
    private string? _previewId;

    /// <summary>
    /// Keeps the resting bar on its display: the icons at the size the settings give, or smaller,
    /// as far as <see cref="DockSettings.IconFloor"/>, to fit; and past that the last items
    /// behind an overflow item at the end of the row (<see cref="DockFit"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked for on 2026-10-03: nothing kept a dock with many items, or large ones, from running
    /// off its display and onto the one next to it. The size the user sets is the most the icons
    /// are, and the dock goes back to it as items go.
    /// </para>
    /// <para>
    /// Measured against the display the dock is being sent to, in that display's own scale —
    /// unlike <see cref="SizeToDock"/>, which sizes the window in the scale it has now. The fit
    /// is about how the bar will rest once it is there, and a dock on its way there is fitted
    /// again when its scale changes (<see cref="OnDpiChanged"/> re-applies).
    /// </para>
    /// <para>
    /// Changes nothing that has not changed — the appearance path runs on every slider tick —
    /// and is given the settings in force, never the stored ones.
    /// </para>
    /// </remarks>
    private void FitToDisplay(DockSettings settings)
    {
        var fit = DockFit.Compute(
            _shelf.Count, settings.IconSize, settings.IconFloor, settings.GapFraction,
            settings.Metrics.PaddingX, RowRoomOn(settings), WaveFractionOf(settings));

        _dock.UpdateMetrics(settings.MetricsAt(fit.IconSize));

        var changed = fit != Fit;
        Fit = fit;

        // Its name says how many it holds, in the language in force, which can change alone.
        var visible = Math.Min(fit.Visible, _shelf.Count);
        var hidden = _shelf.Skip(visible).Count(item => !ReferenceEquals(item, _unpinnedDivider));
        var label = hidden > 0 ? Localizer.Format("Overflow.Items", hidden) : null;

        if (!changed && ReferenceEquals(_fittedPins, _shelf) && _overflow?.Label == label)
        {
            return;
        }

        _fittedPins = _shelf;
        var shown = new List<DockItem>(visible + 1);
        for (var i = 0; i < visible; i++)
        {
            shown.Add(_shelf[i]);
        }

        // Never a divider with nothing after it.
        if (shown.Count > 0 && ReferenceEquals(shown[^1], _unpinnedDivider))
        {
            shown.RemoveAt(shown.Count - 1);
        }

        _overflow = null;
        if (label is not null)
        {
            _overflowFrom = shown.Count;
            _overflow = new DockItem
            {
                Id = OverflowId,
                Label = label,
                IsOverflow = true,
                Icon = OverflowArt.Picture
            };
            shown.Add(_overflow);
        }

        _items = shown;
        UpdateOverflowState();
        _dock.SetItems(_items);
        _dock.PreviewItem(ShownId(_previewId));

        // The keys go on along the items as they are now.
        if (_keyboard)
        {
            ListKeys();
        }

        if (changed)
        {
            FitChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The overflow item's id, which no pin's can be.</summary>
    private const string OverflowId = "\u001foverflow";

    /// <summary>
    /// How wide the resting bar may be on the display the settings put the dock on, in that
    /// display's DIPs: its work area, less the bottom margin at each side.
    /// </summary>
    private static double RowRoomOn(DockSettings settings)
    {
        var screen = Screens.Resolve(settings.ScreenDeviceName, settings.ScreenDevicePath);
        if (screen.WorkArea.IsEmpty || screen.WorkArea.Width <= 0)
        {
            return double.PositiveInfinity;
        }

        var scale = MonitorDpi.ScaleAt(
            (int)(screen.Bounds.Left + (screen.Bounds.Width / 2)),
            (int)(screen.Bounds.Top + (screen.Bounds.Height / 2)));

        return (screen.WorkArea.Width / scale) - (2 * Math.Max(0, settings.BottomMargin));
    }

    /// <summary>
    /// How many more items the dock takes, holding <paramref name="count"/>: as many as fit, and
    /// <see cref="DockFit.OverflowLimit"/> behind the overflow item. What every way of adding one
    /// asks first — the settings dialog's Items page as well, through <c>App</c>.
    /// </summary>
    public int RoomFor(int count) =>
        DockFit.RoomFor(
            count, _applied.IconFloor, _applied.GapFraction, _applied.Metrics.PaddingX, RowRoomOn(_applied),
            WaveFractionOf(_applied));

    /// <summary>
    /// The room the fit keeps beside the bar for its wave (<see cref="DockFit.WaveRoom"/>), as a
    /// fraction of the icon size — so the icons at its ends stay whole on the display when the
    /// pointer is on them. Nothing while the dock does not magnify.
    /// </summary>
    /// <remarks>
    /// The wave is in proportion to the size — the magnification is a multiple of it and the
    /// influence a count of icons — so it is worked out once, at the dock's own size. The margin
    /// is not, and is worth less beside a bigger icon, so this errs towards more room for a dock
    /// shrunk below its size, never less.
    /// </remarks>
    private static double WaveFractionOf(DockSettings settings)
    {
        if (settings.ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            return 0;
        }

        var size = settings.IconSize;
        return DockFit.WaveRoom(new DockLayout(settings.MetricsAt(size)), settings.BottomMargin) / size;
    }

    /// <summary>Where in <see cref="_shelf"/> the items behind the overflow item start.</summary>
    private int _overflowFrom;

    /// <summary>Whether an item is behind the overflow item rather than on the dock.</summary>
    private bool IsHidden(string? id) =>
        id is not null && _overflow is not null && !_items.Any(item => item.Id == id)
        && _shelf.Any(pin => pin.Id == id);

    /// <summary>The id the dock shows an item under: its own, or the overflow item's while it is behind it.</summary>
    private string? ShownId(string? id) => IsHidden(id) ? OverflowId : id;

    /// <summary>The item the dock shows for an item: itself, or the overflow item while it is behind it.</summary>
    private DockItem Shown(DockItem item) => IsHidden(item.Id) && _overflow is { } overflow ? overflow : item;

    /// <summary>The items behind the overflow item, in their order: pins, and the running apps after them.</summary>
    private IEnumerable<DockItem> HiddenPins() =>
        _overflow is null ? [] : _shelf.Skip(_overflowFrom);

    /// <summary>
    /// The overflow item's dot: lit while anything behind it runs, hollow while anything is
    /// closing and nothing runs.
    /// </summary>
    /// <returns>True when it changed.</returns>
    private bool UpdateOverflowState()
    {
        if (_overflow is not { } overflow)
        {
            return false;
        }

        var hidden = HiddenPins().ToList();
        var running = hidden.Any(pin => pin.IsRunning);
        var elevated = running && hidden.Any(pin => pin.IsElevated);
        var closing = !running && hidden.Any(pin => pin.IsClosing);
        var foreground = running && hidden.Any(pin => pin.IsForeground);
        if (overflow.IsRunning == running && overflow.IsElevated == elevated && overflow.IsClosing == closing
            && overflow.IsForeground == foreground)
        {
            return false;
        }

        overflow.IsRunning = running;
        overflow.IsElevated = elevated;
        overflow.IsClosing = closing;
        overflow.IsForeground = foreground;
        return true;
    }

    /// <summary>
    /// Lists the items behind the overflow item in a menu above it, each opening as a click on
    /// its icon would.
    /// </summary>
    /// <remarks>
    /// Only opening: what an item's own menu offers — editing it, taking it off, running it as
    /// administrator — is the settings dialog's Items page's for these, which lists every item.
    /// </remarks>
    /// <param name="at">Where to open it, in physical pixels; null for above the overflow item.</param>
    /// <param name="closed">Told, once the menu has gone, whether an entry was chosen from it.</param>
    private bool ShowOverflowMenu(NativeMethods.NativePoint? at = null, Action<bool>? closed = null)
    {
        if (_overflow is not { } overflow || (at ?? TopOf(overflow)) is not { } point)
        {
            return false;
        }

        var menu = new ContextMenu();
        foreach (var pin in HiddenPins())
        {
            if (pin.IsSeparator)
            {
                // Two in a row, or one at either end, would only be a gap.
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
                {
                    menu.Items.Add(new Separator());
                }

                continue;
            }

            var item = pin;
            var entry = MenuHost.Item(item.Label, MenuIcons.Picture(item.Icon), () =>
            {
                _previews?.Dismiss();
                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                Open(item);
            });
            entry.Header = RunningDot.Header(item);
            System.Windows.Automation.AutomationProperties.SetName(entry, item.Label);
            entry.IsEnabled = item.IsLaunchable;
            menu.Items.Add(entry);
        }

        if (menu.Items.Count > 0 && menu.Items[^1] is Separator trailing)
        {
            menu.Items.Remove(trailing);
        }

        _previews?.Dismiss();
        HoldRevealed(true);
        var claim = _dock.FocusItem(overflow);

        var chosen = false;
        menu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => chosen = true));
        menu.Opened += (_, _) => Dispatcher.InvokeAsync(
            () => { menu.Items.OfType<MenuItem>().FirstOrDefault(entry => entry.IsEnabled)?.Focus(); },
            DispatcherPriority.Input);
        menu.Closed += (_, _) =>
        {
            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
            closed?.Invoke(chosen);
        };

        _menus.ShowMenu(menu, point.X, point.Y);
        return true;
    }

    /// <summary>
    /// Said when the dock will take no more: it is as full as its display allows, and the
    /// overflow item holds as many as it lists.
    /// </summary>
    private static string FullNotice => Localizer.Get("Drop.Full");

    /// <summary>
    /// Set while the dock is being moved in more than one step, so the sheet behind it is
    /// placed once at the end rather than after each.
    /// </summary>
    private bool _holdBackdrop;

    /// <summary>
    /// The settings a change to the dock's own contents should be written into.
    /// </summary>
    /// <remarks>
    /// The items come from what is on screen; everything else from what is on disk. The
    /// settings dialog shows an order without saving it, so the indices a drag on the dock
    /// produces refer to the order being shown — applying them to the stored one moves the
    /// wrong icon. The rest has to stay as stored, or an unaccepted preview would be
    /// persisted by an unrelated reorder and Cancel would have nothing to put back.
    /// </remarks>
    private DockSettings ContentsToSave()
    {
        var settings = _settings.Current.Clone();
        settings.PinnedApps = _applied.Clone().PinnedApps;
        return settings;
    }

    /// <summary>
    /// Brings the acrylic sheet up or takes it down, and has it blur or not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sheet draws the bar whenever it can, the blur on or off: turning the blur off or on
    /// is then the sheet showing its blur or not, under the same bar, and nothing changes hands.
    /// When the dock took the bar back for the blur off, the hand-over was seen as a blink,
    /// however it was timed — see <see cref="CompositionBackdrop.SetBlurred"/>. The dock draws
    /// the bar itself only under No GPU, which keeps the compositor out of it, and where the
    /// sheet cannot draw a bar at all, the fallback's blur being all it has.
    /// </para>
    /// <para>
    /// Once made the sheet is hidden rather than destroyed, because building it again costs a
    /// DWM round trip and No GPU is a setting people flip while watching the dock.
    /// </para>
    /// <para>
    /// Taken down, it is not hidden at once: it has been drawing the bar, and the dock takes
    /// the bar back through WPF's render thread, which was measured reaching the screen a frame
    /// or two after anything the sheet does. Hidden straight away, the bar would be gone for
    /// those frames. So the dock draws the bar again first, and the sheet goes once a few of the
    /// dock's frames have been rendered — which costs, at most, a frame or two of the bar drawn
    /// twice.
    /// </para>
    /// </remarks>
    /// <param name="shadow">
    /// Whether the dock draws the bar's shadow while it draws the bar: not under No GPU, where
    /// the shadow is most of what the wave costs. With the sheet up the shadow is the sheet's.
    /// </param>
    /// <param name="taskbar">
    /// The taskbar's material, for the sheet to draw as the bar while the bar matches the
    /// taskbar; null for the dock's own blur, under the bar's own colour.
    /// </param>
    /// <param name="blur">Whether the bar is blurred behind.</param>
    /// <param name="sheet">Whether the sheet may draw the bar without the blur: not under No GPU.</param>
    private void ApplyBackdrop(bool blur, bool sheet, bool shadow, TaskbarMaterial? taskbar)
    {
        _sheetWanted = (blur || sheet) && SheetTakes(blur);
        if (!_sheetWanted)
        {
            _dock.DrawsShadow = shadow;

            if (!_dock.DrawsBar)
            {
                _dock.DrawsBar = true;
                HideBackdropOnceDrawn();
            }
            else if (!_backdropLeaving)
            {
                _backdrop?.Hide();
            }

            return;
        }

        // Shown with the blur alone while the dock is still drawing the bar on it, until the
        // dock's frame without the bar is on the screen (BarRectChanged, above); and straight
        // under the dock, not at the top of the band first.
        if (_backdrop is null)
        {
            return;
        }

        if (!_backdrop.IsVisible)
        {
            _backdrop.ShowBar(!_dock.RenderedDrawsBar);
            _backdrop.ShowUnder(_chrome?.Hwnd ?? 0);
        }

        _backdrop.Material = taskbar;

        // The sheet draws the shadow the dock would have, at the strength the dock was given.
        _backdrop.SetShadowStrength(_dock.ShadowStrength);
        SyncBackdrop();
    }

    /// <summary>
    /// True while the sheet is to be up, drawing the bar or blurring under it — as of the last
    /// <see cref="ApplyBackdrop"/>.
    /// </summary>
    private bool _sheetWanted;

    /// <summary>
    /// Makes the sheet if there is none yet, and has it blur or not. True when it can be the bar
    /// that way: blurred, always; unblurred, only where it draws the bar and can keep the shadow
    /// from under it.
    /// </summary>
    private bool SheetTakes(bool blur)
    {
        if (_backdrop is null)
        {
            _backdrop = new BackdropWindow();
            _backdrop.SetTopmost(Topmost);
        }

        if (!_backdrop.DrawsBar)
        {
            return blur;
        }

        return _backdrop.SetBlurred(blur) || blur;
    }

    /// <summary>
    /// The taskbar's material as this dock last applied it, or null while the bar does not match
    /// the taskbar — what a change of Windows' colours is compared with.
    /// </summary>
    private TaskbarMaterial? _appliedMaterial;

    /// <summary>True while the sheet is waiting to be hidden — see <see cref="HideBackdropOnceDrawn"/>.</summary>
    private bool _backdropLeaving;

    /// <summary>How many of the dock's frames to wait before the sheet goes.</summary>
    /// <remarks>
    /// The dock's frames were measured reaching the screen up to two frames after the
    /// sheet's changes do; one more for good measure.
    /// </remarks>
    private const int BackdropLeavingFrames = 3;

    /// <summary>
    /// Hides the sheet once the dock has had time to put the bar it took back on the screen.
    /// </summary>
    private void HideBackdropOnceDrawn()
    {
        if (_backdropLeaving)
        {
            return;
        }

        _backdropLeaving = true;
        var frames = 0;

        // Frames of the display, not calls: see DisplayFrames.
        var display = new DisplayFrames();

        void OnRendering(object? sender, EventArgs e)
        {
            if (!_closed && (!display.IsNewFrame() || ++frames < BackdropLeavingFrames))
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            _backdropLeaving = false;

            // Unless the sheet was wanted back while it waited.
            if (!_sheetWanted)
            {
                _backdrop?.Hide();
            }
        }

        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>
    /// Puts the sheet under the bar — and, where the sheet draws the bar, hands the bar to it.
    /// </summary>
    /// <remarks>
    /// The measuring is the sheet's own (<see cref="BackdropWindow.Follow"/>). The bar is only
    /// handed over once the sheet has drawn it, and only while the blur is on: a sync that
    /// arrives while the sheet is on its way out must not take the bar back off the dock.
    /// </remarks>
    private void SyncBackdrop()
    {
        if (_holdBackdrop
            || !_sheetWanted
            || _backdrop is not { IsVisible: true } backdrop
            || _chrome is not { } chrome
            || !backdrop.Follow(_dock, chrome.Hwnd))
        {
            return;
        }

        _dock.DrawsBar = !backdrop.DrawsBar;

        // Re-asserted here rather than once at startup: showing a topmost window puts it at
        // the top of the topmost band, and that is where this one kept ending up — over the
        // icons it is supposed to be behind.
        RestackBackdrop();

        // Two shadows for one object is one too many.
        _dock.DrawsShadow = !backdrop.HasNativeShadow;
    }

    /// <summary>
    /// Moves the dock's window to a top, in DIPs, and the sheet behind it in the same step —
    /// one step of the slide (<see cref="AutoHideController.MoveTo"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two windows used to move by a call each: WPF moved the dock's, and the sheet followed
    /// from <c>LocationChanged</c>, half a millisecond later as measured. A frame composed
    /// between the two shows the bar, which the sheet draws, a step of the slide behind its
    /// icons. Here both go in one batch (<c>DeferWindowPos</c>), which Windows applies together,
    /// and the sync that would have moved the sheet is held back until the batch is done:
    /// the dock's window announces its move from inside it, before the sheet has been placed.
    /// </para>
    /// <para>
    /// Where there is no sheet drawing the bar — the blur off, or the fallback, whose sheet is
    /// no twin of this window — the dock moves alone, as it did.
    /// </para>
    /// </remarks>
    private void SlideTo(double top)
    {
        if (_chrome is not { } chrome
            || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target
            || !NativeMethods.GetWindowRect(chrome.Hwnd, out var at))
        {
            Top = top;
            return;
        }

        // In the scale WPF has for this window, which is the one its own Top goes by.
        var y = (int)Math.Round(top * target.TransformToDevice.M22);
        if (y == at.Top)
        {
            return;
        }

        const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE;

        if (_sheetWanted && !_backdropLeaving && _backdrop is { IsVisible: true, DrawsBar: true } backdrop)
        {
            var held = _holdBackdrop;
            _holdBackdrop = true;
            var moved = false;
            try
            {
                var batch = NativeMethods.BeginDeferWindowPos(2);
                batch = batch == 0 ? 0 : NativeMethods.DeferWindowPos(batch, chrome.Hwnd, 0, at.Left, y, 0, 0, flags);
                batch = backdrop.DeferMove(batch, at.Left, y);
                moved = batch != 0 && NativeMethods.EndDeferWindowPos(batch);
            }
            finally
            {
                _holdBackdrop = held;
            }

            if (moved)
            {
                SyncBackdrop();
                return;
            }
        }

        NativeMethods.SetWindowPos(chrome.Hwnd, 0, at.Left, y, 0, 0, flags);
    }

    /// <summary>
    /// Keeps the dock immediately above its own backdrop.
    /// </summary>
    /// <remarks>
    /// Both windows are topmost, and topmost only says "above the rest" — it says nothing
    /// about the order among themselves. Placing one directly above the other by handle is
    /// the only way to be sure the sheet does not surface over the icons it is behind.
    /// </remarks>
    private void RestackBackdrop()
    {
        if (_chrome is not { } chrome || _backdrop is not { IsVisible: true } backdrop
            || backdrop.Hwnd == 0)
        {
            return;
        }

        // Already directly under the dock, so leave it alone. This runs on every appearance
        // change, and re-ordering two overlapping windows sixty times a second is what made
        // dragging a slider flicker: each call re-composes both of them, and for a moment
        // the sheet is drawn without the bar that belongs on top of it.
        if (NativeMethods.GetWindow(backdrop.Hwnd, NativeMethods.GW_HWNDPREV) == chrome.Hwnd)
        {
            return;
        }

        // The sheet is moved below the dock, rather than the dock above the sheet: the
        // dock's own z-position is managed by auto-hide and by BringToTop, and nudging it
        // from here fights them.
        NativeMethods.SetWindowPos(
            backdrop.Hwnd, chrome.Hwnd, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Puts the dock, and the sheet behind it, in the right z-order band.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both have to move together: they are stacked against each other by handle afterwards,
    /// and that only orders windows within a band. Leaving the sheet topmost while the dock
    /// dropped out would put the blur over every other window with no dock on it.
    /// </para>
    /// <para>
    /// The setting floats the dock only while it is not standing aside for a window filling its
    /// display (<see cref="StandAside"/>). That is decided here, where the band is set, and not
    /// by moving the windows behind this method's back: it runs on every re-apply of the
    /// settings — a display change, a preview — and the sheet re-asserts whatever band it is
    /// given each time, so a stand-aside it did not know about would lift the blur back over
    /// the game at the next one.
    /// </para>
    /// </remarks>
    private void ApplyAlwaysOnTop(bool onTop)
    {
        var floats = onTop && _asideFor == 0;

        Topmost = floats;

        if (_chrome is { } chrome)
        {
            chrome.Topmost = floats;
        }

        // Floating by setting supersedes a lift's hold, which would otherwise let it go later
        // and take a floating dock out of the band. Not floating, a held dock keeps its sheet
        // up with it: this runs on every settings change, and dropping the sheet under the
        // windows the dock is held over would leave the bar there without its blur.
        if (floats)
        {
            _heldAbove = false;
            _overTaskbar = false;
        }

        _backdrop?.SetTopmost(floats || _heldAbove);
        RestackBackdrop();
    }

    /// <summary>
    /// Everything about the pins that would require rebuilding the dock's items — and the icon
    /// set, which changes every picture on the dock without changing a pin.
    /// </summary>
    private static string SignatureOf(DockSettings settings) =>
        settings.IconSet + '' + (settings.GroupFitsContents ? "fit" : null)
        + '' + string.Join(
            '',
            settings.PinnedApps.Select(PinSignature));

    /// <summary>One pin's part of <see cref="SignatureOf"/>: a group's, with what it holds.</summary>
    private static string PinSignature(PinnedAppSetting pin) =>
        string.Join(
            '',
            pin.Id,
            pin.Label,
            pin.TargetPath,
            pin.Aumid,
            pin.IconPath,
            pin.UseIconNotThumbnail ? "icon" : null,
            pin.HideDriveSpace ? "nodrivebar" : null,
            pin.HideDriveLetter ? "nodriveletter" : null,
            pin.FileType,
            pin.FolderColor,
            pin.FolderSymbol,
            pin.FolderText,
            pin.FolderSymbolTone,
            pin.RunAsAdministrator ? "admin" : null,
            OpenWithApp.KeyOf(pin.OpenWith),
            pin.IsSeparator ? "sep" : null,
            pin.Items is { } items ? '' + string.Join('', items.Select(PinSignature)) : null);

    /// <summary>What a button coming up asks for, by the keys its message says were held.</summary>
    private static DockClick ClickOf(bool middle, nint wParam) =>
        DockClicks.Of(
            middle,
            control: (wParam & NativeMethods.MK_CONTROL) != 0,
            shift: (wParam & NativeMethods.MK_SHIFT) != 0);

    /// <summary>
    /// Turns raw mouse messages into dock presses.
    /// </summary>
    /// <remarks>
    /// Only messages the dock actually acts on are marked handled, so a click that lands on
    /// the dock's window but not on an icon is left alone rather than silently eaten.
    /// </remarks>
    private nint OnWindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {

        // A dock that has not settled on screen — hidden, or sliding either way — starts
        // nothing. Hidden it is click-through as well, but that is a window style, and a hidden
        // dock should not depend on one flag to be out of the way; sliding back it is not, and a
        // click there would land on an icon still on its way to where it is drawn. A button
        // coming up is still let through, to finish a gesture begun while the dock was settled.
        if (!IsSettled && msg is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_RBUTTONUP)
        {
            return 0;
        }

        // The pointer taking over from the keys: the keyboard goes back to where it was, and
        // the press is the pointer's like any other.
        if (_keyboard && msg is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_MBUTTONDOWN
                or NativeMethods.WM_RBUTTONUP)
        {
            EndKeyboard(giveBack: true);
        }

        // A new press on the dock: whatever click was to be skipped has been and gone.
        if (msg == NativeMethods.WM_LBUTTONDOWN)
        {
            _groupClickToSkip = null;
        }

        // A click on the dock while a group is open, or on its way up or down. On the group's own
        // place it turns the group round, from wherever it is: going up or open, it goes back
        // down; going down, it comes back up. Between the icons it closes it, and that is all;
        // on another icon it closes it and goes on to that icon, as a click on the dock would —
        // nothing has to be clicked twice.
        if (_flyout is { IsOpen: true, Morphs: true } open && _groupDrag is null
            && msg is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_RBUTTONUP or NativeMethods.WM_MBUTTONDOWN)
        {
            var under = _dock.ItemUnderCursor();
            if (OnGroupsPlace(open.Group) || under?.Id == open.Group.Id)
            {
                ToggleGroup(open);
                handled = true;
                return 0;
            }

            open.Close();
            if (under is null)
            {
                handled = true;
                return 0;
            }

            // The group held the dock, which read nothing of the pointer while it did: let go now,
            // so the press is on the icon actually under it.
            _dock.ReleaseFocus(_flyoutClaim);
        }

        // An item being dragged out of a group has the mouse, captured here: its moves and its
        // letting go are the drag's, wherever the pointer is, as an icon pulled off the dock's
        // are. The capture taken away mid-way does not call the drag off — it is watched for the
        // button from then on (WatchGroupDrag).
        if (_groupDrag is { } dragging)
        {
            switch (msg)
            {
                case NativeMethods.WM_MOUSEMOVE:
                    UpdateGroupDrag();
                    handled = true;
                    return 0;

                case NativeMethods.WM_LBUTTONUP:
                    EndGroupDrag(cancel: false);
                    handled = true;
                    return 0;

                case NativeMethods.WM_CAPTURECHANGED:
                    dragging.Captured = false;
                    return 0;
            }
        }

        switch (msg)
        {
            case NativeMethods.WM_HOTKEY:
                if (_hotkeys?.ActionFor(wParam) is { } action)
                {
                    OnHotkey(action);
                    handled = true;
                }

                break;

            case NativeMethods.WM_LBUTTONDOWN:
                _dock.BeginPress();

                // Whether the Widgets board was open as the weather was pressed: it may close of
                // itself on the press, before the click that would have closed it is seen.
                _widgetsOpenAtPress = _dock.HoveredItem is { } pressed
                    && DockCommands.IsWeather(pressed.ShellTarget)
                    && WidgetsBoard.IsOpen();

                // Held for the length of the gesture. Without it the button-up lands on
                // whatever window the cursor has wandered onto, and a reorder drag that
                // strayed off the bar would never be seen to finish — leaving the icon
                // stuck to the pointer.
                if (_dock.HoveredItem is not null)
                {
                    NativeMethods.SetCapture(hwnd);
                }

                break;

            case NativeMethods.WM_LBUTTONUP:
                // Resolved before the capture is dropped, not after: ReleaseCapture posts
                // WM_CAPTURECHANGED synchronously, and the handler below would cancel the
                // very gesture that is about to be applied.
                handled = _dock.EndPress(ClickOf(middle: false, wParam));
                NativeMethods.ReleaseCapture();
                break;

            case NativeMethods.WM_MOUSEMOVE:
                // Sent here, captured, wherever the pointer is: an icon pulled off the dock is
                // moved by the pointer's own moves.
                if (_lifted is { } lifted && NativeMethods.GetCursorPos(out var cursor))
                {
                    lifted.Follow(cursor.X, cursor.Y);
                }

                break;

            case NativeMethods.WM_MBUTTONDOWN:
                _dock.BeginMiddlePress();

                // Held, as the left button's press is, so a button let go of off the dock is
                // seen and does not leave the press standing for the next one to finish.
                if (_dock.HoveredItem is not null)
                {
                    NativeMethods.SetCapture(hwnd);
                }

                break;

            case NativeMethods.WM_MBUTTONUP:
                handled = _dock.EndMiddlePress(ClickOf(middle: true, wParam));
                NativeMethods.ReleaseCapture();
                break;

            case NativeMethods.WM_CAPTURECHANGED:
                // Capture taken away mid-gesture — a system dialog, Alt-Tab, anything.
                // The drag cannot be completed, so it is abandoned rather than left live.
                _dock.CancelPress();
                break;

            case NativeMethods.WM_RBUTTONUP:
                handled = ShowItemMenu();
                break;

            case NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED:
            case NativeMethods.WM_SETTINGCHANGE:
                // The accent, or light and dark, has just moved under us. A dock that was
                // told to match the taskbar has to follow it there.
                TaskbarColour.Invalidate();
                if (_applied.UseTaskbarColor)
                {
                    ApplyAppearance(_applied);
                }

                break;

            case WM_RECYCLEBINICON:
                if (_binWatch?.IconChanged(wParam, lParam) == true)
                {
                    RefreshRecycleBinIcon();
                }

                handled = true;
                break;

            case WM_ASSOCIATIONSCHANGED:
                AssociationWatch.Take(wParam, lParam);
                _associationsSettle.Stop();
                _associationsSettle.Start();
                handled = true;
                break;
        }

        return 0;
    }

    /// <summary>
    /// Draws every item again once file associations have changed — a default app chosen in
    /// Settings gives its files that app's icon — forgetting what was read for the old ones.
    /// </summary>
    /// <remarks>
    /// The items are rebuilt from the settings in force (<see cref="_applied"/>), never the stored
    /// ones, so a settings dialog previewing something keeps its preview.
    /// </remarks>
    private void RedrawAfterAssociationsChanged()
    {
        _associationsSettle.Stop();
        PinnedAppsService.ForgetAssociations();
        _itemsSignature = null;
        ApplySettings(_applied);
        AssociationsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Draws again the thumbnails of the pinned files that changed on disk, once their saves have
    /// settled — in place, as a thumbnail is when first made.
    /// </summary>
    /// <remarks>
    /// The thumbnail is asked for again, and is made anew, as the file's write time no longer
    /// matches the one it was kept with. One there at once is shown at once; one that has to be
    /// made comes when it is (<see cref="RefreshThumbnail"/>, by
    /// <see cref="PinnedAppsService.ThumbnailDrawn"/>), and the old one stays up meanwhile rather
    /// than the icon in its place. An item shown by its icon or an image of its own has nothing
    /// to draw again.
    /// </remarks>
    private void RedrawChangedFiles()
    {
        _filesSettle.Stop();
        foreach (var path in _filesChanged.ToList())
        {
            _filesChanged.Remove(path);

            // A file on a share is asked about behind the dock's back, and the dock is told when
            // the answer is in (NoteSlowPathsRead); its thumbnail as it was, meanwhile.
            if (SlowPaths.IsSlow(path))
            {
                SlowPaths.Shared.ReadAgain(path);
                continue;
            }

            var shown = _pins.SelectMany(EveryItem).Concat(_dropGhosts).FirstOrDefault(pin =>
                string.Equals(pin.TargetPath, path, StringComparison.OrdinalIgnoreCase)
                && !pin.UseIconNotThumbnail
                && pin.IconPath is not { Length: > 0 });

            if (shown is not null && PinnedAppsService.ThumbnailFor(shown) is not null)
            {
                RefreshThumbnail(path);
            }
        }
    }

    /// <summary>Raised once the dock has drawn its items again after file associations changed.</summary>
    public event EventHandler? AssociationsChanged;

    /// <summary>
    /// Told that something has been read about a pin on a share — whether its file is there,
    /// where its shortcut points, its icon — that the dock was not given when it read its items
    /// (<see cref="SlowPaths.Read"/>): the items are read again, once the answers have settled.
    /// </summary>
    public void NoteSlowPathsRead()
    {
        if (!_closed && !_slowPathsSettle.IsEnabled)
        {
            _slowPathsSettle.Start();
        }
    }

    /// <summary>
    /// Reads the items again with what has now been read about the ones on a share: each is made
    /// from the answers kept, so nothing is asked of the share on the dock's thread this time
    /// either.
    /// </summary>
    /// <remarks>From the settings in force, as <see cref="RedrawAfterAssociationsChanged"/> is.</remarks>
    private void RedrawAfterSlowPathsRead()
    {
        _slowPathsSettle.Stop();
        if (_closed)
        {
            return;
        }

        _itemsSignature = null;
        ApplySettings(_applied);
    }

    /// <summary>
    /// Redraws the Recycle Bin with the icon the shell has for it now.
    /// </summary>
    /// <remarks>
    /// Swapped in place rather than by rebuilding the items, which is what re-reading it used
    /// to go through. Nothing about the dock has changed but one picture, and this runs
    /// whenever anything on the machine changes the bin — so it must not re-lay the row out,
    /// or drop a press that happens to be in progress, over something the user did elsewhere.
    /// </remarks>
    private void RefreshRecycleBinIcon()
    {
        foreach (var item in _pins.Where(pin => DockPresets.IsRecycleBin(pin.TargetPath)))
        {
            item.Icon = PinnedAppsService.LoadIcon(item, _iconSet);
            _dock.RefreshIcon(item);
        }

        // Whether or not the bin is on the dock: one being added in the settings dialog, not
        // yet saved, has a row there all the same.
        RecycleBinIconChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Shows the mode Windows is now in on the light and dark switch: the sun turning into the
    /// moon, or back, on the dock's own item — and at once on a group's picture, which draws it
    /// small.
    /// </summary>
    private void OnThemeSwitched(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        _dock.MorphTheme();

        // Its name is the mode's too, and a label showing now is drawn from it.
        _dock.InvalidateVisual();

        foreach (var group in _pins.Where(pin => pin.IsGroup))
        {
            var held = group.Children.Where(child => DockCommands.IsThemeSwitch(child.ShellTarget)).ToList();
            if (held.Count == 0)
            {
                continue;
            }

            foreach (var child in held)
            {
                child.Icon = PinnedAppsService.LoadIcon(child, _iconSet);
            }

            group.Icon = PinnedAppsService.LoadIcon(group, _iconSet);
            _dock.RefreshIcon(group);
        }
    }

    /// <summary>
    /// Shows the weather now on the weather item: the old picture fading into the new on the
    /// dock's own item, and at once on a group's picture, which draws it small.
    /// </summary>
    private void OnWeatherChanged(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        _dock.FadeWeather();

        // Its name is the weather's too, and a label showing now is drawn from it.
        _dock.InvalidateVisual();

        foreach (var group in _pins.Where(pin => pin.IsGroup))
        {
            var held = group.Children.Where(child => DockCommands.IsWeather(child.ShellTarget)).ToList();
            if (held.Count == 0)
            {
                continue;
            }

            foreach (var child in held)
            {
                child.Icon = PinnedAppsService.LoadIcon(child, _iconSet);
            }

            group.Icon = PinnedAppsService.LoadIcon(group, _iconSet);
            _dock.RefreshIcon(group);
        }
    }

    /// <summary>
    /// Swaps in a file's thumbnail, now the dock has drawn it, on the items that show the file,
    /// the groups that hold one and the previews of a drag holding it — in place, as the Recycle
    /// Bin is, so nothing is re-laid out.
    /// </summary>
    public void RefreshThumbnail(string path)
    {
        bool Shows(DockItem item) => string.Equals(item.TargetPath, path, StringComparison.OrdinalIgnoreCase);

        var groupChanged = false;
        foreach (var pin in _pins)
        {
            if (pin.IsGroup)
            {
                var held = pin.Children.Where(Shows).ToList();
                if (held.Count == 0)
                {
                    continue;
                }

                foreach (var child in held)
                {
                    child.Icon = PinnedAppsService.LoadIcon(child, _iconSet);
                }

                // Its picture is drawn from what it holds.
                pin.Icon = PinnedAppsService.LoadIcon(pin, _iconSet);
                _dock.RefreshIcon(pin);
                groupChanged = true;
            }
            else if (Shows(pin))
            {
                pin.Icon = PinnedAppsService.LoadIcon(pin, _iconSet);
                _dock.RefreshIcon(pin);
            }
        }

        if (groupChanged)
        {
            RefreshOpenGroup();
        }

        // And a file being dragged in: its faded preview shows the thumbnail before it lands,
        // which a file the dock draws itself has only once drawn.
        foreach (var ghost in _dropGhosts.Where(Shows))
        {
            ghost.Icon = PinnedAppsService.LoadIcon(ghost, _iconSet);
            _dock.RefreshIcon(ghost);
        }
    }

    /// <summary>
    /// Accepts files, places such as This PC, and apps out of the Start menu, dragged onto the
    /// dock, pinning them where they were dropped.
    /// </summary>
    /// <remarks>
    /// Worth noting that this works at all: the dock is <c>WS_EX_NOACTIVATE</c>, which
    /// stops WPF routing mouse input here entirely (hence clicks coming from the window
    /// procedure). Drag and drop is unaffected, because it is not mouse routing — WPF
    /// registers an OLE drop target against the HWND, and OLE drives it from the drag
    /// loop in the *source* process.
    /// </remarks>
    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);

        // Whatever DragLeave may have just claimed, the drag is plainly still here.
        _dropLeaving = false;

        // Something is being carried onto the dock: the previews would only be in its way, and
        // the wave is held flat under it, over a group as well as at the preview.
        _previews?.Dismiss();
        _dock.DragHovering = true;

        var point = PointToScreen(e.GetPosition(this));
        var (pinnable, group) = AimDrop(e, point);
        e.Effects = pinnable ? DroppedItems.Effect(e.AllowedEffects) : DragDropEffects.None;
        e.Handled = true;

        // Over a group's middle the group opens to take it, and the preview beside it waits;
        // anywhere else the preview shows where it would land.
        _dock.ShowDropInto(group);
        if (group is null)
        {
            if (pinnable)
            {
                _dock.ShowGhosts(_dropGhosts, point);
            }
            else
            {
                _dock.ClearGhosts();
            }
        }

        // A refused drop shows no preview, so without this the dock's answer to a deliberate
        // gesture is nothing at all.
        _dock.ShowDropNotice(pinnable ? null : _dropRefusal ?? FullNotice);
    }

    /// <summary>
    /// Whether the drag would be taken at <paramref name="point"/>, and the group it would go
    /// into there, if any: one whose middle it is over. Into a group it needs no room on the
    /// dock; beside one, all of it must fit, as for any drop.
    /// </summary>
    private (bool Pinnable, DockItem? Group) AimDrop(DragEventArgs e, Point point)
    {
        if (!PrepareDrop(e))
        {
            return (false, null);
        }

        if (_dock.DropGroupAt(point) is { } group)
        {
            return (true, group);
        }

        return (_dropPins.Count <= RoomFor(_pins.Count), null);
    }

    /// <summary>
    /// Takes the preview back down when the drag leaves, so a drag that wanders off does
    /// not leave a phantom icon on the dock.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deferred, because <c>DragLeave</c> is a bubbling event: it is raised on whatever the
    /// drag was over and arrives here indistinguishable from the pointer leaving the dock
    /// entirely. A real leave is one that no <c>DragOver</c> follows, and both are raised
    /// from the same OLE callback, so a background-priority check runs after whichever of
    /// them was going to arrive already has.
    /// </para>
    /// <para>
    /// That deferral is a guard, not the cure. What actually made previews flicker was the
    /// icons being hit-testable: the row rebuild that splices a preview in removes the
    /// element under the cursor, which raises <c>DragLeave</c> from inside this very
    /// handler's own work — too late for any <c>DragOver</c> to contradict, because the next
    /// one is a mouse-move away. <see cref="Controls.DockItemVisual"/> is out of the
    /// hit-test now, so the only thing a drag can be over is the bar itself, which no
    /// rebuild removes.
    /// </para>
    /// </remarks>
    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);

        _dropLeaving = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (_dropLeaving)
                {
                    ForgetDrop();
                }
            }));
    }

    /// <summary>Set by a <c>DragLeave</c> that a <c>DragOver</c> has not yet contradicted.</summary>
    private bool _dropLeaving;

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        e.Handled = true;

        // The effect is the source's to act on, so it says what was done — a copy or a link,
        // and never the move the source may also have offered.
        var point = PointToScreen(e.GetPosition(this));
        var (pinnable, group) = AimDrop(e, point);
        e.Effects = pinnable ? DroppedItems.Effect(e.AllowedEffects) : DragDropEffects.None;

        // Where the preview was sitting, which is where the user was told it would land —
        // read before it is cleared, since clearing forgets the slot.
        var index = _dock.IsShowingGhosts
            ? _dock.GhostDropIndex
            : _dock.DropIndexAt(point);

        var pins = _dropPins;
        _dropLeaving = false;
        ForgetDrop();

        if (!pinnable)
        {
            return;
        }

        var settings = ContentsToSave();

        // Stamped as they land, for the settings dialog's New mark (PinnedAppSetting.AddedAt).
        var now = DateTimeOffset.UtcNow;
        foreach (var pin in pins)
        {
            pin.AddedAt = now;
        }

        if (group is not null)
        {
            // Into the group, after what it holds already.
            if (settings.FindPin(group.Id) is not { IsGroup: true } into)
            {
                return;
            }

            (into.Items ??= []).AddRange(pins);
        }
        else
        {
            index = Math.Clamp(index, 0, settings.PinnedApps.Count);
            settings.PinnedApps.InsertRange(index, pins);
        }

        // Saving is what applies it: the store raises Changed, and ApplySettings
        // rebuilds the dock from the new list. The preview is cleared first, in the same
        // message, so the two never render as separate frames.
        _settings.Save(settings);
    }

    // ---- drop preview ---------------------------------------------------------

    /// <summary>What the hovering drag holds, so it is resolved once rather than per message.</summary>
    private string? _dropSignature;

    /// <summary>The pins the current drag would add, and the faded items previewing them.</summary>
    private List<PinnedAppSetting> _dropPins = [];
    private List<DockItem> _dropGhosts = [];

    /// <summary>Why the current drag would be refused, when it would be. Null when it would not.</summary>
    private string? _dropRefusal;

    /// <summary>Said of a drag holding nothing the dock can pin — which is to say, no file.</summary>
    private static string NotPinnableNotice => Localizer.Get("Drop.NotPinnable");

    /// <summary>Said of any drag at all while the contents are locked.</summary>
    private static string LockedNotice => Localizer.Get("Drop.Locked");

    /// <summary>Said when everything the drag holds is already pinned.</summary>
    private static string AlreadyPinnedNotice => Localizer.Get("Drop.AlreadyPinned");

    /// <summary>
    /// Resolves what the hovering drag would pin, reusing the last answer while the drag
    /// still holds the same thing.
    /// </summary>
    /// <remarks>
    /// <c>DragOver</c> arrives on every mouse move, and answering it properly means hitting
    /// the filesystem and the shell's icon factory. The pins are kept rather than rebuilt at
    /// drop time so what lands is exactly what was previewed, identity included.
    /// </remarks>
    /// <returns>True when the drop holds something worth pinning.</returns>
    private bool PrepareDrop(DragEventArgs e)
    {
        // Ahead of the signature cache, so a lock ticked while a drag is already hovering
        // bites on the next mouse move rather than on the next drag. Refused with a notice
        // rather than ignored: a drop that silently does nothing reads as a dock that has
        // stopped working, which is the whole reason the refusals say why.
        if (_applied.LockItemContents)
        {
            _dropSignature = null;
            _dropPins = [];
            _dropGhosts = [];
            _dropRefusal = LockedNotice;
            return false;
        }

        var signature = DropSignature(e);
        if (signature is null)
        {
            _dropSignature = null;
            _dropPins = [];
            _dropGhosts = [];
            _dropRefusal = NotPinnableNotice;
            return false;
        }

        if (signature == _dropSignature)
        {
            return _dropPins.Count > 0;
        }

        _dropSignature = signature;
        (_dropPins, _dropRefusal) = PlanDrop(e);
        _dropGhosts = [.. _dropPins.Select(PinnedAppsService.ToDockItem)];
        _pinnedApps.ResolveIcons(_dropGhosts, _iconSet);

        return _dropPins.Count > 0;
    }

    /// <summary>Clears the preview and everything resolved for it.</summary>
    private void ForgetDrop()
    {
        _dropSignature = null;
        _dropPins = [];
        _dropGhosts = [];
        _dropRefusal = null;
        _dock.DragHovering = false;
        _dock.ShowDropInto(null);
        _dock.ClearGhosts();
        _dock.ShowDropNotice(null);
    }

    /// <summary>Identifies a drag by its contents, for deciding whether to resolve it again.</summary>
    private static string? DropSignature(DragEventArgs e) => DroppedItems.Signature(e.Data);

    /// <summary>
    /// What the drop would add, and — if it would add nothing — what to say about it.
    /// </summary>
    /// <remarks>
    /// Anything the dock already has is dropped from the plan rather than pinned twice, and
    /// that includes the same path arriving twice in one drop. A drag holding a mixture of
    /// new and already-pinned things pins the new ones and says nothing about the rest: the
    /// preview shows exactly what will land, which is the answer to the question.
    /// </remarks>
    private (List<PinnedAppSetting> Pins, string? Refusal) PlanDrop(DragEventArgs e)
    {
        if (DroppedItems.Targets(e.Data) is not { } targets)
        {
            return ([], NotPinnableNotice);
        }

        // What the dock is showing, not what is stored. With the settings dialog open the
        // two differ, and it is the shown one the drop is being aimed at.
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _pins.SelectMany(EveryItem))
        {
            if (DroppedItems.Key(item.TargetPath, item.Aumid) is { } existing)
            {
                pinned.Add(existing);
            }
        }

        var pins = new List<PinnedAppSetting>();
        var duplicates = 0;

        foreach (var target in targets)
        {
            if (DroppedItems.Pin(target) is not { } pin)
            {
                continue;
            }

            if (DroppedItems.Key(pin.TargetPath, pin.Aumid) is { } key && !pinned.Add(key))
            {
                duplicates++;
                continue;
            }

            pins.Add(pin);
        }

        // Whether it all fits on the dock is asked where it is aimed (AimDrop): into a group it
        // needs no room on the dock. All or nothing beside one — a drop that pinned some of what
        // it holds would leave the rest to be found missing later.
        if (pins.Count > 0)
        {
            return (pins, null);
        }

        return ([], duplicates > 0 ? AlreadyPinnedNotice : NotPinnableNotice);
    }

    /// <summary>
    /// A file's menu's <em>Open with</em>: the apps it is set to open with, in their order, then
    /// the one Windows opens it with if that is not among them, and Windows' own dialog for any
    /// other app.
    /// </summary>
    private MenuItem OpenWithEntry(DockItem item, string document)
    {
        var entry = new MenuEntry
        {
            Header = Localizer.Get("Menu.OpenWith"),
            Icon = MenuIcons.Glyph(MenuGlyph.Open)
        };

        var extension = System.IO.Path.GetExtension(document);
        // As they stand: Windows' own read from Windows now, and once.
        var apps = OpenWithApps.Effective(item.OpenWith, extension).ToList();
        if (!apps.Any(app => app.Default)
            && OpenWithApps.Resolve(OpenWithApp.WindowsDefault(), extension) is { } windows
            && !apps.Any(app => OpenWithApps.Matches(app, windows.Name, windows.Program)))
        {
            apps.Add(windows);
        }

        foreach (var app in apps)
        {
            // The name as a text block, so an app's own underscore is not taken for an access key.
            var choice = MenuHost.Item(
                new TextBlock { Text = app.Name },
                (object?)MenuIcons.Picture(OpenWithApps.IconOf(app, extension)) ?? MenuIcons.Glyph(MenuGlyph.Apps),
                () => OpenFileWith(item, document, app));
            System.Windows.Automation.AutomationProperties.SetName(choice, app.Name);
            entry.Items.Add(choice);
        }

        if (entry.Items.Count > 0)
        {
            entry.Items.Add(new Separator());
        }

        entry.Items.Add(MenuHost.Item(
            Localizer.Get("Menu.OpenWith.Other"),
            MenuGlyph.Apps,
            () => OpenWithApps.ShowWindowsDialog(document, 0)));

        return entry;
    }

    /// <summary>Opens a file with an app, from its menu, and flashes its item as a launch does.</summary>
    private void OpenFileWith(DockItem item, string document, OpenWithApp app)
    {
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        if (OpenWithApps.Open(document, app))
        {
            _dock.FlashItem(GroupHolding(item) is { } group ? Shown(group) : Shown(item));
        }
    }

    /// <summary>
    /// What stands in the menu where the dock's own commands would be, while they are
    /// locked away. One word, because it is a state and not a command.
    /// </summary>
    private static string LockedMenuNote => Localizer.Get("Menu.Locked");

    /// <summary>
    /// Offers the right-click menu for the icon under the cursor.
    /// </summary>
    /// <remarks>
    /// Read afresh, not taken from <see cref="DockBar.HoveredItem"/>: a right-click on another
    /// icon while one icon's menu is open closes that menu, and the hover is still naming the
    /// icon it was held on — see <see cref="DockBar.ItemUnderCursor"/>.
    /// </remarks>
    /// <returns>True when the menu was shown.</returns>
    private bool ShowItemMenu() => ShowMenuFor(_dock.ItemUnderCursor());

    /// <summary>
    /// Shows the right-click menu, for one item or for the dock itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A WPF menu, shown through <see cref="MenuHost"/> rather than by this window. It used
    /// to be a Win32 <c>TrackPopupMenu</c>, because this window is <c>WS_EX_NOACTIVATE</c>
    /// and a menu it owned could not be reliably clicked — but the menu does not have to be
    /// owned by the window it was opened from, and once it is owned by something that can
    /// take the foreground the objection goes away and it can be themed like everything
    /// else.
    /// </para>
    /// <para>
    /// An item's menu is about that item alone. Right-clicking the bar between icons gets the
    /// dock's own menu instead — <em>Add</em> and <em>Dock settings…</em> — which is the only
    /// way to add anything to a dock that has been emptied, unless the contents are locked, in
    /// which case it carries <em>Dock settings…</em> alone, and that is the way back.
    /// </para>
    /// </remarks>
    /// <param name="at">
    /// Where to open it, in physical pixels — above the item, for the keyboard, which opens it
    /// with its first entry lit as Windows' own menus do — or null for at the cursor.
    /// </param>
    /// <param name="closed">Told, once the menu has gone, whether an entry was chosen from it.</param>
    /// <param name="onGroup">
    /// The open group the item was right-clicked in, and its tile: the menu opens over it, and
    /// the group stays open under it (<see cref="GroupFlyout.ShowMenu"/>).
    /// </param>
    private bool ShowMenuFor(
        DockItem? item,
        NativeMethods.NativePoint? at = null,
        Action<bool>? closed = null,
        (GroupFlyout Flyout, UIElement Tile)? onGroup = null)
    {
        // The overflow item is no item to edit or take off: right-clicked, it is the dock's own
        // menu, as the bar between icons is.
        if (item is { IsOverflow: true } or { IsUnpinned: true, IsSeparator: true })
        {
            item = null;
        }

        NativeMethods.NativePoint cursor;
        if (at is { } point)
        {
            cursor = point;
        }
        else if (!NativeMethods.GetCursorPos(out cursor))
        {
            return false;
        }

        var menu = new ContextMenu();

        // The app's own entries come first of all — its jump list, the tasks and files the
        // taskbar shows above its own entries — and survive the contents lock with the rest of
        // what the item can do.
        if (item is not null
            && JumpListMenu.AddTo(menu, JumpListOf(item), item.Icon, entry => OpenJumpListEntry(item, entry)))
        {
            menu.Items.Add(new Separator());
        }

        // What the item can *do* comes next, above what can be done *to* it: opening another
        // window, starting a program as administrator, ending it, and emptying the Recycle Bin.
        //
        // These survive the contents lock, and have to: that lock is about what is on the
        // dock, and neither changes anything about that. A locked dock still launches what
        // you click, and these are the same kind of act — using an item rather than editing
        // the dock.
        //
        // Run as administrator is offered on an item set to run that way already, too, and
        // greyed while the program is open: asked for, so the entry starts a program only when
        // there is none, rather than a second copy beside the one a click would bring forward.
        // Greyed while it is closing too: a copy started then meets the one on its way out.
        // Greyed rather than absent, as the bin's entry is, since being open is a passing fact.
        //
        // New window is the other way about: there only while the item is open, since a click
        // on one that is not starts it anyway. It is what Shift+click and the middle button do.
        var acts = false;
        if (item is { IsLaunchable: true, IsRunning: true, IsGroup: false })
        {
            menu.Items.Add(MenuHost.Item(
                Localizer.Get("Menu.NewWindow"), MenuGlyph.NewWindow, () => Open(item, DockClick.NewWindow)));
            acts = true;
        }

        if (item is { IsLaunchable: true, CanRunAsAdministrator: true })
        {
            var header = Localizer.Get("Menu.RunAsAdministrator");
            menu.Items.Add(item.IsRunning || item.IsClosing
                ? MenuHost.Note(header, MenuGlyph.Administrator)
                : MenuHost.Item(header, MenuGlyph.Administrator, () => OpenAsAdministrator(item)));
            acts = true;
        }

        // Open with, for a file: the apps it is set to open with, the one Windows opens it with,
        // and Windows' own dialog for any other.
        if (item is { IsLaunchable: true, IsGroup: false, OpensDocument: { } document })
        {
            menu.Items.Add(OpenWithEntry(item, document));
            acts = true;
        }

        // End task, while the app is open, asked first. Greyed where every process it would end
        // runs as administrator, which Windows does not let the dock end.
        if (item is { IsRunning: true, IsGroup: false, ExplorerFolder: null, Document: null }
            && EndTask.TargetsOf(_runningApps.WindowsOf(item.RunningTarget)) is { Count: > 0 } targets)
        {
            var header = Localizer.Get("Menu.EndTask");
            menu.Items.Add(EndTask.CanEndAny(targets)
                ? MenuHost.Item(header, MenuGlyph.EndTask, () => ConfirmEndTask(item))
                : MenuHost.Note(header, MenuGlyph.EndTask));
            acts = true;
        }

        // Close, while the item has windows: each asked to close as its title bar's close button
        // asks, the taskbar's Close window. Greyed where every one belongs to a program running
        // as administrator, which does not take the request from the dock.
        if (item is { IsRunning: true, IsGroup: false }
            && _runningApps.WindowsOf(item.RunningTarget) is { Count: > 0 } windows)
        {
            var header = Localizer.Get(windows.Count == 1 ? "Menu.CloseWindow" : "Menu.CloseAllWindows");
            menu.Items.Add(windows.Any(WindowsApi.CanClose)
                ? MenuHost.Item(header, MenuGlyph.Close, () => CloseWindowsOf(item))
                : MenuHost.Note(header, MenuGlyph.Close));
            acts = true;
        }

        // The light and dark switch's ways to its schedule on the Automations page and to Windows'
        // own setting for the mode, and asking for the weather again: using the item, not editing the dock, so the lock leaves them too.
        if (item is not null && DockCommands.IsThemeSwitch(item.ShellTarget))
        {
            menu.Items.Add(MenuHost.Item(
                Localizer.Get("Menu.SwitchAutomatically"),
                MenuGlyph.Schedule,
                () => AutomationsRequested?.Invoke(this, EventArgs.Empty)));
            menu.Items.Add(MenuHost.Item(Localizer.Get("Menu.ColorSettings"), MenuGlyph.Settings, OpenColorSettings));
            acts = true;
        }
        else if (item is not null && DockCommands.IsWeather(item.ShellTarget))
        {
            menu.Items.Add(MenuHost.Item(Localizer.Get("Menu.RefreshWeather"), MenuGlyph.Refresh, WeatherService.AskNow));
            acts = true;
        }

        if (acts)
        {
            menu.Items.Add(new Separator());
        }

        if (item is not null && DockPresets.IsRecycleBin(item.TargetPath))
        {
            menu.Items.Add(EmptyRecycleBinEntry());
            menu.Items.Add(new Separator());
        }

        // Every remaining command changes the dock, so the lock takes all of them. They go
        // rather than grey, because a menu of disabled entries invites the click that will not
        // work; what replaces them is one greyed word saying why the menu is nearly empty,
        // which greying every entry would say over and over.
        if (_applied.LockItemContents)
        {
            menu.Items.Add(MenuHost.Note(LockedMenuNote, MenuGlyph.Locked));
            menu.Items.Add(new Separator());
        }
        else if (item is { IsUnpinned: true })
        {
            // A running app that is not pinned has nothing to edit or take off: it goes when it
            // quits. What it can be is kept.
            menu.Items.Add(RoomFor(_pins.Count) > 0
                ? MenuHost.Item(Localizer.Get("Menu.KeepInDock"), MenuGlyph.Taskbar, () => KeepInDock(item))
                : MenuHost.Note(Localizer.Get("Menu.Full"), MenuGlyph.Taskbar));
        }
        else if (item is not null)
        {
            // The group on the dock that holds it, for an item in one.
            var holder = GroupHolding(item);

            // A separator has no name, no icon and nothing to launch, so it has nothing the
            // edit dialog could act on; the light and dark switch's and the weather's names and
            // pictures are kept up by the dock.
            if (!item.IsSeparator && !DockCommands.IsLive(item.ShellTarget))
            {
                menu.Items.Add(MenuHost.Item(
                    Localizer.Get("Menu.EditItem"), MenuGlyph.Edit, () => ShowEditDialog(item)));
            }


            foreach (var entry in GroupEntries(item, holder))
            {
                menu.Items.Add(entry);
            }

            // Unpin rather than a bin: nothing is deleted, and the bin is the Empty Recycle
            // Bin entry's, which can be in this same menu. In a group, said as the question
            // that follows says it. An item on the dock itself has no such entry: it is
            // dragged off the dock, or removed in the settings dialog.
            if (item.IsSeparator || holder is not null)
            {
                menu.Items.Add(MenuHost.DangerItem(
                    Localizer.Get(item.IsSeparator ? "Menu.RemoveSeparator" : "Menu.RemoveFromGroup"),
                    MenuGlyph.Unpin,
                    () => ConfirmRemove(item)));
            }

            if (item.IsSeparator)
            {
                menu.Items.Add(new Separator());
                AddDockEntries(menu, InsertIndexAfter(item));
            }
        }
        else
        {
            AddDockEntries(menu, _applied.PinnedApps.Count);
        }

        // An item's menu is about that item alone. Adding to the dock and the dock's settings
        // are the dock's own menu's, on the bar between icons, which keeps Dock settings… —
        // and so the way out of the lock — one right-click away. A separator is a piece of
        // that bar, and its menu has them too, an addition landing just after it.
        if (item is null or { IsSeparator: true })
        {
            menu.Items.Add(MenuHost.Item(
                Localizer.Get("Menu.DockSettings"),
                MenuGlyph.Settings,
                () => SettingsRequested?.Invoke(this, EventArgs.Empty)));
        }
        else if (menu.Items.Count > 0 && menu.Items[^1] is Separator)
        {
            menu.Items.RemoveAt(menu.Items.Count - 1);
        }

        // An item with nothing to offer would open an empty box: it gets the dock's own menu, as
        // the overflow item does.
        if (item is not null && menu.Items.Count == 0)
        {
            return ShowMenuFor(null, at, closed, onGroup);
        }

        // Hold the icon the menu belongs to: magnified, label showing, so it is obvious
        // which one is about to be edited or removed — or, for an item in a group, the group.
        // Released when the menu goes, whether anything was chosen or not. An open group holds
        // its own icon already, and goes on holding it after the menu.
        _previews?.Dismiss();
        var holds = onGroup is null;
        var claim = 0;
        if (holds)
        {
            HoldRevealed(true);
            var held = item is null ? null : GroupHolding(item) is { } groupOf ? Shown(groupOf) : item;
            claim = held is null ? 0 : _dock.FocusItem(held);
        }

        // Clicks on any entry, in a submenu as well, come up to the menu.
        var chosen = false;
        menu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => chosen = true));

        if (at is not null)
        {
            menu.Opened += (_, _) => Dispatcher.InvokeAsync(
                () => { menu.Items.OfType<MenuItem>().FirstOrDefault(entry => entry.IsEnabled)?.Focus(); },
                DispatcherPriority.Input);
        }

        menu.Closed += (_, _) =>
        {
            // By claim, because this runs after the entry's action has already taken the
            // focus for itself — see DockBar._focusClaim. The reveal is a counter and needs
            // no such care: whoever took the next hold has their own.
            if (holds)
            {
                _dock.ReleaseFocus(claim);
                HoldRevealed(false);
            }

            closed?.Invoke(chosen);
        };

        if (onGroup is var (flyout, tile))
        {
            flyout.ShowMenu(menu, tile);
        }
        else
        {
            _menus.ShowMenu(menu, cursor.X, cursor.Y);
        }

        return true;
    }

    /// <summary>
    /// The dock's own <em>Add</em> menu, for the bar's and a separator's right-click menus: what
    /// can be put on the dock — or, on a dock that takes no more, a greyed word saying so.
    /// </summary>
    /// <param name="menu">The menu to add it to.</param>
    /// <param name="insertAt">Where in the pins an addition goes.</param>
    private void AddDockEntries(ContextMenu menu, int insertAt)
    {
        // A dock that takes no more says so where its Add menu would be, as the lock does.
        if (RoomFor(_pins.Count) <= 0)
        {
            menu.Items.Add(MenuHost.Note(Localizer.Get("Menu.Full"), MenuGlyph.Add));
            return;
        }

        var add = new MenuEntry
        {
            Header = Localizer.Get("Menu.Add"),
            Icon = MenuIcons.Glyph(MenuGlyph.Add)
        };

        // A preset the dock has already is greyed: each goes on it once.
        var onDock = DockPresets.OnDock(_applied.EveryPin());
        foreach (var group in DockPresets.Menu())
        {
            if (add.Items.Count > 0)
            {
                add.Items.Add(new Separator());
            }

            foreach (var preset in group)
            {
                var key = preset.Key;
                var there = onDock.Contains(key);
                var entry = MenuHost.Item(
                    preset.Label, MenuIcons.For(preset, there), () => AddPreset(key, insertAt));
                entry.IsEnabled = !there;
                add.Items.Add(entry);
            }

            // With the other entries that ask what to add: Browse and the searches.
            if (group.Any(preset => DockPresets.Asks(preset.Key)))
            {
                add.Items.Add(MenuHost.Item(
                    Localizer.Get("Settings.Items.AddFromTaskbar"), MenuGlyph.Taskbar,
                    () => AddFromTaskbar(insertAt)));
            }
        }

        menu.Items.Add(add);
    }

    /// <summary>
    /// Where an addition made from an item's menu belongs: immediately after that item, so it
    /// lands where the user was pointing rather than at the end of the dock.
    /// </summary>
    private int InsertIndexAfter(DockItem item)
    {
        var pins = _applied.PinnedApps;
        var index = pins.FindIndex(pin => pin.Id == item.Id);
        return index < 0 ? pins.Count : index + 1;
    }

    /// <summary>
    /// The entry that empties the Recycle Bin, greyed when there is nothing in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Greyed rather than absent, which is the opposite of what the contents lock does to
    /// the entries around it — and right for the opposite reason. The lock is a standing
    /// decision, so the commands it governs are gone until it is lifted; an empty bin is a
    /// passing fact, and an entry that vanished with it would leave the menu changing shape
    /// under the pointer for reasons that are nobody's decision.
    /// </para>
    /// <para>
    /// Not in the theme's critical colour, though it deletes permanently. That colour means
    /// one thing in this app — it is on <em>Remove from dock</em> and on the settings
    /// dialog's <em>Remove</em>, so that the two ways of unpinning an icon look alike — and
    /// spending it on a second meaning would cost the first. Explorer draws its own entry in
    /// plain text too, and the confirmation is the guard.
    /// </para>
    /// </remarks>
    private MenuItem EmptyRecycleBinEntry() =>
        RecycleBin.IsEmpty()
            ? MenuHost.Note(EmptyRecycleBinHeader, MenuGlyph.Delete)
            : MenuHost.Item(EmptyRecycleBinHeader, MenuGlyph.Delete, EmptyRecycleBin);

    private static string EmptyRecycleBinHeader => Localizer.Get("Menu.EmptyRecycleBin");

    /// <summary>
    /// Hands the emptying to the shell.
    /// </summary>
    /// <remarks>
    /// The icon is not re-read here. It is re-read when the shell announces the bin's image
    /// has changed (<see cref="RecycleBinWatch"/>), the same as for an empty made in Explorer
    /// — reading it the moment the call returned is what left a full bin on the dock.
    /// </remarks>
    private void EmptyRecycleBin() =>
        RecycleBin.EmptyAsync(new WindowInteropHelper(this).Handle);

    /// <summary>
    /// Holds one item's label open on the dock, or lets it go again.
    /// </summary>
    /// <remarks>
    /// For the settings dialog's copy of the item editor. Editing from the dock's own menu
    /// has always done this — see <see cref="ShowEditDialog"/> — and the held label is the
    /// point of the exercise: the name box describes a label, so there has to be one on
    /// screen for it to describe. Opened from the settings window it had nothing.
    /// </remarks>
    public void HoldItemLabel(DockItem? item)
    {
        if (item is null)
        {
            _dock.ClearFocus();
            HoldRevealed(false);
            return;
        }

        HoldRevealed(true);
        _dock.FocusItem(Shown(item));
    }

    /// <summary>Shows a name being typed on the held label.</summary>
    public void PreviewItemLabel(string? label) => _dock.PreviewLabel(label);

    /// <summary>
    /// What items' looks were before the item editor's boxes were clicked, by id, to be put back
    /// when it closes without saving.
    /// </summary>
    private readonly Dictionary<string, (bool UseIcon, FileTypeMark? Mark, bool HideDrive, bool HideLetter)> _looksBeforePreview = [];

    /// <summary>
    /// Shows an item as the item editor has it — by its icon or its thumbnail, its file type as
    /// chosen, a drive with or without its bar and its letter — as its boxes are clicked; a null
    /// <paramref name="useIcon"/>, <paramref name="hideDrive"/> or <paramref name="hideLetter"/>
    /// leaves that as saved, and a null <paramref name="mark"/> is the item's own.
    /// </summary>
    /// <remarks>
    /// On the item itself, in place, as the Recycle Bin is redrawn: a save rebuilds the items
    /// anyway, and nothing else about the dock changes meanwhile. A thumbnail not yet made comes
    /// when it is, as one does for an item added.
    /// </remarks>
    public void PreviewItemLook(string id, bool? useIcon, FileTypeMark? mark, bool? hideDrive, bool? hideLetter)
    {
        foreach (var pin in _pins.Where(pin => pin.Id == id && !pin.IsGroup))
        {
            if (!_looksBeforePreview.TryGetValue(id, out var saved))
            {
                saved = (pin.UseIconNotThumbnail, pin.FileTypeMark, pin.HideDriveSpace, pin.HideDriveLetter);
                _looksBeforePreview[id] = saved;
            }

            pin.UseIconNotThumbnail = useIcon ?? saved.UseIcon;
            pin.FileTypeMark = mark;
            pin.HideDriveSpace = hideDrive ?? saved.HideDrive;
            pin.HideDriveLetter = hideLetter ?? saved.HideLetter;
            pin.Icon = PinnedAppsService.LoadIcon(pin, _iconSet);
            _dock.RefreshIcon(pin);
            _dock.RefreshDrives();
        }
    }

    /// <summary>Puts an item back as it is saved, when the item editor closes without saving.</summary>
    public void EndItemLookPreview(string id)
    {
        if (!_looksBeforePreview.Remove(id, out var saved))
        {
            return;
        }

        foreach (var pin in _pins.Where(pin => pin.Id == id && !pin.IsGroup))
        {
            pin.UseIconNotThumbnail = saved.UseIcon;
            pin.FileTypeMark = saved.Mark;
            pin.HideDriveSpace = saved.HideDrive;
            pin.HideDriveLetter = saved.HideLetter;
            pin.Icon = PinnedAppsService.LoadIcon(pin, _iconSet);
            _dock.RefreshIcon(pin);
            _dock.RefreshDrives();
        }
    }

    /// <summary>Adds one of the ready-made entries, or browses or searches for targets.</summary>
    private void AddPreset(string key, int index)
    {
        IReadOnlyList<PinnedAppSetting> pins = key switch
        {
            DockPresets.BrowseKey => BrowseForPin() is { } chosen ? [chosen] : [],
            DockPresets.SearchAppsKey => SearchForPins(ScanKind.Apps),
            DockPresets.SearchGamesKey => SearchForPins(ScanKind.Games),
            _ => DockPresets.Create(key) is { } preset ? [preset] : []
        };

        AddPins(pins, index);
    }

    /// <summary>
    /// Offers what is pinned to Windows' taskbar, each ticked, and adds the ones left ticked —
    /// or says there is nothing to offer. The taskbar keeps its pins: see <see cref="TaskbarPins"/>.
    /// </summary>
    /// <remarks>Centred on the screen, as <see cref="SearchForPins"/> is, and for the same reason.</remarks>
    private void AddFromTaskbar(int index)
    {
        var found = TaskbarPins.FindAll(_applied.EveryPin());
        if (found.Count == 0)
        {
            MessageBox.Show(
                Localizer.Get("Settings.Items.AddFromTaskbar.None"),
                "ArtDock", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pick = new TaskbarPickWindow(found, _iconSet, tickPinned: false)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        HoldRevealed(true);
        IReadOnlyList<PinnedAppSetting> chosen;
        try
        {
            chosen = pick.ShowDialog() == true ? pick.Chosen : [];
        }
        finally
        {
            HoldRevealed(false);
        }

        AddPins(chosen, index);
    }

    /// <summary>Puts new pins on the dock at an index — all of them, or none if they do not fit.</summary>
    private void AddPins(IReadOnlyList<PinnedAppSetting> pins, int index)
    {
        if (pins.Count == 0)
        {
            return;
        }

        // The menu offers nothing to add to a full dock, but a search can find more than the dock
        // has room left for — and is refused whole, as a drop is, rather than cut short.
        var room = RoomFor(_pins.Count);
        if (pins.Count > room)
        {
            MessageBox.Show(
                Localizer.Format("Overflow.Full", room, pins.Count),
                "ArtDock", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var pin in pins)
        {
            pin.AddedAt = now;
        }

        var settings = ContentsToSave();

        // A new group is named apart from the others, and opens as it arrives, its name ready to
        // be typed over.
        if (pins is [{ IsGroup: true } group])
        {
            group.Label = DockPresets.NextGroupLabel(settings.EveryPin());
            _nameOnArrival = group.Id;
        }

        settings.PinnedApps.InsertRange(Math.Clamp(index, 0, settings.PinnedApps.Count), pins);
        _settings.Save(settings);
    }

    /// <summary>
    /// Looks through the apps — or the games — on this machine, and makes a pin of each one
    /// ticked. See <see cref="ScanWindow"/>.
    /// </summary>
    /// <remarks>
    /// Centred on the screen rather than on an owner, as the item editor is: the dock never
    /// takes the foreground, and a dialog owned by it would come up behind whatever has it.
    /// </remarks>
    private List<PinnedAppSetting> SearchForPins(ScanKind kind)
    {
        var scan = new ScanWindow(kind, PinnedAppsService.TargetPaths(_applied.PinnedApps), ScanPurpose.Pin)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        HoldRevealed(true);
        try
        {
            return scan.ShowDialog() == true ? PinnedAppsService.CreateFoundPins(scan.ChosenPins) : [];
        }
        finally
        {
            HoldRevealed(false);
        }
    }

    /// <summary>Asks for a file to pin.</summary>
    /// <remarks>See <see cref="FileFilters.Pinnable"/> for why everything is offered first.</remarks>
    private PinnedAppSetting? BrowseForPin()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get("Pin.Browse.Title"),
            Filter = FileFilters.Pinnable,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };

        HoldRevealed(true);
        try
        {
            return dialog.ShowDialog() == true
                ? PinnedAppsService.CreateChosenPin(dialog.FileName)
                : null;
        }
        finally
        {
            HoldRevealed(false);
        }
    }

    /// <summary>Opens the edit dialog for one item.</summary>
    private void ShowEditDialog(DockItem item)
    {

        var editor = new EditPinWindow(item, _iconSet);

        // A name lands on the dock as it is typed, so the preview is the real thing rather
        // than a box in a dialog — and on the item being edited, which is the one whose label
        // the user is actually looking at.
        editor.PreviewChanged += (_, _) =>
        {
            if (GroupHolding(item) is null)
            {
                _dock.PreviewLabel(editor.EditedLabel);
                PreviewItemLook(item.Id, editor.PreviewedUseIcon, editor.PreviewedFileTypeMark, editor.PreviewedHideDriveSpace, editor.PreviewedHideDriveLetter);
            }
        };

        // The dialog is modal, so this blocks until it closes; the hold and the focus both
        // have to be released either way, including if it throws.
        bool saved;
        HoldRevealed(true);
        var holder = GroupHolding(item);
        var claim = _dock.FocusItem(holder is null ? item : Shown(holder));
        if (holder is null)
        {
            _dock.PreviewLabel(item.Label);
        }
        try
        {
            saved = editor.ShowDialog() == true;
        }
        finally
        {
            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
        }

        // What was shown while the boxes were clicked goes back to what the item has; a save
        // rebuilds the items with what it now has.
        EndItemLookPreview(item.Id);
        if (!saved)
        {
            return;
        }

        var settings = ContentsToSave();
        if (settings.FindPin(item.Id) is not { } pin)
        {
            return;
        }

        // The name, the icon and what it opens belong to this item. The lettering of its label
        // is the dock's, and is set on the settings dialog's Icons page.
        pin.Label = editor.EditedLabel;
        pin.IconPath = editor.EditedIconPath;
        pin.UseIconNotThumbnail = editor.EditedUseIconNotThumbnail;
        pin.HideDriveSpace = editor.EditedHideDriveSpace;
        pin.HideDriveLetter = editor.EditedHideDriveLetter;
        pin.FileType = editor.EditedFileType;
        pin.FolderColor = editor.EditedFolderColor;
        pin.FolderSymbol = editor.EditedFolderSymbol;
        pin.FolderText = editor.EditedFolderText;
        pin.FolderSymbolTone = editor.EditedFolderSymbolTone;
        pin.RunAsAdministrator = editor.EditedRunAsAdministrator;
        pin.OpenWith = editor.EditedOpenWith;
        if (!pin.IsGroup)
        {
            pin.TargetPath = editor.EditedTargetPath;
            pin.Aumid = editor.EditedAumid;
        }

        _settings.Save(settings);
    }

    /// <summary>
    /// Asks before taking an item off the dock, and takes it off when told to.
    /// </summary>
    /// <remarks>
    /// The item is held as the edit dialog holds it — magnified, label showing — so the icon
    /// the question is about is the one standing out on the dock. Its own claim, because the
    /// menu's <c>Closed</c> fires while this dialog is up and releases the menu's.
    /// </remarks>
    private void ConfirmRemove(DockItem item)
    {
        var holder = GroupHolding(item);
        var dialog = new ConfirmRemoveWindow(item, holder);

        bool confirmed;
        HoldRevealed(true);
        var claim = _dock.FocusItem(holder is null ? item : Shown(holder));
        try
        {
            confirmed = dialog.ShowDialog() == true;
        }
        finally
        {
            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
        }

        if (!confirmed)
        {
            return;
        }

        if (dialog.KeepsItems)
        {
            Ungroup(item);
        }
        else
        {
            OnItemUnpinned(this, item);
        }
    }

    /// <summary>
    /// Asks before ending an app, and ends it when told to — the processes its windows lead to
    /// as they are then, not as they were when the menu opened.
    /// </summary>
    /// <remarks>Held on the dock while it asks, as <see cref="ConfirmRemove"/> holds its item.</remarks>
    private void ConfirmEndTask(DockItem item)
    {
        var dialog = new ConfirmEndTaskWindow(item);

        bool confirmed;
        HoldRevealed(true);
        var claim = _dock.FocusItem(item);
        try
        {
            confirmed = dialog.ShowDialog() == true;
        }
        finally
        {
            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
        }

        if (confirmed)
        {
            EndTask.End(EndTask.TargetsOf(_runningApps.WindowsOf(item.RunningTarget)));
        }
    }

    /// <summary>
    /// Asks every open window of an item to close, as the close button on its title bar would —
    /// its windows as they are now, not as they were when the menu opened. Any question about
    /// unsaved work is the program's to ask.
    /// </summary>
    private void CloseWindowsOf(DockItem item)
    {
        foreach (var window in _runningApps.WindowsOf(item.RunningTarget))
        {
            if (WindowsApi.CanClose(window))
            {
                WindowsApi.RequestClose(window);
            }
        }
    }

    /// <summary>
    /// An item's jump list, as the taskbar would show it for the same app, or nothing for an
    /// item that is no app's: a folder, a document, a web address, a separator, a group.
    /// </summary>
    /// <remarks>
    /// Read afresh on every right-click: measured 2026-11-20 at 1 to 7 ms an app once the
    /// shell's objects have been made in the process, and 40 to 70 ms the first time.
    /// </remarks>
    private IReadOnlyList<JumpListCategory> JumpListOf(DockItem item)
    {
        if (!item.IsLaunchable || item.IsOverflow || item.IsGroup
            || item.ExplorerFolder is not null || item.Document is not null)
        {
            return [];
        }

        var target = item.RunningTarget;
        var appId = JumpListApp.For(
            item.Aumid,
            item.AppId,
            item.IsRunning ? _runningApps.AppIdOf(target) : null,
            target?.Program,
            JumpListFiles.KnownFolderPath);
        if (appId is null)
        {
            return [];
        }

        var (showRecent, recentLimit) = JumpLists.RecentSettings();
        return JumpLists.Read(appId, showRecent, recentLimit);
    }

    /// <summary>Starts a jump list's entry, and flashes the item it was chosen from when it does.</summary>
    private void OpenJumpListEntry(DockItem item, JumpListEntry entry)
    {
        if (JumpLists.Launch(entry, new WindowInteropHelper(this).Handle))
        {
            _dock.FlashItem(Shown(item));
        }
    }

    /// <summary>
    /// Takes a group off the dock and leaves what it holds there in its place, in its order —
    /// unless the dock has no room for them all, when it says so and leaves the group as it is.
    /// </summary>
    private void Ungroup(DockItem item)
    {
        if (RoomFor(_pins.Count - 1) < item.Children.Count)
        {
            MessageBox.Show(FullNotice, "ArtDock", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var settings = ContentsToSave();
        if (settings.Ungroup(item.Id))
        {
            _settings.Save(settings);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.Invoke(() =>
        {
            // Placed for a display that has just changed under them.
            _previews?.Dismiss();
            ApplySettings(_applied);
        });

    /// <summary>
    /// Re-places the dock when its display is not the size it was placed for, or the displays
    /// are not the ones there were — whether or not anything said so.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reported 2026-10-09: across a wake, Windows brought the display back at a small
    /// resolution and then grew it to its own, and the dock — auto-hidden — came back up from
    /// left of the middle, centred on the small display. The display change is announced
    /// (<see cref="OnDisplaySettingsChanged"/>), but what the dock last heard was the small
    /// one, and nothing looked again; the displays were also read through WinForms' list then,
    /// which keeps the size it last saw until its own handler hears of a change (see
    /// <see cref="Screens"/>). Not reproduced — it takes a real wake — so this does not depend
    /// on which of the two it was.
    /// </para>
    /// <para>
    /// Asked by the look at what is in front, four times a second, and not from inside
    /// <see cref="CheckFront"/>, which every re-apply ends with. Two calls and a third, and a
    /// re-apply only on a difference — after which the dock was placed by the same reading,
    /// so the next look finds none. Nothing is done with no display at all.
    /// </para>
    /// </remarks>
    private void KeepOnDisplay()
    {
        if (_closed || _display.IsEmpty)
        {
            return;
        }

        var count = Screens.Count;
        if (count == 0)
        {
            return;
        }

        if (count == _displayCount
            && Screens.At(_display) is { } now
            && now.Bounds == _display
            && now.WorkArea == _workArea)
        {
            return;
        }

        _previews?.Dismiss();
        ApplySettings(_applied);
    }

    /// <summary>
    /// Re-anchors when the taskbar takes or gives back room on the dock's display.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A display change does not cover this. Across a wake from sleep the displays come back
    /// first and the taskbar claims its strip afterwards, so the re-apply a display change
    /// prompts can read a work area that is the whole screen — and the dock stayed where that
    /// put it, the bottom of the bar under the taskbar, until something else moved it.
    /// </para>
    /// <para>
    /// Through <see cref="SystemEvents"/>, like the display change, rather than the window
    /// procedure: the work area is announced by a broadcast <c>WM_SETTINGCHANGE</c>, and
    /// <see cref="SystemEvents"/> hears broadcasts on a window of its own — this one WPF gives
    /// an owner, and whether a broadcast reaches an owned window has not been shown here. It
    /// arrives as the Desktop category, which a new wallpaper is too — hence asking whether the
    /// work area is actually a new one.
    /// </para>
    /// <para>
    /// Windows' <i>Transparency effects</i> switch is heard here too, for the same reason: its
    /// broadcast (<c>ImmersiveColorSet</c>) arrives as the General category, and is asked whether
    /// it changed anything rather than trusted to have.
    /// </para>
    /// </remarks>
    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle)
        {
            // Compared with what this dock applied, not with what the reading was: of several
            // docks, only the first to hear it would see the reading change.
            //
            // The taskbar's material with it: light and dark, the accent, and whether the
            // accent is shown on the taskbar are announced by the same broadcasts. The window
            // procedure listens for them too, but this window has an owner — WPF's — and a
            // broadcast was found not to reach an owned window here; SystemEvents hears them on
            // an unowned window of its own. Read afresh and applied only if it differs, so a
            // second delivery through the window procedure costs nothing.
            Dispatcher.Invoke(FollowWindowsColours);

            return;
        }

        if (e.Category != UserPreferenceCategory.Desktop)
        {
            return;
        }

        Dispatcher.Invoke(() =>
        {
            var screen = Screens.Resolve(_applied.ScreenDeviceName, _applied.ScreenDevicePath);
            if (screen.WorkArea != _workArea)
            {
                ApplySettings(_applied);
            }
        });
    }

    /// <summary>What tells of Windows' colours being written down — see <see cref="FollowWindowsColours"/>.</summary>
    private readonly RegistryKeyWatch? _coloursWatch;

    /// <summary>
    /// Reads Windows' transparency switch and the taskbar's material again, and re-applies the
    /// appearance if either is no longer what this dock applied.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked from two sides. Windows announces a change of theme by broadcasts
    /// (<see cref="OnUserPreferenceChanged"/>), and it also writes the change down, under one
    /// registry key, which is watched (<see cref="RegistryKeyWatch"/>). The broadcasts alone
    /// were not enough: on 2026-11-28 a dock matching the taskbar went dark with Windows and
    /// stayed dark when Windows went light again — whatever it read at the announcements was
    /// still the old theme, and nothing asked again. The key's own notice comes when the value
    /// has changed, so what is read then is the new one.
    /// </para>
    /// <para>
    /// Compared with what this dock applied, not with what the last reading was, so asking
    /// twice costs a registry read and applies nothing.
    /// </para>
    /// </remarks>
    private void FollowWindowsColours()
    {
        if (_closed)
        {
            return;
        }

        TransparencyEffects.Refresh();
        TaskbarColour.Invalidate();
        ThemeSwitch.Refresh();
        if (_applied.WindowsTransparency != TransparencyEffects.Enabled
            || (_applied.UseTaskbarColor && TaskbarColour.Material() != _appliedMaterial))
        {
            ApplyAppearance(_applied);
        }
    }

    /// <summary>
    /// Re-anchors after a DPI change. Every dimension the dock uses is in DIPs, so the layout
    /// itself is scale-independent; only the work area it sits in has moved.
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // A panel belongs to one display; the dock has just gone to another.
        _previews?.Dismiss();

        // Posted rather than run here.
        //
        // WPF finishes the scale change after this notification, so everything measured now
        // is measured against the old scale — including the window's own, which is what the
        // dock is sized from. Applying settings at that moment placed the dock for the
        // display it was leaving, and the correct placement a few milliseconds later then
        // had to undo it. One dispatcher turn later the scale is the new one and the dock is
        // laid out once, correctly.
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => ApplySettings(_applied)));
    }

    /// <summary>
    /// Keeps the dock on screen while a configuration window is open, whatever auto-hide
    /// would otherwise do.
    /// </summary>
    public void HoldRevealed(bool hold) => _autoHide?.HoldRevealed(hold);

    /// <summary>Holds the dock up and, unless told not to, sweeps its wave, for a measuring run (<see cref="Bench"/>).</summary>
    public void StartBench()
    {
        HoldRevealed(true);
        _dock.PreviewSweep(Bench.Sweep);
    }

    /// <summary>
    /// Puts the dock into the state the settings dialog wants: the wave up and moving, and
    /// the window held at a fixed size so dragging a slider does not resize it.
    /// </summary>
    public void PreviewMagnification(bool active)
    {
        _previewing = active;
        _dock.PreviewMagnification(active);
        _dock.PreviewSweep(active && _applied.PreviewSweep);

        // Takes up or releases the held size.
        SizeToDock(_applied);
    }

    /// <summary>True while the settings dialog is open and showing the dock off.</summary>
    private bool _previewing;

    /// <summary>
    /// Holds up the item selected on the settings dialog's Items page — magnified, its label
    /// showing, as if the pointer were on it — or, given null, goes back to the dialog's usual
    /// demonstration.
    /// </summary>
    /// <param name="id">The pin's id, or null when no row is selected or the page is not open.</param>
    /// <remarks>An item behind the overflow item holds that, which is where it is on the dock.</remarks>
    public void PreviewItem(string? id)
    {
        _previewId = id;
        _dock.PreviewItem(ShownId(id));
    }

    /// <summary>
    /// Lifts the dock, and the sheet behind it, above whatever is covering it.
    /// </summary>
    /// <remarks>
    /// Also what auto-hide calls, both to bring a hidden dock back and to lift a covered one
    /// when the cursor is held against the edge or arrives on the dock.
    /// Not above the window in the foreground, though, unless this process holds the
    /// foreground at the time: Windows declines that silently. The lift checks, and falls back
    /// on <see cref="HoldAbove"/>; a reveal, which cannot check, holds regardless.
    /// </remarks>
    /// <returns>
    /// The window the dock was directly under, for <see cref="Lower"/> to put it back under —
    /// or 0 when nothing was over it.
    /// </returns>
    public nint Raise()
    {
        var under = _chrome?.WindowAbove() ?? 0;

        _chrome?.BringToTop();

        // Raised on its own, the dock leaves the sheet where it was, under whatever it has
        // just risen above: the bar would be drawn over that window rather than over a blur.
        RestackBackdrop();
        KeepOverDock();

        return under;
    }

    /// <summary>
    /// True when a window of another program lies over the dock — what a lift asks before it
    /// lifts, and again after raising to see whether that got through.
    /// </summary>
    private bool IsCovered() =>
        _chrome is { } chrome && chrome.IsCovered(RestingBarOnScreen());

    /// <summary>
    /// The bar at rest, in physical screen pixels where the window is now — empty before the
    /// dock has been laid out, when nothing about it can be measured.
    /// </summary>
    /// <remarks>
    /// What a lift asks is covered; and, across, where the edge brings the dock up and the strip
    /// below a dock that is up keeps it there (<see cref="AutoHideController.IsUnderDock(double, Rect, Rect)"/>)
    /// — as wide as the dock.
    /// </remarks>
    private Rect RestingBarOnScreen()
    {
        if (PresentationSource.FromVisual(_dock) is null || _dock.ActualWidth <= 0 || _dock.ActualHeight <= 0)
        {
            return Rect.Empty;
        }

        var bar = _dock.RestingBarRect;
        if (bar.Width <= 0 || bar.Height <= 0)
        {
            return Rect.Empty;
        }

        return new Rect(_dock.PointToScreen(bar.TopLeft), _dock.PointToScreen(bar.BottomRight));
    }

    /// <summary>
    /// True while the dock and its sheet are held in the topmost band by a lift, rather than
    /// floating there because the settings say so.
    /// </summary>
    private bool _heldAbove;

    /// <summary>
    /// Holds the dock, and the sheet behind it, in the topmost band until <see cref="Lower"/>
    /// lets them go.
    /// </summary>
    /// <remarks>
    /// For when <see cref="Raise"/> did not get the dock above what covers it: Windows is
    /// entitled to refuse to put a background program's window over the one in the
    /// foreground, and refuses silently. Entering the topmost band is not refused — it is
    /// how a dock set to float stays up — so the dock goes there for as long as the pointer
    /// is on it, or auto-hide has it revealed. The sheet first, so the dock, going second,
    /// lands above it.
    /// </remarks>
    public void HoldAbove()
    {
        if (_chrome is not { } chrome || Topmost)
        {
            return;
        }

        if (_backdrop is { IsVisible: true } backdrop && backdrop.Hwnd != 0)
        {
            NativeMethods.SetWindowPos(
                backdrop.Hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        NativeMethods.SetWindowPos(
            chrome.Hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        // A lift's or a reveal's hold from here, even if the taskbar's had the dock up already:
        // the window in front does not take it back (KeepOverTaskbar), the pointer leaving does.
        _heldAbove = true;
        _overTaskbar = false;
        RestackBackdrop();
        KeepOverDock();
    }

    /// <summary>Lets go of a <see cref="HoldAbove"/>: both windows back to the ordinary band.</summary>
    private void LetDown()
    {
        if (!_heldAbove || _chrome is not { } chrome)
        {
            return;
        }

        _heldAbove = false;
        _overTaskbar = false;

        if (_backdrop is { IsVisible: true } backdrop && backdrop.Hwnd != 0)
        {
            NativeMethods.SetWindowPos(
                backdrop.Hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        NativeMethods.SetWindowPos(
            chrome.Hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        RestackBackdrop();
    }

    /// <summary>
    /// Puts the dock, and the sheet behind it, back under the window a <see cref="Raise"/>
    /// lifted it over — if that is still a move down.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sheet goes first. Moved second, it would be left over the window for a frame with
    /// the dock already gone from on top of it: a patch of blur, floating on its own. The
    /// other way round, the frame in between has the bar without its blur, which is what a
    /// raise shows too and reads as nothing.
    /// </para>
    /// <para>
    /// Then a look at what is in front, since the dock may be coming down in front of a window
    /// that fills its display: it does not stand aside for one while it is up on request, and
    /// waiting for the next look would leave it over the game for up to a quarter of a second.
    /// So the caller has to have stopped counting the dock as up before it calls this.
    /// </para>
    /// </remarks>
    public void Lower(nint window)
    {
        // Nothing to go back under, and the taskbar's hold would take the dock straight back into
        // the band: kept there instead, so no frame shows the taskbar over it in between.
        if (window == 0 && KeepsHoldForTaskbar())
        {
            CheckFront();
            return;
        }

        LetDown();

        if (_chrome is { } chrome && chrome.CanGoUnder(window))
        {
            if (_backdrop is { IsVisible: true } backdrop && backdrop.Hwnd != 0)
            {
                NativeMethods.SetWindowPos(
                    backdrop.Hwnd, window, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }

            chrome.GoUnder(window);
            RestackBackdrop();
        }

        CheckFront();
    }

    /// <summary>
    /// True while a program the dock stays down for is in front and covers the dock's display,
    /// which is when holding the edge is to do nothing.
    /// </summary>
    /// <remarks>
    /// The list in force, not the stored one, so a program added in the settings dialog is
    /// honoured before Save — and one removed there stops being honoured on Cancel. Asked
    /// a few times a second by <see cref="CheckFront"/>, and whenever the pointer is down at
    /// the edge; an empty list, the usual case, costs nothing either way.
    /// </remarks>
    private bool IsFullscreenAppInFront() =>
        _applied.NoRevealApps is { Count: > 0 } apps
        && _foreground.FillingDisplay(_display) is { } program
        && FullscreenApps.Contains(apps, program);

    /// <summary>
    /// True while a program the dock stays down for is in front at all — whatever the size of
    /// its window, and on either display — which is when the hotkeys are its own.
    /// </summary>
    /// <remarks>
    /// Wider than <see cref="IsFullscreenAppInFront"/>, which is the edge's question: the edge
    /// matters only over a window that reaches it, but a key goes to the window in front wherever
    /// it is, and a game in a window, or on the other display, wants its keys as much. Asked on
    /// 2026-10-02; until then the hotkeys stood down with the edge. The list in force, as there,
    /// and nothing to resolve while it is empty.
    /// </remarks>
    private bool IsExcludedAppInFront() =>
        _applied.NoRevealApps is { Count: > 0 } apps
        && _foreground.InFront() is { } program
        && FullscreenApps.Contains(apps, program);

    // ---- what is in front -----------------------------------------------------------------

    /// <summary>
    /// Looks at what is in front of the dock's display, and puts the dock where that wants it:
    /// away while a window fills the display, and back once there is none. The rules are
    /// <see cref="DockFront"/>'s; this reads what they are asked and moves the windows they
    /// answer for.
    /// </summary>
    /// <param name="foregroundChanged">True when this is the foreground changing.</param>
    /// <remarks>
    /// <para>
    /// <b>The dock is not on top of anything that fills its display</b> — a game, a video, a
    /// presentation, or a window maximized with the taskbar showing — whatever <em>Always on
    /// top</em> says; asked on 2026-09-30, fullscreen first and maximized the same day. It hides
    /// as auto-hide would (<see cref="AutoHideController.Yield"/>): slides away, pops back up
    /// from the bottom when the pointer is held against the edge, and slides away again once
    /// the pointer has left. It went under such a window at first, which left nothing to see
    /// when it came back up; hiding was asked for the same day, for the animation. Only the
    /// foreground is asked, as the Exclusions page has always asked it: overlays are never the
    /// foreground, and a window that is has the user's attention — so a maximized window left
    /// behind while the user works on the other display had the dock back over it, until
    /// 2026-11-22: since then any window filling the dock's display counts, in front or not,
    /// wherever the focus is (<see cref="ForegroundApp.AnyFilling"/>).
    /// </para>
    /// <para>
    /// <b>A program on the Exclusions page outranks all of that</b>: the dock goes under it as
    /// well as away — under first, so the slide happens behind the game rather than over it —
    /// and the edge does not bring it back: the pointer's ways of bringing the dock up stand
    /// down for such a program by themselves.
    /// </para>
    /// <para>
    /// A timer and a hook both. The hook answers a change of foreground the moment it happens —
    /// alt-tabbing back into a game with the dock set to float would otherwise show the dock
    /// over it for up to a tick — and the timer catches what no foreground change announces: a
    /// window maximized, restored or made fullscreen while already in front, a window that
    /// raised the dock, a window moved over the dock or away from it.
    /// </para>
    /// <para>
    /// Safe to call as often as anything likes: it acts only on a change, and checks where the
    /// windows actually are before moving one — re-placing a window where it already is still
    /// recomposes it.
    /// </para>
    /// </remarks>
    private void CheckFront(bool foregroundChanged = false)
    {
        if (_closed || _chrome is null)
        {
            return;
        }

        // The taskbar, Alt+Tab, Start and the like come and go over whatever is in front, and
        // everything holds still for them — see ForegroundApp.IsPassingShellInFront.
        if (!ForegroundApp.IsPassingShellInFront())
        {
            var excluded = IsFullscreenAppInFront();

            // The keys of a program the dock stays down for are its own, whether or not it fills
            // the display: the hotkeys are let go of, not merely ignored, since a hotkey ignored
            // is still a key the game never saw. Its own question — see IsExcludedAppInFront.
            _hotkeys?.SetStandingDown(excluded || IsExcludedAppInFront());

            // The general test is not asked once the list has answered, which settles it: a
            // listed program counts only when it fills the display.
            // And any other window filling this display, under a smaller one or left there while
            // the focus is on the other display — see ForegroundApp.AnyFilling.
            var filled = excluded
                || ForegroundApp.Filling(_workArea)
                || ForegroundApp.AnyFilling(_display, _workArea);

            switch (DockFront.Decide(excluded, filled))
            {
                // Not every look: these come round every quarter of a second for as long as the
                // window is in front, a dock brought up over it at the edge included, and closing
                // the previews on each closed them a moment after they opened. They go as the dock
                // goes behind the program — once — and, for a window that only fills the display,
                // as auto-hide slides it away (VisibilityChanged), which a held dock does not.
                case FrontAction.HideOutranked:
                    var game = WindowsApi.GetForegroundWindow();
                    if (game != _asideFor)
                    {
                        _previews?.Dismiss();
                    }

                    StandAside(game);
                    _autoHide?.Yield(true);
                    break;

                case FrontAction.Hide:
                    StepBack();
                    _autoHide?.Yield(true);
                    break;

                case FrontAction.Show:
                    StepBack();
                    _autoHide?.Yield(false);
                    break;
            }
        }

        // A click anywhere else changes the foreground, and is the dock's only word of it.
        if (foregroundChanged)
        {
            _previews?.ForegroundChanged();
        }

        KeepOverTaskbar(thorough: true);
        KeepOverDock();
        KeepTaskbarRoom();
        KeepHiddenInPlace();
    }

    /// <summary>The open group's window, or 0 while no group is open.</summary>
    /// <summary>
    /// Whether a window is one of the dock's groups': the open one, or one on its way down into
    /// its icon as the next opens. The one going down reaches over the next group's place — its
    /// window keeps room at the sides — and counted as covering the dock, it had the wave start
    /// to fall flat under the group just opened, and come back up: the dock jumping at each
    /// change of group, recorded frame by frame on 2026-11-30.
    /// </summary>
    private bool IsGroupWindow(nint window) =>
        window != 0
        && (window == OpenGroupWindow()
            || _leavingGroups.Any(left => left.IsOpen
                && PresentationSource.FromVisual(left.Popup.Child) is HwndSource source && source.Handle == window));

    private nint OpenGroupWindow() =>
        _flyout is { IsOpen: true } open && PresentationSource.FromVisual(open.Popup.Child) is HwndSource source
            ? source.Handle
            : 0;

    /// <summary>Puts the open group's window back over the dock, if one is open.</summary>
    private void KeepGroupOnTop()
    {
        if (_flyout is { IsOpen: true } open && PresentationSource.FromVisual(open.Popup.Child) is HwndSource source)
        {
            // Straight under an icon being carried out of it, in one move, or else at the top.
            // Raised to the top and the icon raised back over it after, the icon was under the
            // open group for a frame each time the dock lifted itself — every second and a bit
            // through a drag, a blink of the icon, seen frame by frame on 2026-11-21.
            // The icon itself first back over the dock, which has just risen over everything.
            var carried = _lifted ?? _homing;
            carried?.KeepOnTop();
            var under = carried?.Hwnd is { } lifted and not 0 ? lifted : NativeMethods.HWND_TOPMOST;
            NativeMethods.SetWindowPos(
                source.Handle, under, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

            // And its blurred sheet straight under it again, over the dock.
            open.KeepSheetUnder();
        }
    }

    /// <summary>
    /// Keeps what stands over the dock — the window previews and an open group — over it.
    /// </summary>
    /// <remarks>
    /// Asked by every look at what is in front, and straight after the dock puts itself at the
    /// top of the band — a raise or a hold — since that lands it over them. The band changing
    /// with <em>Always on top</em> is covered by the look that every re-apply of the settings
    /// ends with.
    /// </remarks>
    private void KeepOverDock()
    {
        // The window previews, which a raise of the dock would otherwise bury.
        _previews?.KeepOnTop([_chrome?.Hwnd ?? 0, _backdrop?.Hwnd ?? 0]);

        // And an open group: the dock rising over it, as it does whenever the foreground changes —
        // opening one changes it — hid the foot of the card where it stands on the dock, and the
        // card going down into its place went behind the dock.
        KeepGroupOnTop();
    }

    /// <summary>
    /// Takes the dock, and the sheet behind it, out of the topmost band and puts them under
    /// <paramref name="game"/>, a program on the Exclusions page filling the dock's display in
    /// front.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Out of the band through <see cref="ApplyAlwaysOnTop"/>, which is what decides the band,
    /// so everything that re-applies the settings keeps it that way; a hold is let go as well,
    /// every time — no lift gets the dock over a listed program, but one held up when the
    /// program came to the front would otherwise stay over it. Then under the game, if the
    /// dock is not already: leaving the band puts a window at the top of the ordinary one, over
    /// the game. The sheet goes first, as in <see cref="Lower"/>, so no frame shows the blur
    /// over the game without the dock.
    /// </para>
    /// <para>
    /// Only for the list's programs since the dock began to hide for anything else that fills
    /// the display; it hides for these as well, and being under the game is what keeps its
    /// slide away out of sight.
    /// </para>
    /// </remarks>
    private void StandAside(nint game)
    {
        if (_chrome is not { } chrome || game == 0)
        {
            return;
        }

        LetDown();

        if (_asideFor == 0)
        {
            _asideFor = game;
            ApplyAlwaysOnTop(_applied.AlwaysOnTop);
        }

        _asideFor = game;

        if (!chrome.CanGoUnder(game))
        {
            return;
        }

        if (_backdrop is { IsVisible: true } backdrop && backdrop.Hwnd != 0)
        {
            NativeMethods.SetWindowPos(
                backdrop.Hwnd, game, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        chrome.GoUnder(game);
        RestackBackdrop();
    }

    /// <summary>
    /// Ends a stand-aside: a dock set to float goes back to floating. One that is not set to
    /// float is left where it is, as any window is when another comes to the front.
    /// </summary>
    private void StepBack()
    {
        if (_asideFor == 0)
        {
            return;
        }

        _asideFor = 0;
        ApplyAlwaysOnTop(_applied.AlwaysOnTop);
    }

    // ---- over the taskbar -----------------------------------------------------------------

    /// <summary>
    /// True while a dock not set to float is in the topmost band all the same, held there to be
    /// over the taskbar — the taskbar's hold, which the window in front takes back by coming over
    /// the dock. Never true without <see cref="_heldAbove"/>; a lift's hold clears it.
    /// </summary>
    private bool _overTaskbar;

    /// <summary>The taskbar last found on the dock's display, so the poll need not look again.</summary>
    private nint _taskbar;

    /// <summary>When the dock was last put back over the taskbar, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    private long _putOverTaskbar;

    /// <summary>
    /// Keeps the dock over the taskbar of its display — the bar's shadow, which falls on it, and
    /// the whole dock while an auto-hiding taskbar is up under it — whether or not it is set to
    /// float. Asked on 2026-11-30.
    /// </summary>
    /// <param name="thorough">
    /// True from <see cref="CheckFront"/>, a few times a second, which may also take a dock not set
    /// to float into the band; false from the poll, which only keeps it where it belongs there.
    /// </param>
    /// <remarks>
    /// <para>
    /// The taskbar floats, and the z-order is one stack: a window that ordinary windows can come
    /// over is under every window that floats, the taskbar included. So a dock not set to float
    /// cannot be over the taskbar and under the windows over it at once — it is in the topmost
    /// band while no window covers it, put straight over the taskbar there, under every other
    /// window that floats, and leaves the band under the window in front the moment that comes
    /// over it, as it would have come over a dock that does not float. Back out from under it, the
    /// dock is taken into the band again, a few times a second, once nothing covers it.
    /// </para>
    /// <para>
    /// Set to float, or held up by a lift, the dock is already in the band; all there is to do is
    /// put it back over the taskbar after the taskbar comes forward — clicked, or sliding up as an
    /// auto-hiding one does as the pointer reaches the edge — since it comes forward to the top of
    /// the band. Straight over it, not to the top: what floats over the taskbar, its own previews
    /// among them, floats over the dock as well.
    /// </para>
    /// <para>
    /// Nothing while the dock stands aside for a program on the Exclusions page, which it is to be
    /// under, nor while it is hidden, which there is nothing to see of.
    /// </para>
    /// </remarks>
    private void KeepOverTaskbar(bool thorough)
    {
        if (_closed || _chrome is not { } chrome || _asideFor != 0
            || _autoHide?.Visibility is DockVisibility.Hidden)
        {
            return;
        }

        var taskbar = Taskbars.On(chrome.Hwnd, ref _taskbar);
        if (taskbar == 0)
        {
            return;
        }

        if (!WindowChrome.IsTopmostWindow(chrome.Hwnd))
        {
            // Only a dock not set to float is out of the band, and only one no window covers is
            // taken into it — the taskbar passed over, which would otherwise count where an
            // auto-hiding one comes up over the bar.
            if (thorough && !_applied.AlwaysOnTop && !_heldAbove
                && !chrome.IsCovered(RestingBarOnScreen(), passOver: taskbar))
            {
                HoldAbove();
                _overTaskbar = true;
                PutOver(taskbar, chrome);
            }

            return;
        }

        if (_overTaskbar && WindowInFrontOver(chrome) is { } window)
        {
            GiveWay(window, chrome);
            return;
        }

        if (!Taskbars.IsAbove(taskbar, chrome.Hwnd))
        {
            return;
        }

        // The poll does not try again within a look of the front's after a move that did not take,
        // so a taskbar that kept coming back over the dock would not be fought thirty times a second.
        if (!thorough && System.Diagnostics.Stopwatch.GetElapsedTime(_putOverTaskbar) < TimeSpan.FromMilliseconds(250))
        {
            return;
        }

        PutOver(taskbar, chrome);
    }

    /// <summary>
    /// True when the dock, held up by a lift that has nothing to go back under, is to stay in the
    /// band for the taskbar — and if so, makes the hold the taskbar's, put straight over it.
    /// </summary>
    private bool KeepsHoldForTaskbar()
    {
        if (!_heldAbove || _applied.AlwaysOnTop || _asideFor != 0 || _chrome is not { } chrome)
        {
            return false;
        }

        var taskbar = Taskbars.On(chrome.Hwnd, ref _taskbar);
        if (taskbar == 0 || WindowInFrontOver(chrome) is not null)
        {
            return false;
        }

        _overTaskbar = true;
        PutOver(taskbar, chrome);
        return true;
    }

    /// <summary>
    /// The window in front, or the one it belongs to, when it lies over the dock as it would come
    /// over a dock that does not float — null when it does not, or it is the shell's or this
    /// program's own.
    /// </summary>
    /// <remarks>
    /// The window it belongs to as well, since a dialog brought forward brings its owner with it:
    /// a small one in the middle of the screen, over a window that reaches down over the dock.
    /// </remarks>
    private nint? WindowInFrontOver(WindowChrome chrome)
    {
        var front = WindowsApi.GetForegroundWindow();
        if (front == 0 || ForegroundApp.IsShellOrDesktop(front))
        {
            return null;
        }

        WindowsApi.GetWindowThreadProcessId(front, out var process);
        if (process == (uint)Environment.ProcessId)
        {
            return null;
        }

        var bar = RestingBarOnScreen();
        var owner = NativeMethods.GetAncestor(front, NativeMethods.GA_ROOTOWNER);
        if (owner != 0 && owner != front && chrome.WouldCover(owner, bar))
        {
            return owner;
        }

        return chrome.WouldCover(front, bar) ? front : null;
    }

    /// <summary>
    /// Puts the dock, and the sheet behind it, straight over <paramref name="taskbar"/> — both in
    /// one batch, so no frame has the bar on one side of the taskbar and its icons on the other.
    /// </summary>
    /// <remarks>
    /// Under whatever is directly over the taskbar: that is a window that floats over it, and so
    /// over the dock as well. The dock must be in the band already, since a window put under one
    /// that floats is not said anywhere to be taken into the band by it.
    /// </remarks>
    private void PutOver(nint taskbar, WindowChrome chrome)
    {
        _putOverTaskbar = System.Diagnostics.Stopwatch.GetTimestamp();

        var sheet = _backdrop is { IsVisible: true } backdrop ? backdrop.Hwnd : 0;
        var after = NativeMethods.GetWindow(taskbar, NativeMethods.GW_HWNDPREV);

        // Already straight over it: the dock, or the dock and then its sheet.
        if (after == chrome.Hwnd
            || (after != 0 && after == sheet && NativeMethods.GetWindow(sheet, NativeMethods.GW_HWNDPREV) == chrome.Hwnd))
        {
            return;
        }

        while (after != 0 && (after == chrome.Hwnd || after == sheet))
        {
            after = NativeMethods.GetWindow(after, NativeMethods.GW_HWNDPREV);
        }

        var insertAfter = after == 0 ? NativeMethods.HWND_TOPMOST : after;
        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;

        // The sheet first and the dock second, both under the same window, leaves the dock over the
        // sheet.
        var batch = NativeMethods.BeginDeferWindowPos(sheet != 0 ? 2 : 1);
        if (batch != 0 && sheet != 0)
        {
            batch = NativeMethods.DeferWindowPos(batch, sheet, insertAfter, 0, 0, 0, 0, flags);
        }

        if (batch != 0)
        {
            batch = NativeMethods.DeferWindowPos(batch, chrome.Hwnd, insertAfter, 0, 0, 0, 0, flags);
        }

        if (batch == 0 || !NativeMethods.EndDeferWindowPos(batch))
        {
            if (sheet != 0)
            {
                NativeMethods.SetWindowPos(sheet, insertAfter, 0, 0, 0, 0, flags);
            }

            NativeMethods.SetWindowPos(chrome.Hwnd, insertAfter, 0, 0, 0, 0, flags);
        }

        RestackBackdrop();
        KeepOverDock();
    }

    /// <summary>
    /// Takes the dock, and the sheet behind it, out of the band under <paramref name="window"/>,
    /// which has come over it in front — the taskbar's hold given up, as a dock that does not
    /// float would have been covered.
    /// </summary>
    /// <remarks>
    /// Under it in the one batch, which also takes both out of the band: a window put under one
    /// that does not float stops floating. Under a window that floats itself there is no place in
    /// the band for a dock that does not float, and it goes to the top of the ordinary one, as it
    /// would have been anyway.
    /// </remarks>
    private void GiveWay(nint window, WindowChrome chrome)
    {
        _heldAbove = false;
        _overTaskbar = false;

        var floats = WindowChrome.IsTopmostWindow(window);
        var insertAfter = floats ? NativeMethods.HWND_NOTOPMOST : window;
        var sheet = _backdrop is { IsVisible: true } backdrop ? backdrop.Hwnd : 0;
        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;

        var batch = NativeMethods.BeginDeferWindowPos(sheet != 0 ? 2 : 1);
        if (batch != 0 && sheet != 0)
        {
            batch = NativeMethods.DeferWindowPos(batch, sheet, insertAfter, 0, 0, 0, 0, flags);
        }

        if (batch != 0)
        {
            batch = NativeMethods.DeferWindowPos(batch, chrome.Hwnd, insertAfter, 0, 0, 0, 0, flags);
        }

        var moved = batch != 0 && NativeMethods.EndDeferWindowPos(batch);

        // Out of the band by hand if the batch did not do it, then under the window.
        if (!moved || WindowChrome.IsTopmostWindow(chrome.Hwnd))
        {
            if (sheet != 0)
            {
                NativeMethods.SetWindowPos(sheet, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            }

            NativeMethods.SetWindowPos(chrome.Hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            if (!floats && chrome.CanGoUnder(window))
            {
                if (sheet != 0)
                {
                    NativeMethods.SetWindowPos(sheet, window, 0, 0, 0, 0, flags);
                }

                chrome.GoUnder(window);
            }
        }

        _backdrop?.SetTopmost(false);
        RestackBackdrop();
    }

    private void HookForeground()
    {
        if (_foregroundHook != 0)
        {
            return;
        }

        // Out of context, so the callback arrives on this thread through its message loop.
        // Not skipping this process: the settings dialog coming to the front is a change of
        // foreground like any other, and the dock should float again for it.
        _foregroundHook = WindowsApi.SetWinEventHook(
            WindowsApi.EVENT_SYSTEM_FOREGROUND,
            WindowsApi.EVENT_SYSTEM_FOREGROUND,
            0,
            _onForeground,
            idProcess: 0,
            idThread: 0,
            WindowsApi.WINEVENT_OUTOFCONTEXT);
    }

    private void UnhookForeground()
    {
        if (_foregroundHook == 0)
        {
            return;
        }

        WindowsApi.UnhookWinEvent(_foregroundHook);
        _foregroundHook = 0;
    }

    /// <summary>
    /// Hides the dock or shows it, as the tray's entry, the hotkey or a second launch asks — a
    /// choice, which a hold letting go does not undo (<see cref="AutoHideController.Choose"/>).
    /// </summary>
    /// <remarks>
    /// While the Windows key and Ctrl have the dock up, by the dock as it was before they brought
    /// it up: the hotkey, Win+Ctrl+H, is pressed with them, and they bring it up the moment they are
    /// down — so the toggle would otherwise find it up every time, and never show a hidden dock.
    /// </remarks>
    public void ToggleVisibility() =>
        _autoHide?.Choose(shown: !(_winCtrlRevealing ? _shownBeforeWinCtrl : IsDockShown));

    // ---- the keyboard ---------------------------------------------------------

    /// <summary>
    /// The hotkeys as Windows has them — made with the window, since they are registered
    /// against it.
    /// </summary>
    private HotkeyRegistry? _hotkeys;

    private static readonly IReadOnlyDictionary<HotkeyAction, Hotkey> NoHotkeys =
        new Dictionary<HotkeyAction, Hotkey>();

    /// <summary>Raised by the hotkey that hides or shows the dock, which is the tray menu's toggle.</summary>
    public event EventHandler? ShowHideRequested;

    /// <summary>Raised when <see cref="TakenHotkeys"/> has changed.</summary>
    public event EventHandler? TakenHotkeysChanged;

    /// <summary>
    /// The hotkeys in force that Windows would not register, another program having them — what
    /// the settings dialog's Hotkeys page says beside them.
    /// </summary>
    public IReadOnlyDictionary<HotkeyAction, Hotkey> TakenHotkeys => _hotkeys?.Taken ?? NoHotkeys;

    /// <summary>
    /// Lets every hotkey go while the settings dialog records one, so the keys being pressed reach
    /// the dialog rather than the dock, and takes them back after.
    /// </summary>
    public void SetHotkeyRecording(bool recording) => _hotkeys?.SetRecording(recording);

    /// <summary>Asks Windows again for the hotkeys it would not give, as the settings dialog opens.</summary>
    public void RetryHotkeys() => _hotkeys?.Retry();

    private void OnHotkey(HotkeyAction action)
    {
        // A key pressed with the Windows key and Ctrl has done what their numbers were up for: they
        // go on the next look, after this has acted. The toggle goes by the dock as it was before
        // the two brought it up (ToggleVisibility).
        _winCtrl.Spend();

        switch (action)
        {
            case HotkeyAction.Keyboard:
                ToggleKeyboard();
                return;

            case HotkeyAction.ShowHide:
                // A dock in use from the keyboard is up, so this hides it, as the tray's entry
                // would. Chosen before the keys let go: their letting go puts a dock that had been
                // put away back away, and a toggle after that would bring it straight back.
                ShowHideRequested?.Invoke(this, EventArgs.Empty);
                EndKeyboard(giveBack: true);
                return;

            case HotkeyAction.Settings:
                // The dialog takes the foreground, and with it the keyboard. Opened before the
                // keys let go, for the same reason: the dialog holds the dock up for its preview,
                // and the keys letting go first would start a dock that had been put away on its
                // way back out, to be brought up again a moment later.
                SettingsRequested?.Invoke(this, EventArgs.Empty);
                EndKeyboard(giveBack: true);
                return;
        }

        // By its place among all the pins: one behind the overflow item has its key all the same.
        var index = DockKeys.Place(_pins, HotkeyActions.Place(action));
        if (index < 0 || _pins[index].IsDisabled)
        {
            return;
        }

        // The hotkey went to the dock, which may therefore pass the foreground on — to whatever
        // a launch starts, as well as to a window it raises.
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        Open(_pins[index]);
        EndKeyboard(giveBack: true);
    }

    // ---- the Windows key and Ctrl held ----------------------------------------------------

    /// <summary>Whether the Windows key and Ctrl count as held — see <see cref="WatchWinCtrl"/>.</summary>
    private readonly WinCtrlHold _winCtrl = new();

    /// <summary>The places whose numbers are up, as bits — bit 1 for place 1; 0 while none are.</summary>
    private int _badges;

    /// <summary>True while the hold has the dock up (<see cref="HoldRevealed"/>).</summary>
    private bool _winCtrlRevealing;

    /// <summary>Whether the dock was up as the hold brought it up — what a toggle pressed with the keys goes by.</summary>
    private bool _shownBeforeWinCtrl;

    /// <summary>
    /// Looks at the Windows key and Ctrl, on each of the dock's looks at the pointer, and while they
    /// are held — alone, from the moment they are down (<see cref="WinCtrlHold"/>) — puts each
    /// item's number on its icon and brings the dock up, each if the settings say so
    /// (<see cref="DockSettings.NumbersOnWinCtrl"/>, <see cref="DockSettings.RevealOnWinCtrl"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked for on 2026-10-02, so the number of the key that opens an item can be read off the
    /// dock — Win+Ctrl and that number on the keypad, to begin with. Numbered: the items whose
    /// keys Windows has given the dock now — quick launch on, the item not turned off by itself,
    /// its keys not another program's — and that are there to open, not one whose program is
    /// missing, which its hotkey does not open either. Nothing at all while the hotkeys are let go
    /// of: while a program on the Exclusions page is in front, whose keys are its own and which
    /// the dock does not come up over, and while the settings dialog records a hotkey.
    /// </para>
    /// <para>
    /// Up by the hold the settings dialog and the keyboard take, and back as they let it go: after
    /// the hide delay, or put away again if it had been put away from the tray — and straight back,
    /// without the delay, when another key ended the hold (<see cref="WinCtrlHold.CutShort"/>): the
    /// two were the start of that key's shortcut, Win+Ctrl and an arrow switching desktops above
    /// all. Not lifted over a window that covers a dock in sight, as the keyboard lifts it: that
    /// wants the foreground, which keys held in another program do not give.
    /// </para>
    /// <para>
    /// Ctrl asked of Windows thirty times a second, the Windows keys only while it is down, and
    /// the few keys that end a hold only while both are (<see cref="HeldKeys"/>).
    /// </para>
    /// </remarks>
    private void WatchWinCtrl()
    {
        if (_closed)
        {
            return;
        }

        // Not the keys the dock itself has just sent to go to another desktop.
        var down = HeldKeys.WinAndCtrl() && !VirtualDesktops.SendingKeys;
        _winCtrl.Look(down, down && HeldKeys.AnythingElse());

        var held = _winCtrl.IsHeld && _hotkeys is { IsLettingGo: false };
        ShowBadges(held && _applied.NumbersOnWinCtrl ? BadgedPlaces() : 0);
        RevealForWinCtrl(held && _applied.RevealOnWinCtrl, lingers: !_winCtrl.CutShort);
    }

    /// <summary>
    /// The places to number, as bits: those with a key Windows has given the dock, first or
    /// second, and an item there that its key would open.
    /// </summary>
    private int BadgedPlaces()
    {
        if (_hotkeys is not { } hotkeys)
        {
            return 0;
        }

        var places = 0;
        for (var place = 1; place <= 9; place++)
        {
            if (!hotkeys.Registered.ContainsKey(HotkeyAction.Place1 + (place - 1))
                && !hotkeys.Registered.ContainsKey(HotkeyAction.Place1Secondary + (place - 1)))
            {
                continue;
            }

            // Among the items on the dock: one behind the overflow item has no icon to number.
            var index = DockKeys.Place(_items, place);
            if (index >= 0 && !_items[index].IsDisabled && !_items[index].IsOverflow)
            {
                places |= 1 << place;
            }
        }

        return places;
    }

    private void ShowBadges(int places)
    {
        if (places == _badges)
        {
            return;
        }

        _badges = places;
        _dock.ShowBadges(places);
    }

    private void RevealForWinCtrl(bool reveal, bool lingers)
    {
        if (reveal == _winCtrlRevealing)
        {
            return;
        }

        if (reveal)
        {
            _shownBeforeWinCtrl = IsDockShown;
        }

        _winCtrlRevealing = reveal;
        _autoHide?.HoldRevealed(reveal, lingers);
    }

    /// <summary>The window that has the keys while the dock does; made the first time it is wanted.</summary>
    private KeyboardHost? _keys;

    /// <summary>True while the dock has the keyboard.</summary>
    private bool _keyboard;

    /// <summary>The item held up for the keys, and the claim it is held by — see <see cref="DockBar.FocusItem"/>.</summary>
    private DockItem? _keyItem;

    private int _keyClaim;

    /// <summary>The window that had the foreground when the dock took the keyboard, to be given it back.</summary>
    private nint _keyReturn;

    /// <summary>Whether the dock was lifted over what covered it, and the window it was under, to go back under.</summary>
    private bool _keyLifted;

    private nint _keyLiftedOver;

    /// <summary>
    /// True while a menu opened from the keyboard is up, which has the keys for that time — its
    /// taking the foreground is not the person leaving.
    /// </summary>
    private bool _keyMenu;

    /// <summary>
    /// The dock takes the keyboard, or gives it back if it has it: the hotkey, and
    /// <c>--keyboard</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Up as the edge brings it — out from hiding, the tray's <em>Hide dock</em> included, and over
    /// what covers it — with an item held up, magnified and labelled, as a menu holds one. The keys
    /// are <see cref="DockKeys"/>'; Esc, the hotkey again, or the foreground going elsewhere hands
    /// the keyboard back, the first two to the window that had it.
    /// </para>
    /// <para>
    /// The keys go to a window of their own (<see cref="KeyboardHost"/>), since this one never
    /// takes the foreground. It can take it now because the hotkey that asked was sent to this
    /// process, which Windows counts as the last input being the dock's; so can a second launch
    /// with <c>--keyboard</c>, which hands its own right on before it asks.
    /// </para>
    /// </remarks>
    public void ToggleKeyboard()
    {
        if (_keyboard)
        {
            EndKeyboard(giveBack: true);
            return;
        }

        TakeKeyboard();
    }

    private void TakeKeyboard()
    {
        if (_closed || _chrome is null || _autoHide is null)
        {
            return;
        }

        _previews?.Dismiss();

        if (_keys is null)
        {
            _keys = new KeyboardHost();
            _keys.Command += OnKeyCommand;
            _keys.Typed += OnKeyTyped;
            _keys.Lost += OnKeysLost;
        }

        var foreground = WindowsApi.GetForegroundWindow();
        _keyReturn = IsKeysOrMenus(foreground) ? 0 : foreground;
        _keyboard = true;
        _keyMenu = false;
        _keyItem = null;

        HoldRevealed(true);

        // Where the bar comes to rest, not where it is: a hidden dock is below the screen as this
        // runs, and a list there would be read as off the screen.
        if (!_keys.Open(_items, RestingBarWhenShown()))
        {
            // No key would reach it, so the dock is not left held up waiting for one.
            EndKeyboard(giveBack: false);
            return;
        }

        // Lifted as the edge lifts it, now that this process has the foreground: Windows does
        // not let a background program's window over the one in front.
        if (IsDockShown && IsCovered())
        {
            _keyLifted = true;
            _keyLiftedOver = Raise();
            if (IsCovered())
            {
                HoldAbove();
            }
        }

        HoldKey(DockKeys.First(_items));
    }

    /// <summary>
    /// Hands the keyboard back: to the window that had it, when <paramref name="giveBack"/> and
    /// the foreground is still this process's to give — and otherwise to whatever has taken it
    /// since, which is never taken back: an app raised from the dock, a dialog a menu opened, a
    /// window clicked.
    /// </summary>
    /// <param name="giveBack">
    /// False when the foreground is known to have gone, and with it any right to move it.
    /// </param>
    /// <remarks>
    /// An app launched from the keys has not come up yet when this runs, so the window it came
    /// from is given the keyboard meanwhile, and the app takes it from there as it arrives —
    /// see <see cref="OpenFromKeys"/>. Left to Windows instead, the foreground would go to
    /// whichever window it chose as the keys' window went.
    /// </remarks>
    private void EndKeyboard(bool giveBack)
    {
        if (!_keyboard)
        {
            return;
        }

        _keyboard = false;
        _keyMenu = false;
        _keyItem = null;
        _dock.ReleaseFocus(_keyClaim);
        _keyClaim = 0;

        // Before the keys' window goes, while it still has the foreground to give.
        if (giveBack && IsKeysOrMenus(WindowsApi.GetForegroundWindow())
            && _keyReturn != 0 && WindowsApi.IsWindow(_keyReturn))
        {
            AppLauncher.Activate(_keyReturn);
        }

        _keyReturn = 0;
        _keys?.Dismiss();

        // Which puts a dock that had been put away from the tray away again, once nothing else
        // holds it up: a dialog an entry of the item's menu opened holds it for itself, and
        // puts it away as it closes (AutoHideController.HoldRevealed).
        HoldRevealed(false);

        if (_keyLifted)
        {
            _keyLifted = false;
            Lower(_keyLiftedOver);
        }

        _keyLiftedOver = 0;
    }

    /// <summary>Holds up the item at an index for the keys, and has the list a screen reader reads follow.</summary>
    private void HoldKey(int index)
    {
        if (!_keyboard || index < 0 || index >= _items.Count)
        {
            return;
        }

        _keyItem = _items[index];
        _keyClaim = _dock.FocusItem(_keyItem);
        _keys?.Select(_keyItem);
    }

    /// <summary>Lists the items again for the keys, after a change of contents, and finds the one held up.</summary>
    private void ListKeys()
    {
        _keys?.List(_items);

        var index = _keyItem is { } held ? IndexOf(held) : -1;
        HoldKey(index >= 0 ? index : DockKeys.First(_items));
    }

    /// <summary>Where an item is among the dock's items: the same one, or, after a rebuild, the one with its id.</summary>
    private int IndexOf(DockItem item)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(_items[i], item))
            {
                return i;
            }
        }

        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Id == item.Id)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnKeyCommand(object? sender, DockKeyCommand command)
    {
        if (!_keyboard)
        {
            return;
        }

        var at = _keyItem is { } held ? IndexOf(held) : -1;
        switch (command.Kind)
        {
            case DockKeyKind.Previous:
                HoldKey(DockKeys.Step(_items, at, -1));
                break;

            case DockKeyKind.Next:
                HoldKey(DockKeys.Step(_items, at, 1));
                break;

            case DockKeyKind.First:
                HoldKey(DockKeys.First(_items));
                break;

            case DockKeyKind.Last:
                HoldKey(DockKeys.Last(_items));
                break;

            case DockKeyKind.Open:
                OpenFromKeys(at);
                break;

            case DockKeyKind.OpenAsAdministrator:
                OpenFromKeys(at, DockClick.AsAdministrator);
                break;

            case DockKeyKind.Place:
                // Held up, not opened: Enter or Space opens it — asked on 2026-10-02.
                HoldKey(DockKeys.Place(_items, command.Place));
                break;

            case DockKeyKind.Menu:
                MenuFromKeys();
                break;

            case DockKeyKind.Back:
                EndKeyboard(giveBack: true);
                break;
        }
    }

    /// <summary>Goes to the next item whose name starts with what was typed.</summary>
    private void OnKeyTyped(object? sender, string text)
    {
        if (!_keyboard)
        {
            return;
        }

        var at = _keyItem is { } held ? IndexOf(held) : -1;
        HoldKey(DockKeys.StartingWith(_items, at, text, CultureInfo.CurrentCulture));
    }

    /// <summary>Something else has taken the foreground: the keyboard is not the dock's any more.</summary>
    private void OnKeysLost(object? sender, EventArgs e)
    {
        if (_keyboard && !_keyMenu)
        {
            EndKeyboard(giveBack: false);
        }
    }

    /// <summary>Opens the item at an index, as a click on it would, and hands the keyboard to whatever that brings up.</summary>
    /// <remarks>
    /// A window raised has the foreground at once. An app launched is still starting, so the
    /// foreground is handed on to anyone first: the window the keys came from has it meanwhile
    /// (<see cref="EndKeyboard"/>), and the app takes it from that one as it comes up.
    /// </remarks>
    /// <param name="click">
    /// What the keys ask for: Enter and Space open, Ctrl+Shift+Enter opens as administrator.
    /// </param>
    private void OpenFromKeys(int index, DockClick click = DockClick.Open)
    {
        if (index < 0 || index >= _items.Count || _items[index].IsSeparator || _items[index].IsDisabled)
        {
            return;
        }

        // The overflow item opens its list, and the keys go into it, as into an item's menu.
        if (_items[index].IsOverflow)
        {
            if (TopOf(_items[index]) is { } top)
            {
                _keyMenu = true;
                if (!ShowOverflowMenu(top, AfterKeyMenu))
                {
                    _keyMenu = false;
                }
            }

            return;
        }

        // A group opens above itself, and the keys go into it, as into the overflow item's list.
        if (_items[index].IsGroup)
        {
            HoldKey(index);
            _keyMenu = true;
            if (!ShowGroup(_items[index], AfterKeyMenu))
            {
                _keyMenu = false;
            }

            return;
        }

        // Held up as it opens, so the launch's flash is on the item the keys chose.
        HoldKey(index);
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        Open(_items[index], click);
        EndKeyboard(giveBack: true);
    }

    /// <summary>
    /// Opens the held item's menu above it — or the dock's own, on an empty dock — as a
    /// right-click there would.
    /// </summary>
    /// <remarks>
    /// The menu has the keys while it is up. Closed on nothing — Esc — they come back to the dock,
    /// on the item they were on, as Esc out of a menu anywhere goes back to what it was opened
    /// from. Closed by an entry, or by a click elsewhere, the keyboard is the dock's no longer;
    /// it goes back to the window it came from only if nothing has taken it since, as a dialog
    /// the entry opened has.
    /// </remarks>
    private void MenuFromKeys()
    {
        if (TopOf(_keyItem) is not { } at)
        {
            return;
        }

        _keyMenu = true;
        if (!ShowMenuFor(_keyItem, at, AfterKeyMenu))
        {
            _keyMenu = false;
        }
    }

    private void AfterKeyMenu(bool chosen)
    {
        if (!_keyboard || !_keyMenu)
        {
            return;
        }

        _keyMenu = false;

        var menusInFront = WindowsApi.GetForegroundWindow() == new WindowInteropHelper(_menus).Handle;

        if (!chosen && menusInFront && _keys?.TakeForeground() == true)
        {
            HoldKey(_keyItem is { } held && IndexOf(held) is var index and >= 0 ? index : DockKeys.First(_items));
            return;
        }

        EndKeyboard(giveBack: true);
    }

    /// <summary>
    /// The top middle of an item as it is drawn, in physical pixels — or of the bar, for no item.
    /// </summary>
    private NativeMethods.NativePoint? TopOf(DockItem? item)
    {
        if (PresentationSource.FromVisual(_dock) is null)
        {
            return null;
        }

        Point top;
        if (item is not null && _dock.ItemBounds(item) is { } bounds)
        {
            top = _dock.PointToScreen(new Point(bounds.Left + (bounds.Width / 2), bounds.Top));
        }
        else if (RestingBarOnScreen() is { IsEmpty: false } bar)
        {
            top = new Point(bar.Left + (bar.Width / 2), bar.Top);
        }
        else
        {
            return null;
        }

        return new NativeMethods.NativePoint { X = (int)Math.Round(top.X), Y = (int)Math.Round(top.Y) };
    }

    /// <summary>Whether a window is the keys' or the menus' — this process's windows that are never anyone's place to go back to.</summary>
    private bool IsKeysOrMenus(nint window) =>
        window != 0
        && (window == new WindowInteropHelper(_menus).Handle
            || (_keys is not null && window == new WindowInteropHelper(_keys).Handle));

    /// <summary>Turns stored pins into dock items with their icons resolved.</summary>
    private IReadOnlyList<DockItem> ResolveItems(DockSettings settings)
    {
        var items = settings.PinnedApps.Select(PinnedAppsService.ToDockItem).ToList();
        _pinnedApps.ResolveIcons(items, _iconSet);

        // A Store app's Run as administrator is slow to ask, so asked behind the dock's back and
        // set on whichever items have that app when the answer comes — the menu reads it as it
        // opens, so nothing is redrawn for it.
        PinnedAppsService.LearnRunAsAdministrator(items.SelectMany(EveryItem), (aumid, elevates) =>
            Dispatcher.BeginInvoke(() =>
            {
                foreach (var pin in _pins.SelectMany(EveryItem)
                             .Where(pin => string.Equals(pin.Aumid, aumid, StringComparison.OrdinalIgnoreCase)))
                {
                    pin.CanRunAsAdministrator = elevates;
                }
            }));

        return items;
    }

    /// <summary>
    /// Reads how full the drives on the dock are, off the dock's thread — a network drive can take
    /// seconds to answer — and sets their bars to it once read. Keeps <see cref="_driveWatch"/>
    /// running while there is a drive on the dock, and only then.
    /// </summary>
    private async void ReadDrives()
    {
        var roots = _pins.SelectMany(EveryItem)
            .Select(item => item.DriveRoot)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (roots.Count == 0)
        {
            _driveWatch.Stop();
            return;
        }

        if (!_driveWatch.IsEnabled)
        {
            _driveWatch.Start();
        }

        if (_readingDrives)
        {
            return;
        }

        _readingDrives = true;
        try
        {
            var readings = await Task.Run(() => roots.Select(root => (root, DriveSpace.UsedShare(root))).ToList());
            foreach (var (root, used) in readings)
            {
                _driveUsed[root] = used;
            }
        }
        finally
        {
            _readingDrives = false;
        }

        if (SetDriveReadings())
        {
            _dock.RefreshDrives();
        }
    }

    /// <summary>Gives each drive on the dock its last reading.</summary>
    /// <returns>Whether any changed.</returns>
    private bool SetDriveReadings()
    {
        var changed = false;
        foreach (var item in _pins.SelectMany(EveryItem))
        {
            if (item.DriveRoot is { } root)
            {
                var used = _driveUsed.GetValueOrDefault(root);
                if (item.DriveUsed != used)
                {
                    item.DriveUsed = used;
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>An item, and after a group what it holds.</summary>
    private static IEnumerable<DockItem> EveryItem(DockItem item) => item.IsGroup ? [item, .. item.Children] : [item];

    private void OnItemActivated(object? sender, (DockItem Item, DockClick Click) activation)
    {
        var (item, click) = activation;

        // The click goes on cycling the app's windows, as it did before there were previews;
        // the previews are for choosing, and close for the window the click brings up.
        _previews?.Dismiss();


        // Once the click is over, not from inside it: this runs on the button coming up, while the
        // dock still holds the mouse, and the capture let go of straight after closed a menu
        // opened here as it came up — seen on 2026-10-03, the list never appeared. A right-click's
        // menu opens on its button-up with no capture held, which is why that one never minded.
        if (item.IsOverflow)
        {
            Dispatcher.BeginInvoke(() => ShowOverflowMenu(), DispatcherPriority.Input);
            return;
        }

        Open(item, click);
    }

    // ---- groups --------------------------------------------------------------------------

    /// <summary>The group open above the dock now, or null while none is.</summary>
    private GroupFlyout? _flyout;

    /// <summary>
    /// Groups on their way down into their icons while another has opened in their place: left to
    /// land, and turned back up should the pointer come back to one before it has.
    /// </summary>
    private readonly List<GroupFlyout> _leavingGroups = [];

    /// <summary>
    /// An icon the pointer may rest on without the open group closing (<see cref="WatchGroupLeft"/>):
    /// one just let go on the dock from the group, under the pointer as it lands. Spared until
    /// the pointer is on it no longer.
    /// </summary>
    private string? _groupLeftSpared;

    /// <summary>
    /// Has the open group slide to where its place on the dock is now, after the row has changed
    /// under it, and holds the wave there afresh.
    /// </summary>
    private void FollowGroupPlace(GroupFlyout flyout)
    {
        if (_pins.FirstOrDefault(pin => pin.Id == flyout.Group.Id) is not { } group)
        {
            return;
        }

        var shown = Shown(group);
        if (GroupAnchor(shown, fromFoot: flyout.Morphs) is { } anchor)
        {
            flyout.FollowPlace(new Point(anchor.X, anchor.Y));
        }

        // The wave was held where the place was; held afresh, it goes to where it is.
        if (flyout.Morphs)
        {
            var reach = flyout.ScreenBounds;
            _dock.HoldForGroup(null);
            _dock.HoldForGroup(shown, reach.IsEmpty
                ? default
                : new Int32Rect((int)reach.Left, (int)reach.Top, (int)Math.Ceiling(reach.Width), (int)Math.Ceiling(reach.Height)));
        }
    }

    /// <summary>
    /// Closes an open group as soon as the pointer is on another icon on the dock: the group is
    /// left for the dock, as a menu is when the pointer goes on to the next.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not on the bar between icons, nor on the group's own place, nor on its card or a little
    /// round it; not while an icon is being dragged out of the group, nor once it is closing; and
    /// not on an icon just let go on the dock from the group, until the pointer has left it.
    /// </para>
    /// <para>
    /// At once, since 2026-11-30: half a second on another icon was asked for at first, and the
    /// group stayed open over the dock while the pointer went on along it. Looked for on the dock's
    /// own reading of the pointer (<see cref="DockBar.Polled"/>), every frame while its wave runs,
    /// and on a timer of its own for while it does not.
    /// </para>
    /// </remarks>
    private void WatchGroupLeft(GroupFlyout flyout)
    {
        var watch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };

        void Stop()
        {
            watch.Stop();
            _dock.Polled -= OnPolled;
        }

        void OnPolled(object? sender, EventArgs e) => Look();

        void Look()
        {
            if (!ReferenceEquals(_flyout, flyout) || !flyout.IsOpen)
            {
                Stop();
                return;
            }

            if (flyout.IsClosing || _groupDrag is not null || !NativeMethods.GetCursorPos(out var cursor))
            {
                return;
            }

            // Back on the group: on its card, a little round it, or on its own place.
            var card = flyout.CardOnScreen;
            if (!card.IsEmpty)
            {
                card.Inflate(8, 8);
            }

            if ((!card.IsEmpty && card.Contains(new Point(cursor.X, cursor.Y))) || OnGroupsPlace(flyout.Group))
            {
                return;
            }

            // On another icon — but not on one just let go there from the group, until the
            // pointer has left it.
            var under = PointerOnDockWindow() ? _dock.ItemUnderCursor() : null;
            if (_groupLeftSpared is { } spared && under?.Id != spared)
            {
                _groupLeftSpared = null;
            }

            if (under is { IsSeparator: false } && under.Id != flyout.Group.Id && under.Id != _groupLeftSpared)
            {
                // The group beside it on the dock, only once the pointer is well onto it: just
                // over the line between the two, the wave held for the next stood on that line,
                // and the least move back went over it again — the two groups trading places on
                // every wobble, seen as the new one held up and the dock jumping (2026-11-30).
                var next = AdjacentGroup(flyout, under);
                if (next is not null && !WellOnto(next, flyout.Group))
                {
                    return;
                }

                Stop();
                WaveTrace.Event($"close {flyout.Group.Id} for {under.Id}{(next is null ? "" : " (next)")}");
                flyout.Close();

                // That one opens out of its icon at once, as a click on it would open it, while
                // this one is still closing down into its own. Not at Input, below the frames:
                // with both groups moving it waited a quarter of a second for a turn (recorded
                // 2026-11-30).
                if (next is not null)
                {
                    Dispatcher.BeginInvoke(
                        () =>
                        {
                            if (_flyout is not { IsClosing: false } && _pins.Contains(next))
                            {
                                ShowGroup(next);
                            }
                        },
                        DispatcherPriority.Normal);
                }
            }
        }

        watch.Tick += (_, _) => Look();
        _dock.Polled += OnPolled;
        flyout.Closed += (_, _) => Stop();
        watch.Start();
    }

    /// <summary>
    /// The group of the dock's that <paramref name="under"/> is, when it stands right beside the
    /// open one on the dock — nothing between them, a separator included — and both open out of
    /// their icons; null otherwise.
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-11-30: the pointer gone on to it opens it at once, as the open one closes.
    /// Only beside it: the pointer on its way to one further off crosses other icons, and the
    /// group closes on the first of them. A glide of the open card over to the next group, as the
    /// window previews glide, was built first and set aside the same day; then the next group
    /// opened only once the first had landed, and that was too slow.
    /// </remarks>
    private DockItem? AdjacentGroup(GroupFlyout flyout, DockItem under)
    {
        if (!flyout.Morphs || _groupDrag is not null || !under.IsGroup
            || _pins.FirstOrDefault(pin => pin.Id == under.Id) is not { IsGroup: true } next
            || !ReferenceEquals(Shown(next), next))
        {
            return null;
        }

        var ids = _items.Select(item => item.Id).ToList();
        var open = ids.IndexOf(flyout.Group.Id);
        var other = ids.IndexOf(next.Id);
        return open >= 0 && other >= 0 && Math.Abs(open - other) == 1 ? next : null;
    }

    /// <summary>
    /// How far onto the group beside the open one the pointer must be for that one to open, as a
    /// share of its place's width, from the side the open one is on.
    /// </summary>
    private const double OntoNextGroup = 0.25;

    /// <summary>
    /// Whether the pointer is on <paramref name="next"/>'s place by at least <see cref="OntoNextGroup"/>
    /// of it, from the side <paramref name="open"/> is on; true when either place cannot be found.
    /// </summary>
    private bool WellOnto(DockItem next, DockItem open)
    {
        if (PresentationSource.FromVisual(_dock) is null || !NativeMethods.GetCursorPos(out var cursor)
            || _dock.ItemBounds(next) is not { Width: > 0 } slot
            || _dock.ItemBounds(_pins.FirstOrDefault(pin => pin.Id == open.Id) ?? open) is not { } from)
        {
            return true;
        }

        var x = _dock.PointFromScreen(new Point(cursor.X, cursor.Y)).X;
        var onto = from.Left < slot.Left ? x - slot.Left : slot.Right - x;
        return onto >= slot.Width * OntoNextGroup;
    }

    /// <summary>The open group's hold on its icon (<see cref="DockBar.FocusItem"/>).</summary>
    private int _flyoutClaim;

    /// <summary>
    /// A group closed by a press of the left button still down as it went, and when: the release
    /// of that press, landing on the group's icon, is not to open it again.
    /// </summary>
    private (string Id, long At)? _groupClickToSkip;

    /// <summary>How long a click to skip is kept for, should its release land somewhere else.</summary>
    private const long StaleSkipMs = 1500;

    /// <summary>
    /// The id of a group just made, to be opened for naming once it is on the dock; null when
    /// there is none.
    /// </summary>
    private string? _nameOnArrival;

    /// <summary>
    /// Opens the group just made, with its name selected to be typed over, once the dock shows
    /// it — after the row has taken it in, so the flyout stands over where it ends up.
    /// </summary>
    private void NameArrivedGroup()
    {
        if (_nameOnArrival is not { } id)
        {
            return;
        }

        _nameOnArrival = null;
        if (_pins.FirstOrDefault(pin => pin.Id == id && pin.IsGroup) is not { } group)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                // Still the group the dock has, and nothing else open over it.
                if (_flyout is null && _pins.Contains(group))
                {
                    ShowGroup(group, naming: true);
                }
            },
            DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// Shows the open group as the dock now has it — after a change made from one of its items'
    /// menus, say — or takes it down when the dock has it no longer.
    /// </summary>
    private void RefreshOpenGroup()
    {
        if (_flyout is not { IsOpen: true } flyout)
        {
            return;
        }

        if (_pins.FirstOrDefault(pin => pin.Id == flyout.Group.Id && pin.IsGroup) is { } group)
        {
            flyout.Refresh(group);
        }
        else
        {
            flyout.CloseNow();
        }
    }

    /// <summary>
    /// Closes the open group once the foreground has gone to a window that is not its own: a
    /// click elsewhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of Windows, a moment after whatever raised the question, and from three places: the
    /// menus' window losing the foreground, the group's own window losing it, and the foreground
    /// changing at all. The menus' window alone was listened to at first, and that missed a
    /// click elsewhere made after a click in the group — on its empty ground, say — which had
    /// passed the foreground to the group's own window, so that the menus' window had none left
    /// to lose (reported 2026-11-21).
    /// </para>
    /// <para>
    /// Not while the pointer is on the dock: a click there takes the foreground too, and is the
    /// dock's to answer — on the group's own place, by turning the group round. Answered here as
    /// well, the group began to close and the dock's answer turned it back up: the click seemed
    /// to do nothing.
    /// </para>
    /// </remarks>
    private void CloseGroupIfLeft()
    {
        if (_flyout is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                if (_flyout is not { IsOpen: true } open || PointerOnDockWindow())
                {
                    return;
                }

                // Nothing in front for a moment, between two windows: the change that follows asks again.
                var front = WindowsApi.GetForegroundWindow();
                if (front == 0 || front == OpenGroupWindow() || front == new WindowInteropHelper(_menus).Handle)
                {
                    return;
                }

                open.Close();
            },
            DispatcherPriority.Input);
    }

    /// <summary>Whether the pointer is over the dock's own window, wherever on it.</summary>
    private bool PointerOnDockWindow()
    {
        if (PresentationSource.FromVisual(this) is null || !NativeMethods.GetCursorPos(out var cursor))
        {
            return false;
        }

        var local = PointFromScreen(new Point(cursor.X, cursor.Y));
        return local.X >= 0 && local.Y >= 0 && local.X <= ActualWidth && local.Y <= ActualHeight;
    }

    /// <summary>
    /// Turns the open group round: closing — from wherever it is, part of the way up included —
    /// or, on its way down, back up, the foreground taken again for the menus' window so a click
    /// elsewhere still closes it.
    /// </summary>
    private void ToggleGroup(GroupFlyout open)
    {
        if (!open.IsClosing)
        {
            open.Close();
            return;
        }

        if (open.Reopen())
        {
            NativeMethods.SetForegroundWindow(new WindowInteropHelper(_menus).Handle);
        }
    }

    /// <summary>
    /// Whether the pointer is on a group's place on the dock — across the slot it was lifted from,
    /// at any height over the dock. Asked of the slot itself rather than of what the dock reads
    /// as under the pointer, which the moving row and the empty slot leave in doubt.
    /// </summary>
    private bool OnGroupsPlace(DockItem group)
    {
        if (PresentationSource.FromVisual(_dock) is null || !NativeMethods.GetCursorPos(out var cursor)
            || _dock.ItemBounds(_pins.FirstOrDefault(pin => pin.Id == group.Id) ?? group) is not { } slot)
        {
            return false;
        }

        var local = _dock.PointFromScreen(new Point(cursor.X, cursor.Y));
        return local.X >= slot.Left && local.X <= slot.Right;
    }

    /// <summary>Gives a group of the dock's the name typed for it.</summary>
    private void RenameGroup(string id, string name)
    {
        var settings = ContentsToSave();
        if (settings.FindPin(id) is { IsGroup: true } pin && pin.Label != name)
        {
            pin.Label = name;
            _settings.Save(settings);
        }
    }

    /// <summary>
    /// Opens a group of the dock's own above its icon: what it holds, to be clicked as the dock's
    /// own icons are (<see cref="GroupFlyout"/>).
    /// </summary>
    /// <remarks>
    /// The item is held as a menu holds its item — magnified, its name showing under the flyout —
    /// and the dock kept up while it is open. Placed above the name, where the window previews
    /// go, so nothing of the dock's is under it.
    /// </remarks>
    /// <param name="closed">Told, once it has gone, whether anything was chosen from it.</param>
    /// <param name="naming">Opened for a group just made, its title to be typed over (<see cref="GroupFlyout"/>).</param>
    private bool ShowGroup(DockItem group, Action<bool>? closed = null, bool naming = false)
    {
        WaveTrace.Event($"show {group.Id}");
        // One on its way down into its icon is left to land there while this one opens — the
        // group beside it, gone on to (WatchGroupLeft); anything else open goes at once.
        if (_flyout is { IsOpen: true, Morphs: true, IsClosing: true } leaving)
        {
            _leavingGroups.Add(leaving);
            _flyout = null;
        }
        else
        {
            _flyout?.CloseNow();
        }

        // This very group still on its way down, gone back to before it has landed: turned back up.
        if (_leavingGroups.FirstOrDefault(left => left.Group.Id == group.Id && left.IsOpen) is { } back
            && back.Reopen())
        {
            _leavingGroups.Remove(back);
            _flyout = back;
            NativeMethods.SetForegroundWindow(new WindowInteropHelper(_menus).Handle);
            KeepGroupOnTop();
            WatchGroupLeft(back);
            return true;
        }

        var shown = Shown(group);
        _previews?.Dismiss();
        HoldRevealed(true);

        // The icon lifted off the dock and opened out, unless motion is reduced — then the group
        // simply appears over it — or the group is behind the overflow item, which stays.
        var morphs = _dock.MagnificationEnabled && ReferenceEquals(shown, group);

        // One that simply appears is held magnified, without its label — the open group's title
        // says the same, right above. One lifted off the dock is not held: its place stays the
        // size the dock draws it at rest, so it closes back onto the icon as it comes back, not
        // onto one half as big again that shrinks as it shows.
        var claim = morphs ? 0 : _dock.FocusItem(shown, showLabel: false);
        _flyoutClaim = claim;
        if (GroupAnchor(shown, morphs) is not { } anchor)
        {
            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
            return false;
        }

        var flyout = new GroupFlyout(
            group,
            naming,
            canEdit: !_applied.LockItemContents,
            morphIcon: morphs ? _dock.Metrics.MaxSize : 0,
            morphReach: morphs ? _dock.WaveReach : 0,
            blurred: !_applied.SolidBar,
            overlay: _dock.OverlayOf(group.Id))
        {
            Anchor = new Point(anchor.X, anchor.Y)
        };

        // The icon goes from the dock as the card leaves its place, and comes back as it lands.
        // From lifting off to landing, the wave is held where it stood, as under window previews,
        // while the pointer is on the place or up on the open group: the place stays as it was
        // for the card to come back to.
        // The icon's shadow passes to the card as the icon lifts off the dock, and back to the
        // dock as the card lands. The card draws the very picture the dock does, under itself, so
        // the dock draws as much less of it.
        flyout.ShadowOnDock = amount => _dock.ShadowOf(group.Id, amount);
        flyout.IconShadowOnDock = () =>
            _dock.IconShadows && (_pins.FirstOrDefault(pin => pin.Id == group.Id) ?? shown).Icon is { } icon
                ? IconShadow.For(icon)
                : null;
        flyout.Lifted += (_, _) =>
        {
            _dock.HideItem(group.Id);
            var reach = flyout.ScreenBounds;
            _dock.HoldForGroup(group, reach.IsEmpty
                ? default
                : new Int32Rect((int)reach.Left, (int)reach.Top, (int)Math.Ceiling(reach.Width), (int)Math.Ceiling(reach.Height)));
        };
        // The wave was let go as the closing began (Closing, below).
        flyout.Landed += (_, _) => _dock.HideItem(group.Id, hidden: false);

        // Measured as it is drawn, at both ends of the way.
        flyout.IconOnScreen = () =>
        {
            var current = _pins.FirstOrDefault(pin => pin.Id == group.Id) ?? shown;
            // To the fraction of a pixel: the card is drawn over this, and is the icon's size by it.
            if (_dock.ItemBounds(current) is not { } bounds
                || ScreenSpace.ToScreen(_dock, bounds.TopLeft) is not { } topLeft
                || ScreenSpace.ToScreen(_dock, bounds.BottomRight) is not { } bottomRight)
            {
                return null;
            }

            return new Rect(topLeft, bottomRight);
        };

        // As it starts to close, the wave is let go, and goes to the pointer while the card comes
        // down; the card is drawn against the icon's place on every frame, so it lands on the icon
        // wherever that has taken it.
        flyout.Closing += (_, _) =>
        {
            if (_flyout is null || ReferenceEquals(_flyout, flyout))
            {
                _dock.HoldForGroup(null);
            }
        };

        // A click on the group's place that the flyout, over it, took itself.
        flyout.PlaceClicked += (_, _) => ToggleGroup(flyout);

        // A click in the group can pass the foreground to the group's own window, and a click
        // elsewhere is then heard of from it.
        flyout.Deactivated += (_, _) => CloseGroupIfLeft();

        // Should neither window of the group's have the foreground — the menus' window was
        // refused it as the group opened — a press in the group is the moment it can be had:
        // Windows gives it to the program just clicked. A click elsewhere then takes it away.
        flyout.Pressed += (_, _) =>
        {
            var menus = new WindowInteropHelper(_menus).Handle;
            var front = WindowsApi.GetForegroundWindow();
            if (menus != 0 && front != menus && front != OpenGroupWindow())
            {
                NativeMethods.SetForegroundWindow(menus);
            }
        };

        var chosen = false;

        // After the event, since the new name rebuilds the dock's items — the open group's too,
        // which then shows it (RefreshOpenGroup).
        flyout.Renamed += (_, name) =>
            Dispatcher.BeginInvoke(() => RenameGroup(group.Id, name), DispatcherPriority.Input);
        flyout.Chosen += (_, choice) =>
        {
            chosen = true;
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            Open(choice.Item, choice.Click);
        };
        flyout.MenuAsked += (_, ask) => ShowMenuFor(ask.Item, onGroup: (flyout, ask.Tile));
        flyout.DragOut += (_, drag) =>
        {
            chosen = true;
            BeginDragOutOfGroup(drag.Item, flyout.Group, drag.Bounds, flyout);
        };
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_flyout, flyout))
            {
                _flyout = null;
            }

            _leavingGroups.Remove(flyout);
            if (morphs)
            {
                _dock.HideItem(group.Id, hidden: false);
                _dock.ShadowOf(group.Id, 1);

                // Not the wave held for the group that opened as this one went down.
                if (_flyout is null)
                {
                    _dock.HoldForGroup(null);
                }
            }

            // Closed by a press still going on — a click elsewhere taken by the group itself, when
            // it closes on one — whose release is not to open it again.
            var button = SystemParameters.SwapButtons ? 0x02 : 0x01;
            _groupClickToSkip = WindowsApi.GetAsyncKeyState(button) < 0
                ? (group.Id, Environment.TickCount64)
                : null;

            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
            closed?.Invoke(chosen);
        };

        _flyout = flyout;
        _menus.ShowPopup(flyout.Popup, anchor.X, anchor.Y);
        KeepGroupOnTop();
        WatchGroupLeft(flyout);

        // It stays open by itself until a click elsewhere takes the foreground from the menus'
        // window; should that window not have got it, it closes on such a click itself instead.
        if (flyout.Morphs)
        {
            Dispatcher.BeginInvoke(
                () =>
                {
                    // Asked of Windows, not of WPF, whose word on it comes by message and may not
                    // have come yet; and once everything else on hand is done.
                    var menus = new WindowInteropHelper(_menus).Handle;
                    if (flyout.IsOpen && menus != 0 && WindowsApi.GetForegroundWindow() != menus)
                    {
                        flyout.CloseOnClickElsewhere();
                    }
                },
                DispatcherPriority.ApplicationIdle);
        }

        return true;
    }

    /// <summary>
    /// Where an open group stands, in physical pixels: centred over its icon as the wave holds
    /// it, right above the magnified icon (<see cref="DockBar.HeldIconTop"/>), its label not showing
    /// — or, for one that opens out of the icon, from the icon's foot, its room kept under the card.
    /// </summary>
    private NativeMethods.NativePoint? GroupAnchor(DockItem item, bool fromFoot = false)
    {
        if (PresentationSource.FromVisual(_dock) is null)
        {
            return null;
        }

        if ((fromFoot ? _dock.RestingCentreX(item) : _dock.HeldCentreX(item)) is not { } centre)
        {
            return TopOf(item);
        }

        var anchor = _dock.PointToScreen(new Point(centre, fromFoot ? _dock.IconFoot : _dock.HeldIconTop));
        return new NativeMethods.NativePoint { X = (int)Math.Round(anchor.X), Y = (int)Math.Floor(anchor.Y) };
    }

    /// <summary>The group on the dock holding an item, or null for an item on the dock itself.</summary>
    private DockItem? GroupHolding(DockItem item) =>
        _pins.FirstOrDefault(pin => pin.IsGroup && pin.Children.Any(child => child.Id == item.Id));

    /// <summary>Opens Windows' Colors settings, where its light and dark mode is chosen.</summary>
    private static void OpenColorSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:colors")
            {
                UseShellExecute = true
            });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Nothing to open it with; the switch itself still works.
        }
    }

    /// <summary>
    /// The item's menu's entries for groups: into one of the dock's groups, or into a new one
    /// in its place, for an item on the dock; out onto the dock beside its group, for one in a
    /// group. Nothing for what a group cannot hold — a group, a separator, the light and dark switch, the weather.
    /// </summary>
    private IEnumerable<MenuItem> GroupEntries(DockItem item, DockItem? holder)
    {
        if (holder is not null)
        {
            yield return RoomFor(_pins.Count) > 0
                ? MenuHost.Item(Localizer.Get("Menu.MoveOutOfGroup"), MenuGlyph.MoveOutOfGroup, () => MoveOutOfGroup(item))
                : MenuHost.Note(Localizer.Get("Menu.MoveOutOfGroup.Full"), MenuGlyph.MoveOutOfGroup);
            yield break;
        }

        if (!PinnedAppsService.CanGoInGroup(item))
        {
            yield break;
        }

        var into = new MenuEntry
        {
            Header = Localizer.Get("Menu.MoveToGroup"),
            Icon = MenuIcons.Glyph(MenuGlyph.MoveToGroup)
        };

        foreach (var group in _pins.Where(pin => pin.IsGroup))
        {
            var id = group.Id;
            var entry = MenuHost.Item(group.Label, MenuIcons.Picture(group.Icon), () => MoveToGroup(item, id));
            entry.Header = new TextBlock { Text = group.Label };
            System.Windows.Automation.AutomationProperties.SetName(entry, group.Label);
            into.Items.Add(entry);
        }

        if (into.Items.Count > 0)
        {
            into.Items.Add(new Separator());
        }

        into.Items.Add(MenuHost.Item(
            Localizer.Get("Menu.NewGroup"), MenuGlyph.NewGroup, () => MoveToGroup(item, groupId: null)));

        yield return into;
    }

    /// <summary>
    /// Moves an item from the dock into one of its groups, at the end — or, for no group, into a
    /// new group that takes its place on the dock.
    /// </summary>
    private void MoveToGroup(DockItem item, string? groupId)
    {
        var settings = ContentsToSave();
        if (settings.FindPin(item.Id) is not { } pin || !PinnedAppsService.CanGoInGroup(pin))
        {
            return;
        }

        if (groupId is null)
        {
            // Only an item on the dock itself becomes a new group, in its place.
            var index = settings.PinnedApps.IndexOf(pin);
            if (index < 0)
            {
                return;
            }

            var group = DockPresets.CreateGroup([pin]);
            group.Label = DockPresets.NextGroupLabel(settings.EveryPin());
            group.AddedAt = DateTimeOffset.UtcNow;
            settings.PinnedApps[index] = group;
            _nameOnArrival = group.Id;
        }
        else
        {
            // From the dock, or from another group.
            if (settings.PinnedApps.Find(candidate => candidate.Id == groupId && candidate.IsGroup) is not { } group
                || ReferenceEquals(settings.GroupOf(item.Id), group))
            {
                return;
            }

            settings.RemovePin(item.Id);
            (group.Items ??= []).Add(pin);
        }

        _settings.Save(settings);
    }

    /// <summary>Puts an item of a group at another place in it, by dragging it there in the open group.</summary>
    private void SortInGroup(string groupId, string itemId, int index)
    {
        var settings = ContentsToSave();
        if (settings.PinnedApps.Find(candidate => candidate.Id == groupId && candidate.IsGroup) is not { Items: { } items }
            || items.FindIndex(pin => pin.Id == itemId) is not (>= 0 and var from)
            || from == index)
        {
            return;
        }

        var pin = items[from];
        items.RemoveAt(from);
        items.Insert(Math.Clamp(index, 0, items.Count), pin);
        _settings.Save(settings);
    }

    /// <summary>Moves an item out of its group onto the dock: at <paramref name="at"/>, or just after the group.</summary>
    private void MoveOutOfGroup(DockItem item, int? at = null)
    {
        var settings = ContentsToSave();
        if (settings.GroupOf(item.Id) is not { Items: { } items } group
            || items.Find(pin => pin.Id == item.Id) is not { } pin)
        {
            return;
        }

        if (RoomFor(_pins.Count) <= 0)
        {
            MessageBox.Show(FullNotice, "ArtDock", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        items.Remove(pin);
        var index = at is { } chosen
            ? Math.Clamp(chosen, 0, settings.PinnedApps.Count)
            : settings.PinnedApps.IndexOf(group) + 1;
        settings.PinnedApps.Insert(index, pin);
        _settings.Save(settings);
    }

    // ---- dragging out of a group -------------------------------------------------------

    /// <summary>An item being dragged out of an open group, while one is.</summary>
    private sealed class GroupDrag(DockItem item, DockItem group, Rect bounds, GroupFlyout? flyout)
    {
        public DockItem Item { get; } = item;

        public DockItem Group { get; } = group;

        /// <summary>The group, open over the dock for the length of the drag.</summary>
        public GroupFlyout? Flyout { get; } = flyout;

        /// <summary>Where the group stood open and an icon round it, in device pixels: letting go inside puts the item back.</summary>
        public Rect Bounds { get; } = bounds;

        /// <summary>The preview of it on the dock, kept as one list so the dock moves it rather than rebuilding it.</summary>
        public IReadOnlyList<DockItem> Ghosts { get; } = [item];

        /// <summary>Where it stands: on the dock, lifted clear of it, or far enough off to be removed.</summary>
        public DragOffState State { get; set; } = DragOffState.Lifted;

        /// <summary>Another group whose middle it is over, which letting go puts it in.</summary>
        public DockItem? Into { get; set; }

        /// <summary>Where on the dock letting go puts it, or null where it would not go on the dock.</summary>
        public int? Slot { get; set; }

        /// <summary>Whether the dock's window has the mouse for it, so its moves come by input.</summary>
        public bool Captured { get; set; }

        /// <summary>
        /// Looks in on the drag a few times a second: for Escape, for a button let go of unseen,
        /// for the wave having lain down under a pointer at rest — and follows the pointer itself
        /// only if the capture was lost.
        /// </summary>
        public DispatcherTimer? Watch { get; set; }
    }

    private GroupDrag? _groupDrag;

    /// <summary>How far round the open group, in icons, letting go of an item dragged out of it puts it back.</summary>
    private const double KeepAroundGroup = 2;

    /// <summary>
    /// Carries an item out of the group it was pulled from, under the pointer, as an icon pulled
    /// off the dock is carried: let go on the dock and it goes there, at the gap that opens for
    /// it; on another group's middle, into that group; far enough from both the dock and the group
    /// that <i>Remove</i> shows, out of the group altogether; and anywhere else — the group's own
    /// place included — back where it was. The group stays open throughout, and after, unless the
    /// item has gone onto the dock or into another group.
    /// </summary>
    private void BeginDragOutOfGroup(DockItem item, DockItem group, Rect bounds, GroupFlyout? flyout = null)
    {
        EndGroupDrag(cancel: true);
        if (_applied.LockItemContents || _chrome is not { } chrome)
        {
            return;
        }

        // The group's place, and two icons' width round it: inside, letting go puts the item back,
        // so a drag that wanders out of the group on its way to the dock does not remove it, and
        // Remove takes a clear pull away from the group.
        var scale = MonitorDpi.ScaleForWindow(chrome.Hwnd);
        var keep = bounds;
        if (!keep.IsEmpty)
        {
            keep.Inflate(_dock.Metrics.BaseSize * scale * KeepAroundGroup, _dock.Metrics.BaseSize * scale * KeepAroundGroup);
        }

        var drag = new GroupDrag(item, group, keep, flyout);
        // The wave frozen as it stands until the item is let go of: not flattened, as it is for
        // files brought from outside, nor following the pointer (DockBar.FreezeWave).
        _groupDrag = drag;
        HoldRevealed(true);
        _dock.FreezeWave = true;

        _lifted?.Dispose();
        _lifted = new LiftedIconWindow(item, _dock.Metrics.MaxSize, _dock.LabelLettering, scale, _dock.OverlayOf(group.Id));

        // Moved by the mouse's own moves, the dock's window holding the mouse for the length of the
        // drag — as an icon pulled off the dock is, and never by a frame clock. For two rounds on
        // 2026-11-21 it was moved from CompositionTarget.Rendering, which is what CompositorClock
        // was written to avoid: each move has WPF draw again and raise Rendering again a
        // millisecond later, so frames came in bursts with long waits between, and the sheet under
        // the bar — kept in step with the icons by counting frames — fell out of step with them
        // whenever the dock moved during the drag: the bar's background standing still for a
        // tenth of a second and jumping, under icons that eased smoothly inside it.
        // The group stays open through the drag now, so nothing takes the capture back as its
        // closing once did; should something, the watch below follows the pointer instead.
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetCapture(hwnd);
        drag.Captured = NativeMethods.GetCapture() == hwnd;

        drag.Watch = new DispatcherTimer(
            TimeSpan.FromMilliseconds(30), DispatcherPriority.Normal, (_, _) => WatchGroupDrag(), Dispatcher);

        UpdateGroupDrag();
    }

    /// <summary>
    /// Looks in on a drag out of a group between the mouse's moves: Escape calls it off, a button
    /// up that was never seen ends it, and a pointer at rest still has the dock answer it — the
    /// gap opening once the wave has lain down.
    /// </summary>
    private void WatchGroupDrag()
    {
        if (_groupDrag is null)
        {
            return;
        }

        var button = SystemParameters.SwapButtons ? 0x02 : 0x01;
        if (WindowsApi.GetAsyncKeyState(0x1B) < 0)
        {
            EndGroupDrag(cancel: true);
        }
        else if (WindowsApi.GetAsyncKeyState(button) >= 0)
        {
            EndGroupDrag(cancel: false);
        }
        else
        {
            UpdateGroupDrag();
        }
    }

    /// <summary>Follows the pointer: the icon under it, and what letting go there would do shown on the dock.</summary>
    private void UpdateGroupDrag()
    {
        if (_groupDrag is not { } drag || !NativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }

        _lifted?.Follow(cursor.X, cursor.Y);
        var point = new Point(cursor.X, cursor.Y);

        // On the dock inside its space. Armed only well clear of both the group and the dock — as
        // far from the dock as an icon dragged off it has to go, three icons — and lifted between,
        // where letting go puts it back.
        var beyond = _dock.DistanceBeyond(point);
        drag.Into = null;
        drag.Slot = null;
        // On the dock from inside its space, and off it again only a quarter of an icon clear of it:
        // a hand resting at the dock's edge flipped between the two, the preview opening and
        // closing under it and the dock's width with it, frame by frame.
        var wasOnBar = drag.State == DragOffState.OnBar;
        var offAt = wasOnBar ? _dock.Metrics.BaseSize / 4 : 0;
        drag.State = double.IsNaN(beyond) ? DragOffState.Lifted
            : beyond < offAt ? DragOffState.OnBar
            : drag.Bounds.Contains(point) || beyond < _dock.Metrics.BaseSize * 3 ? DragOffState.Lifted
            : DragOffState.Armed;

        // The wave is frozen for the whole drag (BeginDragOutOfGroup), so the gap for the item
        // opens the moment it is on the dock and closes the moment it is off: one slot's worth of
        // change either way, and nothing else of the dock moving.
        var onBar = drag.State == DragOffState.OnBar;
        string? notice = null;
        if (onBar && _dock.DropGroupAt(point) is { } over)
        {
            // Over a group's middle: it opens to take the item — the one it came from as well,
            // where letting go leaves it be. The row holds still under it, the preview kept where
            // it was and not drawn: taken away, the gap closing would slide the group from under
            // the pointer, the preview would come back beside it, and the two would trade places
            // on every frame.
            drag.Into = over;
            _dock.ShowDropInto(over);
        }
        else if (onBar)
        {
            _dock.ShowDropInto(null);
            if (RoomFor(_pins.Count) <= 0)
            {
                _dock.ClearGhosts();
                notice = FullNotice;
            }
            else
            {
                _dock.ShowGhosts(drag.Ghosts, point);
                drag.Slot = _dock.GhostDropIndex;
            }
        }
        else
        {
            _dock.ShowDropInto(null);
            _dock.ClearGhosts();
        }

        _dock.ShowDropNotice(notice);
        _lifted?.SetArmed(drag.State == DragOffState.Armed);

        // Over the group it came from, sorted among the others there; anywhere else, its place
        // there kept for it as it was.
        drag.Flyout?.SortAt(drag.State == DragOffState.Lifted ? point : null);

    }

    /// <summary>Lets go of the item dragged out of a group, doing what letting go there does — or nothing, when <paramref name="cancel"/>.</summary>
    private void EndGroupDrag(bool cancel)
    {
        if (_groupDrag is not { } drag)
        {
            return;
        }

        _groupDrag = null;
        drag.Watch?.Stop();

        // After the drag is no longer current, so the capture going is not taken for its loss.
        if (NativeMethods.GetCapture() == new WindowInteropHelper(this).Handle)
        {
            NativeMethods.ReleaseCapture();
        }

        // Let go on the dock, the preview there is landed, as the item goes in (LandGhosts); taken
        // down otherwise.
        var landing = !cancel && drag.State != DragOffState.Armed && drag.Slot is not null
            && !(drag.Into is { } other && other.Id != drag.Group.Id);
        _dock.ShowDropInto(null);
        if (!landing)
        {
            _dock.ClearGhosts();
        }

        _dock.ShowDropNotice(null);
        _dock.FreezeWave = false;
        HoldRevealed(false);

        // The group, still open, takes its tile back and closes on a click elsewhere again — the
        // tile once the icon has flown back into it, when it is let go of short of anywhere.
        var flyout = drag.Flyout is { IsOpen: true } open ? open : null;
        var goesSomewhere = !cancel
            && (drag.State == DragOffState.Armed
                || drag.Slot is not null
                || (drag.Into is { } elsewhere && elsewhere.Id != drag.Group.Id));
        var flies = !goesSomewhere && flyout is not null && _lifted is not null;

        // Called off, it goes back to where it was in the group; let go over the group, it stays
        // where sorting put it, kept once it has flown into its tile there.
        if (cancel)
        {
            flyout?.SortAt(null);
        }
        else if (!goesSomewhere)
        {
            // Let go while the group scrolled under it, it is sorted where it was let go.
            flyout?.SortNow();
        }

        var sortedTo = goesSomewhere ? null : flyout?.SortedTo;
        flyout?.EndDrag(tileBack: !flies);

        if (flies && flyout is not null && _lifted is { } homing)
        {
            // Back into its tile, as an icon let go of short of Remove flies back into its place
            // on the dock — not gone from under the pointer, and the tile back at once.
            // Over the group all the way: kept on top of it as the carried icon was (KeepGroupOnTop).
            _lifted = null;
            _homing = homing;
            homing.FlyHome(
                () => flyout.HomingIconOnScreen,
                () =>
                {
                    flyout.TileHome();
                    if (ReferenceEquals(_homing, homing))
                    {
                        _homing = null;
                    }

                    // Saved once it has landed: saving rebuilds the open group, and the tile it
                    // was flying into with it.
                    if (sortedTo is { } to)
                    {
                        SortInGroup(drag.Group.Id, drag.Item.Id, to);
                    }
                });
            KeepGroupOnTop();
            return;
        }

        if (sortedTo is { } placed)
        {
            SortInGroup(drag.Group.Id, drag.Item.Id, placed);
        }

        if (!cancel && drag.State == DragOffState.Armed)
        {
            // Out of the group, which stays open with what is left in it (RefreshOpenGroup).
            _lifted?.Vanish();
            _lifted = null;
            OnItemUnpinned(this, drag.Item);
            return;
        }

        _lifted?.Dispose();
        _lifted = null;

        // Into another group, or onto the dock: this one closes back into its icon, as the row
        // moves under it — the card follows its icon wherever the row takes it. Taken down at
        // once, it blinked out (reported 2026-11-21).
        if (!cancel && drag.Into is { } into && into.Id != drag.Group.Id)
        {
            flyout?.Close();
            MoveToGroup(drag.Item, into.Id);
        }
        else if (!cancel && drag.Slot is { } slot)
        {
            // Onto the dock, where the group stays open over its place — wherever the row has
            // put that now — for more to come out of it; the icon just let go on the dock does not
            // count as the pointer going on to another (WatchGroupLeft).
            _dock.LandGhosts(() => MoveOutOfGroup(drag.Item, slot));
            if (flyout is { IsOpen: true, IsClosing: false } stays)
            {
                _groupLeftSpared = drag.Item.Id;
                FollowGroupPlace(stays);
            }
        }
        else if (flyout is null && _pins.FirstOrDefault(pin => pin.Id == drag.Group.Id) is { } group)
        {
            // Back where it was, and the group open again to show it, if it had gone.
            Dispatcher.BeginInvoke(() => ShowGroup(group), DispatcherPriority.Input);
        }
    }

    /// <summary>Puts an icon dragged along the dock and let go on a group into that group.</summary>
    private void OnDroppedIntoGroup(object? sender, (DockItem Item, DockItem Group) drop)
    {
        if (!_applied.LockItemContents)
        {
            MoveToGroup(drop.Item, drop.Group.Id);
        }
    }

    /// <summary>
    /// Whether the window previews may be up: the dock settled on screen, and nothing else — a
    /// menu, a dialog's hold on an item, the keyboard — in charge of it.
    /// </summary>
    /// <remarks>
    /// Not while a group is open: the previews of an icon beside it opened under the open group,
    /// over the dock and behind the card.
    /// </remarks>
    private bool PreviewsAllowed() =>
        !_closed && IsSettled && !_keyboard && !_dock.IsHoldingLabel && _flyout is not { IsOpen: true }
        && _fan is not { IsOpen: true };

    /// <summary>
    /// Where an item's window previews go: over the icon as the wave holds it, above the dock's
    /// hover zone, on the dock's display — all in physical pixels, and for a dock still sliding
    /// up, where it will be once it has.
    /// </summary>
    private PreviewPlace? PreviewPlaceFor(DockItem item)
    {
        if (_chrome is null || PresentationSource.FromVisual(_dock) is null || _workArea.IsEmpty
            || _dock.HeldCentreX(item) is not { } centre)
        {
            return null;
        }

        var anchor = _dock.PointToScreen(new Point(centre, _dock.HoverTop));
        var floor = _dock.PointToScreen(new Point(centre, _dock.PreviewFloor));
        var lift = _shownTop is { } shown && NativeMethods.GetWindowRect(_chrome.Hwnd, out var actual)
            ? shown - actual.Top
            : 0;

        var work = new Int32Rect(
            (int)Math.Round(_workArea.X),
            (int)Math.Round(_workArea.Y),
            (int)Math.Round(_workArea.Width),
            (int)Math.Round(_workArea.Height));

        return new PreviewPlace(
            work,
            MonitorDpi.ScaleForWindow(_chrome.Hwnd),
            (int)Math.Round(anchor.X),
            (int)Math.Floor(floor.Y) + lift,
            (int)Math.Floor(anchor.Y) + lift);
    }

    /// <summary>
    /// Click behaviour: raise the app if it already has a window, otherwise start it.
    /// Clicking an app that is already in front moves to its next window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A folder's windows are the File Explorer windows showing it, in any of their tabs (see
    /// <see cref="DockItem.RunningTarget"/>), so a click on a folder goes to one of those, on the
    /// folder's tab, and opens the folder when none shows it.
    /// </para>
    /// <para>
    /// Shift or the middle button start it again whatever it has open (<see cref="DockClick.NewWindow"/>),
    /// as the taskbar does — what a second copy makes of that is the program's: most open a
    /// window, some bring forward the one they have. Ctrl+Shift starts it as administrator, but
    /// only where a click would start it at all: with a window open it brings that forward, as a
    /// pin ticked to run as administrator does, so it never puts a second copy beside the first.
    /// On anything Windows cannot elevate it is a plain click.
    /// </para>
    /// </remarks>
    /// <returns>True when a window was raised or something was started.</returns>
    private bool Open(DockItem item, DockClick click = DockClick.Open)
    {
        // Opened above itself, once whatever asked — a click, a key, a menu — is over: a popup
        // opened while the dock still holds the mouse would lose it as the capture is let go.
        if (item.IsGroup)
        {
            // The click that has just closed it, carried on to its icon, is not a new one: it would
            // open it all over again. Only that click — the next is a click like any other.
            if (_groupClickToSkip is { } skip && skip.Id == item.Id)
            {
                _groupClickToSkip = null;
                if (Environment.TickCount64 - skip.At < StaleSkipMs)
                {
                    return true;
                }
            }

            // Its own icon clicked while it is open closes it, as the taskbar's buttons close what
            // they opened; clicked while it is on its way down, it comes back up.
            if (_flyout is { IsOpen: true } open && open.Group.Id == item.Id)
            {
                ToggleGroup(open);
                return true;
            }

            // One that opens out of its icon stays open by itself and needs nothing of the mouse,
            // so it opens there and then; one that closes on a click elsewhere waits for the dock
            // to let the mouse go, or it would lose it.
            if (_dock.MagnificationEnabled)
            {
                ShowGroup(item);
            }
            else
            {
                Dispatcher.BeginInvoke(() => ShowGroup(item), DispatcherPriority.Input);
            }

            return true;
        }

        // The weather opens the Widgets board, and a click with the board open puts it away, as
        // the taskbar's button does. Open as the weather was pressed and gone by now, it has put
        // itself away, and the click does nothing more.
        if (DockCommands.IsWeather(item.ShellTarget))
        {
            var wasOpen = _widgetsOpenAtPress;
            _widgetsOpenAtPress = false;
            if (WidgetsBoard.IsOpen())
            {
                _ = Task.Run(WidgetsBoard.Close);
                return true;
            }

            if (wasOpen)
            {
                return true;
            }
        }

        // ArtDock itself, pinned: it is this, running already, so its settings open instead.
        if (DockCommands.IsThisDock(item.TargetPath, item.Aumid))
        {
            SettingsRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }

        if (click != DockClick.NewWindow)
        {
            var window = _runningApps.NextWindow(item.RunningTarget);
            if (window != 0 && Raise(window, item.RunningTarget))
            {
                return true;
            }
        }

        // Still closing — its window gone, its process not — so a copy started now would meet
        // the one on its way out: Rider's lock, measured, stopped the new copy with an error.
        // So the click waits for it, and is then taken again, which launches or, if a window
        // has come back meanwhile, raises it. It bounces now, so the click is seen to count;
        // more clicks while it waits do nothing, as the taskbar does nothing.
        if (_waitingToOpen.ContainsKey(item.Id))
        {
            return true;
        }

        // An item behind the overflow item flashes that, which is where it is on the dock.
        var id = item.Id;
        if (_runningApps.WhenClosed(item.RunningTarget, () => Dispatcher.BeginInvoke(() => OpenWhenClosed(id))))
        {
            _waitingToOpen[id] = click;
            _dock.FlashItem(Shown(item));
            return true;
        }

        // A file set to open with apps of the user's choosing: with one, it opens with that, and
        // with more they are offered round its icon to choose from — once the dock has let the
        // mouse go, which the fan would otherwise lose, as an open group would (ShowGroup). An app
        // that cannot be started any more leaves the file to the one Windows opens it with.
        if (item.OpensDocument is { } document
            && OpenWithApps.Effective(item.OpenWith, System.IO.Path.GetExtension(document)) is { Count: > 0 } apps)
        {
            if (apps.Count > 1)
            {
                var fromKeys = _keyboard;
                Dispatcher.BeginInvoke(() => ShowOpenWith(item, document, fromKeys), DispatcherPriority.Input);
                return true;
            }

            if (OpenWithApps.Open(document, apps[0]))
            {
                _dock.FlashItem(Shown(item));
                return true;
            }
        }

        // Flash only on a real launch. Raising a window that was already open is not
        // something the dock needs to announce — and macOS does not bounce for it either.
        var launched = click == DockClick.AsAdministrator && item.CanRunAsAdministrator
            ? AppLauncher.Launch(item, asAdministrator: true)
            : AppLauncher.Launch(item);

        if (launched)
        {
            // The light and dark switch answers with its picture changing instead.
            if (!DockCommands.IsThemeSwitch(item.ShellTarget))
            {
                _dock.FlashItem(Shown(item));
            }

            return true;
        }

        return false;
    }

    /// <summary>The apps a file opens with, up round its icon to choose from, or null (<see cref="ShowOpenWith"/>).</summary>
    private OpenWithFan? _fan;

    /// <summary>
    /// Offers the apps a file is set to open with round its icon, as a half circle of buttons over
    /// it (<see cref="OpenWithFan"/>), and opens the file with the one chosen.
    /// </summary>
    /// <remarks>
    /// The icon is held as an open group's is — magnified, its label not showing, the name over
    /// the fan saying the same — and the dock kept up while the fan is out. For a file in a group,
    /// or behind the overflow item, the fan stands over that.
    /// </remarks>
    /// <param name="item">The file's item.</param>
    /// <param name="document">The file.</param>
    /// <param name="fromKeys">Whether the dock was being used from the keyboard, when the fan's name follows the keys from the start.</param>
    private void ShowOpenWith(DockItem item, string document, bool fromKeys)
    {
        if (_closed)
        {
            return;
        }

        _fan?.CloseNow();
        var shown = GroupHolding(item) is { } group ? Shown(group) : Shown(item);
        var magnified = _dock.MagnificationEnabled;
        var iconSize = magnified ? _dock.Metrics.MaxSize : _dock.Metrics.BaseSize;
        var extension = System.IO.Path.GetExtension(document);

        // As they stand: Windows' own read from Windows now, and once.
        var apps = OpenWithApps.Effective(item.OpenWith, extension);
        if (apps.Count == 0)
        {
            return;
        }

        if (PresentationSource.FromVisual(_dock) is null
            || (magnified ? _dock.HeldCentreX(shown) : _dock.RestingCentreX(shown)) is not { } centre)
        {
            // Nowhere to put it: the first app, as a click on a file set to only that one opens it.
            if (OpenWithApps.Open(document, apps[0]))
            {
                _dock.FlashItem(shown);
            }

            return;
        }

        // The buttons stand clear of the bar: its top, from the icon's middle.
        var floor = _dock.RestingBarRect.Top - (_dock.IconFoot - (iconSize / 2));
        var fan = new OpenWithFan(
            [.. apps.Select(app => (app, OpenWithApps.IconOf(app, extension)))],
            iconSize,
            animate: magnified,
            fromKeys,
            floor);

        _previews?.Dismiss();
        HoldRevealed(true);
        var claim = _dock.FocusItem(shown, showLabel: false);

        // Its foot, under the middle of the icon as the dock holds it.
        var foot = _dock.PointToScreen(new Point(centre, _dock.IconFoot - (iconSize / 2) + fan.BelowMiddle));

        fan.Chosen += (_, app) =>
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            if (OpenWithApps.Open(document, app))
            {
                _dock.FlashItem(shown);
            }
        };
        fan.Closed += (_, _) =>
        {
            if (ReferenceEquals(_fan, fan))
            {
                _fan = null;
            }

            _dock.ReleaseFocus(claim);
            HoldRevealed(false);
        };

        _fan = fan;
        _menus.ShowPopup(fan.Popup, (int)Math.Round(foot.X), (int)Math.Round(foot.Y));
    }

    /// <summary>
    /// The items whose click is waiting for their program to finish closing, by id, with what
    /// the click asked for.
    /// </summary>
    private readonly Dictionary<string, DockClick> _waitingToOpen = [];

    /// <summary>Whether the Widgets board was open when the weather item was last pressed.</summary>
    private bool _widgetsOpenAtPress;

    /// <summary>
    /// Takes a held click again, once its program has finished closing — on the item as it is
    /// now, found by id: the items may have been rebuilt meanwhile, and the pin taken off.
    /// </summary>
    private void OpenWhenClosed(string id)
    {
        if (!_waitingToOpen.Remove(id, out var click) || _closed
            || _pins.FirstOrDefault(candidate => candidate.Id == id) is not { IsLaunchable: true } item)
        {
            return;
        }

        Open(item, click);
    }

    /// <summary>
    /// Starts an item's program as administrator, from its menu, which offers it only while the
    /// program is not open. Flashes as <see cref="Open"/> does, and not when Windows was told no.
    /// </summary>
    private void OpenAsAdministrator(DockItem item)
    {
        if (DockCommands.IsThisDock(item.TargetPath, item.Aumid))
        {
            SettingsRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (AppLauncher.Launch(item, asAdministrator: true))
        {
            _dock.FlashItem(item);
        }
    }

    /// <summary>
    /// Brings forward a window of a pinned target's — a folder's on the tab showing it, which may
    /// be behind another (<see cref="ExplorerWindows.Activate"/>).
    /// </summary>
    private bool Raise(nint window, RunningTarget? target) =>
        _runningApps.TabShowing(window, target) is { } tab
            ? ExplorerWindows.Activate(tab, Dispatcher)
            : AppLauncher.Activate(window);

    /// <summary>Persists a drag that moved an icon to a new position.</summary>
    private void OnItemReordered(object? sender, (int From, int To) move)
    {
        // A running app that is not pinned: let go among the pins, before the divider, it is pinned
        // there, as on a Mac; among the other running apps, it is moved among them — their order
        // is the dock's own, kept while the dock runs, and nothing is saved.
        if (move.From >= 0 && move.From < _items.Count && _items[move.From] is { IsUnpinned: true } dragged)
        {
            var firstUnpinned = _items.ToList().FindIndex(item => item is { IsUnpinned: true, IsSeparator: false });
            if (move.To < firstUnpinned)
            {
                KeepInDock(dragged, move.To);
            }
            else
            {
                ReorderUnpinned(dragged, move.To);
            }

            return;
        }

        var settings = ContentsToSave();
        if (move.From < 0 || move.From >= settings.PinnedApps.Count)
        {
            return;
        }

        var pin = settings.PinnedApps[move.From];
        settings.PinnedApps.RemoveAt(move.From);
        settings.PinnedApps.Insert(Math.Clamp(move.To, 0, settings.PinnedApps.Count), pin);

        _settings.Save(settings);
    }

    /// <summary>The icon pulled off the dock, carried under the pointer; null while none is.</summary>
    private LiftedIconWindow? _lifted;

    /// <summary>An icon let go of out of a group, flying back into its tile; kept over the group meanwhile.</summary>
    private LiftedIconWindow? _homing;

    /// <summary>
    /// Carries a dragged icon under the pointer once it is off the dock, with <i>Remove</i> over it
    /// once letting go will take it off, and puts it away when it comes back.
    /// </summary>
    private void OnDragOffChanged(object? sender, (DockItem Item, DragOffState State) change)
    {
        if (change.State == DragOffState.OnBar)
        {
            _lifted?.Dispose();
            _lifted = null;
            return;
        }

        if (_lifted is null && _chrome is { } chrome)
        {
            // An icon still flying home from the last drag lands at once.
            _flying?.Dispose();
            _flying = null;

            // As big as the dock's magnified icon, in the dock's display's pixels.
            _lifted = new LiftedIconWindow(
                change.Item, _dock.Metrics.MaxSize, _dock.LabelLettering, MonitorDpi.ScaleForWindow(chrome.Hwnd), _dock.OverlayOf(change.Item.Id));
            if (NativeMethods.GetCursorPos(out var cursor))
            {
                _lifted.Follow(cursor.X, cursor.Y);
            }
        }

        _lifted?.SetArmed(change.State == DragOffState.Armed);
    }

    /// <summary>An icon let go of short of <i>Remove</i>, flying home to its slot; null while none is.</summary>
    private LiftedIconWindow? _flying;

    /// <summary>
    /// Flies an icon let go of short of <i>Remove</i> home to its slot, as the macOS dock does,
    /// and shows the dock's own once it is there.
    /// </summary>
    private void OnDroppedBack(object? sender, DockItem item)
    {
        _flying?.Dispose();
        _flying = _lifted;
        _lifted = null;

        if (_flying is not { } flying)
        {
            _dock.Land();
            return;
        }

        flying.FlyHome(
            () => _dock.LandingRect() is { } rect && PresentationSource.FromVisual(_dock) is not null
                ? new Rect(_dock.PointToScreen(rect.TopLeft), _dock.PointToScreen(rect.BottomRight))
                : null,
            () =>
            {
                _dock.Land();
                if (ReferenceEquals(_flying, flying))
                {
                    _flying = null;
                }
            });
    }

    /// <summary>Takes an icon off the dock that was pulled far enough from it that <i>Remove</i> showed, and let go.</summary>
    private void OnDraggedOff(object? sender, DockItem item)
    {
        _lifted?.Vanish();
        _lifted = null;

        // A group holding something asks whether that goes with it or stays on the dock, as the
        // menu's Remove does, once the drag is over.
        if (item is { IsGroup: true, Children.Count: > 0 })
        {
            Dispatcher.BeginInvoke(() => ConfirmRemove(item), DispatcherPriority.Input);
            return;
        }

        OnItemUnpinned(this, item);
    }

    /// <summary>Persists an icon removed from the dock's own menu, or dragged off it.</summary>
    private void OnItemUnpinned(object? sender, DockItem item)
    {
        var settings = ContentsToSave();
        if (settings.RemovePin(item.Id))
        {
            _settings.Save(settings);
        }
    }

    private void OnRunningAppsChanged(object? sender, EventArgs e) => RefreshRunningState();

    private void RefreshRunningState()
    {
        // First, so the running apps' own dots below are of the windows counted for them now.
        RefreshRunningApps();

        var changed = false;
        foreach (var item in _pins.SelectMany(pin => pin.IsGroup ? pin.Children : [pin]).Concat(_unpinned))
        {
            var running = _runningApps.IsRunning(item.RunningTarget);
            var elevated = running && _runningApps.IsElevated(item.RunningTarget);
            var closing = !running && _runningApps.IsClosing(item.RunningTarget);
            var foreground = running && _runningApps.IsForeground(item.RunningTarget);
            if (item.IsRunning != running || item.IsElevated != elevated || item.IsClosing != closing
                || item.IsForeground != foreground)
            {
                item.IsRunning = running;
                item.IsElevated = elevated;
                item.IsClosing = closing;
                item.IsForeground = foreground;
                changed = true;
            }
        }

        // A group's dot stands for what it holds, as the overflow item's does for the items
        // behind it.
        foreach (var group in _pins.Where(pin => pin.IsGroup))
        {
            var running = group.Children.Any(child => child.IsRunning);
            var elevated = running && group.Children.Any(child => child.IsElevated);
            var closing = !running && group.Children.Any(child => child.IsClosing);
            var foreground = running && group.Children.Any(child => child.IsForeground);
            if (group.IsRunning != running || group.IsElevated != elevated || group.IsClosing != closing
                || group.IsForeground != foreground)
            {
                group.IsRunning = running;
                group.IsElevated = elevated;
                group.IsClosing = closing;
                group.IsForeground = foreground;
                changed = true;
            }
        }

        // The overflow item's dot stands for the items behind it.
        if (UpdateOverflowState())
        {
            changed = true;
        }

        if (changed)
        {
            _dock.RefreshRunningState();
        }

        // The window in front may now be another of an app's, and an app may have come or gone.
        SyncLiveWindows();
    }

    /// <summary>Whether running apps were shown, and which, as of the last <see cref="RefreshRunningApps"/>.</summary>
    private bool _runningShown;

    private RunningAppsScope _runningScope;

    /// <summary>The prefix of a running app's item's id, which no pin's can begin with.</summary>
    private const string UnpinnedIdPrefix = "\u001frunning:";

    /// <summary>
    /// Puts the running apps no pin stands for on the dock after the pins, or takes them off:
    /// those with a window open that no pin claims, on any display or only on the dock's
    /// (<see cref="DockSettings.ShowRunningApps"/>, <see cref="DockSettings.RunningAppsScope"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pin claims the windows that light its dot, so an app pinned is never shown twice, and
    /// File Explorer is shown for its windows on folders no pin shows. What an app is shown as
    /// is worked out off the dock's thread (<see cref="RunningAppPins"/>): it comes onto the dock
    /// once that is known, a moment after its first window.
    /// </para>
    /// <para>
    /// Asked whenever the census changes, and while only the dock's display counts, at every look
    /// at what is in front as well — a window dragged to another display makes or destroys no
    /// window, and the census does not hear it. The row is rebuilt only when what is shown changes.
    /// </para>
    /// </remarks>
    private void RefreshRunningApps()
    {
        if (_runningPins is null)
        {
            return;
        }

        _runningShown = _applied.ShowRunningApps;
        _runningScope = _applied.RunningAppsScope;

        List<RunningApp> apps = [];
        if (_runningShown)
        {
            var claimed = new HashSet<nint>();
            foreach (var pin in _pins.SelectMany(EveryItem))
            {
                claimed.UnionWith(_runningApps.WindowsOf(pin.RunningTarget));
            }

            var display = _runningScope == RunningAppsScope.DockDisplay ? DockMonitor() : 0;
            apps = RunningSection.Unclaimed(
                _runningApps.Census,
                claimed,
                window => display == 0
                    || NativeMethods.MonitorFromWindow(window.Window, NativeMethods.MONITOR_DEFAULTTONEAREST) == display);
        }

        var byKey = apps.ToDictionary(app => app.Key, StringComparer.Ordinal);
        _runningApps.SetUnpinned(apps.ToDictionary(app => app.Key, app => app.Windows, StringComparer.Ordinal));
        _runningPins.Forget(byKey.Keys.ToHashSet(StringComparer.Ordinal));
        _unpinnedOrder = RunningSection.Order(_unpinnedOrder, byKey.Keys);

        var shown = new List<DockItem>();
        foreach (var key in _unpinnedOrder)
        {
            var app = byKey[key];
            if (_unpinnedItems.TryGetValue(key, out var made))
            {
                shown.Add(made.Item);
                continue;
            }

            if (!_runningPins.TryGet(key, app.Path, app.AppId, out var pin) || pin is null)
            {
                continue;
            }

            var item = PinnedAppsService.ToDockItem(
                pin, UnpinnedIdPrefix + key, new RunningTarget { Unpinned = key });
            _pinnedApps.ResolveIcons([item], _iconSet);
            item.IsRunning = true;
            _unpinnedItems[key] = (item, pin);
            shown.Add(item);
        }

        foreach (var gone in _unpinnedItems.Keys.Where(key => !byKey.ContainsKey(key)).ToList())
        {
            _unpinnedItems.Remove(gone);
        }

        if (shown.SequenceEqual(_unpinned))
        {
            return;
        }

        _unpinned = shown;
        ComposeShelf();
        FitToDisplay(_applied);
    }

    /// <summary>
    /// Shows each running app's window live on its item: registers with Windows a live picture of
    /// the window (<see cref="DwmThumbnail"/>) in the dock's own window, and puts it where the item
    /// has it. An app whose window Windows will not picture shows its icon.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Windows draws it from the window's own surface, so it moves as the window does and costs the
    /// dock nothing per frame — the same with the blur, without it and under No GPU. It draws it over
    /// everything in its rectangle, so the item keeps the window clear of what it draws itself: the
    /// app's icon on the corner and the dot (<c>DockItemVisual.LiveBoxLocal</c>).
    /// </para>
    /// <para>
    /// The window is the one in front if it is the app's, or else its front-most not minimized, or
    /// failing that its front-most: a minimized window gives the picture it had. Asked whenever what
    /// is running changes and every two seconds; where the pictures go is
    /// <see cref="PlaceLiveWindows"/>'s, every frame the icons move.
    /// </para>
    /// </remarks>
    private void SyncLiveWindows()
    {
        var host = _chrome?.Hwnd ?? 0;

        foreach (var (key, made) in _unpinnedItems)
        {
            var item = made.Item;
            var window = host == 0 ? 0 : LiveWindowFor(item);
            if (_liveWindows.TryGetValue(key, out var live) && live.Source != window)
            {
                live.Dispose();
                _liveWindows.Remove(key);
                live = null;
            }

            if (live is null && window != 0 && DwmThumbnail.Register(host, window) is { } registered)
            {
                live = registered;
                _liveWindows[key] = live;
            }

            Size? size = live?.SourceSize() is { IsEmpty: false } source ? source : null;
            if (live is not null && size is null)
            {
                live.Dispose();
                _liveWindows.Remove(key);
                live = null;
            }

            if (item.LiveWindowSize != size)
            {
                item.LiveWindowSize = size;
                _dock.RefreshIcon(item);

                // Its dot goes, or comes back: none under a window shown live.
                _dock.RefreshRunningState();
            }
        }

        foreach (var gone in _liveWindows.Keys.Where(key => !_unpinnedItems.ContainsKey(key)).ToList())
        {
            _liveWindows[gone].Dispose();
            _liveWindows.Remove(gone);
        }

        PlaceLiveWindows();
    }

    /// <summary>
    /// Puts each live window where its item has it, as the dock last drew the icons
    /// (<see cref="DockBar.RenderedLiveBoxes"/>), in the dock window's pixels, or hides it while its
    /// item is not on the dock.
    /// </summary>
    private void PlaceLiveWindows()
    {
        if (_liveWindows.Count == 0)
        {
            return;
        }

        var target = PresentationSource.FromVisual(_dock) is { CompositionTarget: { } composition, RootVisual: { } root }
            ? (composition.TransformToDevice, _dock.TransformToAncestor(root))
            : ((Matrix, GeneralTransform)?)null;

        foreach (var (key, live) in _liveWindows)
        {
            var where = Int32Rect.Empty;
            byte opacity = 255;
            if (target is var (toDevice, toWindow)
                && _unpinnedItems.TryGetValue(key, out var made)
                && _dock.RenderedLiveBoxes.TryGetValue(made.Item.Id, out var placed))
            {
                var near = toDevice.Transform(toWindow.Transform(placed.Box.TopLeft));
                var far = toDevice.Transform(toWindow.Transform(placed.Box.BottomRight));
                var left = (int)Math.Round(near.X);
                var top = (int)Math.Round(near.Y);
                where = new Int32Rect(left, top, (int)Math.Round(far.X) - left, (int)Math.Round(far.Y) - top);

                // Faded as the item crosses to its icon, dragged in among the pins.
                opacity = (byte)Math.Round(Math.Clamp(placed.Opacity, 0, 1) * 255);
            }

            live.Show(where, opacity: opacity);
        }
    }

    /// <summary>Takes every live window down, and puts their items back to their icons.</summary>
    private void DropLiveWindows()
    {
        foreach (var live in _liveWindows.Values)
        {
            live.Dispose();
        }

        _liveWindows.Clear();
        foreach (var (_, made) in _unpinnedItems)
        {
            if (made.Item.LiveWindowSize is not null)
            {
                made.Item.LiveWindowSize = null;
                _dock.RefreshIcon(made.Item);
                _dock.RefreshRunningState();
            }
        }
    }

    /// <summary>
    /// The window of a running app to show live: the one in front if it is the app's, or else its
    /// front-most not minimized, or its front-most — 0 for none.
    /// </summary>
    private nint LiveWindowFor(DockItem item)
    {
        var windows = _runningApps.WindowsOf(item.RunningTarget);
        if (windows.Count == 0)
        {
            return 0;
        }

        var foreground = WindowsApi.GetForegroundWindow();
        if (windows.Contains(foreground))
        {
            return foreground;
        }

        var inOrder = _runningApps.Census.Select(open => open.Window).Where(windows.Contains).ToList();
        return inOrder.FirstOrDefault(open => !WindowsApi.IsIconic(open)) is var shown and not 0
            ? shown
            : inOrder.FirstOrDefault();
    }

    /// <summary>
    /// Moves a running app that is not pinned to <paramref name="to"/>, a place in the row as the
    /// dock shows it, among the running apps — those behind the overflow item staying after them.
    /// </summary>
    private void ReorderUnpinned(DockItem dragged, int to)
    {
        var row = _items.Where(item => item is { IsUnpinned: true, IsSeparator: false }).ToList();
        if (row.Count == 0 || !row.Remove(dragged))
        {
            return;
        }

        var first = _items.ToList().FindIndex(item => item is { IsUnpinned: true, IsSeparator: false });
        row.Insert(Math.Clamp(to - first, 0, row.Count), dragged);

        var keys = row.Select(item => item.Id[UnpinnedIdPrefix.Length..]).ToList();
        _unpinnedOrder = [.. keys, .. _unpinnedOrder.Where(key => !keys.Contains(key))];
        RefreshRunningState();
    }

    /// <summary>Puts the pins and the running apps after them together (<see cref="_shelf"/>).</summary>
    private void ComposeShelf()
    {
        if (_unpinned.Count == 0)
        {
            _shelf = _pins;
            return;
        }

        var shelf = new List<DockItem>(_pins.Count + _unpinned.Count + 1);
        shelf.AddRange(_pins);

        // Not after a separator of the user's, which already sets the end off.
        if (_pins.Count > 0 && !_pins[^1].IsSeparator)
        {
            shelf.Add(_unpinnedDivider);
        }

        shelf.AddRange(_unpinned);
        _shelf = shelf;
    }

    /// <summary>The display the dock is on, as Windows' handle for it; 0 with a single display, where every window counts.</summary>
    private nint DockMonitor()
    {
        if (_display.IsEmpty || Screens.Count < 2)
        {
            return 0;
        }

        var bounds = new NativeMethods.NativeRect
        {
            Left = (int)_display.Left,
            Top = (int)_display.Top,
            Right = (int)_display.Right,
            Bottom = (int)_display.Bottom
        };
        return NativeMethods.MonitorFromRect(ref bounds, NativeMethods.MONITOR_DEFAULTTONEAREST);
    }

    /// <summary>
    /// Pins a running app: at the end of the pins, for <em>Keep in dock</em>, or at
    /// <paramref name="at"/>, a place among the pins, for one dragged there. It is then the pin that
    /// claims its windows, and it leaves the running apps.
    /// </summary>
    private void KeepInDock(DockItem item, int? at = null)
    {
        if (_applied.LockItemContents || RoomFor(_pins.Count) <= 0
            || _unpinnedItems.Values.FirstOrDefault(made => ReferenceEquals(made.Item, item)).Pin is not { } kept)
        {
            return;
        }

        var pin = kept.Clone();
        pin.Id = Guid.NewGuid().ToString("N");
        var settings = ContentsToSave();
        settings.PinnedApps.Insert(Math.Clamp(at ?? settings.PinnedApps.Count, 0, settings.PinnedApps.Count), pin);

        // Let go among the pins with a pin on its corner: the new pin arrives with it, and it fades.
        _dock.FadePinOn(at is null ? null : pin.Id);
        _settings.Save(settings);
        _dock.FadePinOn(null);
    }

    /// <summary>
    /// Sizes the window to the widest the bar ever gets, so a magnifying wave never has to
    /// resize the window — resizing a layered window mid-gesture is both visible and slow.
    /// </summary>
    private void SizeToDock(DockSettings settings)
    {
        var wanted = _dock.PreferredSize();

        // While the settings dialog is open the window only ever grows.
        //
        // It used to jump straight to the largest the tuning values could ask for, so that
        // dragging a slider never resized it — but that made opening and closing the dialog
        // a large resize in itself, and a resized layered window shows its previous bitmap
        // inside its new bounds until it renders again. Growing on demand costs nothing at
        // all to open or close, and a drag resizes only when it asks for more room than the
        // window already has rather than on every tick. A window bigger than it needs to be
        // is invisible: it is transparent where the dock does not draw, and the bar lands in
        // the same place on the screen either way — see the placement below.
        //
        // Held in the dock's own units rather than read back off the window. The window's
        // size means different numbers on displays of different scales, so feeding it back
        // in made the held size grow every time the dock crossed between them — which is
        // what sent the window off to fill the screen.
        if (_previewing)
        {
            wanted = new Size(
                Math.Max(wanted.Width, _heldSize.Width),
                Math.Max(wanted.Height, _heldSize.Height));
        }

        _heldSize = _previewing ? wanted : default;

        // The work area comes from the display the dock is being sent to; the scale comes
        // from the display it is on at this instant.
        //
        // That pairing looks wrong and is the whole of the fix. WPF preserves a window's
        // size in device-independent units across a change of scale, so sizing the window
        // in the target's scale while it still sits at the old one makes WPF record the
        // wrong number and restore the window to it the moment the scale changes — a fight
        // this code cannot win. Sized in the scale it currently has, WPF's own rescale
        // produces exactly the size wanted, and the re-place that follows the change then
        // runs with the two scales equal and puts it precisely.
        //
        // The scale is asked of Windows rather than of WPF for the same reason: WPF learns
        // it from a message, and a layout computed in the gap before that message arrives
        // is computed for the display the dock has already left.
        var screen = Screens.Resolve(settings.ScreenDeviceName, settings.ScreenDevicePath);
        _display = screen.Bounds;
        _workArea = screen.WorkArea;
        _displayCount = Screens.Count;
        var scale = _chrome is { } current
            ? MonitorDpi.ScaleForWindow(current.Hwnd)
            : VisualTreeHelper.GetDpi(this).DpiScaleX;

        var width = (int)Math.Round(wanted.Width * scale);
        var height = (int)Math.Round(wanted.Height * scale);

        // The width the resting row may take, in the window's own units — so a row that all but
        // fills it (FitToDisplay) gives up the room it keeps for the wave at the ends rather than
        // rest off the display. The window is placed the same way either way: see RowLeft.
        _dock.RowRoom = (screen.WorkArea.Width / scale) - (2 * Math.Max(0, settings.BottomMargin));

        // Position by where the bar appears, not by the window's bounds: the window extends
        // below the bar to give its shadow somewhere to fall, and that slack should not read
        // as extra margin above the screen edge.
        var margin = (settings.BottomMargin - DockBar.BottomInset) * scale;

        // Along the edge, the window is slid the same fraction of the way along the screen as
        // the dock puts its row along the window. Aligning a box within a box composes, so
        // the row lands where the setting says whatever size the window is — which matters,
        // because the settings dialog holds the window wider than the dock, and a row placed
        // any other way would wander along the edge as that happened.
        //
        // The window's ends are kept the bottom margin inside the screen's, less the slack
        // it carries beside the bar, so a dock moved all the way along stops with its widest
        // wave as far from the side of the screen as the bar is from the bottom. Centred, all
        // of this is the middle of the work area, which is where the dock always sat.
        var side = (settings.BottomMargin - DockBar.SideInset) * scale;
        var left = (int)Math.Round(DockLayout.Align(
            screen.WorkArea.Left + side,
            screen.WorkArea.Width - (2 * side),
            width,
            settings.EdgeAlignment));
        // Above an auto-hiding taskbar as well as a showing one, which the work area does not
        // leave out: resting where it comes up, the dock and the taskbar took turns on top of
        // each other (TaskbarSpace).
        var reserve = (int)Math.Round(TaskbarSpace.Reserve(
            screen.Bounds, screen.WorkArea, Taskbars.RectOn(screen.Bounds, ref _taskbarOnDisplay)));
        _taskbarReserve = reserve;
        var top = (int)Math.Round(screen.WorkArea.Bottom - reserve - height - margin);

        // Where it hides: the whole window below where its bottom is when shown, and a little
        // more, worked out here in the same physical pixels and the same scale as the shown
        // place. It used to be left to auto-hide, as the shown top plus the window's height in
        // WPF's units — and WPF's idea of the height lags a change of scale like its idea of
        // the scale does. After a wake on 2026-09-30 the dock had been counted on the 4K display
        // for a moment, and hid at 1266 + 142 ÷ 1.5 + 4 = 1364 instead of 1412: the top of the
        // bar left showing over the taskbar, for as long as it stayed hidden.
        //
        // Below where it would show without the room kept for an auto-hiding taskbar, which is
        // off the display: kept from there, the hidden window's top would lie on the screen where
        // the hidden taskbar leaves it bare.
        var hidden = top + reserve + height + (int)Math.Round(HiddenGap * scale);
        _hiddenPlace = (left, hidden, width, height);
        _shownTop = top;

        // A hidden dock is put where it hides as surely as a shown one where it shows, rather
        // than left where it happens to be — which is what kept that wrong place. One on its
        // way out or in is left to its slide, which heads for the places given below: put
        // where it shows now, it would jump there for a frame and back.
        var y = _autoHide?.Visibility switch
        {
            DockVisibility.Hidden => hidden,
            DockVisibility.Hiding or DockVisibility.Revealing => CurrentTop(),
            _ => top
        };

        // At either end that leaves the window reaching past the side of the screen by the
        // slack beside the bar, which is transparent — but a label is not, and it is kept
        // inside the window. So the dock is told which part of it is actually on the screen,
        // and cuts off whatever reaches past it: a full dock's wave, the slot a drop opens on
        // one. Before the window moves, which the sheet follows, cut to the same.
        _dock.OnScreen = (
            (screen.WorkArea.Left - left) / scale,
            (screen.WorkArea.Right - left) / scale);

        Place(left, y, width, height);

        // Auto-hide works in the window's own units, which are the target display's once it
        // has arrived there — all but across, where the edge answers under the bar, which is
        // read off the screen in physical pixels, and within the display in the same.
        //
        // The reveal edge is the display's bottom, not the work area's — the work area
        // stops at the top of the taskbar, and anchoring there made the whole taskbar
        // count as "at the edge". Its sides are the display's too: a bar wider than its
        // screen must not reach onto the display next door.
        _autoHide?.AnchorTo(top / scale, hidden / scale, screen.Bounds.Bottom / scale, screen.Bounds);
    }

    /// <summary>
    /// How far below where its bottom is when shown the window's top goes when it hides, in
    /// DIPs — so nothing of it, shadow included, is left on the screen.
    /// </summary>
    private const double HiddenGap = 4;

    /// <summary>
    /// Where the window goes when hidden, in physical pixels, as it was last worked out — see
    /// <see cref="KeepHiddenInPlace"/>.
    /// </summary>
    private (int X, int Y, int Width, int Height)? _hiddenPlace;

    /// <summary>Where the window's top is when it is shown, in physical pixels, as it was last worked out.</summary>
    private int? _shownTop;

    /// <summary>
    /// The room kept under the dock for an auto-hiding taskbar when it was last placed, in
    /// physical pixels — see <see cref="TaskbarSpace"/>.
    /// </summary>
    private int _taskbarReserve;

    /// <summary>The taskbar last found on the dock's display by its bounds, so a look need not search again.</summary>
    private nint _taskbarOnDisplay;

    /// <summary>The dock's display's taskbar as it is now, in physical pixels; empty for none.</summary>
    private Rect TaskbarOnDisplay() => Taskbars.RectOn(_display, ref _taskbarOnDisplay);

    /// <summary>
    /// True while the dock's display has an auto-hiding taskbar and it is coming up or up — for
    /// auto-hide, which brings the dock up with it (<see cref="AutoHideController.IsTaskbarComingUp"/>).
    /// </summary>
    private bool IsTaskbarComingUp() => TaskbarSpace.IsComingUp(_display, _workArea, TaskbarOnDisplay());

    /// <summary>
    /// Places the dock again when the room an auto-hiding taskbar needs is no longer what it was
    /// placed with.
    /// </summary>
    /// <remarks>
    /// The work area does not change for it, so nothing else would: a taskbar that comes after
    /// the dock — Explorer starting late at sign-in, or again after a crash — or that changes
    /// its height. Not while the dock slides, which the re-placing would leave to its slide
    /// anyway. Asked by every look at what is in front, a few times a second.
    /// </remarks>
    private void KeepTaskbarRoom()
    {
        if (_display.IsEmpty
            || _autoHide?.Visibility is DockVisibility.Hiding or DockVisibility.Revealing)
        {
            return;
        }

        var reserve = (int)Math.Round(TaskbarSpace.Reserve(_display, _workArea, TaskbarOnDisplay()));
        if (reserve != _taskbarReserve)
        {
            ApplySettings(_applied);
        }
    }

    /// <summary>
    /// The bar at rest where it is when the dock is shown, in physical screen pixels — which, for
    /// a dock still sliding up, or about to, is not where it is now.
    /// </summary>
    private Rect RestingBarWhenShown()
    {
        var bar = RestingBarOnScreen();
        if (!bar.IsEmpty && _shownTop is { } shown && _chrome is { } chrome
            && NativeMethods.GetWindowRect(chrome.Hwnd, out var actual))
        {
            bar.Offset(0, shown - actual.Top);
        }

        return bar;
    }

    /// <summary>
    /// Puts a hidden dock back where it hides, if anything has moved it since.
    /// </summary>
    /// <remarks>
    /// Asked by every look at what is in front, a few times a second, and it costs one
    /// <c>GetWindowRect</c> while the dock is hidden and nothing otherwise. The re-placing that
    /// every change of display and scale runs puts a hidden dock right; this is for a move that
    /// comes after the last of them, or without one — Windows moving windows about as the
    /// displays come back from sleep, say. A dock left partly on the screen while it counts as
    /// hidden is the worst of both: seen, and in the way, while nothing about it expects the
    /// pointer. Within a pixel, since the slide away lands through WPF's units.
    /// </remarks>
    private void KeepHiddenInPlace()
    {
        if (_autoHide is not { Visibility: DockVisibility.Hidden }
            || _hiddenPlace is not { } place
            || _chrome is not { } chrome
            || !NativeMethods.GetWindowRect(chrome.Hwnd, out var actual))
        {
            return;
        }

        if (Math.Abs(actual.Left - place.X) <= 1 && Math.Abs(actual.Top - place.Y) <= 1
            && Math.Abs(actual.Right - actual.Left - place.Width) <= 1
            && Math.Abs(actual.Bottom - actual.Top - place.Height) <= 1)
        {
            return;
        }

        Place(place.X, place.Y, place.Width, place.Height);
    }

    /// <summary>
    /// The size the settings dialog is holding the window at, in the dock's own units.
    /// </summary>
    private Size _heldSize;

    /// <summary>Where the window is now, for leaving a dock on its way out to its slide.</summary>
    private int CurrentTop() =>
        _chrome is { } chrome && NativeMethods.GetWindowRect(chrome.Hwnd, out var actual)
            ? actual.Top
            : 0;

    /// <summary>
    /// Moves and resizes the window in one go.
    /// </summary>
    /// <remarks>
    /// Not through <c>Left</c>, <c>Top</c>, <c>Width</c> and <c>Height</c>: WPF turns each of
    /// those into its own <c>SetWindowPos</c>, and the window is composed between them. The
    /// held preview size is wider than the screen, so its left edge is off screen to the
    /// left — and closing the settings dialog shrank the width before moving the window,
    /// putting the dock in the bottom-left corner for a frame on the way back to the middle.
    /// One call cannot be caught halfway.
    /// </remarks>
    /// <summary>Where the window was last put, so it is not put there again.</summary>
    private (int X, int Y, int Width, int Height)? _placed;

    private void Place(int x, int y, int width, int height)
    {
        if (_chrome is not { } chrome)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = x / dpi.DpiScaleX;
            Top = y / dpi.DpiScaleY;
            Width = width / dpi.DpiScaleX;
            Height = height / dpi.DpiScaleY;
            return;
        }

        // Checked against where the window actually is as well as against what was asked
        // for, so a move by anything else is still corrected. Every appearance change came
        // through here, and moving a layered window to where it already is still costs it a
        // recomposition — which is what the colour and opacity sliders were flickering.
        if (_placed == (x, y, width, height)
            && NativeMethods.GetWindowRect(chrome.Hwnd, out var actual)
            && actual.Left == x && actual.Top == y
            && actual.Right - actual.Left == width
            && actual.Bottom - actual.Top == height)
        {
            return;
        }

        _placed = (x, y, width, height);

        NativeMethods.SetWindowPos(
            chrome.Hwnd, 0, x, y, width, height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
    }
}
