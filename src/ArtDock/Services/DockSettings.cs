using System.Text.Json.Serialization;
using ArtDock.Dock;

namespace ArtDock.Services;

/// <summary>One pinned application, as stored on disk.</summary>
public sealed class PinnedAppSetting
{
    /// <summary>What tells this pin from every other, for as long as it is on the dock.</summary>
    /// <remarks>
    /// Neither of the obvious stand-ins will do. The position changes with every reorder, which
    /// is exactly when the dock's icons have to keep their elements — and their slide — across
    /// a rebuild, and the settings dialog has to put its rows in the dock's new order without
    /// losing an unsaved rename. The target is not there for a separator or a Store app, and
    /// the edit dialog can set one pin's to another's. So the menu's <em>Remove</em> and
    /// <em>Edit</em> find their pin by this, and it must be unique: see
    /// <see cref="DockSettings.RepairPinIds"/>.
    /// </remarks>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// What the item is called, never longer than <see cref="MaxLabelLength"/>: a longer name,
    /// however it arrives — typed, read off a program, or from a settings file written before
    /// the limit — is cut to it here, so nothing else has to. The light and dark switch is called
    /// by the mode Windows is in now, and the weather by the weather now, whatever was stored.
    /// </summary>
    public string Label
    {
        get => DockCommands.IsThemeSwitch(TargetPath)
            ? DockCommands.ThemeLabel
            : DockCommands.IsWeather(TargetPath) ? DockCommands.WeatherLabel : _label;
        set => _label = ClampLabel(value);
    }

    private string _label = string.Empty;

    /// <summary>The most characters an item's name may have.</summary>
    public const int MaxLabelLength = 45;

    /// <summary>
    /// <paramref name="label"/> cut to <see cref="MaxLabelLength"/>, without splitting a
    /// surrogate pair, and with no trailing space left by the cut.
    /// </summary>
    public static string ClampLabel(string? label)
    {
        if (label is null)
        {
            return string.Empty;
        }

        if (label.Length <= MaxLabelLength)
        {
            return label;
        }

        var length = MaxLabelLength;
        if (char.IsHighSurrogate(label[length - 1]))
        {
            length--;
        }

        return label[..length].TrimEnd();
    }

    /// <summary>Filesystem target for a classic app. Null for Store apps.</summary>
    public string? TargetPath { get; set; }

    /// <summary>Application User Model ID for a Store app.</summary>
    public string? Aumid { get; set; }

    /// <summary>
    /// A custom icon chosen by the user, overriding whatever the shell would supply.
    /// Null means "use the target's own icon".
    /// </summary>
    public string? IconPath { get; set; }

    /// <summary>
    /// For a pin that opens a picture: draw it with the file's icon instead of its thumbnail.
    /// </summary>
    /// <remarks>
    /// Off by default, so a picture is shown as itself — and so a file written before this
    /// existed, which has no such property, draws its pictures the new way. An image chosen
    /// in <see cref="IconPath"/> wins over both.
    /// </remarks>
    public bool UseIconNotThumbnail { get; set; }

    /// <summary>
    /// For a drive: leave out the bar that shows how full it is. Off by default, so a drive
    /// shows it. Left out of the file while off.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideDriveSpace { get; set; }

    /// <summary>
    /// For a drive: leave out its letter on the icon. Off by default, so a drive shows it. Left
    /// out of the file while off.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideDriveLetter { get; set; }

    /// <summary>
    /// For a file: how it shows its type on the dock — <c>Hidden</c>, <c>Icon</c> or <c>Badge</c>
    /// (<see cref="Dock.FileTypeMark"/>) — or null, as most are, for its own: the type's icon on a
    /// thumbnail, the badge on a file shown by its icon. Left out of the file while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FileType { get; set; }

    /// <summary>
    /// For a folder: its colour, as <c>#RRGGBB</c>, which has the dock draw it in place of the
    /// shell's folder icon. Null keeps the shell's.
    /// </summary>
    /// <remarks>
    /// The folder is drawn from this, <see cref="FolderSymbol"/> or <see cref="FolderText"/>, and
    /// <see cref="FolderSymbolTone"/> every time the pins are read — see <c>FolderArt</c> — and
    /// never saved as a picture, so these values are the whole of it: a reinstall or an import
    /// loses nothing. An image chosen in <see cref="IconPath"/> still wins over it.
    /// </remarks>
    public string? FolderColor { get; set; }

    /// <summary>
    /// The symbol pressed into such a folder: a glyph of the system's symbol font, as its code
    /// point in hex — <c>E896</c> is Downloads. Null for none; means nothing while
    /// <see cref="FolderColor"/> is null.
    /// </summary>
    public string? FolderSymbol { get; set; }

    /// <summary>
    /// Up to six characters on such a folder in place of a symbol. Its own property rather than
    /// a form of <see cref="FolderSymbol"/>, so that text reading <c>E896</c> can never be taken
    /// for the glyph. Null for none.
    /// </summary>
    public string? FolderText { get; set; }

    /// <summary>
    /// What the symbol or text is painted in: <c>White</c>, <c>Black</c>, or null for a deeper
    /// shade of the folder's own colour.
    /// </summary>
    public string? FolderSymbolTone { get; set; }

    /// <summary>
    /// Start the program as administrator when the pin is clicked, as Windows' own
    /// <em>Run this program as an administrator</em> does — Windows asks every time.
    /// </summary>
    /// <remarks>
    /// Off by default, and means nothing for a pin that cannot be started that way: see
    /// <c>DockItem.CanRunAsAdministrator</c>. Only a launch is elevated — a click on a pin whose
    /// program is already open brings its window forward, as for any other.
    /// </remarks>
    public bool RunAsAdministrator { get; set; }

    /// <summary>
    /// For a file: the apps it opens with, in order, at most <see cref="MostOpenWith"/> — or null,
    /// as most are, for the one Windows opens it with. One opens it; two or more are offered on a
    /// click, to choose from. Left out of the file while null.
    /// </summary>
    /// <remarks>
    /// Tidied as it is set, however it arrives — the item editor, or a file edited by hand: an app
    /// with nothing to start is left out, so is one already there, and the rest are cut to
    /// <see cref="MostOpenWith"/>. None left is null.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OpenWithApp>? OpenWith
    {
        get => _openWith;
        set => _openWith = OpenWithApp.Tidy(value);
    }

    private List<OpenWithApp>? _openWith;

    /// <summary>The most apps a file can be set to open with.</summary>
    public const int MostOpenWith = 4;

    /// <summary>
    /// The label's typeface, as files written before the lettering was the dock's carry it.
    /// </summary>
    /// <remarks>
    /// Read and never written. Every pin held the same lettering by then — the item editor
    /// wrote its choice to all of them — so <see cref="DockSettings.AdoptPinLettering"/> takes
    /// it from the first pin that has one into <see cref="DockSettings.LabelFontFamily"/> and
    /// its two companions as the file is read, and empties these. Nothing else reads them.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FontFamily { get; set; }

    /// <summary>The label's size, read from older files as <see cref="FontFamily"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FontSize { get; set; }

    /// <summary>The label's emphasis, read from older files as <see cref="FontFamily"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FontStyle { get; set; }

    /// <summary>A divider rather than an application; launches nothing.</summary>
    public bool IsSeparator { get; set; }

    /// <summary>
    /// For a group of the dock's own (<see cref="IsGroup"/>), what it holds, in its order: the
    /// first four are what its icon shows. Null for every other pin, and left out of the file.
    /// </summary>
    /// <remarks>
    /// One level deep: what a group holds is never a group, nor a separator — the dock
    /// refuses both on the way in, and leaves out any a hand-edited file puts there.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PinnedAppSetting>? Items { get; set; }

    /// <summary>Whether this is a group of the dock's own, which holds <see cref="Items"/>.</summary>
    [JsonIgnore]
    public bool IsGroup => !IsSeparator && DockCommands.IsGroup(TargetPath);

    /// <summary>
    /// A copy of the pin, its group's items copied too — never shared, or the settings
    /// dialog's preview and the store would hold the same list, and Cancel would stop cancelling.
    /// </summary>
    public PinnedAppSetting Clone() => new()
    {
        Id = Id,
        Label = Label,
        TargetPath = TargetPath,
        Aumid = Aumid,
        IconPath = IconPath,
        UseIconNotThumbnail = UseIconNotThumbnail,
        HideDriveSpace = HideDriveSpace,
        HideDriveLetter = HideDriveLetter,
        FileType = FileType,
        FolderColor = FolderColor,
        FolderSymbol = FolderSymbol,
        FolderText = FolderText,
        FolderSymbolTone = FolderSymbolTone,
        RunAsAdministrator = RunAsAdministrator,
        OpenWith = OpenWith?.Select(app => app.Clone()).ToList(),

        // Not the pin's lettering, which is only ever read from an older file and is moved
        // to the dock's as it is read — see AdoptPinLettering.
        IsSeparator = IsSeparator,
        AddedAt = AddedAt,
        Items = Items is null ? null : [.. Items.Select(item => item.Clone())]
    };

    /// <summary>
    /// When the pin was put on the dock, in UTC — what the settings dialog's Items page marks a
    /// recently added row by (<see cref="IsRecent"/>). Null for a pin from before this was kept,
    /// and for the set a new dock starts with, which nobody added.
    /// </summary>
    /// <remarks>
    /// Stamped where a pin is added — a drop, the dock's Add menu, the Items page — and not where
    /// one is made: pins are made for the drop preview and the starter set too.
    /// </remarks>
    public DateTimeOffset? AddedAt { get; set; }

    /// <summary>How long a pin counts as recently added: a day, asked for on 2026-10-03.</summary>
    public static readonly TimeSpan RecentFor = TimeSpan.FromDays(1);

    /// <summary>
    /// Whether the pin was added within <see cref="RecentFor"/> of <paramref name="now"/>. Not one
    /// stamped more than a minute ahead of it, so a clock put back does not leave a pin new for
    /// as long as it takes to catch up.
    /// </summary>
    public bool IsRecent(DateTimeOffset now) =>
        !IsSeparator
        && AddedAt is { } added
        && added <= now + TimeSpan.FromMinutes(1)
        && now - added < RecentFor;
}

/// <summary>
/// An app a file pin is set to open with (<see cref="PinnedAppSetting.OpenWith"/>): one of the
/// apps Windows offers for the file's type, or a program picked from disk.
/// </summary>
public sealed class OpenWithApp
{
    /// <summary>The app's name, as Windows' <em>Open with</em> list shows it; empty for <see cref="Default"/>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// What Windows' <em>Open with</em> list knows the app by: the program's full path, or, for a
    /// Store app with no program of its own, its name — <c>Photo Viewer</c>. See
    /// <c>Interop.OpenWithApps</c>. Empty for <see cref="Default"/>.
    /// </summary>
    public string Program { get; set; } = string.Empty;

    /// <summary>
    /// Not an app but whichever one Windows opens the file's type with, as it is set in Windows
    /// at the time: its name and icon are read from Windows when they are shown, and choosing it
    /// opens the file as Windows would. Left out of the file while off.
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-12-05: the list started with the default app by name, and Windows set to
    /// another left that app on the dock, with only the <em>Windows default</em> tag moving.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Default { get; set; }

    /// <summary>The entry that stands for the app Windows opens the type with (<see cref="Default"/>).</summary>
    public static OpenWithApp WindowsDefault() => new() { Default = true };

    /// <summary>A copy, never shared, as <see cref="PinnedAppSetting.Clone"/> needs.</summary>
    public OpenWithApp Clone() => new() { Name = Name, Program = Program, Default = Default };

    /// <summary>
    /// <paramref name="apps"/> as a pin keeps them: none with no program but the default, none
    /// twice — the same program, whatever the case, or a second default — and no more than
    /// <see cref="PinnedAppSetting.MostOpenWith"/>; null when none is left.
    /// </summary>
    public static List<OpenWithApp>? Tidy(IEnumerable<OpenWithApp?>? apps)
    {
        if (apps is null)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<OpenWithApp>();
        foreach (var app in apps)
        {
            if (app is { Default: true })
            {
                if (seen.Add(DefaultKey))
                {
                    kept.Add(WindowsDefault());
                }
            }
            else if (app?.Program?.Trim() is { Length: > 0 } program && seen.Add(program))
            {
                kept.Add(new OpenWithApp { Name = app.Name?.Trim() ?? string.Empty, Program = program });
            }

            if (kept.Count == PinnedAppSetting.MostOpenWith)
            {
                break;
            }
        }

        return kept.Count > 0 ? kept : null;
    }

    /// <summary>What the default is known by among the programs, where none can be called so.</summary>
    private const string DefaultKey = "\u0001default";

    /// <summary>The apps as one string, for telling whether two pins open with the same; null for none.</summary>
    public static string? KeyOf(IEnumerable<OpenWithApp>? apps) =>
        apps is null ? null : string.Join('\u001d', apps.Select(app => app.Default ? DefaultKey : app.Name + '\u001c' + app.Program));
}

/// <summary>
/// Everything the user can configure. Serialised as-is, so property names are the file
/// format — rename with care.
/// </summary>
public sealed class DockSettings
{
    // ---- format --------------------------------------------------------------

    /// <summary>The settings format this build writes and understands.</summary>
    /// <remarks>
    /// Do not bump this for adding a setting: an unknown property is ignored on read and a
    /// missing one falls back to its initialiser, so growing the file is already safe. It is
    /// for a change that would make an existing file mean the wrong thing — a property whose
    /// units, scale or meaning changed, or one that was split or removed. Bumping it then is
    /// what lets a migration tell "this file predates the change" from "the user chose that
    /// value", which is not recoverable after the fact. <see cref="Migrate"/> is where a file
    /// from an older format is brought up to this one.
    /// <para>
    /// 2, since 2026-10-01: the bar's stock colour and opacity. A file of format 1 that holds
    /// <c>#EEF1FF</c> at 0.76 holds the stock values of its day, which the dock never painted.
    /// </para>
    /// <para>
    /// A build older than a format still reads its files — nothing was renamed or removed —
    /// so going back a version by hand costs nothing; see docs/downloads.md.
    /// </para>
    /// </remarks>
    public const int CurrentVersion = 2;

    /// <summary>The format this file was written against.</summary>
    /// <remarks>
    /// Declared first so it is the first line of the file, where it can be read without
    /// parsing the rest. A file written before this field existed has no version, and would
    /// read as <see cref="CurrentVersion"/> by this initialiser; its contents are format 1,
    /// the one the field was introduced alongside, so <see cref="SettingsStore"/> stamps it 1
    /// as it is read, before <see cref="Migrate"/> sees it.
    /// </remarks>
    public int Version { get; set; } = CurrentVersion;

    // ---- appearance ----------------------------------------------------------

    // ---- limits --------------------------------------------------------------
    //
    // Named because three places need to agree on them: the clamps below, the sliders in the
    // settings dialog, and the window size the dock holds while those sliders are being
    // dragged.

    public const double IconSizeMin = 20;
    public const double IconSizeMax = 96;
    public const double ScaleMin = 1;
    public const double ScaleMax = 2.5;
    public const double InfluenceMax = 400;
    public const double GapMax = 40;

    public const double GapRatioMax = 0.6;

    /// <summary>Sixteen per cent, which is the eight pixels the dock has always sat at.</summary>
    public const double DefaultGapRatio = 0.16;

    public const double InfluenceIconsMin = 1;
    public const double InfluenceIconsMax = 6;

    public const double DefaultInfluenceIcons = 3;

    /// <summary>
    /// Resting icon size in DIPs — the most it is: the settings dialog calls it the dock's size.
    /// </summary>
    /// <remarks>
    /// A dock with more items than its display has room for at this size shrinks them, as far as
    /// <see cref="MinIconSize"/>, and grows them back as items go — see <c>Dock.DockFit</c>.
    /// </remarks>
    public double BaseSize { get; set; } = 50;

    /// <summary>The smallest a full dock shrinks its icons to, before the last go behind a "more" item.</summary>
    public const double DefaultMinIconSize = 32;

    /// <summary>
    /// How small the icons may be made to fit the display, in DIPs, before the last items go
    /// behind the overflow item. Never above <see cref="BaseSize"/>: see <see cref="IconFloor"/>.
    /// </summary>
    public double MinIconSize { get; set; } = DefaultMinIconSize;

    /// <summary>The size a full dock stops shrinking at: <see cref="MinIconSize"/>, but never more than the dock's own size.</summary>
    [JsonIgnore]
    public double IconFloor =>
        Math.Min(
            Math.Clamp(double.IsFinite(MinIconSize) ? MinIconSize : DefaultMinIconSize, IconSizeMin, IconSizeMax),
            IconSize);

    /// <summary>The dock's own size as the dock uses it, held to the slider's range.</summary>
    [JsonIgnore]
    public double IconSize => Math.Clamp(double.IsFinite(BaseSize) ? BaseSize : 50, IconSizeMin, IconSizeMax);

    /// <summary>Peak magnification, as a multiple of <see cref="BaseSize"/>.</summary>
    public double MaxScale { get; set; } = 1.4;

    /// <summary>
    /// How many icons either side of the pointer lift with it.
    /// </summary>
    /// <remarks>
    /// Counted in icons rather than measured in pixels, so that changing the icon size does
    /// not quietly change the wave. A range in pixels covers a different number of
    /// neighbours at every icon size — and since the falloff has to span whole icon pitches
    /// for the dock to spread without changing width, it was rounded to a count anyway. This
    /// is that count, said out loud.
    /// </remarks>
    public double? InfluenceIcons { get; set; }

    /// <summary>
    /// The old radius in pixels, kept only so a settings file written before the change is
    /// not thrown away. <see cref="Neighbours"/> converts it once.
    /// </summary>
    /// <remarks>
    /// Nullable, and with no default, precisely so that absent and zero are different
    /// things. A file written before the change always carries a number here; a settings
    /// object that has never seen one carries nothing, and takes the current default
    /// instead of being migrated from a value it never had.
    /// </remarks>
    public double? InfluenceRange { get; set; }

    /// <summary>
    /// The influence range in icons, converting a pre-existing pixel value if that is all
    /// there is.
    /// </summary>
    [JsonIgnore]
    public double Neighbours
    {
        get
        {
            if (InfluenceIcons is { } icons)
            {
                return Math.Clamp(icons, InfluenceIconsMin, InfluenceIconsMax);
            }

            if (InfluenceRange is not { } legacy)
            {
                return DefaultInfluenceIcons;
            }

            var size = Math.Clamp(BaseSize, IconSizeMin, IconSizeMax);
            var pitch = size + (size * GapFraction);
            if (pitch <= 0)
            {
                return DefaultInfluenceIcons;
            }

            // The same rounding the dock used to do to the pixel value, so a dock that has
            // been tuned comes across looking exactly as it did.
            return Math.Clamp(
                Math.Ceiling(Math.Clamp(legacy, 0, InfluenceMax) / pitch),
                InfluenceIconsMin,
                InfluenceIconsMax);
        }
    }

    /// <summary>
    /// Space between icons, as a fraction of the icon size.
    /// </summary>
    /// <remarks>
    /// Relative for the same reason the influence range is: a gap fixed in pixels is a
    /// different gap at every icon size, so the dock reads as more crowded the larger the
    /// icons get. Everything about the dock's geometry is now a multiple of one number.
    /// </remarks>
    public double? GapRatio { get; set; }

    /// <summary>
    /// The old gap in pixels, kept only so a settings file written before the change is not
    /// thrown away. Absent and zero are different things — see <see cref="InfluenceRange"/>.
    /// </summary>
    public double? Gap { get; set; }

    /// <summary>The gap as a fraction of the icon size, converting a pixel value if that is all there is.</summary>
    [JsonIgnore]
    public double GapFraction
    {
        get
        {
            if (GapRatio is { } ratio)
            {
                return Math.Clamp(ratio, 0, GapRatioMax);
            }

            if (Gap is not { } legacy)
            {
                return DefaultGapRatio;
            }

            var size = Math.Clamp(BaseSize, IconSizeMin, IconSizeMax);
            return size <= 0 ? DefaultGapRatio : Math.Clamp(legacy / size, 0, GapRatioMax);
        }
    }

    /// <summary>Opacity of the bar's fill, 0 to 1.</summary>
    public double BarOpacity { get; set; } = BarPalette.DefaultOpacity;

    /// <summary>
    /// The bar's fill colour as <c>#RRGGBB</c> — or anything <see cref="BarPalette.Parse"/> reads,
    /// CSS's <c>oklch()</c> among them. Alpha comes from <see cref="BarOpacity"/>, so the two
    /// settings stay independent — picking a colour must not silently reset how see-through the
    /// bar is.
    /// </summary>
    /// <remarks>
    /// Still written as hex, beside the exact colour in <see cref="BarColorOklch"/>: the settings
    /// file is shared by every copy of the dock on a machine, and one from before OKLCH reads an
    /// <c>oklch()</c> here as its stock colour — then, saving, writes the stock colour back over
    /// the one chosen.
    /// </remarks>
    public string BarColor { get; set; } = DefaultBarColor;

    /// <summary>
    /// The bar's colour exactly as it was chosen, as CSS writes OKLCH —
    /// <c>oklch(87.415% 0.06312 279.118)</c> — or null where there is none: a file from before
    /// it, or a colour written by hand into <see cref="BarColor"/>.
    /// </summary>
    /// <remarks>
    /// Unrounded (<see cref="BarPalette.ToOklch"/>), so the colour chosen is the colour kept —
    /// finer than eight bits a channel, and reaching past sRGB where the sliders were taken past
    /// it. Read through <see cref="ExactBarColor"/>, which trusts it only while it is still the
    /// colour in <see cref="BarColor"/>: a dock older than it changes that and leaves this behind.
    /// </remarks>
    public string? BarColorOklch { get; set; }

    /// <summary>The bar's colour as exactly as it is known — see <see cref="BarColorOklch"/>.</summary>
    [JsonIgnore]
    public string ExactBarColor => Exact(BarColor, BarColorOklch);

    /// <summary>
    /// The exact colour, while it still rounds to the colour beside it; otherwise that colour,
    /// which a dock that knows nothing of the exact one has changed since.
    /// </summary>
    private static string Exact(string color, string? oklch) =>
        BarPalette.TryParseOklch(oklch, out _) && BarPalette.Parse(oklch) == BarPalette.Parse(color)
            ? oklch!
            : color;

    /// <summary>The stock bar colour, and the fallback for anything unparseable.</summary>
    /// <remarks>The same colour as <see cref="BarPalette.Default"/>, which a test holds it to.</remarks>
    public const string DefaultBarColor = "#1F2227";

    /// <summary>
    /// The stock bar colour exactly, as the first ready-made look, Graphite, has it;
    /// <see cref="DefaultBarColor"/> is it to the nearest hex.
    /// </summary>
    public const string DefaultBarColorOklch = "oklch(25% 0.01 260)";

    /// <summary>
    /// The stock look before 2026-11-30, a pale frost at a half: what a format-1 file on its
    /// stock bar is moved to (<see cref="Migrate"/>), since that is what it showed.
    /// </summary>
    public const string FrostBarColor = "#CCD2FF";

    /// <summary>How opaque <see cref="FrostBarColor"/> was as the stock bar.</summary>
    public const double FrostBarOpacity = 0.5;

    /// <summary>
    /// Whether the bar fades from <see cref="BarColor"/> to <see cref="BarGradientColor"/>,
    /// along <see cref="BarGradientDirection"/>, rather than being one colour.
    /// </summary>
    /// <remarks>
    /// Both colours at <see cref="BarOpacity"/>, and both set aside, with the colour, while the
    /// bar matches the taskbar. Off by default: a new dock is one colour, as it always was.
    /// </remarks>
    public bool BarGradient { get; set; }

    /// <summary>
    /// The colour the gradient ends in, written as <see cref="BarColor"/> is; it starts in that.
    /// </summary>
    public string BarGradientColor { get; set; } = DefaultBarGradientColor;

    /// <summary>The gradient's end exactly, as <see cref="BarColorOklch"/> is the bar's colour.</summary>
    public string? BarGradientColorOklch { get; set; }

    /// <summary>The gradient's end as exactly as it is known — see <see cref="BarColorOklch"/>.</summary>
    [JsonIgnore]
    public string ExactBarGradientColor => Exact(BarGradientColor, BarGradientColorOklch);

    /// <summary>The stock end of the gradient: a pale violet, beside the stock pale blue.</summary>
    public const string DefaultBarGradientColor = "#F0C8FF";

    /// <summary>
    /// Which way the gradient runs, by <see cref="BarPalette.GradientDirection"/>'s name —
    /// stored as a name, as <see cref="Edge"/> is, so the file stays legible. Anything else
    /// reads as <see cref="BarPalette.GradientDirection.Horizontal"/>.
    /// </summary>
    public string BarGradientDirection { get; set; } = nameof(BarPalette.GradientDirection.Horizontal);

    /// <summary>
    /// How opaque the gradient's end is, 0 to 1 — its start is <see cref="BarOpacity"/> — or null
    /// for the same as the start, as every file from before it reads. Read through
    /// <see cref="GradientOpacity"/>.
    /// </summary>
    /// <remarks>Asked for on 2026-11-22: an opacity for each of the gradient's colours.</remarks>
    public double? BarGradientOpacity { get; set; }

    /// <summary>
    /// Where along the bar the gradient's colours meet half and half, 0 to 1 from its start —
    /// or null for halfway, an even fade, as every file from before it reads. Read through
    /// <see cref="GradientMidpoint"/>.
    /// </summary>
    /// <remarks>Asked for on 2026-11-22: a slider for where the colours mix.</remarks>
    public double? BarGradientMidpoint { get; set; }

    /// <summary>Where the gradient's colours meet, kept within <see cref="BarPalette.MidpointMin"/> and its max.</summary>
    [JsonIgnore]
    public double GradientMidpoint => BarPalette.Midpoint(BarGradientMidpoint);

    /// <summary>How opaque the gradient's end is, as stored: its own, or the start's.</summary>
    [JsonIgnore]
    public double GradientOpacity => Math.Clamp(BarGradientOpacity ?? BarOpacity, 0, 1);

    /// <summary>
    /// The angle the gradient runs at, in degrees, clockwise from left to right — 90° is top to
    /// bottom — or null where a file has none, and <see cref="BarGradientDirection"/> says which
    /// way it ran. Read through <see cref="GradientAngle"/>.
    /// </summary>
    /// <remarks>Asked for on 2026-11-30, in place of left to right or top to bottom alone.</remarks>
    public double? BarGradientAngle { get; set; }

    /// <summary>
    /// The angle the gradient runs at, 0 up to 360: <see cref="BarGradientAngle"/>, or the
    /// direction a file from before it holds.
    /// </summary>
    [JsonIgnore]
    public double GradientAngle =>
        BarGradientAngle is { } angle && double.IsFinite(angle) ? BarPalette.Angle(angle) : BarPalette.AngleOf(GradientDirection);

    /// <summary>
    /// The shape the gradient fades in, by <see cref="BarPalette.GradientShape"/>'s name: along a
    /// line, or out from the middle in a circle. Read through <see cref="GradientShape"/>.
    /// </summary>
    /// <remarks>Asked for on 2026-11-30.</remarks>
    public string BarGradientShape { get; set; } = nameof(BarPalette.GradientShape.Linear);

    /// <summary>
    /// Whether the gradient is painted the other way round: the end colour, at its opacity, where
    /// the start is, and the start where the end is (<see cref="BarPalette.Inverted"/>).
    /// </summary>
    /// <remarks>Asked for on 2026-11-30.</remarks>
    public bool BarGradientInverted { get; set; }

    /// <summary>The gradient's shape, read from <see cref="BarGradientShape"/>.</summary>
    [JsonIgnore]
    public BarPalette.GradientShape GradientShape => BarPalette.ShapeOf(BarGradientShape);

    /// <summary>The gradient's direction, read from <see cref="BarGradientDirection"/>.</summary>
    [JsonIgnore]
    public BarPalette.GradientDirection GradientDirection =>
        Enum.TryParse<BarPalette.GradientDirection>(BarGradientDirection, ignoreCase: true, out var direction)
        && Enum.IsDefined(direction)
            ? direction
            : BarPalette.GradientDirection.Horizontal;

    /// <summary>The stock bar colour of format 1, which no dock on it ever painted.</summary>
    private const string FormerBarColor = "#EEF1FF";

    /// <summary>The stock opacity of format 1, as <see cref="FormerBarColor"/>.</summary>
    private const double FormerBarOpacity = 0.76;

    /// <summary>
    /// Brings settings read from a file of an older format up to
    /// <see cref="CurrentVersion"/>. Returns true when the file was older.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>1 to 2, the bar's stock look.</b> Format 1's stock bar was <c>#EEF1FF</c> at 0.76,
    /// and a dock started on it painted <c>#CCD2FF</c> at a half: its first fill was written
    /// out beside the stock values rather than made from them, and setting the bar to what it
    /// was already recorded as holding changed nothing. So the stock look everyone had, at
    /// every start, was the one the settings did not describe — until the colour or the
    /// opacity was changed in the settings dialog, when the bar turned to what they said, a
    /// good deal lighter, and stayed there until the dock was next started.
    /// </para>
    /// <para>
    /// The fill is now made from the settings, and the stock values are the ones that were on
    /// the screen. A file still holding the old pair is moved to the new one, or its dock would
    /// turn lighter with the update for no reason its owner could find. A file from this format
    /// holding the old pair is somebody's choice, made with the dock showing it truly, and is
    /// left — which is what the version is for. Not while the bar takes the taskbar's colour:
    /// that never matched the stock one, so it was always painted as asked, at the opacity
    /// stored.
    /// </para>
    /// </remarks>
    public bool Migrate()
    {
        if (Version >= CurrentVersion)
        {
            return false;
        }

        if (Version < 2
            && !UseTaskbarColor
            && BarPalette.Parse(BarColor) == BarPalette.Parse(FormerBarColor)
            && Math.Abs(BarOpacity - FormerBarOpacity) < 0.0005)
        {
            BarColor = FrostBarColor;
            BarOpacity = FrostBarOpacity;
        }

        Version = CurrentVersion;
        return true;
    }

    /// <summary>
    /// Whether the bar is painted as Windows paints the taskbar — <i>Match the taskbar</i> —
    /// instead of in <see cref="BarColor"/> at <see cref="BarOpacity"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The taskbar's material, not a colour taken from it: its blur, its tint and its edge
    /// (<see cref="TaskbarMaterial"/>). So it sets aside all three of the bar's own —
    /// <see cref="BarColor"/>, <see cref="BarOpacity"/> and <see cref="BlurBackground"/>, which
    /// the taskbar has no say in and always has on (<see cref="Blurs"/>) — and the settings
    /// dialog greys them. Until 2026-11-21 it took only the colour Windows tints the taskbar
    /// with and painted it at the bar's own opacity, which matched the taskbar in name: a pale
    /// grey at a half over the dock's blur is not what the taskbar looks like. The name is the
    /// file format's, and is from then.
    /// </para>
    /// <para>
    /// A standing choice rather than a one-off "start from this", so the dock keeps matching
    /// when the accent changes or Windows switches between light and dark. What it sets aside
    /// is kept underneath it, as under <see cref="NoGpu"/>, so turning this off puts back the
    /// bar that was there rather than leaving whatever the taskbar happened to be.
    /// </para>
    /// <para>
    /// On by default since 2026-11-22, asked for: a new dock looks like part of Windows.
    /// </para>
    /// </remarks>
    public bool UseTaskbarColor { get; set; } = true;

    /// <summary>
    /// What the dock itself paints the bar with while it matches the taskbar: the colour, and
    /// how opaque, 0 to 1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Where the bar is solid (<see cref="SolidBar"/>) or the taskbar is one plain colour, that
    /// colour, as the taskbar is with Windows' transparency effects off — and not mixed with
    /// grey by <see cref="BarOpacity"/> as the bar's own colour is (<see cref="BarPaint"/>):
    /// the opacity is set aside, and the taskbar's solid colour is already the one to match.
    /// </para>
    /// <para>
    /// Otherwise the sheet behind the dock draws the material and this is not painted at all —
    /// except on a machine whose sheet cannot (<c>BackdropWindow.Material</c>), where it is the
    /// nearest a flat fill over a blur comes: the tint, as strong as the material lays it on.
    /// </para>
    /// </remarks>
    public (string Color, double Alpha) TaskbarPaint(TaskbarMaterial material) =>
        SolidBar || material.Opaque
            ? (BarPalette.ToHex(material.Solid), 1)
            : (BarPalette.ToHex(material.Tint), material.LuminosityOpacity);

    /// <summary>
    /// Colours the user has kept, in the order they were saved — written now as the colours of
    /// <see cref="AppearancePresets"/>, for a dock older than them.
    /// </summary>
    /// <remarks>
    /// Their own list rather than a setting with a right answer, so — like the pinned items —
    /// no reset throws it away. Stored as <c>#RRGGBB</c>. Read only where there are no presets:
    /// a file from before them, or one a dock older than them has written, which keeps this and
    /// drops what it does not know.
    /// </remarks>
    public List<string> CustomColors { get; set; } = [];

    /// <summary>
    /// The looks the user has kept, newest first — each a colour, a gradient, an opacity and a
    /// blur to put back with one click (<see cref="AppearancePreset"/>). Null in a file from
    /// before them; read through <see cref="Presets"/>.
    /// </summary>
    /// <remarks>
    /// Kept by no reset, like <see cref="CustomColors"/> before them, and as many as it held.
    /// Asked for on 2026-11-22, to save the whole look rather than the colour alone.
    /// </remarks>
    public List<AppearancePreset>? AppearancePresets { get; set; }

    /// <summary>
    /// The looks kept: <see cref="AppearancePresets"/>, or — in a file without them — each of
    /// <see cref="CustomColors"/> as a preset of its colour alone.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<AppearancePreset> Presets =>
        AppearancePresets ?? [.. CustomColors.Select(AppearancePreset.OfColor)];

    /// <summary>
    /// Keeps <paramref name="presets"/> as the looks kept, and their colours, in order and once
    /// each, as the saved colours an older dock shows.
    /// </summary>
    public void KeepPresets(IEnumerable<AppearancePreset> presets)
    {
        AppearancePresets = [.. presets.Select(preset => preset.Copy())];
        CustomColors = ColorsOf(AppearancePresets);
    }

    /// <summary>The presets' colours as hex, in order and once each — what an older dock shows.</summary>
    public static List<string> ColorsOf(IEnumerable<AppearancePreset> presets) =>
    [
        .. presets
            .Select(preset => BarPalette.ToHex(BarPalette.Parse(preset.Color)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    /// The most colours — now presets — the dialog will keep.
    /// </summary>
    /// <remarks>
    /// Eight, matching the stock row above it, so the two read as one palette of the same
    /// shape rather than as a short row and a long one.
    /// </remarks>
    public const int MaxCustomColors = 8;

    /// <summary>
    /// How rounded the bar's ends are: 1 is a full stadium, 0 the subtle rounding a flat
    /// bar wants. Deliberately never square — see <see cref="DockMetrics.MinBarRadius"/>.
    /// The roundness of the shape in use; the others keep theirs in <see cref="RoundnessByCorners"/>.
    /// </summary>
    public double BarRoundness { get; set; } = DefaultBarRoundness;

    /// <summary>The roundness a new dock starts with, and a shape never given one of its own.</summary>
    public const double DefaultBarRoundness = 0.40;

    /// <summary>
    /// The roundness each corner shape was last given, by its name, so that switching shapes in
    /// the settings brings back each one's own. <see cref="BarRoundness"/> wins for the shape in use.
    /// </summary>
    public Dictionary<string, double> RoundnessByCorners
    {
        get;
        set => field = value ?? [];
    } = [];

    /// <summary>
    /// The roundness <paramref name="shape"/> has: <see cref="BarRoundness"/> for the shape in
    /// use, the one it was last given for another, and the default for one never given any.
    /// </summary>
    public double RoundnessFor(BarCorners shape)
    {
        var value = shape == CornerShape
            ? BarRoundness
            : RoundnessByCorners.TryGetValue(shape.ToString(), out var kept) ? kept : DefaultBarRoundness;
        return double.IsFinite(value) ? Math.Clamp(value, 0, 1) : DefaultBarRoundness;
    }

    /// <summary>
    /// The shape of the bar's corners, by name: <c>Round</c> or <c>Beveled</c>. A string, as
    /// <see cref="Edge"/> is, so the settings file stays readable; anything else reads as round.
    /// </summary>
    public string BarCorners { get; set; } = nameof(Dock.BarCorners.Round);

    /// <summary>The corners as the dock understands them, defaulting to round.</summary>
    [JsonIgnore]
    public BarCorners CornerShape =>
        Enum.TryParse<BarCorners>(BarCorners, ignoreCase: true, out var corners) && Enum.IsDefined(corners)
            ? corners
            : Dock.BarCorners.Round;

    /// <summary>
    /// Whether a sheet of system acrylic sits behind the bar, blurring what is under it.
    /// </summary>
    /// <remarks>
    /// It costs a second window, kept in step with the first, so it is worth being able to
    /// turn off — and on a machine whose DWM will not give us the material, the dock is
    /// better off without an empty window behind it.
    /// </remarks>
    public bool BlurBackground { get; set; } = true;

    /// <summary>
    /// How strong the bar's shadow is, 0 (none) to 1 (the strongest it gets): the opacity of the
    /// shadow <see cref="BarShadow"/> lays out. A settings file from before it had no such property
    /// and reads as the default.
    /// </summary>
    public double ShadowStrength { get; set; } = BarShadow.DefaultStrength;

    /// <summary>
    /// Whether each icon casts a faint shadow onto the bar, falling a little below it.
    /// </summary>
    /// <remarks>
    /// On unless turned off, chosen once it had been seen on the dock. A settings file from
    /// before the shadow existed has no such property and so reads as on: a dock already set up
    /// gains the shadow with the update that brings it.
    /// </remarks>
    public bool IconShadows { get; set; } = true;

    /// <summary>
    /// Whether a colour is laid over the icons — <see cref="IconOverlayColor"/> at
    /// <see cref="IconOverlayStrength"/> — see <see cref="Services.IconOverlay"/>.
    /// </summary>
    /// <remarks>Off by default: a new dock shows the apps' icons as they are.</remarks>
    public bool IconColorOverlay { get; set; }

    /// <summary>The colour laid over the icons, written as <see cref="BarColor"/> is.</summary>
    public string IconOverlayColor { get; set; } = Services.IconOverlay.DefaultColor;

    /// <summary>The overlay's colour exactly, as <see cref="BarColorOklch"/> is the bar's colour.</summary>
    public string? IconOverlayColorOklch { get; set; }

    /// <summary>The overlay's colour as exactly as it is known — see <see cref="BarColorOklch"/>.</summary>
    [JsonIgnore]
    public string ExactIconOverlayColor => Exact(IconOverlayColor, IconOverlayColorOklch);

    /// <summary>How strongly the icons are recoloured, 0 (not at all) to 1 (wholly, their shading kept).</summary>
    public double IconOverlayStrength { get; set; } = Services.IconOverlay.DefaultStrength;

    /// <summary>
    /// Whether the icons take the bar's colour rather than <see cref="IconOverlayColor"/>: each
    /// the colour the bar is painted where it stands, along the gradient where there is one.
    /// </summary>
    public bool IconOverlayFromBar { get; set; }

    /// <summary>The overlay the icons are drawn with, or null for none.</summary>
    [JsonIgnore]
    public IconOverlay? IconOverlay =>
        IconColorOverlay && double.IsFinite(IconOverlayStrength) && IconOverlayStrength > 0
            ? new IconOverlay(BarPalette.Parse(IconOverlayColor), Math.Clamp(IconOverlayStrength, 0, 1))
            : null;

    /// <summary>
    /// Whether a group's picture places its icons by how many it holds — one, two or three
    /// centred, and past four a count of the rest in the last place — rather than always two by two.
    /// </summary>
    public bool GroupFitsContents { get; set; }

    /// <summary>
    /// The icon set the dock's items are drawn from, by its id, or null for the apps' own
    /// icons.
    /// </summary>
    /// <remarks>
    /// Per dock rather than per application, with the rest of the dock's appearance — two
    /// docks in two styles is a reasonable thing to want once there can be two. A set that is
    /// no longer installed is carried through as it was, and the dock draws the apps' own
    /// icons until it comes back, rather than the choice being forgotten on the next save.
    /// An icon chosen for one item (<see cref="PinnedAppSetting.IconPath"/>) wins over the set.
    /// </remarks>
    public string? IconSet { get; set; }

    /// <summary>
    /// The typeface of the label over a hovered icon, or null for the dock's own,
    /// <c>Segoe UI</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The dock's rather than each item's, with <see cref="LabelFontSize"/> and
    /// <see cref="LabelFontStyle"/>: one dock, one lettering. Until 2026-10-01 these were
    /// stored on every pin and chosen in the item editor, which wrote its choice to all of them
    /// — so a dock with no pins had nowhere to keep it, and a pin added from the dock itself
    /// came in with the default lettering beside the others. A file from then is read across
    /// by <see cref="AdoptPinLettering"/>.
    /// </para>
    /// <para>
    /// Null rather than the name written in, so a typeface nobody chose keeps following the
    /// dock's own if that ever changes. A typeface that is not installed falls back the way
    /// WPF falls back for any missing font.
    /// </para>
    /// </remarks>
    public string? LabelFontFamily { get; set; }

    /// <summary>The labels' size in points, or null for the dock's own, 14.</summary>
    public double? LabelFontSize { get; set; }

    /// <summary>
    /// The labels' emphasis — <c>Regular</c>, <c>Bold</c>, <c>Italic</c> or <c>BoldItalic</c>
    /// — or null for the dock's own, which is bold.
    /// </summary>
    public string? LabelFontStyle { get; set; }

    /// <summary>
    /// Whether the dock sweeps its own wave while the settings dialog is open.
    /// </summary>
    /// <remarks>
    /// On by default because two of the tuning values — magnification and influence range —
    /// do nothing at all until the wave is up, and a dock sitting flat gives no sign that
    /// moving those sliders is doing anything.
    /// </remarks>
    public bool PreviewSweep { get; set; } = true;

    // ---- position ------------------------------------------------------------

    /// <summary>
    /// Which edge of the display the dock sits on: <c>Bottom</c>, <c>Left</c> or
    /// <c>Right</c>.
    /// </summary>
    /// <remarks>
    /// A string rather than the enum's number, so the settings file stays readable — the
    /// same reason the theme and the bar colour are stored as they are.
    /// </remarks>
    public string Edge { get; set; } = nameof(DockEdge.Bottom);

    /// <summary>The edge as the dock understands it, defaulting to the bottom.</summary>
    [JsonIgnore]
    public DockEdge Position =>
        Enum.TryParse<DockEdge>(Edge, ignoreCase: true, out var edge) ? edge : DockEdge.Bottom;

    /// <summary>
    /// Where along its edge the dock sits: 0 is the middle, -1 as far left as it goes and 1
    /// as far right.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A share of the room there is rather than a distance, so it means the same thing on
    /// every display and at every size of dock. A dock pushed to one end stays at that end as
    /// icons come and go — it grows away from it — where a distance in pixels would leave it
    /// wherever that many pixels happened to land, and off the edge of a smaller screen.
    /// </para>
    /// <para>
    /// As far as it goes is where its widest wave is <see cref="BottomMargin"/> from the side
    /// of the screen, the same gap the bar keeps from the bottom. At rest the bar stops short
    /// of that by the room the wave grows into — see <c>DockLayout.RestingLeft</c> for why the
    /// wave is given room rather than held back. Along the edge rather than left and right,
    /// so the same number will mean up and down once there is a side edge to put the dock on.
    /// </para>
    /// </remarks>
    public double OffsetAlongEdge { get; set; }

    /// <summary>
    /// <see cref="OffsetAlongEdge"/> as the dock places it: 0 against the left end, ½ centred,
    /// 1 against the right.
    /// </summary>
    [JsonIgnore]
    public double EdgeAlignment =>
        double.IsFinite(OffsetAlongEdge) ? (Math.Clamp(OffsetAlongEdge, -1, 1) + 1) / 2 : 0.5;

    /// <summary>
    /// Windows' name for the display the dock lives on, or null for the main one.
    /// </summary>
    /// <remarks>
    /// The name rather than an index: indices shuffle when a monitor is unplugged, and a
    /// dock that quietly moved to another screen because of that would be worse than one
    /// that fell back to the main display and stayed put. It turned out not to be enough on
    /// its own: Windows reassigns the names too, so <see cref="ScreenDevicePath"/> is matched
    /// first and this is what a file without one goes by.
    /// </remarks>
    public string? ScreenDeviceName { get; set; }

    /// <summary>
    /// The identity of the monitor the dock lives on — its device interface path — or null
    /// for the main display, or for a file written before it was stored.
    /// </summary>
    /// <remarks>
    /// Stored beside <see cref="ScreenDeviceName"/> rather than instead of it, so an older
    /// file keeps working by the route it always took. The name is only the name of the
    /// moment: on this machine the two displays swapped names across a wake from sleep, and
    /// a dock asking for the name it was given moved to the other monitor with nothing to
    /// say anything had gone wrong. See <c>Screens.Match</c>.
    /// </remarks>
    public string? ScreenDevicePath { get; set; }

    // ---- behaviour -----------------------------------------------------------

    /// <summary>
    /// Whether the dock floats above other windows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On by default, which is what a dock is for. Turned off it behaves like an ordinary
    /// window and can be covered — worth having for anyone who wants it out of the way of
    /// every window, not only a maximized or fullscreen one, without giving up the dock
    /// altogether.
    /// </para>
    /// <para>
    /// Not over a window that fills the dock's display, either way: while a window in front is
    /// maximized there or fullscreen — a game, a video, a browser maximized with the taskbar
    /// showing — the dock hides as <see cref="AutoHide"/> would, and comes back up over it
    /// only when the pointer reaches the bottom edge; and not at all over one of
    /// <see cref="NoRevealApps"/>.
    /// </para>
    /// </remarks>
    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>
    /// Whether the dock slides away until the pointer reaches the edge under it.
    /// </summary>
    /// <remarks>On by default since 2026-11-22, asked for.</remarks>
    public bool AutoHide { get; set; } = true;

    public int HideDelayMs { get; set; } = 700;

    /// <summary>
    /// How long the cursor must be held at the screen edge before the dock returns.
    /// </summary>
    /// <remarks>
    /// Long enough to be a deliberate hold. It was 120ms when the reveal zone was, in
    /// effect, the whole taskbar — you dwelled in it without meaning to, so the delay
    /// never registered as a hold at all. Against a three-pixel band it does.
    /// </remarks>
    public int RevealDelayMs { get; set; } = 300;

    /// <summary>
    /// How fast the dock slides away and back, as a percentage of the stock pace: 100 is
    /// <c>Dock/DockSlide</c>'s 280 ms up and 320 ms away, 200 — the most — half of each, 50 twice. Read through
    /// <c>DockSlide.Duration</c>, which holds a hand-edited value to the slider's range.
    /// </summary>
    public int SlideSpeed { get; set; } = 100;

    /// <summary>
    /// Whether resting the pointer on a running app's icon shows its windows, live, above it —
    /// the taskbar's previews, on the dock.
    /// </summary>
    /// <remarks>
    /// On by default, for a dock already set up as much as for a new one: a settings file from
    /// before the previews has no such property and reads as on, decided on 2026-10-02. They
    /// open after <see cref="PreviewDelayMs"/> and close after <see cref="HideDelayMs"/> with the
    /// pointer elsewhere.
    /// </remarks>
    public bool WindowPreviews { get; set; } = true;

    /// <summary>
    /// How long the pointer rests on a running app's icon before its window previews open.
    /// </summary>
    /// <remarks>
    /// Its own setting since 2026-10-03, asked for once the previews had been seen: they first
    /// waited as long as the taskbar's (<c>ExtendedUIHoverTime</c>, 400 ms unless set), and felt
    /// slower than the taskbar's all the same — the icons grow and shift under a pointer arriving
    /// on the dock, and each icon it lands on starts the wait again. Shorter by default for that:
    /// 250 ms at first, 150 since 2026-11-20, asked for once the previews glided between apps.
    /// </remarks>
    public int PreviewDelayMs { get; set; } = 150;

    /// <summary>
    /// Whether apps with a window open that no pin stands for are shown on the dock, after the
    /// pins and a divider of the dock's own, for as long as they run — as macOS does. Never pins:
    /// nothing of them is saved. See <c>DockWindow.RefreshRunningApps</c>.
    /// </summary>
    /// <remarks>Asked for on 2026-12-01, with a setting to turn it off; off by default for now.</remarks>
    public bool ShowRunningApps { get; set; }

    /// <summary>
    /// Which running apps <see cref="ShowRunningApps"/> shows, by
    /// <see cref="Dock.RunningAppsScope"/>'s name: those with a window on any display, or only
    /// those with one on the dock's. Read through <see cref="RunningAppsScope"/>.
    /// </summary>
    public string RunningAppsShown { get; set; } = nameof(Dock.RunningAppsScope.AllDisplays);

    /// <summary>The running apps' scope, read from <see cref="RunningAppsShown"/>; all displays for anything unknown.</summary>
    [JsonIgnore]
    public RunningAppsScope RunningAppsScope =>
        Enum.TryParse<RunningAppsScope>(RunningAppsShown, ignoreCase: true, out var scope) && Enum.IsDefined(scope)
            ? scope
            : RunningAppsScope.AllDisplays;

    /// <summary>
    /// The programs the dock stays down for: while one of them is in front and fills the
    /// dock's display, the dock is under it, holding the pointer against the edge neither
    /// brings a hidden dock back nor lifts a covered one. While
    /// one is in front at all, whatever its size and whichever display it is on, the dock lets
    /// go of its hotkeys, so their keys reach the program.
    /// </summary>
    /// <remarks>
    /// Full paths to their executables, so the settings dialog can say which is which, but
    /// matched by file name alone — see <see cref="FullscreenApps.Contains"/>. The user's own
    /// list rather than a setting with a right answer, so, like the pinned items, no reset
    /// throws it away. Empty by default: which fullscreen programs want the edge to
    /// themselves is not something to guess at.
    /// </remarks>
    public List<string> NoRevealApps { get; set; } = [];

    /// <summary>Gap between the dock and the bottom of the work area.</summary>
    /// <remarks>
    /// Also the closest the dock comes to the side of the screen when it is moved to one end
    /// of its edge — see <see cref="OffsetAlongEdge"/> — so a dock in the corner sits the same
    /// distance from both of its walls.
    /// </remarks>
    public double BottomMargin { get; set; } = 12;

    // ---- keyboard ------------------------------------------------------------

    /// <summary>
    /// The hotkeys, by what they do — <see cref="HotkeyAction"/>'s names — as a settings file
    /// writes them: <c>"Keyboard": "Win+Ctrl+A"</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Absent and empty are different things, as they are for <see cref="InfluenceIcons"/>: an
    /// action that is not here has its default (<see cref="HotkeyActions.Default"/>), and one
    /// stored as <c>""</c> has been given none. Reading empty as absent would put a hotkey the
    /// user cleared back at every start. So the settings dialog writes nothing for an action left
    /// at its default, which goes on following the default if that ever changes — as the places'
    /// did on 2026-10-02, from none to the numeric keypad — and a dock set up before hotkeys
    /// existed, or before an action did, has its default from the update that brings it.
    /// </para>
    /// <para>
    /// Each key is stored by its virtual key, not by what it types — see <see cref="Hotkey"/> — so
    /// it is the same physical key on every keyboard layout. A name this build does not know is
    /// a later version's action, and is carried through as it was.
    /// </para>
    /// </remarks>
    public Dictionary<string, string> Hotkeys
    {
        get;
        set => field = value ?? [];
    } = [];

    /// <summary>The hotkey an action has, as these settings have it — see <see cref="Hotkeys"/>.</summary>
    public Hotkey? HotkeyFor(HotkeyAction action) => HotkeyActions.Resolve(Hotkeys, action);

    /// <summary>The hotkey each action has, as these settings have it.</summary>
    public Dictionary<HotkeyAction, Hotkey?> HotkeyChoices() =>
        HotkeyActions.All.ToDictionary(action => action, HotkeyFor);

    /// <summary>
    /// Whether the items' hotkeys — the places', first keys and second — are registered: the
    /// Hotkeys page's <em>Enable quick launch</em>. On by default. Off, the dock lets go of them,
    /// and they are free for other programs; they are kept as they were set, for when it is on
    /// again. The keyboard's own 1 to 9, once the dock has the keys, are not hotkeys, and work
    /// either way.
    /// </summary>
    public bool QuickLaunch { get; set; } = true;

    /// <summary>
    /// The items whose hotkeys are off by themselves, by place, 1 to 9: the checkbox on each
    /// item's row of the Hotkeys page, all of them ticked by default. An item that is here has
    /// its keys, first and second, let go of as <see cref="QuickLaunch"/> off lets go of every
    /// item's, and kept as they were set.
    /// </summary>
    /// <remarks>
    /// The places that are off rather than the ones that are on, so an empty list — and a file
    /// from before 2026-10-02, which has none — is every item on. By place, as the keys are: a
    /// place's checkbox goes with its keys, not with whichever item is in the place.
    /// </remarks>
    public List<int> QuickLaunchOff
    {
        get;
        set => field = value ?? [];
    } = [];

    /// <summary>
    /// Whether holding the Windows key and Ctrl puts each item's number on its icon — the place
    /// its keys open, while quick launch has keys: the Hotkeys page's <em>Show item numbers on
    /// Win+Ctrl</em>, on by default. Asked for on 2026-10-02, as a checkbox of its own, the same
    /// evening as the numbers; <see cref="RevealOnWinCtrl"/> is the dock coming up for them.
    /// </summary>
    public bool NumbersOnWinCtrl { get; set; } = true;

    /// <summary>
    /// Whether holding the Windows key and Ctrl brings the dock up until they are let go — out of
    /// auto-hide, from behind a window that fills the display, or put away from the tray: the
    /// Hotkeys page's <em>Reveal the dock on Win+Ctrl</em>, on by default. The items' numbers come
    /// up with it (<see cref="NumbersOnWinCtrl"/>); off, they still come up on a dock already in
    /// sight.
    /// </summary>
    /// <remarks>
    /// Asked for on 2026-10-02, with the numbers. Never while a program on the Exclusions page is
    /// in front, whose keys are its own (<see cref="NoRevealApps"/>).
    /// </remarks>
    public bool RevealOnWinCtrl { get; set; } = true;

    /// <summary>The hotkeys to register, as these settings have them.</summary>
    public Dictionary<HotkeyAction, Hotkey> HotkeysInForce() =>
        HotkeyActions.InForce(HotkeyActions.InUse(HotkeyChoices(), QuickLaunch, QuickLaunchOff));

    // ---- system --------------------------------------------------------------

    /// <summary>Whether the dock starts when the user signs in. On by default.</summary>
    /// <remarks>
    /// Not what decides it: the Run key does, and the settings dialog reads its checkbox from
    /// there — see <see cref="Interop.Autostart"/>. This records what was saved, and is what
    /// the System page's reset goes back to. A default nobody wrote to the registry would be a
    /// checkbox that says one thing while Windows does another, so a first run
    /// (<c>App.OnStartup</c>) and Velopack's setup (<see cref="AppUpdater.OnInstalled"/>)
    /// put the entry there.
    /// </remarks>
    public bool RunAtLogin { get; set; } = true;

    /// <summary>
    /// The settings page that was open last, so reopening the dialog goes back to it.
    /// </summary>
    /// <remarks>
    /// Where the user was rather than something they chose, so it is kept whether the dialog
    /// was saved or cancelled — see <c>App.ShowSettings</c>. Cancelling an edit should not
    /// also throw away which page the edit was on.
    /// </remarks>
    public int SettingsPage { get; set; }

    /// <summary>
    /// The settings dialog's width when it was last closed, in device-independent pixels; 0
    /// for the dialog's own default.
    /// </summary>
    /// <remarks>
    /// Kept whether the dialog was saved or cancelled, as <see cref="SettingsPage"/> is.
    /// </remarks>
    public double SettingsWidth { get; set; }

    /// <summary>The settings dialog's height, as <see cref="SettingsWidth"/>.</summary>
    public double SettingsHeight { get; set; }

    /// <summary>
    /// Which appearance the dialogs use: <c>System</c>, <c>Light</c> or <c>Dark</c>.
    /// </summary>
    /// <remarks>
    /// Defaults to following Windows, which is what an app that has not been told otherwise
    /// should do. The dock itself is unaffected — its colours are the user's own.
    /// </remarks>
    public string Theme { get; set; } = AppTheme.System;

    /// <summary>
    /// How Windows' light and dark mode is switched by the clock, by
    /// <see cref="Services.ThemeScheduleKind"/>'s name: not at all, at <see cref="LightFromMinutes"/>
    /// and <see cref="DarkFromMinutes"/>, or at sunrise and sunset. Read through
    /// <see cref="ThemeScheduleKind"/>; see <see cref="ThemeScheduler"/>.
    /// </summary>
    /// <remarks>Asked for on 2026-12-05.</remarks>
    public string ThemeSchedule { get; set; } = nameof(Services.ThemeScheduleKind.Off);

    /// <summary>The schedule's kind, read from <see cref="ThemeSchedule"/>; off for anything unknown.</summary>
    [JsonIgnore]
    public ThemeScheduleKind ThemeScheduleKind =>
        Enum.TryParse<ThemeScheduleKind>(ThemeSchedule, ignoreCase: true, out var kind) && Enum.IsDefined(kind)
            ? kind
            : ThemeScheduleKind.Off;

    /// <summary>When the schedule's light mode starts, in minutes after midnight.</summary>
    public int LightFromMinutes { get; set; } = 7 * 60;

    /// <summary>When the schedule's dark mode starts, in minutes after midnight.</summary>
    public int DarkFromMinutes { get; set; } = 19 * 60;

    /// <summary>By the sun: light mode starts this many minutes after sunrise, or before it when negative.</summary>
    public int SunriseOffsetMinutes { get; set; }

    /// <summary>By the sun: dark mode starts this many minutes after sunset, or before it when negative.</summary>
    public int SunsetOffsetMinutes { get; set; }

    /// <summary>
    /// The language the dock's own text is shown in, as a language tag (<c>ru</c>,
    /// <c>pt-BR</c>), or null to follow Windows' display language.
    /// </summary>
    /// <remarks>
    /// Per application, like the theme: it is the language of the dialogs and menus, which
    /// every dock shares. A language whose pack has gone falls back the way following Windows
    /// does, and the choice is kept for when the pack returns — see
    /// <c>Localization.LanguageLibrary.Resolve</c>.
    /// </remarks>
    public string? Language { get; set; }

    /// <summary>
    /// Forces magnification off regardless of the system animation setting. The system
    /// setting is honoured on its own; this is the explicit override.
    /// </summary>
    /// <remarks>
    /// Half of the Performance slider's lowest stop, Minimal, with <see cref="NoGpu"/>: the two
    /// are set together, and a file with only one of them set is read as both
    /// (<see cref="JoinMinimal"/>).
    /// </remarks>
    public bool ReduceMotion { get; set; }

    /// <summary>
    /// The Performance slider's lowest stop, Minimal: no magnification (<see cref="ReduceMotion"/>)
    /// and nothing drawn with a graphics card (<see cref="NoGpu"/>).
    /// </summary>
    [JsonIgnore]
    public bool Minimal => ReduceMotion && NoGpu;

    /// <summary>
    /// Sets both halves of <see cref="Minimal"/> where a file has one: they were two settings
    /// before the slider, and are one stop on it now. Returns true when it changed anything.
    /// </summary>
    /// <remarks>
    /// Not by the version, which would keep a build from before the slider from reading the
    /// file: both flags are ones it knows, and set together they still mean what they did.
    /// </remarks>
    public bool JoinMinimal()
    {
        if (ReduceMotion == NoGpu)
        {
            return false;
        }

        ReduceMotion = NoGpu = true;
        return true;
    }

    /// <summary>The lowest <see cref="Performance"/> that still magnifies: about 30 frames a second.</summary>
    public const int PerformanceLight = 1;

    /// <summary>About 60 frames a second.</summary>
    public const int PerformanceBalanced = 2;

    /// <summary>Every frame the display shows.</summary>
    public const int PerformanceFull = 3;

    /// <summary>
    /// How often the wave and the dock's own animations are drawn: <see cref="PerformanceFull"/>,
    /// <see cref="PerformanceBalanced"/> or <see cref="PerformanceLight"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The System page's Performance slider, whose lowest stop is <see cref="Minimal"/> rather
    /// than a value of this: no magnification and no graphics card are what those two flags
    /// already meant, and leaving them the flags keeps every file meaning what it did — one with
    /// either set opens the slider at its lowest stop, and a build from before the slider reads
    /// the files this one writes. So the slider sets the flags at its lowest stop and this at the
    /// others, and leaves this as it was at the lowest, which is where it comes back to.
    /// </para>
    /// <para>
    /// Only the frame rate, because that was all the measuring found worth anything — see
    /// <c>Dock.FramePacing</c>. Not per display: the dock is on one.
    /// </para>
    /// </remarks>
    public int Performance { get; set; } = PerformanceFull;

    /// <summary>
    /// The most frames a second <see cref="Performance"/> allows, or 0 for every frame; a value
    /// out of range, edited in by hand, is held to the nearest stop.
    /// </summary>
    [JsonIgnore]
    public int MaxFrameRate => Math.Clamp(Performance, PerformanceLight, PerformanceFull) switch
    {
        PerformanceFull => 0,
        PerformanceBalanced => 60,
        _ => 30
    };

    /// <summary>
    /// Whether the dock is drawn without a graphics card: for a virtual machine, a remote
    /// session, a server — anywhere Windows has only the processor to draw with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The other half of the Performance slider's Minimal stop, with <see cref="ReduceMotion"/>.
    /// The user's to choose, and off unless they do. The dock decides it once only, on a first
    /// run where WPF reports nothing to draw with (<see cref="AdoptNoGpu"/>), and says so; after
    /// that the settings dialog only says when that is so and the slider is above Minimal. On, the dock is
    /// drawn in software, with no Direct3D device at all (<see cref="SoftwareRendering"/>), and
    /// gives up what leans on the compositor: the blur behind the bar (<see cref="Blurs"/>),
    /// the bar's translucency (<see cref="BarAlpha"/>) and the dialogs' Mica. And it draws
    /// less: neither the
    /// bar nor the icons cast a shadow (<see cref="CastsBarShadow"/>,
    /// <see cref="CastsIconShadows"/>).
    /// </para>
    /// <para>
    /// What it overrides is kept underneath, the way <see cref="BarColor"/> is under
    /// <see cref="UseTaskbarColor"/>: nothing here rewrites <see cref="BlurBackground"/>,
    /// <see cref="BarOpacity"/> or <see cref="IconShadows"/>, so turning it off puts back the
    /// dock that was there. Per application, like the theme, since the render mode is the
    /// process's.
    /// </para>
    /// </remarks>
    public bool NoGpu { get; set; }

    /// <summary>
    /// Sets the dock to <see cref="Minimal"/> when it starts for the first time on a machine with
    /// no hardware to draw with. Returns true when it did, which is the caller's cue to say so.
    /// </summary>
    /// <remarks>
    /// A first run only. A dock with a settings file has an owner, who has had the checkbox and
    /// the line under it that says when this machine looks like one it is for; turning it on
    /// under them — after a remote session, say, where the tier reads 0 for a while — would
    /// change their dock for a reason they could not see.
    /// </remarks>
    public bool AdoptNoGpu(bool firstRun, bool hardwareMissing)
    {
        if (!firstRun || !hardwareMissing || NoGpu)
        {
            return false;
        }

        NoGpu = ReduceMotion = true;
        return true;
    }

    /// <summary>
    /// Whether Windows' own <i>Transparency effects</i> are on (Personalization › Colors). Not a
    /// setting and not in the file: the system's, put here by the dock as it applies these
    /// (<c>Interop.TransparencyEffects</c>), so that what follows from it is worked out in one
    /// place with what follows from <see cref="NoGpu"/>. On unless the dock has said otherwise.
    /// </summary>
    [JsonIgnore]
    public bool WindowsTransparency { get; set; } = true;

    /// <summary>
    /// Whether the bar is solid, with no blur behind it: under <see cref="NoGpu"/>, or with
    /// Windows' transparency effects off (<see cref="WindowsTransparency"/>) — where Windows makes
    /// its own taskbar solid, and the dock's bar follows it. Only the bar: the shadows are not
    /// transparency, and are No GPU's alone.
    /// </summary>
    [JsonIgnore]
    public bool SolidBar => NoGpu || !WindowsTransparency;

    /// <summary>
    /// Whether the acrylic sheet is up: asked for — or needed, to match the taskbar, whose
    /// material is a blur (<see cref="UseTaskbarColor"/>) — and not ruled out by
    /// <see cref="SolidBar"/>.
    /// </summary>
    [JsonIgnore]
    public bool Blurs => (BlurBackground || UseTaskbarColor) && !SolidBar;

    /// <summary>
    /// The opacity the bar is painted at: <see cref="BarOpacity"/>, or solid under
    /// <see cref="SolidBar"/> — where the opacity goes into the colour instead, see
    /// <see cref="BarPaint"/>.
    /// </summary>
    [JsonIgnore]
    public double BarAlpha => SolidBar ? 1 : BarOpacity;

    /// <summary>
    /// The opacity the gradient's end is painted at, as <see cref="BarAlpha"/> is its start's:
    /// <see cref="GradientOpacity"/>, or solid under <see cref="SolidBar"/>.
    /// </summary>
    [JsonIgnore]
    public double GradientAlpha => SolidBar ? 1 : GradientOpacity;

    /// <summary>
    /// The colour the bar is painted, given the colour in force — <see cref="BarColor"/>, or
    /// the taskbar's: that colour, or under <see cref="SolidBar"/> what it looks like at
    /// <see cref="BarOpacity"/> over grey (<see cref="BarPalette.Underlay"/>), as
    /// <c>#RRGGBB</c>.
    /// </summary>
    /// <remarks>
    /// So a solid bar keeps the look it was chosen for, and the opacity slider still does
    /// something: it sets how much of the grey comes through, where it used to set how much of
    /// the desktop did. Painted in the stored colour alone, a bar set up translucent was
    /// lighter solid than it had ever been seen.
    /// <para>
    /// Nor at the Performance slider's Light stop (<see cref="PerformanceLight"/>), which goes
    /// without them too; the setting keeps its value underneath, as under No GPU.
    /// </para>
    /// </remarks>
    public string BarPaint(string color) => BarPaint(color, BarOpacity);

    /// <summary>
    /// As <see cref="BarPaint(string)"/>, for a colour of the bar at an opacity of its own — the
    /// gradient's end, at <see cref="GradientOpacity"/>.
    /// </summary>
    public string BarPaint(string color, double opacity) => SolidBar
        ? BarPalette.ToHex(BarPalette.Over(BarPalette.Parse(color), opacity, BarPalette.Underlay))
        : color;

    /// <summary>
    /// Whether the icons cast their shadows: asked for in <see cref="IconShadows"/>, and not
    /// ruled out by <see cref="NoGpu"/>, under which each would be one more picture to scale
    /// for every icon on every frame of the wave.
    /// </summary>
    [JsonIgnore]
    public bool CastsIconShadows => IconShadows && !NoGpu && Math.Clamp(Performance, PerformanceLight, PerformanceFull) > PerformanceLight;

    /// <summary>
    /// Whether the bar casts its shadow: always, but under <see cref="NoGpu"/>.
    /// </summary>
    /// <remarks>
    /// The shadow is a stack of see-through rounded rectangles under a clip, drawn again every
    /// frame the bar changes width, which is every frame of the wave. On a graphics card that
    /// is about a tenth of what the wave costs. In software it is most of it: measured on
    /// 2026-10-01 with the dock as No GPU has it, the sweep cost about 85% of one core with the
    /// shadow and 14% without, at a display's 120 frames a second — all of the difference on
    /// WPF's render thread. Which is also why the wave is not slowed under No GPU: drawn at
    /// thirty frames a second, as it was for an evening, it came to 11%, three points for two
    /// frames in three.
    /// </remarks>
    [JsonIgnore]
    public bool CastsBarShadow => !NoGpu;

    /// <summary>
    /// How strong the bar's shadow is drawn: <see cref="ShadowStrength"/>, kept to 0 to 1, and
    /// nothing at all where <see cref="CastsBarShadow"/> rules the shadow out — the stored value
    /// stays underneath, and comes back with it.
    /// </summary>
    [JsonIgnore]
    public double BarShadowStrength => !CastsBarShadow
        ? 0
        : double.IsFinite(ShadowStrength) ? Math.Clamp(ShadowStrength, 0, 1) : BarShadow.DefaultStrength;

    // ---- contents ------------------------------------------------------------

    /// <summary>
    /// Whether the order of the pinned items is fixed, so that nothing but an explicit edit
    /// can rearrange them.
    /// </summary>
    /// <remarks>
    /// Honoured by both of the places that can reorder — the drag along the dock itself, and
    /// the settings list's drag along with its Move up and Move down buttons — because a lock
    /// that held in one of them is a lock the other quietly undoes. Adding and removing are
    /// untouched: this is about an order that has settled down, not about a list that is
    /// closed.
    /// </remarks>
    public bool LockItemOrder { get; set; }

    /// <summary>
    /// Whether the dock is closed to changes, so that nothing can be added to it, taken off
    /// it or edited.
    /// </summary>
    /// <remarks>
    /// The companion to <see cref="LockItemOrder"/>, and deliberately a separate switch: one
    /// fixes the arrangement of a list that is still open, the other closes the list while
    /// leaving the arrangement free. Honoured by every way in which the dock's contents can
    /// change — the dock's own <em>Edit item…</em>, <em>Remove from dock</em> and
    /// <em>Add</em>, which give way to a single greyed <em>Locked</em> rather than being
    /// greyed one by one, dropping a file onto the bar, and the settings list's <em>Item
    /// settings…</em>, <em>Add</em>, <em>Remove</em> and <em>Clear all</em>, double-click
    /// included — because a lock that held in one of them is a lock the others quietly undo.
    /// <em>Dock settings…</em> is never taken away, so the lock is always one right-click
    /// from being undone.
    /// </remarks>
    public bool LockItemContents { get; set; }

    public List<PinnedAppSetting> PinnedApps { get; set; } = [];

    /// <summary>
    /// Gives a new id to every pin whose id is blank or repeats an earlier pin's. Returns true
    /// when it changed any.
    /// </summary>
    /// <remarks>
    /// Everything the dock creates gets an id of its own, so this is for a file written
    /// somewhere else: by hand, or by an older build. A pin with no <c>Id</c> in the file reads
    /// as an empty one, and pins that share an id are one pin to everything that finds them by
    /// it — <em>Remove from dock</em> would take every one of them off, and <em>Edit</em>
    /// change the first. The first of a repeated id keeps it.
    /// </remarks>
    public bool RepairPinIds()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var changed = false;

        // Across the groups too: an item in a group is found by its id as one on the dock is.
        foreach (var pin in EveryPin())
        {
            if (string.IsNullOrWhiteSpace(pin.Id) || !seen.Add(pin.Id))
            {
                pin.Id = Guid.NewGuid().ToString("N");
                seen.Add(pin.Id);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Takes out of its group, onto the dock just after it, any pin a group may not hold but the
    /// dock may — the light and dark switch or the weather, put in a group before groups refused
    /// them — so it
    /// stays on the dock rather than vanishing from it. Returns true when it moved any.
    /// </summary>
    /// <remarks>A separator or a group inside a group is left where it is, and passed over as before.</remarks>
    public bool LiftOutOfGroups()
    {
        var changed = false;
        for (var i = 0; i < PinnedApps.Count; i++)
        {
            if (PinnedApps[i] is not { IsGroup: true, Items: { } held })
            {
                continue;
            }

            var lifted = held
                .Where(pin => !pin.IsSeparator && !pin.IsGroup && !PinnedAppsService.CanGoInGroup(pin))
                .ToList();
            if (lifted.Count == 0)
            {
                continue;
            }

            held.RemoveAll(lifted.Contains);
            PinnedApps.InsertRange(i + 1, lifted);
            i += lifted.Count;
            changed = true;
        }

        return changed;
    }

    /// <summary>Every pin: each on the dock, and after a group what it holds.</summary>
    public IEnumerable<PinnedAppSetting> EveryPin()
    {
        foreach (var pin in PinnedApps)
        {
            yield return pin;
            if (pin.Items is { } items)
            {
                foreach (var item in items)
                {
                    yield return item;
                }
            }
        }
    }

    /// <summary>A pin by its id, on the dock or in one of its groups; null when there is none.</summary>
    public PinnedAppSetting? FindPin(string id) => EveryPin().FirstOrDefault(pin => pin.Id == id);

    /// <summary>The group holding the pin with this id, or null for one on the dock itself, or none.</summary>
    public PinnedAppSetting? GroupOf(string id) =>
        PinnedApps.FirstOrDefault(pin => pin.Items?.Any(item => item.Id == id) == true);

    /// <summary>Takes the pin with this id off the dock, or out of whichever group holds it.</summary>
    /// <returns>True when there was one to take.</returns>
    public bool RemovePin(string id)
    {
        if (PinnedApps.RemoveAll(pin => pin.Id == id) > 0)
        {
            return true;
        }

        return GroupOf(id)?.Items?.RemoveAll(item => item.Id == id) > 0;
    }

    /// <summary>
    /// Takes the group on the dock with this id off it, and puts what it holds there in its
    /// place, in its order — less anything a group cannot hold, which a hand-edited file may
    /// have put in it.
    /// </summary>
    /// <returns>True when there was such a group.</returns>
    public bool Ungroup(string id)
    {
        var index = PinnedApps.FindIndex(pin => pin.Id == id && pin.IsGroup);
        if (index < 0)
        {
            return false;
        }

        var held = PinnedAppsService.GroupContents(PinnedApps[index]).ToList();
        PinnedApps.RemoveAt(index);
        PinnedApps.InsertRange(index, held);
        return true;
    }

    /// <summary>
    /// Takes the labels' lettering from the pins of a file written before it was the dock's,
    /// and empties it from every pin. Returns true when it changed anything.
    /// </summary>
    /// <remarks>
    /// <para>
    /// From the first pin that carries any of the three, and all three from that one, since
    /// the item editor wrote them together. Not simply the first pin: one added from the dock
    /// after the lettering was chosen came in without any, and taking it would have put the
    /// labels back to the default.
    /// </para>
    /// <para>
    /// Only into a file that has no lettering of its own. One that has both was written by
    /// hand, and what it says at the dock's level is the newer word.
    /// </para>
    /// </remarks>
    public bool AdoptPinLettering()
    {
        var source = PinnedApps.Find(pin =>
            pin.FontFamily is not null || pin.FontSize is not null || pin.FontStyle is not null);

        if (source is null)
        {
            return false;
        }

        if (LabelFontFamily is null && LabelFontSize is null && LabelFontStyle is null)
        {
            LabelFontFamily = string.IsNullOrWhiteSpace(source.FontFamily) ? null : source.FontFamily;
            LabelFontSize = source.FontSize;
            LabelFontStyle = string.IsNullOrWhiteSpace(source.FontStyle) ? null : source.FontStyle;
        }

        foreach (var pin in EveryPin())
        {
            pin.FontFamily = null;
            pin.FontSize = null;
            pin.FontStyle = null;
        }

        return true;
    }

    /// <summary>Projects the tuning values into the geometry the dock actually uses.</summary>
    [JsonIgnore]
    public DockMetrics Metrics => MetricsAt(IconSize);

    /// <summary>
    /// The geometry the dock uses with its icons at <paramref name="size"/> rather than at
    /// <see cref="BaseSize"/> — what a dock shrunk to fit its display is drawn with
    /// (<c>Dock.DockFit</c>). Everything scales with the size, as it does with the setting.
    /// </summary>
    public DockMetrics MetricsAt(double size)
    {
        size = Math.Clamp(double.IsFinite(size) ? size : IconSize, IconSizeMin, IconSizeMax);
        var gap = size * GapFraction;

        var metrics = new DockMetrics
        {
            BaseSize = size,
            MaxSize = size * Math.Clamp(MaxScale, ScaleMin, ScaleMax),

            // Multiplied out here, from a count of icons. Everything about the wave is
            // therefore a multiple of the icon size — its height through MaxScale, its
            // width through this — so changing the icon size scales the whole effect
            // rather than reshaping it.
            InfluenceRange = Neighbours * (size + gap),
            Gap = gap,
            Roundness = Math.Clamp(BarRoundness, 0, 1),
            Corners = CornerShape
        };

        // A bevel cuts into the room at the bar's ends, and more the deeper it is: given more,
        // so the end icons keep clear of it. Set here, where everything about the bar's width —
        // the layout, the window, the fit to the display — reads it from.
        return metrics with { PaddingX = BarOutline.EndPadding(metrics) };
    }


    public DockSettings Clone() => new()
    {
        Version = Version,
        BaseSize = BaseSize,
        MinIconSize = MinIconSize,
        MaxScale = MaxScale,
        InfluenceRange = InfluenceRange,
        InfluenceIcons = InfluenceIcons,
        Gap = Gap,
        GapRatio = GapRatio,
        BarOpacity = BarOpacity,
        BarColor = BarColor,
        BarColorOklch = BarColorOklch,
        BarGradient = BarGradient,
        BarGradientColor = BarGradientColor,
        BarGradientColorOklch = BarGradientColorOklch,
        BarGradientOpacity = BarGradientOpacity,
        BarGradientMidpoint = BarGradientMidpoint,
        BarGradientAngle = BarGradientAngle,
        BarGradientShape = BarGradientShape,
        BarGradientInverted = BarGradientInverted,
        BarGradientDirection = BarGradientDirection,
        UseTaskbarColor = UseTaskbarColor,
        CustomColors = [.. CustomColors],
        AppearancePresets = AppearancePresets?.Select(preset => preset.Copy()).ToList(),
        BarRoundness = BarRoundness,
        RoundnessByCorners = new Dictionary<string, double>(RoundnessByCorners, StringComparer.Ordinal),
        BarCorners = BarCorners,
        BlurBackground = BlurBackground,
        ShadowStrength = ShadowStrength,
        IconShadows = IconShadows,
        IconColorOverlay = IconColorOverlay,
        IconOverlayColor = IconOverlayColor,
        IconOverlayColorOklch = IconOverlayColorOklch,
        IconOverlayStrength = IconOverlayStrength,
        IconOverlayFromBar = IconOverlayFromBar,
        GroupFitsContents = GroupFitsContents,
        IconSet = IconSet,
        LabelFontFamily = LabelFontFamily,
        LabelFontSize = LabelFontSize,
        LabelFontStyle = LabelFontStyle,
        PreviewSweep = PreviewSweep,
        Edge = Edge,
        OffsetAlongEdge = OffsetAlongEdge,
        ScreenDeviceName = ScreenDeviceName,
        ScreenDevicePath = ScreenDevicePath,
        AlwaysOnTop = AlwaysOnTop,
        AutoHide = AutoHide,
        HideDelayMs = HideDelayMs,
        RevealDelayMs = RevealDelayMs,
        SlideSpeed = SlideSpeed,
        WindowPreviews = WindowPreviews,
        PreviewDelayMs = PreviewDelayMs,
        ShowRunningApps = ShowRunningApps,
        RunningAppsShown = RunningAppsShown,
        NoRevealApps = [.. NoRevealApps],
        BottomMargin = BottomMargin,
        Hotkeys = new Dictionary<string, string>(Hotkeys, StringComparer.Ordinal),
        QuickLaunch = QuickLaunch,
        QuickLaunchOff = [.. QuickLaunchOff],
        NumbersOnWinCtrl = NumbersOnWinCtrl,
        RevealOnWinCtrl = RevealOnWinCtrl,
        RunAtLogin = RunAtLogin,
        Theme = Theme,
        ThemeSchedule = ThemeSchedule,
        LightFromMinutes = LightFromMinutes,
        DarkFromMinutes = DarkFromMinutes,
        SunriseOffsetMinutes = SunriseOffsetMinutes,
        SunsetOffsetMinutes = SunsetOffsetMinutes,
        Language = Language,
        SettingsPage = SettingsPage,
        SettingsWidth = SettingsWidth,
        SettingsHeight = SettingsHeight,
        ReduceMotion = ReduceMotion,
        Performance = Performance,
        NoGpu = NoGpu,
        WindowsTransparency = WindowsTransparency,
        LockItemOrder = LockItemOrder,
        LockItemContents = LockItemContents,
        PinnedApps = [.. PinnedApps.Select(app => app.Clone())]
    };
}

/// <summary>Source-generated serialisation, so settings survive trimming.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DockSettings))]
internal partial class DockSettingsContext : JsonSerializerContext;
