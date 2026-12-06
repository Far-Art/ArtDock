using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.IconSets;
using ArtDock.Interop;
using ArtDock.Localization;
using ArtDock.Services;
using Microsoft.Win32;

namespace ArtDock.Views;

/// <summary>
/// Renames a pinned item and lets the user give it a custom icon.
/// </summary>
/// <remarks>
/// A window rather than a context menu on purpose. The dock is
/// <c>WS_EX_NOACTIVATE</c> and takes no keyboard focus, so a popup hosted by it could
/// not host a text box the user can actually type in; a separate, ordinary window can.
/// </remarks>
public sealed partial class EditPinWindow : Window
{
    private string? _iconPath;

    /// <summary>The icon set the dock is drawing from, so the preview shows what the dock will.</summary>
    private readonly IconSet? _iconSet;

    /// <summary>
    /// Whether the icon is to be the folder the dock draws: one of the three ways to have it,
    /// with an image chosen for the item and the item's own icon, each of which undoes the others.
    /// </summary>
    private bool _drawsFolder;

    /// <summary>
    /// The colour the folder is drawn in. Kept while the drawn folder is turned off, so that
    /// customizing it again before saving brings back what was chosen.
    /// </summary>
    private Color _folderColor;

    /// <summary>The symbol on the folder, as its glyph; null for none.</summary>
    private string? _folderSymbol;

    /// <summary>A few letters on the folder in place of the symbol; null for none.</summary>
    private string? _folderText;

    /// <summary>What the symbol, or the text, is painted in.</summary>
    private FolderSymbolTone _tone;

    /// <summary>
    /// Set while the dialog writes a box itself — the hex box after the wheel moves, the text box
    /// after a symbol is picked — so the box's own change handler does not take it for typing.
    /// </summary>
    private bool _writing;

    private readonly ColorWheel _folderWheel = new();

    private readonly List<(ToggleButton Tile, string? Glyph)> _symbolTiles = [];

    /// <summary>
    /// A text style that sets nothing, for text inside the symbol tiles: being explicit, it keeps
    /// the window's own implicit one — which holds every TextBlock to the ordinary text colour —
    /// off them, so they take the tile's colour, which turns to the accent's when it is pressed.
    /// </summary>
    private readonly Style _tileText = new(typeof(TextBlock));

    /// <summary>
    /// Whether what the item opens is a folder, and for which target that was asked — a trip
    /// to the shell, so asked once per target rather than on every tick of the colour wheel.
    /// </summary>
    private (string? Target, bool IsFolder)? _folderCheck;

    /// <summary>
    /// The name <em>Reset</em> puts back, and for which target it was asked — a file's version
    /// resource or a trip to the shell, so asked once per target rather than on every keystroke
    /// in the name box.
    /// </summary>
    private (string? Target, string? Name)? _defaultName;

    public EditPinWindow(DockItem item, IconSet? iconSet = null)
    {
        InitializeComponent();

        Item = item;
        _iconPath = item.IconPath;
        _iconSet = iconSet;

        NameBox.MaxLength = PinnedAppSetting.MaxLabelLength;
        NameBox.Text = item.Label;
        TargetBox.Text = item.TargetPath ?? item.Aumid ?? string.Empty;
        UseIconBox.IsChecked = item.UseIconNotThumbnail;
        ShowDriveSpaceBox.IsChecked = !item.HideDriveSpace;
        ShowDriveLetterBox.IsChecked = !item.HideDriveLetter;
        _fileTypeChosen = item.FileTypeMark;
        foreach (var mark in Enum.GetValues<FileTypeMark>())
        {
            // Each key written out whole, so the strings' tests find it used.
            var name = mark switch
            {
                FileTypeMark.Hidden => Localizer.Get("EditItem.FileType.Hidden"),
                FileTypeMark.Icon => Localizer.Get("EditItem.FileType.App"),
                _ => Localizer.Get("EditItem.FileType.Badge")
            };
            var entry = new ComboBoxItem { Content = name, Tag = mark };
            if (mark == FileTypeMark.Icon)
            {
                _appMark = entry;
            }

            FileTypeBox.Items.Add(entry);
        }
        RunAsAdminBox.IsChecked = item.RunAsAdministrator;
        _openWith = [.. item.OpenWith.Select(app => app.Clone())];
        AddOpenWithGlyph.Text = MenuIcons.CodePoint(MenuGlyph.Add);
        AddOpenWithChevron.Text = MenuIcons.CodePoint(MenuGlyph.Expand);
        AddOpenWithButton.Click += (_, _) => ShowAppMenu(AddOpenWithButton);

        // Escape during a row's drag calls the drag off, rather than the dialog.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _rowDragging && _rowPress is { } press)
            {
                e.Handled = true;
                DropRow(press, press.From);
            }
        };

        // A folder that was never drawn starts from the design's own colour, so customizing it
        // shows the folder as it was meant to look rather than a colour nobody chose.
        _drawsFolder = item.FolderColor is { Length: > 0 };
        _folderColor = FolderArt.ParseColor(item.FolderColor) ?? FolderArt.DefaultColor;
        _folderSymbol = FolderArt.ParseSymbol(item.FolderSymbol);
        _folderText = FolderArt.ParseText(item.FolderText);
        _tone = FolderArt.ParseTone(item.FolderSymbolTone);

        BuildFolderControls();

        // A folder already customized opens with its customization out, which is what it is
        // most likely being edited for. Pressed here, before the button's handler is attached,
        // so opening is all it does: Customize would also set aside an image chosen for the item.
        if (_drawsFolder && _iconPath is not { Length: > 0 })
        {
            CustomizeButton.IsChecked = true;
            CustomizePanel.Visibility = Visibility.Visible;
        }

        // The window takes the height of what it shows, which for a folder is a good deal more
        // than for anything else — but never more than the display it is on, where it scrolls
        // instead. The main display's until the window exists; then the display WPF centres it
        // on, its owner's if it has one; then wherever it is moved, since the displays need
        // not be the same height.
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - HeightMargin);
        SourceInitialized += (_, _) => CapHeight(
            new WindowInteropHelper(Owner ?? this).Handle);
        LocationChanged += (_, _) => CapHeight(new WindowInteropHelper(this).Handle);

        // The dock holds this item's label open while the dialog is up, so a name being
        // typed should appear there as it is typed rather than only after saving.
        NameBox.TextChanged += (_, _) =>
        {
            RaisePreview();
            ShowDefaultName();
        };

        ResetNameButton.Click += (_, _) => ResetName();
        BrowseButton.Click += (_, _) => ChooseImage();
        BrowseTargetButton.Click += (_, _) => ChooseTarget();

        // The icon follows what the item opens, so a changed target re-reads it — the
        // preview would otherwise keep showing the old app's glyph. On lost focus rather
        // than on every keystroke: resolving an icon is a COM round trip to the shell, and
        // every half-typed path would cost one. The default name follows it for the same
        // reason, and at the same cost.
        TargetBox.LostFocus += (_, _) =>
        {
            RefreshIcon();
            ShowDefaultName();
        };
        ResetIconButton.Click += (_, _) => UseOwnIcon();
        CustomizeButton.Checked += (_, _) => Customize();
        CustomizeButton.Unchecked += (_, _) => CustomizePanel.Visibility = Visibility.Collapsed;
        UseIconBox.Checked += (_, _) => { RefreshIcon(); RaisePreview(); };
        UseIconBox.Unchecked += (_, _) => { RefreshIcon(); RaisePreview(); };
        ShowDriveSpaceBox.Checked += (_, _) => RaisePreview();
        ShowDriveSpaceBox.Unchecked += (_, _) => RaisePreview();
        ShowDriveLetterBox.Checked += (_, _) => RaisePreview();
        ShowDriveLetterBox.Unchecked += (_, _) => RaisePreview();

        // Shown on the dock as it is chosen, as a name is as it is typed. Chosen only by a hand:
        // the list showing the item's own as its thumbnail comes and goes is not a choice.
        FileTypeBox.SelectionChanged += (_, _) =>
        {
            if (_showingFileType || FileTypeBox.SelectedItem is not ComboBoxItem { Tag: FileTypeMark mark })
            {
                return;
            }

            _fileTypeChosen = mark;
            RaisePreview();
        };
        SaveButton.Click += (_, _) => { DialogResult = true; };

        // A group of the dock's own opens what it holds, so there is no target to set and
        // nothing to run as administrator. Its picture is what it holds, too, and nothing else:
        // the icon is shown, with what it is drawn from, and cannot be changed.
        if (item.IsGroup)
        {
            OpensCard.Visibility = Visibility.Collapsed;
            BrowseButton.Visibility = Visibility.Collapsed;
            ResetIconButton.Visibility = Visibility.Collapsed;
            _iconPath = null;
        }

        RefreshIcon();
        ShowDefaultName();

        // A thumbnail made off the dock's thread arrives after the icon shown meanwhile, and
        // the line under it should then say it is a thumbnail.
        PinnedAppsService.ThumbnailDrawn += OnThumbnailDrawn;
        Closed += (_, _) => PinnedAppsService.ThumbnailDrawn -= OnThumbnailDrawn;

        // As does the icon of a target on a share, which is read behind the dialog's back.
        SlowPaths.Shared.Read += OnSlowPathsRead;
        Closed += (_, _) => SlowPaths.Shared.Read -= OnSlowPathsRead;

        Loaded += (_, _) =>
        {
            // The dock never takes the foreground, so its process has no foreground
            // rights and this dialog opens unfocused — you would have to click it before
            // you could type. AppLauncher.Activate does the AttachThreadInput dance that
            // Windows requires to hand focus over.
            AppLauncher.Activate(new WindowInteropHelper(this).Handle);

            NameBox.SelectAll();
            NameBox.Focus();
        };
    }

    /// <summary>The item being edited.</summary>
    public DockItem Item { get; }

    /// <summary>Raised as the name is typed, or a box about the item's look is clicked, so the dock can show it live.</summary>
    public event EventHandler? PreviewChanged;

    private void RaisePreview() => PreviewChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>The edited name, trimmed. Falls back to the original if left blank.</summary>
    public string EditedLabel =>
        PinnedAppSetting.ClampLabel(
            string.IsNullOrWhiteSpace(NameBox.Text) ? Item.Label : NameBox.Text.Trim());

    /// <summary>The chosen icon path, or null to use the target's own icon.</summary>
    public string? EditedIconPath => _iconPath;

    /// <summary>
    /// Whether a file is drawn with its icon rather than its thumbnail.
    /// </summary>
    /// <remarks>
    /// Read against the target as it stands, not as it stood when the box was last shown: a
    /// target typed and saved with Enter never loses focus, so nothing has re-read it. Kept only
    /// for a file with a thumbnail, so the file never holds a choice the dialog no longer offers for it.
    /// </remarks>
    public bool EditedUseIconNotThumbnail =>
        UseIconBox.IsChecked == true && !IsStoreTarget && PinnedAppsService.HasThumbnail(EditedTargetPath);

    /// <summary>How the file's type is shown, as chosen in the list or as the item had it; null for the item's own.</summary>
    private FileTypeMark? _fileTypeChosen;

    /// <summary>Set while the list is made to show the item's own, which is no choice.</summary>
    private bool _showingFileType;

    /// <summary>The list's entry for what opens the file: <em>App</em>, or <em>Apps</em> while two or more are chosen.</summary>
    private ComboBoxItem? _appMark;

    /// <summary>
    /// How the file shows its type, by name for the settings file, or null for its own: kept only
    /// while the list is offered, so an item whose target is no longer a file holds no choice the
    /// dialog does not show.
    /// </summary>
    public string? EditedFileType => FileTypeRow.Visibility == Visibility.Visible ? _fileTypeChosen?.ToString() : null;

    /// <summary>
    /// How the dock should show the file's type while the dialog is open: as chosen, or as the
    /// item has it while the list is not offered; null for the item's own.
    /// </summary>
    public FileTypeMark? PreviewedFileTypeMark => FileTypeRow.Visibility == Visibility.Visible ? _fileTypeChosen : Item.FileTypeMark;

    /// <summary>
    /// Whether the dock should show the file by its icon rather than its thumbnail while the
    /// dialog is open: as the box is, or null — as the item is saved — while it is not offered.
    /// </summary>
    public bool? PreviewedUseIcon => UseIconBox.Visibility == Visibility.Visible ? UseIconBox.IsChecked == true : null;

    /// <summary>
    /// Whether a drive leaves out the bar that shows how full it is. Kept only while the item opens
    /// a drive, read against the target as it stands, as the thumbnail choice is.
    /// </summary>
    public bool EditedHideDriveSpace => ShowDriveSpaceBox.IsChecked != true && OpensDrive;

    /// <summary>Whether the dock should leave out the drive's bar while the dialog is open: as the box is, or null while it is not offered.</summary>
    public bool? PreviewedHideDriveSpace => OpensDrive ? ShowDriveSpaceBox.IsChecked != true : null;

    /// <summary>Whether a drive leaves out its letter on the icon, kept as <see cref="EditedHideDriveSpace"/> is.</summary>
    public bool EditedHideDriveLetter => ShowDriveLetterBox.IsChecked != true && OpensDrive;

    /// <summary>Whether the dock should leave out the drive's letter while the dialog is open: as the box is, or null while it is not offered.</summary>
    public bool? PreviewedHideDriveLetter => OpensDrive ? ShowDriveLetterBox.IsChecked != true : null;

    /// <summary>Whether what the item opens, as it stands, is a whole drive, or a shortcut to one.</summary>
    private bool OpensDrive =>
        !IsStoreTarget
        && DriveSpace.RootOf(PinnedAppsService.ResolveLinkTarget(EditedTargetPath) ?? EditedTargetPath) is not null;

    /// <summary>Whether the item's program is started as administrator.</summary>
    /// <remarks>
    /// Kept only for a program that can be, and read against the target as it stands, as the
    /// thumbnail choice is.
    /// </remarks>
    public bool EditedRunAsAdministrator => RunAsAdminBox.IsChecked == true && TargetElevates;

    /// <summary>Whether what the item opens, as it stands, is a program Windows can run as administrator.</summary>
    private bool TargetElevates =>
        IsStoreTarget
            ? EditedAumid is { } aumid && PinnedAppsService.CanRunAppAsAdministrator(aumid)
            : PinnedAppsService.CanRunAsAdministrator(
                EditedTargetPath, PinnedAppsService.ResolveLinkTarget(EditedTargetPath));

    /// <summary>
    /// The apps the file is to open with, in order, or null for the one Windows opens it with. Kept
    /// only while the item opens a file, read against the target as it stands, as the thumbnail
    /// choice is: a target typed and saved with Enter never loses focus, so nothing has re-read it.
    /// </summary>
    /// <remarks>
    /// A list of only the app Windows opens the type with is none: the file opens as Windows opens
    /// it, and goes on following Windows should its default change (<see cref="OpenWithApps.ToKeep"/>).
    /// </remarks>
    public List<OpenWithApp>? EditedOpenWith =>
        OpensDocument is { } document
            ? OpenWithApps.ToKeep(_openWith, OpenWithApps.DefaultFor(Path.GetExtension(document)))
            : null;

    /// <summary>The apps as the card has them, in order.</summary>
    private readonly List<OpenWithApp> _openWith;

    /// <summary>The file the card's rows were last made for.</summary>
    private string? _openWithFor;

    /// <summary>The file the item opens, as the dialog has its target now, or null when it opens none.</summary>
    private string? OpensDocument =>
        IsStoreTarget
            ? null
            : PinnedAppsService.DocumentFile(EditedTargetPath, PinnedAppsService.ResolveLinkTarget(EditedTargetPath));

    /// <summary>The colour of the folder the dock is to draw, or null for the shell's icon.</summary>
    /// <remarks>
    /// Kept only for a folder, as the thumbnail choice is kept only for a picture, and read
    /// against the target as it stands.
    /// </remarks>
    public string? EditedFolderColor => DrawsFolder ? FolderArt.FormatColor(_folderColor) : null;

    /// <summary>The symbol on that folder, or null for none — and for text, which takes its place.</summary>
    public string? EditedFolderSymbol =>
        DrawsFolder && _folderText is null && _folderSymbol is { Length: > 0 } glyph ? FolderArt.FormatSymbol(glyph) : null;

    /// <summary>The text on that folder, or null for none.</summary>
    public string? EditedFolderText => DrawsFolder ? _folderText : null;

    /// <summary>What the symbol or the text is painted in, or null for toned.</summary>
    public string? EditedFolderSymbolTone => DrawsFolder ? FolderArt.FormatTone(_tone) : null;

    /// <summary>Whether the dock is to draw this item as a folder of its own.</summary>
    private bool DrawsFolder => _drawsFolder && IsFolderTarget();

    /// <summary>Whether the item opens a folder on disk, by path or by <c>shell:</c> name.</summary>
    /// <remarks>
    /// A folder already drawn that still opens the same place counts whatever the shell says
    /// now, so a share that happens to be offline while the dialog is open does not lose its
    /// colour on Save.
    /// </remarks>
    private bool IsFolderTarget()
    {
        var target = EditedTargetPath;
        if (_folderCheck is { } check && string.Equals(check.Target, target, StringComparison.Ordinal))
        {
            return check.IsFolder;
        }

        var drawnBefore = Item.FolderColor is { Length: > 0 }
            && string.Equals(target, Item.TargetPath, StringComparison.OrdinalIgnoreCase);
        var isFolder = !IsStoreTarget && DriveSpace.RootOf(target) is null
            && (drawnBefore || ShellNames.IsFileSystemFolder(target));
        _folderCheck = (target, isFolder);
        return isFolder;
    }

    /// <summary>
    /// What the item should open. Null when the item is a Store app, whose activation goes
    /// through <see cref="EditedAumid"/> instead.
    /// </summary>
    public string? EditedTargetPath => IsStoreTarget ? null : Trimmed(TargetBox.Text);

    /// <summary>The Store app id, when that is what this item was and still is.</summary>
    public string? EditedAumid => IsStoreTarget ? Trimmed(TargetBox.Text) : null;

    /// <summary>
    /// Whether the box holds an AUMID rather than a path.
    /// </summary>
    /// <remarks>
    /// Decided by what the item already was rather than by inspecting the text: an AUMID is
    /// just a string with a bang in it, and guessing wrong would send activation down the
    /// wrong path. Editing a Store item's id keeps it a Store item; a classic app stays a
    /// classic app whatever is typed.
    /// </remarks>
    private bool IsStoreTarget => Item.Aumid is { Length: > 0 };

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Fills the folder's controls, which Customize opens: the wheel, the swatches and the hex
    /// box for its colour; what its symbol is painted in; a tile for each symbol it can carry;
    /// and the box for text in place of one.
    /// </summary>
    private void BuildFolderControls()
    {
        _folderWheel.Color = _folderColor;
        _folderWheel.ColorPicked += (_, color) => SetFolderColor(color, fromWheel: true);
        FolderWheelHost.Content = _folderWheel;

        foreach (var hex in FolderArt.Swatches)
        {
            FolderSwatchPanel.Children.Add(BuildSwatch(hex));
        }

        WriteHex();

        // Taken as it is typed, once it reads as a colour; half-typed hex changes nothing.
        FolderHexBox.TextChanged += (_, _) =>
        {
            if (!_writing && FolderArt.TryParseColor(FolderHexBox.Text) is { } typed)
            {
                SetFolderColor(typed, fromWheel: false, fromHex: true);
            }
        };

        // Put back as the colour it stands for once the box is left, so "f00" reads "#FF0000".
        FolderHexBox.LostFocus += (_, _) => WriteHex();

        foreach (var (button, tone) in new[]
                 {
                     (ToneTonedButton, FolderSymbolTone.Toned),
                     (ToneWhiteButton, FolderSymbolTone.White),
                     (ToneBlackButton, FolderSymbolTone.Black)
                 })
        {
            button.IsChecked = _tone == tone;
            button.Checked += (_, _) =>
            {
                _tone = tone;
                ShowFolder();
            };
        }

        AddSymbolTile(null, Localizer.Get("EditItem.Symbol.None"));
        foreach (var symbol in FolderArt.Symbols)
        {
            AddSymbolTile(symbol.Glyph, Localizer.Get(symbol.NameKey));
        }

        FolderTextBox.MaxLength = FolderArt.MaxTextLength;
        FolderTextBox.Text = _folderText ?? string.Empty;

        // Text takes the symbol's place as soon as there is any; emptied, the symbol is back.
        FolderTextBox.TextChanged += (_, _) =>
        {
            if (_writing)
            {
                return;
            }

            _folderText = FolderArt.ParseText(FolderTextBox.Text);
            MarkSymbol();
            ShowFolder();
        };

        MarkSymbol();
    }

    /// <summary>A colour from the wheel, a swatch or the hex box, carried to the other two and shown.</summary>
    private void SetFolderColor(Color color, bool fromWheel, bool fromHex = false)
    {
        _folderColor = color;
        if (!fromWheel)
        {
            _folderWheel.Color = color;
        }

        if (!fromHex)
        {
            WriteHex();
        }

        ShowFolder();
    }

    /// <summary>The colour into the hex box, as the dialog's own write rather than typing.</summary>
    private void WriteHex()
    {
        _writing = true;
        FolderHexBox.Text = FolderArt.FormatColor(_folderColor);
        _writing = false;
    }

    /// <summary>One colour swatch, drawn as the settings dialog draws the bar's.</summary>
    private Button BuildSwatch(string hex)
    {
        var color = FolderArt.ParseColor(hex) ?? FolderArt.DefaultColor;
        var fill = new SolidColorBrush(color);
        fill.Freeze();

        var swatch = new Button
        {
            Width = 30,
            Height = 22,
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(0),
            ToolTip = hex,

            // The colour lives in a child rather than in the button's own Background, which the
            // template repaints on hover — see the settings dialog's swatches.
            Content = new Border
            {
                Width = 22,
                Height = 14,
                Background = fill,
                CornerRadius = new CornerRadius(3)
            }
        };

        swatch.Click += (_, _) => SetFolderColor(color, fromWheel: false);

        return swatch;
    }

    /// <summary>One symbol tile; <paramref name="glyph"/> null for the tile that takes the symbol away.</summary>
    private void AddSymbolTile(string? glyph, string name)
    {
        var text = new TextBlock
        {
            Style = _tileText,
            Text = glyph ?? FolderArt.NoSymbolGlyph,
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // In the theme's own symbol font, as the menus' glyphs are, and as the folder is drawn.
        text.SetResourceReference(TextBlock.FontFamilyProperty, "SymbolThemeFontFamily");

        var tile = new ToggleButton
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 3, 3),
            ToolTip = name,
            Content = text
        };

        // A glyph means nothing read aloud, so the tile is named for what it shows.
        AutomationProperties.SetName(tile, name);

        // A symbol picked is a symbol shown, so it takes the place of any text.
        tile.Click += (_, _) =>
        {
            _folderSymbol = glyph;
            _folderText = null;
            _writing = true;
            FolderTextBox.Text = string.Empty;
            _writing = false;
            MarkSymbol();
            ShowFolder();
        };

        _symbolTiles.Add((tile, glyph));
        SymbolPanel.Children.Add(tile);
    }

    /// <summary>
    /// Shows which symbol is chosen: one tile pressed, as in a group of radio buttons — a
    /// pressed tile clicked again stays pressed rather than leaving none — and none while text
    /// stands in the symbol's place.
    /// </summary>
    private void MarkSymbol()
    {
        foreach (var (tile, glyph) in _symbolTiles)
        {
            tile.IsChecked = _folderText is null && glyph == _folderSymbol;
        }
    }

    /// <summary>Shows the folder in the colour and with the symbol just picked.</summary>
    private void ShowFolder()
    {
        _drawsFolder = true;
        RefreshIcon();
    }

    /// <summary>
    /// The drawn folder, with its colour and symbol opened under the button. Pressing it is
    /// asking for the folder, so the folder is drawn at once — in the colour last chosen, or the
    /// design's own — rather than when something is picked, which would leave the panel showing
    /// a colour the icon above it is not in.
    /// </summary>
    private void Customize()
    {
        _iconPath = null;
        _drawsFolder = true;
        CustomizePanel.Visibility = Visibility.Visible;
        RefreshIcon();
    }

    /// <summary>
    /// The item's own icon, as the shell has it: no chosen image, and no drawn folder either —
    /// the button had cleared only the image, and left a drawn folder standing in front of it.
    /// </summary>
    private void UseOwnIcon()
    {
        _iconPath = null;
        _drawsFolder = false;
        CustomizeButton.IsChecked = false;
        RefreshIcon();
    }

    /// <summary>Room left between the window and the edges of the work area, in DIPs.</summary>
    private const double HeightMargin = 40;

    /// <summary>
    /// Holds the window to the work area of the display <paramref name="hwnd"/> is on, in that
    /// display's DIPs, which is what WPF keeps a window's size in across a change of scale.
    /// </summary>
    /// <remarks>
    /// Was the main display's (<c>SystemParameters.WorkArea</c>) wherever the editor opened.
    /// Both displays here are 1392 DIPs tall, so it never showed; a shorter second display
    /// would have had a folder's editor run past its bottom edge rather than scroll. Setting an
    /// unchanged height does nothing, so asking on every move costs two calls into Windows.
    /// </remarks>
    private void CapHeight(nint hwnd)
    {
        if (hwnd != 0 && MonitorDpi.WorkAreaHeightForWindow(hwnd) is { } height)
        {
            MaxHeight = Math.Max(MinHeight, height - HeightMargin);
        }
    }

    /// <summary>An image chosen for the item, in place of the drawn folder as of the item's own icon.</summary>
    private void UseImage(string path)
    {
        _iconPath = path;
        _drawsFolder = false;
        CustomizeButton.IsChecked = false;
        RefreshIcon();
    }


    /// <summary>Picks what the item opens.</summary>
    private void ChooseTarget()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get("EditItem.ChooseTarget.Title"),
            Filter = FileFilters.Pinnable,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            TargetBox.Text = dialog.FileName;
            RefreshIcon();
            ShowDefaultName();
        }
    }

    /// <summary>
    /// The name the item would be given if what it opens, as the dialog has it now, were pinned
    /// afresh — see <see cref="PinnedAppsService.DefaultLabel"/>. Null when there is none.
    /// </summary>
    private string? DefaultName()
    {
        var target = Trimmed(TargetBox.Text);
        if (_defaultName is { } known && string.Equals(known.Target, target, StringComparison.Ordinal))
        {
            return known.Name;
        }

        // As it would be saved, so a long default once put back does not leave Reset lit.
        var name = PinnedAppsService.DefaultLabel(EditedTargetPath, EditedAumid) is { } found
            ? PinnedAppSetting.ClampLabel(found)
            : null;
        _defaultName = (target, name);
        return name;
    }

    /// <summary>
    /// Offers <em>Reset</em> only when it would change the name, and says on it what it would
    /// change it to.
    /// </summary>
    private void ShowDefaultName()
    {
        var name = DefaultName();
        ResetNameButton.IsEnabled = name is not null
            && !string.Equals(name, NameBox.Text.Trim(), StringComparison.Ordinal);
        ResetNameButton.ToolTip = name is null ? null : Localizer.Format("EditItem.ResetName.Tip", name);
    }

    /// <summary>
    /// Puts the default name in the box, where it is shown on the dock as typing would be, and
    /// saved — or not — with everything else.
    /// </summary>
    private void ResetName()
    {
        if (DefaultName() is not { } name)
        {
            return;
        }

        NameBox.Text = name;

        // The button greys as the name changes, and would leave the keyboard nowhere.
        NameBox.Focus();
        NameBox.CaretIndex = name.Length;
    }

    private void ChooseImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get("EditItem.ChooseIcon.Title"),
            Filter = FileFilters.Images,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            UseImage(dialog.FileName);
        }
    }

    /// <summary>Shows a file's thumbnail once made, if the file is what the item opens now.</summary>
    private void OnThumbnailDrawn(string path) => Dispatcher.BeginInvoke(() =>
    {
        if (IsLoaded && string.Equals(path, EditedTargetPath, StringComparison.OrdinalIgnoreCase))
        {
            RefreshIcon();
        }
    });

    private void OnSlowPathsRead() => Dispatcher.BeginInvoke(() =>
    {
        if (IsLoaded && (SlowPaths.IsSlow(EditedTargetPath) || SlowPaths.IsSlow(_iconPath)))
        {
            RefreshIcon();
        }
    });

    // ---- open with --------------------------------------------------------------------------

    /// <summary>
    /// Fills the card: a row per app, in order, with its place, its icon, its name and the buttons
    /// that move it and take it off — Windows' own among them, marked, from the start (see
    /// <see cref="OpenWithApps.StartingList"/>) — or, for a type Windows has no app for, a row
    /// saying so; and under them what a click on the item does.
    /// </summary>
    private void ShowOpenWith()
    {
        OpenWithList.Children.Clear();
        var extension = Path.GetExtension(_openWithFor);
        var windows = OpenWithApps.DefaultFor(extension);

        if (_openWith.Count == 0)
        {
            OpenWithList.Children.Add(OpenWithRow(null, Localizer.Get("EditItem.OpenWith.NoDefault"), null, tag: null, -1));
        }

        // Windows' own shown as the app it is set to now; one chosen by name that Windows has since
        // made its default, beside Windows' own, said to be the same — the dock offers it once.
        var followsWindows = _openWith.Any(app => app.Default);
        for (var i = 0; i < _openWith.Count; i++)
        {
            var app = _openWith[i];
            if (app.Default)
            {
                var now = OpenWithApps.Resolve(app, extension);
                OpenWithList.Children.Add(OpenWithRow(
                    now is null ? null : OpenWithApps.IconOf(now, extension),
                    now?.Name ?? Localizer.Get("EditItem.OpenWith.NoDefault"),
                    now?.Program,
                    Localizer.Get("EditItem.OpenWith.Default"),
                    i));
                continue;
            }

            var same = followsWindows && windows is not null && OpenWithApps.Matches(app, windows.Name, windows.Program);
            OpenWithList.Children.Add(OpenWithRow(
                OpenWithApps.IconOf(app, extension),
                app.Name,
                app.Program,
                same ? Localizer.Get("EditItem.OpenWith.SameAsDefault") : null,
                i));
        }

        var full = _openWith.Count >= PinnedAppSetting.MostOpenWith;
        AddOpenWithButton.IsEnabled = !full;
        AddOpenWithButton.Opacity = full ? DisabledOpacity : 1;
        AddOpenWithButton.ToolTip = full ? Localizer.Get("EditItem.OpenWith.Limit") : null;
        ToolTipService.SetShowOnDisabled(AddOpenWithButton, true);

        OpenWithHint.Text = _openWith.Count switch
        {
            0 => Localizer.Get("EditItem.OpenWith.Hint.None"),
            1 => Localizer.Get("EditItem.OpenWith.Hint.One"),
            _ => Localizer.Get("EditItem.OpenWith.Hint.Several")
        };
    }

    /// <summary>
    /// One row of the card: the app's place in the order, its icon and name, <em>Windows default</em>
    /// beside the one Windows opens the type with, and — for an app chosen, not Windows' own shown
    /// in their absence (<paramref name="index"/> −1) — up, down and remove.
    /// </summary>
    private Border OpenWithRow(ImageSource? icon, string name, string? program, string? tag, int index)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(22) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        // Its place: what a number key picks it by once the apps are offered round the item.
        if (index >= 0)
        {
            var place = new TextBlock
            {
                Text = (index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture),
                Style = (Style)FindResource("Hint"),
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(place);
        }

        FrameworkElement picture = icon is null
            ? MenuIcons.Glyph(MenuGlyph.Apps)
            : new Image
            {
                Source = icon,
                Width = 20,
                Height = 20,
                VerticalAlignment = VerticalAlignment.Center
            };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        picture.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(picture, 1);
        grid.Children.Add(picture);

        var label = new TextBlock
        {
            Text = name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = program is { Length: > 0 } && Path.IsPathFullyQualified(program) ? program : null
        };
        Grid.SetColumn(label, 2);
        grid.Children.Add(label);

        if (tag is not null)
        {
            var said = new TextBlock
            {
                Text = tag,
                Style = (Style)FindResource("Hint"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(said, 3);
            grid.Children.Add(said);
        }

        if (index >= 0)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            buttons.Children.Add(RowButton(
                MenuGlyph.MoveUp, Localizer.Get("Settings.Items.MoveUp"), index > 0, () => MoveOpenWith(index, -1)));
            buttons.Children.Add(RowButton(
                MenuGlyph.MoveDown, Localizer.Get("Settings.Items.MoveDown"), index < _openWith.Count - 1, () => MoveOpenWith(index, 1)));
            // The last app stays: a file always has one to open with.
            var last = _openWith.Count <= 1;
            buttons.Children.Add(RowButton(
                MenuGlyph.Close,
                Localizer.Get("Common.Remove"),
                !last,
                () => RemoveOpenWith(index),
                last ? Localizer.Get("EditItem.OpenWith.KeepOne") : null,
                danger: true));
            Grid.SetColumn(buttons, 4);
            grid.Children.Add(buttons);
        }

        var row = new Border
        {
            Child = grid,
            MinHeight = 40,
            Padding = new Thickness(10, 4, 4, 4),
            Margin = new Thickness(0, 0, 0, RowGap),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            RenderTransform = new TranslateTransform()
        };
        row.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        row.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        AutomationProperties.SetName(row, tag is null ? name : $"{name}, {tag}");
        if (index >= 0)
        {
            MakeClickable(row, index);
        }

        return row;
    }

    /// <summary>The room under each row, in DIPs.</summary>
    private const double RowGap = 4;

    /// <summary>How long the other rows take to slide aside for a row dragged past them, and a row let go to settle in its place.</summary>
    private const double RowSlideMs = 150;

    /// <summary>
    /// The row pressed, for a drag: the row, its place, where the pointer went down on the list,
    /// and how far one row is from the next; null while none is.
    /// </summary>
    private (Border Row, int From, double StartY, double Step)? _rowPress;

    /// <summary>Whether the row pressed has been pulled far enough to be dragging.</summary>
    private bool _rowDragging;

    /// <summary>The place the row being dragged would go, let go now.</summary>
    private int _rowTarget;

    /// <summary>
    /// Lets a row be clicked, anywhere on it but its buttons, for the apps' menu to put another app
    /// in its place (<see cref="ShowAppMenu"/>) — lit under the pointer, as the theme lights what
    /// can be clicked — and, with two or more, dragged to another place among the rest: it comes up
    /// off the list and follows the pointer, held to the list's ends; the others slide aside to
    /// make its room; let go, it eases into that room and the order is the new one.
    /// </summary>
    private void MakeClickable(Border row, int index)
    {
        row.ToolTip = _openWith.Count > 1
            ? Localizer.Get("EditItem.OpenWith.ChangeOrMove")
            : Localizer.Get("EditItem.OpenWith.Change");
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
        row.MouseLeave += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_rowPress is not null || OnAButton(e.OriginalSource as DependencyObject, row))
            {
                return;
            }

            _rowPress = (row, index, e.GetPosition(OpenWithList).Y, row.ActualHeight + RowGap);
            _rowDragging = false;
            row.CaptureMouse();
            e.Handled = true;
        };
        row.MouseMove += (_, e) =>
        {
            if (_rowPress is { } press && ReferenceEquals(press.Row, row))
            {
                DragRow(press, e.GetPosition(OpenWithList).Y);
            }
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (_rowPress is { } press && ReferenceEquals(press.Row, row))
            {
                var clicked = !_rowDragging;
                DropRow(press, _rowDragging ? _rowTarget : press.From);

                // Let go where it was pressed: a click, for another app in its place.
                if (clicked)
                {
                    ShowAppMenu(row, index);
                }
            }
        };

        // Taken from it some other way — the window losing the foreground: back where it was.
        row.LostMouseCapture += (_, _) =>
        {
            if (_rowPress is { } press && ReferenceEquals(press.Row, row))
            {
                DropRow(press, press.From);
            }
        };
    }

    /// <summary>Whether a press landed on one of a row's buttons, which are the buttons' to answer.</summary>
    private static bool OnAButton(DependencyObject? at, Border row)
    {
        for (; at is not null && !ReferenceEquals(at, row); at = VisualTreeHelper.GetParent(at))
        {
            if (at is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }

    private void DragRow((Border Row, int From, double StartY, double Step) press, double y)
    {
        var moved = y - press.StartY;
        if (!_rowDragging)
        {
            // One alone has nowhere to go.
            if (_openWith.Count < 2 || Math.Abs(moved) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            // Up off the list, over the rows it passes.
            _rowDragging = true;
            _rowTarget = press.From;
            Panel.SetZIndex(press.Row, 1);
            press.Row.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.25
            };
        }

        var count = _openWith.Count;
        var offset = Math.Clamp(moved, -press.From * press.Step, (count - 1 - press.From) * press.Step);
        var lifted = (TranslateTransform)press.Row.RenderTransform;
        lifted.BeginAnimation(TranslateTransform.YProperty, null);
        lifted.Y = offset;

        var target = DropPlace(press.From, offset, press.Step, count);
        if (target == _rowTarget)
        {
            return;
        }

        _rowTarget = target;
        for (var i = 0; i < OpenWithList.Children.Count; i++)
        {
            if (i != press.From && OpenWithList.Children[i] is Border { RenderTransform: TranslateTransform shift })
            {
                Slide(shift, shift.Y, MadeWayBy(i, press.From, target, press.Step));
            }
        }
    }

    /// <summary>
    /// Where a row dragged from <paramref name="from"/> goes, let go <paramref name="offset"/> from
    /// its place, among <paramref name="count"/> rows <paramref name="step"/> apart: the place it is
    /// nearer, never past either end.
    /// </summary>
    public static int DropPlace(int from, double offset, double step, int count) =>
        step <= 0 || count <= 0 ? Math.Max(0, from) : Math.Clamp((int)Math.Round(from + (offset / step)), 0, count - 1);

    /// <summary>
    /// How far the row at <paramref name="place"/> moves to make room for one dragged from
    /// <paramref name="from"/> to <paramref name="target"/>: a row towards the dragged one's place,
    /// for those between, and not at all for the rest.
    /// </summary>
    public static double MadeWayBy(int place, int from, int target, double step) =>
        from < place && place <= target ? -step
        : target <= place && place < from ? step
        : 0;

    /// <summary>
    /// Lets the row go at <paramref name="to"/> — its own place, for a press that never became a
    /// drag or one called off — and has it ease there from where it was let go.
    /// </summary>
    private void DropRow((Border Row, int From, double StartY, double Step) press, int to)
    {
        _rowPress = null;
        var dragged = _rowDragging;
        _rowDragging = false;
        if (press.Row.IsMouseCaptured)
        {
            press.Row.ReleaseMouseCapture();
        }

        if (!dragged)
        {
            return;
        }

        // Where it is drawn now, from the place it is going to.
        var landing = ((TranslateTransform)press.Row.RenderTransform).Y - ((to - press.From) * press.Step);
        if (to != press.From)
        {
            var app = _openWith[press.From];
            _openWith.RemoveAt(press.From);
            _openWith.Insert(to, app);
        }

        OpenWithChanged();
        if (to < OpenWithList.Children.Count && OpenWithList.Children[to] is Border { RenderTransform: TranslateTransform settle })
        {
            Slide(settle, landing, 0);
        }
    }

    /// <summary>Eases a row's offset from one place to another, smoothstepped; at once where Windows' animations are off.</summary>
    private static void Slide(TranslateTransform shift, double from, double to)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            shift.Y = to;
            return;
        }

        shift.BeginAnimation(
            TranslateTransform.YProperty,
            new System.Windows.Media.Animation.DoubleAnimation(from, to, TimeSpan.FromMilliseconds(RowSlideMs))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                }
            });
    }

    /// <summary>
    /// How the card's buttons are drawn while they can do nothing: faded, as the dock draws what
    /// cannot be opened. The theme's own disabled look — a glyph a shade greyer, much the same
    /// frame — was taken for a button that worked (reported 2026-12-05).
    /// </summary>
    private const double DisabledOpacity = 0.4;

    /// <summary>
    /// The apps changed — one added, taken off or moved: the rows made again, and the icon and the
    /// type's list read again, the apps' icons being one of the marks a file can show.
    /// </summary>
    private void OpenWithChanged()
    {
        ShowOpenWith();
        RefreshIcon();
    }

    /// <summary>
    /// A small button of a row, drawn as its glyph and named for what it does — faded while it can
    /// do nothing (<see cref="DisabledOpacity"/>), and its tooltip then why, where <paramref name="why"/> says.
    /// </summary>
    /// <param name="danger">
    /// For what takes something away: the glyph in the theme's critical red, as the dock's menus and
    /// the settings dialog paint their <em>Remove</em>.
    /// </param>
    private static Button RowButton(
        MenuGlyph glyph, string name, bool enabled, Action action, string? why = null, bool danger = false)
    {
        var symbol = MenuIcons.Glyph(glyph);
        symbol.FontSize = 12;
        if (danger)
        {
            symbol.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        }
        else
        {
            // In the colour the theme gives the button's content, grey while the button is: content
            // of its own inherits from the button rather than from where the theme sets that colour,
            // and the window's text style would hold it to the ordinary colour besides.
            symbol.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding
            {
                Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty),
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ContentPresenter), 1)
            });
        }

        var button = new Button
        {
            Content = symbol,
            Width = 32,
            Height = 30,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = !enabled && why is not null ? why : name,
            IsEnabled = enabled,
            Opacity = enabled ? 1 : DisabledOpacity
        };
        ToolTipService.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>
    /// The apps that can be added — or put in place of the app of the row at
    /// <paramref name="replacing"/>: those Windows offers for the file's type, the default and the
    /// ones it recommends first, the rest under <em>More apps</em>, less the ones on the list
    /// already; and a program from disk. Opened under <paramref name="anchor"/>.
    /// </summary>
    private void ShowAppMenu(UIElement anchor, int replacing = -1)
    {
        var extension = Path.GetExtension(_openWithFor);
        var current = replacing >= 0 && replacing < _openWith.Count ? _openWith[replacing] : null;
        var others = _openWith.Where(app => !ReferenceEquals(app, current)).ToList();
        var followsWindows = others.Any(app => app.Default);
        void Pick(OpenWithApp app)
        {
            if (current is null)
            {
                AddOpenWith(app);
            }
            else
            {
                ReplaceOpenWith(replacing, app);
            }
        }

        // Not one there already — the row's own included — nor the app Windows has now, which
        // Windows' own stands for: by name it would be the same app twice in the menu.
        var choices = OpenWithApps.For(extension)
            .Where(choice => !choice.IsDefault
                && !_openWith.Any(app => !app.Default && OpenWithApps.Matches(app, choice.Name, choice.Program)))
            .ToList();

        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            FlowDirection = Localizer.FlowDirection
        };

        // Windows' own first, where it is not on the list: whichever app Windows is set to.
        if (!followsWindows && current is not { Default: true } && OpenWithApps.DefaultFor(extension) is { } windows)
        {
            var name = Localizer.Format("EditItem.OpenWith.DefaultApp", windows.Name);
            var entry = MenuHost.Item(
                new TextBlock { Text = name },
                (object?)MenuIcons.Picture(OpenWithApps.IconOf(windows)) ?? MenuIcons.Glyph(MenuGlyph.Apps),
                () => Pick(OpenWithApp.WindowsDefault()));
            AutomationProperties.SetName(entry, name);
            menu.Items.Add(entry);
            menu.Items.Add(new Separator());
        }

        var first = choices.Where(choice => choice.IsDefault || choice.IsRecommended).ToList();
        var rest = choices.Where(choice => !choice.IsDefault && !choice.IsRecommended).ToList();
        foreach (var choice in first)
        {
            menu.Items.Add(ChoiceEntry(choice, Pick));
        }

        if (rest.Count > 0)
        {
            ItemsControl into = menu;
            if (first.Count > 0)
            {
                var more = new MenuEntry
                {
                    Header = Localizer.Get("EditItem.OpenWith.More"),
                    Icon = MenuIcons.Glyph(MenuGlyph.More)
                };
                menu.Items.Add(more);
                into = more;
            }

            foreach (var choice in rest)
            {
                into.Items.Add(ChoiceEntry(choice, Pick));
            }
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(MenuHost.Item(Localizer.Get("EditItem.OpenWith.Browse"), MenuGlyph.Browse, () => BrowseForOpenWith(Pick)));
        menu.IsOpen = true;
    }

    /// <summary>One app of Windows' list as an entry of the apps' menu, by its icon and name.</summary>
    private static MenuItem ChoiceEntry(OpenWithChoice choice, Action<OpenWithApp> pick)
    {
        var name = choice.Name;

        // The name as a text block, so an app's own underscore is not taken for an access key.
        var entry = MenuHost.Item(
            new TextBlock { Text = name },
            (object?)MenuIcons.Picture(OpenWithApps.IconOf(choice)) ?? MenuIcons.Glyph(MenuGlyph.Apps),
            () => pick(choice.ToApp()));
        AutomationProperties.SetName(entry, name);
        return entry;
    }

    /// <summary>Picks a program from disk — as Windows' list has it, if it is on the list.</summary>
    private void BrowseForOpenWith(Action<OpenWithApp> pick)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get("EditItem.OpenWith.Browse.Title"),
            Filter = FileFilters.Programs,
            CheckFileExists = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var listed = OpenWithApps.For(Path.GetExtension(_openWithFor))
            .FirstOrDefault(choice => string.Equals(choice.Program, dialog.FileName, StringComparison.OrdinalIgnoreCase));
        pick(listed?.ToApp() ?? OpenWithApps.FromProgram(dialog.FileName));
    }

    private void AddOpenWith(OpenWithApp app)
    {
        if (_openWith.Count >= PinnedAppSetting.MostOpenWith
            || _openWith.Any(chosen => app.Default
                ? chosen.Default
                : !chosen.Default && string.Equals(chosen.Program, app.Program, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _openWith.Add(app);
        OpenWithChanged();
    }

    /// <summary>Puts an app in place of the app of the row at <paramref name="index"/> — not one on the list already.</summary>
    private void ReplaceOpenWith(int index, OpenWithApp app)
    {
        if (index < 0 || index >= _openWith.Count
            || _openWith.Where((_, at) => at != index).Any(chosen => app.Default
                ? chosen.Default
                : !chosen.Default && string.Equals(chosen.Program, app.Program, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _openWith[index] = app;
        OpenWithChanged();
    }

    private void MoveOpenWith(int index, int delta)
    {
        var to = index + delta;
        if (index < 0 || index >= _openWith.Count || to < 0 || to >= _openWith.Count)
        {
            return;
        }

        // How far one row is from the next, read before the rows are made again.
        var step = OpenWithList.Children[index] is FrameworkElement was ? was.ActualHeight + RowGap : 0;
        (_openWith[index], _openWith[to]) = (_openWith[to], _openWith[index]);
        OpenWithChanged();

        // The two change places on the screen as in the list: each slides from where it was, the
        // one moved over the other.
        if (step > 0
            && OpenWithList.Children[to] is Border { RenderTransform: TranslateTransform moved } movedRow
            && OpenWithList.Children[index] is Border { RenderTransform: TranslateTransform passed })
        {
            Panel.SetZIndex(movedRow, 1);
            Slide(moved, (index - to) * step, 0);
            Slide(passed, (to - index) * step, 0);
        }

        // The keys stay with the app moved, on the same button of its new row.
        FocusRowButton(to, delta < 0 ? 0 : 1);
    }

    private void RemoveOpenWith(int index)
    {
        // Never the last: a file always has one app to open with.
        if (index < 0 || index >= _openWith.Count || _openWith.Count <= 1)
        {
            return;
        }

        _openWith.RemoveAt(index);
        OpenWithChanged();

        // The row gone, the keys go to the add button rather than nowhere.
        AddOpenWithButton.Focus();
    }

    /// <summary>Gives the keys to one of a row's buttons — 0 up, 1 down — or, greyed, the next that is not.</summary>
    private void FocusRowButton(int row, int button)
    {
        if (row < 0 || row >= OpenWithList.Children.Count
            || OpenWithList.Children[row] is not Border { Child: Grid grid }
            || grid.Children.OfType<StackPanel>().FirstOrDefault() is not { } buttons)
        {
            return;
        }

        var candidates = buttons.Children.OfType<Button>().ToList();
        (candidates.Skip(button).FirstOrDefault(candidate => candidate.IsEnabled)
            ?? candidates.FirstOrDefault(candidate => candidate.IsEnabled))?.Focus();
    }

    private void RefreshIcon()
    {
        // Preview exactly what the dock will show, by asking for it the same way — and
        // against the edited target, so changing what the item opens changes its icon here
        // rather than only after saving.
        var preview = new DockItem
        {
            Id = Item.Id,
            Label = Item.Label,
            TargetPath = EditedTargetPath,
            Aumid = EditedAumid,
            IconPath = _iconPath,
            UseIconNotThumbnail = UseIconBox.IsChecked == true,
            FolderColor = EditedFolderColor,
            FolderSymbol = EditedFolderSymbol,
            FolderText = EditedFolderText,
            FolderSymbolTone = EditedFolderSymbolTone,
            IsGroup = Item.IsGroup,
            Children = Item.Children,

            // The apps it opens with as they stand, for the mark they make.
            OpensDocument = OpensDocument,
            OpenWith = EditedOpenWith ?? [],

            // An icon set matches a shortcut by what it points at, as the dock does.
            LinkTarget = PinnedAppsService.ResolveLinkTarget(EditedTargetPath)
        };

        // A drawn folder is drawn here without being kept. LoadIcon keeps what it is given, and
        // dragging the colour wheel would leave a folder in its caches for every colour passed.
        var drawsFolder = DrawsFolder && _iconPath is not { Length: > 0 };
        IconPreview.Source = drawsFolder
            ? FolderArt.Draw(FolderArt.Look(_folderColor, _folderSymbol, _folderText, _tone))
            : PinnedAppsService.LoadIcon(preview, _iconSet);

        // Offered for a folder only; a target changed to something else closes what it opened.
        var isFolder = IsFolderTarget();
        CustomizeButton.Visibility = isFolder ? Visibility.Visible : Visibility.Collapsed;
        if (!isFolder)
        {
            CustomizeButton.IsChecked = false;
        }

        // Offered for a file with a thumbnail only, and greyed while a chosen image is shown, which wins
        // over the thumbnail and the icon alike.
        UseIconBox.Visibility = !IsStoreTarget && PinnedAppsService.HasThumbnail(EditedTargetPath)
            ? Visibility.Visible
            : Visibility.Collapsed;
        UseIconBox.IsEnabled = _iconPath is not { Length: > 0 };

        // Offered for a drive only.
        var drive = OpensDrive ? Visibility.Visible : Visibility.Collapsed;
        ShowDriveSpaceBox.Visibility = drive;
        ShowDriveLetterBox.Visibility = drive;

        // Offered for a file the dock would show the type of — the preview, asked as the dock
        // asks and with nothing chosen, has just said how: what opens it — the apps' icons where
        // apps are chosen, else the type's — on those and on a thumbnail, the badge on an icon.
        // Until a hand chooses, the list shows that, and follows it.
        FileTypeMark? own = preview.OpenWithIcons.Count > 0 || preview.TypeIcon is not null ? FileTypeMark.Icon
            : preview.TypeLabel is not null ? FileTypeMark.Badge
            : null;
        FileTypeRow.Visibility = !drawsFolder && own is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_appMark is not null)
        {
            // Each key written out whole, so the strings' tests find it used.
            _appMark.Content = OpenWithApps.Effective(EditedOpenWith ?? [], Path.GetExtension(OpensDocument)).Count > 1
                ? Localizer.Get("EditItem.FileType.Apps")
                : Localizer.Get("EditItem.FileType.App");
        }

        if (own is { } fallback)
        {
            _showingFileType = true;
            FileTypeBox.SelectedIndex = (int)(_fileTypeChosen ?? fallback);
            _showingFileType = false;
        }

        // Offered for a program only. Here with the icon because it follows the target the same
        // way, and is asked as rarely: a shortcut is read to see what it points at.
        RunAsAdminBox.Visibility = TargetElevates ? Visibility.Visible : Visibility.Collapsed;

        // Offered for a file only, and read again only when the file changes: the rows ask the
        // shell for the apps of its type and their icons.
        var document = OpensDocument;
        OpenWithCard.Visibility = document is null ? Visibility.Collapsed : Visibility.Visible;
        if (document is not null && !string.Equals(document, _openWithFor, StringComparison.OrdinalIgnoreCase))
        {
            // A list that is only Windows' own app for the file before — or none — becomes the new
            // file's own: another type has another default. One the user made is kept.
            var before = _openWithFor;
            _openWithFor = document;
            if (_openWith.Count == 0
                || (before is not null
                    && OpenWithApps.ToKeep(_openWith, OpenWithApps.DefaultFor(Path.GetExtension(before))) is null))
            {
                var started = OpenWithApps.StartingList(null, OpenWithApps.DefaultFor(Path.GetExtension(document)));
                _openWith.Clear();
                _openWith.AddRange(started);
            }

            ShowOpenWith();
        }

        // Says where the picture comes from, which with a set in use is not always the app:
        // the set is asked the same question the dock will ask it.
        IconPathText.Text = _iconPath is { Length: > 0 }
            ? Path.GetFileName(_iconPath)
            : Item.IsGroup
                ? Localizer.Get("EditItem.UsingGroupItems")
            : PinnedAppsService.ThumbnailFor(preview) is not null
                ? Localizer.Get("EditItem.UsingThumbnail")
            : drawsFolder
                ? Localizer.Get("EditItem.UsingFolder")
            : _iconSet is not null && _iconSet.FileFor(PinnedAppsService.SubjectOf(preview, _iconSet)) is not null
                ? Localizer.Format("EditItem.UsingSetIcon", _iconSet.Name)
                : Localizer.Get("EditItem.UsingOwnIcon");
    }
}
