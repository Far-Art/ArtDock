using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.IconSets;
using ArtDock.Localization;
using ArtDock.Services;
using Microsoft.Win32;

namespace ArtDock.Views;

/// <summary>
/// The settings dialog's Items page: the dock's items, and what each group holds, to arrange,
/// group, tidy, add to and take from.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="_pinned"/> is the list as the page has it — the dock's own items, each group with
/// what it holds — and is what Save writes. Every change to it goes through
/// <see cref="ItemEdits"/>, which gives back a new list and changes no pin (the pins are the
/// store's own objects, and a change made to one in place would survive Cancel), and through
/// <see cref="Apply"/>, which keeps the list before it for Undo. The list box shows
/// <see cref="_rows"/>: an <see cref="ItemRow"/> for each item on the dock, and under each open
/// group one for each of its items.
/// </para>
/// <para>
/// Every command works on the selection, whichever way it is given — a button, the row's menu,
/// a key or a drag — so they cannot come to disagree.
/// </para>
/// </remarks>
public sealed partial class SettingsWindow
{
    /// <summary>What the list box shows: the items, and the items of the open groups under them.</summary>
    private readonly ObservableCollection<ItemRow> _rows = [];

    /// <summary>The row of each item, by id, so each keeps its row however often its pin is replaced.</summary>
    private readonly Dictionary<string, ItemRow> _rowCache = new(StringComparer.Ordinal);

    /// <summary>The groups open on the page; for as long as the dialog is, and not saved.</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);

    private readonly ItemHistory _history = new();

    /// <summary>What is wrong with which item, as last found; see <see cref="CheckProblems"/>.</summary>
    private Dictionary<string, ItemProblem> _problems = new(StringComparer.Ordinal);

    /// <summary>What the last look for problems was made of, so the same list is not looked at twice.</summary>
    private string _problemsOf = "";

    /// <summary>Counts the looks for problems, so a slow one does not overwrite a newer one's answer.</summary>
    private int _problemsLook;

    /// <summary>True while the rows are being brought in step, when the selection's changes are not the user's.</summary>
    private bool _syncingRows;

    private void WireItemsPage()
    {
        // The button is the dropdown: WPF has no split button, and a menu opened from the
        // button is closer to what the dock's own right-click Add offers than a second
        // combo box beside it would be.
        // Built afresh each time, so the presets the list has by now are greyed.
        AddButton.Click += (_, _) =>
        {
            BuildAddMenu();
            OpenBelow(AddButton, AddButton.ContextMenu);
        };
        AddFromTaskbarButton.Click += (_, _) => AddFromTaskbar();
        MoreItemsButton.Click += (_, _) => OpenBelow(MoreItemsButton, BuildMoreMenu());

        PinnedList.SelectionChanged += (_, _) =>
        {
            if (_syncingRows)
            {
                return;
            }

            UpdateItemButtons();
            AnnounceSelectedItem();
        };

        // A selection change inside any page bubbles up to here as well, which is harmless:
        // the announcement is made only when what it says has changed.
        Tabs.SelectionChanged += (_, _) => AnnounceSelectedItem();

        // A press on nothing in particular puts the rows down, and the dock lets go of its item.
        PreviewMouseDown += OnPressOutsideItems;

        PinnedList.MouseDoubleClick += (_, e) =>
        {
            if (RowUnder(e.OriginalSource as DependencyObject) is not null && !IsOnChevron(e.OriginalSource as DependencyObject))
            {
                EditSelected();
            }
        };

        ItemSettingsButton.Click += (_, _) => EditSelected();
        RemoveButton.Click += (_, _) => RemoveSelected();
        GroupButton.Click += (_, _) => GroupOrUngroupSelected();
        MoveUpButton.Click += (_, _) => MoveSelected(-1);
        MoveDownButton.Click += (_, _) => MoveSelected(1);
        UndoButton.Click += (_, _) => Undo();

        LockOrderCheck.Checked += (_, _) => OnItemLockChanged();
        LockOrderCheck.Unchecked += (_, _) => OnItemLockChanged();
        LockContentsCheck.Checked += (_, _) => OnItemLockChanged();
        LockContentsCheck.Unchecked += (_, _) => OnItemLockChanged();

        // Dragging rows is the same reorder the Move buttons do, said the direct way — and the
        // way into and out of a group.
        PinnedList.PreviewMouseLeftButtonDown += OnPinnedPress;
        PinnedList.PreviewMouseLeftButtonUp += OnPinnedRelease;
        PinnedList.PreviewMouseMove += OnPinnedMove;
        PinnedList.DragOver += OnPinnedDragOver;
        PinnedList.Drop += OnPinnedDrop;
        PinnedList.DragLeave += (_, _) => SetDropGroup(null);

        // The rows' menu is built as it opens, from the selection then — by the mouse, or by the
        // menu key and Shift+F10, which open it too.
        PinnedList.ContextMenu = new ContextMenu();
        PinnedList.ContextMenuOpening += (_, e) =>
        {
            if (PinnedList.ContextMenu is { } menu)
            {
                BuildRowMenu(menu);
            }
        };

        PinnedList.PreviewKeyDown += OnItemsKey;
        ItemsPage.PreviewKeyDown += OnItemsPageKey;

        ItemSearchBox.TextChanged += (_, _) =>
        {
            ItemSearchHint.Visibility = ItemSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshRows();
        };
        ItemSearchBox.PreviewKeyDown += (_, e) =>
        {
            // Down goes into the list, as from Windows' own search boxes.
            if (e.Key == Key.Down && _rows.Count > 0)
            {
                FocusRow(_rows[0], select: PinnedList.SelectedItems.Count == 0);
                e.Handled = true;
            }
        };
    }

    // ---- the list and its rows ---------------------------------------------------------------

    /// <summary>The search box's text, or empty when nothing is being looked for.</summary>
    private string ItemFilter => ItemSearchBox.Text.Trim();

    /// <summary>Whether the list shows only what is being looked for — when its order on screen is not the order.</summary>
    private bool Filtering => ItemFilter.Length > 0;

    /// <summary>
    /// Makes <paramref name="pins"/> the page's list — moving the items that stay, so their rows
    /// slide, and replacing only those that changed — and shows it.
    /// </summary>
    private void SetPins(IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string>? select = null)
    {
        var wanted = pins.Select(pin => pin.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = _pinned.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(_pinned[i].Id))
            {
                _pinned.RemoveAt(i);
            }
        }

        for (var i = 0; i < pins.Count; i++)
        {
            if (i < _pinned.Count && ReferenceEquals(_pinned[i], pins[i]))
            {
                continue;
            }

            var at = IndexOfPin(pins[i].Id);
            if (at > i)
            {
                _pinned.Move(at, i);
            }
            else if (at < 0)
            {
                _pinned.Insert(i, pins[i]);
                continue;
            }

            if (!ReferenceEquals(_pinned[i], pins[i]))
            {
                _pinned[i] = pins[i];
            }
        }

        while (_pinned.Count > pins.Count)
        {
            _pinned.RemoveAt(_pinned.Count - 1);
        }

        RefreshRows(select);
        CheckProblems();
    }

    /// <summary>
    /// Brings the rows in step with the list, the open groups and the search, and keeps the
    /// selection — or selects <paramref name="select"/>, opening the groups they are in.
    /// </summary>
    private void RefreshRows(IEnumerable<string>? select = null)
    {
        // A group still folding shut is shut first, so nothing changes the rows under it.
        FinishFold();

        var selecting = select?.ToList();
        foreach (var id in selecting ?? [])
        {
            if (GroupIdOf(id) is { } group)
            {
                _expanded.Add(group);
            }
        }

        // Groups that are gone stay closed if they come back.
        _expanded.RemoveWhere(id => !_pinned.Any(pin => pin.Id == id && pin.IsGroup));

        var keep = selecting ?? [.. SelectedRows().Select(row => row.Id)];
        _syncingRows = true;
        try
        {
            ItemRows.Sync(_rows, ItemRows.Flatten(_pinned, _expanded, ItemFilter), _rowCache);
            foreach (var row in _rows)
            {
                DescribeRow(row);
            }

            PinnedList.SelectedItems.Clear();
            foreach (var id in keep)
            {
                if (_rowCache.TryGetValue(id, out var row) && _rows.Contains(row))
                {
                    PinnedList.SelectedItems.Add(row);
                }
            }
        }
        finally
        {
            _syncingRows = false;
        }

        if (selecting is { Count: > 0 } && _rowCache.TryGetValue(selecting[^1], out var last) && _rows.Contains(last))
        {
            PinnedList.ScrollIntoView(last);
        }

        NoMatchHint.Visibility = Filtering && _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateItemButtons();
        AnnounceSelectedItem();
    }

    /// <summary>Puts in a row what the page says of it besides its item: a problem, and what a screen reader hears.</summary>
    private void DescribeRow(ItemRow row)
    {
        row.Problem = _problems.TryGetValue(row.Id, out var problem)
            ? problem switch
            {
                ItemProblem.Missing => Localizer.Format("Settings.Items.Problem.Missing", ItemEdits.LocalPath(row.Pin)),
                _ => Localizer.Get("Settings.Items.Problem.Duplicate")
            }
            : null;

        var parts = new List<string>();
        if (row.IsGroup)
        {
            parts.Add(row.CountText);
            parts.Add(Localizer.Get(row.IsExpanded ? "Settings.Items.Status.Open" : "Settings.Items.Status.Closed"));
        }

        if (row.GroupId is { } groupId && _pinned.FirstOrDefault(pin => pin.Id == groupId) is { } group)
        {
            parts.Add(Localizer.Format("Settings.Items.Status.InGroup", group.Label));
        }

        if (row.Pin.IsRecent(DateTimeOffset.UtcNow))
        {
            parts.Add(Localizer.Get("Settings.Items.New.Status"));
        }

        if (row.Problem is { } text)
        {
            parts.Add(text);
        }

        row.Status = string.Join(", ", parts);
    }

    /// <summary>Says every row's words again, in a new language.</summary>
    private void RelabelItemRows()
    {
        foreach (var row in _rowCache.Values)
        {
            row.Relabel();
        }

        foreach (var row in _rows)
        {
            DescribeRow(row);
        }

        BuildAddMenu();
    }

    /// <summary>The selected rows, in the order the list shows them.</summary>
    private List<ItemRow> SelectedRows()
    {
        var selected = PinnedList.SelectedItems.Cast<ItemRow>().ToHashSet();
        return [.. _rows.Where(selected.Contains)];
    }

    private List<string> SelectedIds() => [.. SelectedRows().Select(row => row.Id)];

    /// <summary>The row the selection began with, which the dock holds up and the item editor edits.</summary>
    private ItemRow? PrimaryRow => PinnedList.SelectedItem as ItemRow;

    /// <summary>The group an item is in, by its id, or null for one on the dock itself.</summary>
    private string? GroupIdOf(string id) =>
        _pinned.FirstOrDefault(pin => pin.Items?.Any(item => item.Id == id) == true)?.Id;

    /// <summary>An item by its id, on the dock or in a group.</summary>
    private PinnedAppSetting? PinOf(string id) =>
        _pinned.FirstOrDefault(pin => pin.Id == id)
        ?? _pinned.SelectMany(pin => pin.Items ?? []).FirstOrDefault(item => item.Id == id);

    private int IndexOfPin(string id)
    {
        for (var i = 0; i < _pinned.Count; i++)
        {
            if (string.Equals(_pinned[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private FrameworkElement? RowContainer(ItemRow row) =>
        PinnedList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;

    /// <summary>The row an element belongs to, or null when it belongs to none.</summary>
    private ItemRow? RowUnder(DependencyObject? source) =>
        source is not null && ItemsControl.ContainerFromElement(PinnedList, source) is ListBoxItem item
            ? item.DataContext as ItemRow
            : null;

    /// <summary>Whether a press landed on a group's chevron, which is a button of its own.</summary>
    private static bool IsOnChevron(DependencyObject? source)
    {
        for (var at = source; at is not null; at = PressParent(at))
        {
            if (at is ButtonBase)
            {
                return true;
            }

            if (at is ListBoxItem)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Selects a row alone, or only moves to it, and gives it the keyboard.</summary>
    private void FocusRow(ItemRow row, bool select = true)
    {
        if (select)
        {
            PinnedList.SelectedItems.Clear();
            PinnedList.SelectedItems.Add(row);
        }

        PinnedList.ScrollIntoView(row);
        (RowContainer(row) as ListBoxItem)?.Focus();
    }

    // ---- making a change ---------------------------------------------------------------------

    /// <summary>
    /// Takes the list an edit came to, keeping the one before it for Undo, and selects what the
    /// edit says — or tells the user why it was turned down.
    /// </summary>
    /// <returns>True when the list changed.</returns>
    private bool Apply(ItemEditResult result)
    {
        if (result.Refusal is { } reason)
        {
            Inform(reason);
            return false;
        }

        if (result.Pins is not { } pins)
        {
            return false;
        }

        var hadKeyboard = PinnedList.IsKeyboardFocusWithin;
        _history.Record(_pinned);
        SetPins(pins, result.Selection);

        if (hadKeyboard && PrimaryRow is { } row)
        {
            FocusRow(row, select: false);
        }

        _pinsEdited = true;
        Preview();
        return true;
    }

    private void Inform(string message) =>
        MessageBox.Show(this, message, "ArtDock", MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>Whether Undo has anything to take back now: not while a lock is on, which an undo would get round.</summary>
    private bool CanUndoItems => _history.CanUndo && !OrderLocked && !ContentsLocked;

    private bool CanRedoItems => _history.CanRedo && !OrderLocked && !ContentsLocked;

    private void Undo()
    {
        if (CanUndoItems && _history.Undo(_pinned) is { } list)
        {
            TakeFromHistory(list);
        }
    }

    private void Redo()
    {
        if (CanRedoItems && _history.Redo(_pinned) is { } list)
        {
            TakeFromHistory(list);
        }
    }

    private void TakeFromHistory(IReadOnlyList<PinnedAppSetting> list)
    {
        SetPins(list);
        _pinsEdited = true;
        Preview();
    }

    // ---- the commands ------------------------------------------------------------------------

    private void RemoveSelected()
    {
        if (!ContentsLocked)
        {
            Apply(ItemEdits.Remove(_pinned, SelectedIds()));
        }
    }

    private void MoveSelected(int delta)
    {
        if (!OrderLocked && !Filtering)
        {
            Apply(ItemEdits.Move(_pinned, SelectedIds(), delta));
        }
    }

    /// <summary>Whether the selection is only groups, which the group button then takes apart.</summary>
    private static bool AllGroups(IReadOnlyList<ItemRow> rows) => rows.Count > 0 && rows.All(row => row.IsGroup);

    private void GroupOrUngroupSelected()
    {
        if (AllGroups(SelectedRows()))
        {
            UngroupSelected();
        }
        else
        {
            GroupSelected();
        }
    }

    /// <summary>Puts the selection in a new group, which opens with them in it.</summary>
    private void GroupSelected()
    {
        if (ContentsLocked)
        {
            return;
        }

        var result = ItemEdits.Group(_pinned, SelectedIds(), RoomFor);
        if (result.Changed)
        {
            _expanded.Add(result.Selection[0]);
        }

        Apply(result);
    }

    private void UngroupSelected()
    {
        if (!ContentsLocked)
        {
            Apply(ItemEdits.Ungroup(_pinned, SelectedIds(), RoomFor));
        }
    }

    /// <summary>Moves the selection into a group, which opens to show them there.</summary>
    private void MoveSelectedToGroup(string groupId)
    {
        if (ContentsLocked)
        {
            return;
        }

        _expanded.Add(groupId);
        Apply(ItemEdits.MoveTo(_pinned, SelectedIds(), groupId, null, RoomFor));
    }

    /// <summary>Takes the selected items out of their group, onto the dock just after it.</summary>
    private void MoveSelectedOutOfGroup()
    {
        var rows = SelectedRows();
        if (ContentsLocked || rows.Count == 0 || rows[^1].GroupId is not { } groupId)
        {
            return;
        }

        var after = IndexOfPin(groupId) + 1;
        var before = after < _pinned.Count ? _pinned[after].Id : null;
        Apply(ItemEdits.MoveTo(_pinned, rows.Where(row => row.IsChild).Select(row => row.Id), null, before, RoomFor));
    }

    private void SortSelected()
    {
        if (!OrderLocked)
        {
            Apply(ItemEdits.SortByName(_pinned, SelectedIds()));
        }
    }

    private void ExpandAll(bool open)
    {
        FinishFold();
        if (open)
        {
            RowsPanel?.Unhurry();
            _expanded.UnionWith(_pinned.Where(pin => pin.IsGroup).Select(pin => pin.Id));
            RefreshRows();
            return;
        }

        Fold([.. _expanded]);
    }

    private void ToggleExpanded(ItemRow row)
    {
        if (!row.IsGroup)
        {
            return;
        }

        FinishFold();
        if (_expanded.Contains(row.Id))
        {
            Fold([row.Id]);
            return;
        }

        RowsPanel?.Unhurry();
        _expanded.Add(row.Id);
        RefreshRows();
    }

    /// <summary>The panel the list's rows stand in, once the list has made it.</summary>
    private AnimatedRowPanel? RowsPanel => FindVisualChild<AnimatedRowPanel>(PinnedList);

    /// <summary>Groups closing, and the rows moving as they do, until <see cref="FinishFold"/>.</summary>
    private (IReadOnlyCollection<string> Groups, List<UIElement> Rows)? _folding;

    /// <summary>
    /// Closes groups as an accordion closes: each group's own rows fold up under its row, fading
    /// as they go, while the rows below come up to close the gap — the real rows, all moving
    /// together, over <see cref="AnimatedRowPanel.OpenCloseMs"/>. Only once they are there are the
    /// closed groups' rows taken out of the list, the panel told not to slide the rest again
    /// (<see cref="AnimatedRowPanel.Settle"/>), since they are already where they now belong.
    /// </summary>
    /// <remarks>
    /// The first build folded pictures of the rows over the list instead, and took the rows out
    /// at once; the rows below then slid up under the pictures, and the two crossed — which read
    /// as a mess rather than as a group closing.
    /// </remarks>
    private void Fold(IReadOnlyCollection<string> groups)
    {
        if (groups.Count == 0)
        {
            return;
        }

        var closing = groups.ToHashSet(StringComparer.Ordinal);
        if (!SystemParameters.ClientAreaAnimation || RowsPanel is null)
        {
            _expanded.ExceptWith(closing);
            RefreshRows();
            return;
        }

        // The chevrons turn at once, with the click, rather than when the rows are gone.
        foreach (var id in closing)
        {
            if (_rowCache.TryGetValue(id, out var header))
            {
                header.IsExpanded = false;
            }
        }

        var duration = TimeSpan.FromMilliseconds(AnimatedRowPanel.OpenCloseMs);
        var moving = new List<UIElement>();
        var headerTop = 0d;
        var gone = 0d;

        foreach (var row in _rows)
        {
            if (RowContainer(row) is not { } container)
            {
                continue;
            }

            // Where layout put the row, apart from any slide it is still in.
            var slot = LayoutInformation.GetLayoutSlot(container);
            double to;
            var folds = row.GroupId is { } group && closing.Contains(group);
            if (folds)
            {
                // Up under its group's row, which it goes behind as it fades.
                to = headerTop - slot.Top;
                gone += slot.Height;
                Panel.SetZIndex(container, -1);
            }
            else
            {
                if (row.IsGroup && closing.Contains(row.Id))
                {
                    headerTop = slot.Top - gone;
                }

                to = -gone;
            }

            if (Math.Abs(to) < 0.5 && !folds)
            {
                continue;
            }

            if (container.RenderTransform is not TranslateTransform slide || slide.IsFrozen)
            {
                slide = new TranslateTransform();
                container.RenderTransform = slide;
            }

            // Each says when it is done, which ends the fold. Told before it starts: a running
            // animation is a frozen copy of the one given, and a handler added afterwards is
            // added to the original, which never runs — that left the closed group's rows in
            // the list, invisible, holding their space. All end on the same frame; the first to
            // end the fold ends it, and stops the others.
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var move = new DoubleAnimation(to, duration) { EasingFunction = ease };
            move.Completed += (_, _) => FinishFold();
            slide.BeginAnimation(TranslateTransform.YProperty, move);
            if (folds)
            {
                container.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
            }

            moving.Add(container);
        }

        _folding = (closing, moving);
        if (moving.Count == 0)
        {
            FinishFold();
        }
    }

    /// <summary>
    /// Ends a fold in progress: the rows' movements let go, the closed groups' rows taken out, and
    /// the rest left where the fold brought them. Also what anything else that changes the rows
    /// calls first, so a fold never runs under another change.
    /// </summary>
    private void FinishFold()
    {
        if (_folding is not { } folding)
        {
            return;
        }

        _folding = null;
        foreach (var row in folding.Rows)
        {
            row.BeginAnimation(OpacityProperty, null);
            if (row.RenderTransform is TranslateTransform slide)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                slide.Y = 0;
            }

            row.ClearValue(Panel.ZIndexProperty);
        }

        _expanded.ExceptWith(folding.Groups);
        RowsPanel?.Settle();
        RefreshRows();
    }

    /// <summary>The chevron on a group's row: opens the group, or closes it.</summary>
    private void OnRowChevronClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ItemRow row)
        {
            ToggleExpanded(row);
        }
    }

    /// <summary>Selects every item something is wrong with, so Remove can take them all.</summary>
    private void SelectProblems()
    {
        if (_problems.Count > 0)
        {
            RefreshRows(_problems.Keys.Where(id => PinOf(id) is not null).ToList());
        }
    }

    /// <summary>
    /// Empties the list, once asked — the one change here that asks, being the one that takes
    /// everything; Undo takes it back as well, until the dialog closes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This was a page reset, and re-seeded the list with the machine's own stock apps; what the
    /// page is actually reached for is starting again from nothing. Emptying only means anything
    /// because the first-run seeding no longer fires on an empty list — see
    /// <see cref="SettingsStore.LoadedFromDisk"/>.
    /// </para>
    /// <para>
    /// The order lock is left alone: it is this page's own setting rather than part of the list.
    /// Nothing is written until Save, so Cancel still puts the whole list back.
    /// </para>
    /// </remarks>
    private void ClearItems()
    {
        if (ContentsLocked || _pinned.Count == 0)
        {
            return;
        }

        var count = _pinned.Count;
        if (MessageBox.Show(
                this, Localizer.Format("Settings.Items.ClearAll.Confirm", count), "ArtDock",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Apply(ItemEdits.ReplaceAll(_pinned, [], null));
    }

    /// <summary>
    /// Adds whichever of the items a new dock starts with the list lacks, each where it goes
    /// among them (<see cref="DockPresets.WithDefaults"/>) — or says they are all there. Nothing
    /// on the list is taken off or moved; all or nothing against the room on the display.
    /// </summary>
    private void AddDefaults()
    {
        if (ContentsLocked)
        {
            return;
        }

        var (pins, added) = DockPresets.WithDefaults(_pinned);
        if (added.Count == 0)
        {
            Inform(Localizer.Get("Settings.Items.AddDefaults.AllThere"));
            return;
        }

        var room = RoomFor?.Invoke(_pinned.Count) ?? int.MaxValue;
        if (pins.Count - _pinned.Count > room)
        {
            Inform(Localizer.Format("Overflow.Full", room, pins.Count - _pinned.Count));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var pin in added.Where(pin => !pin.IsSeparator))
        {
            pin.AddedAt = now;
        }

        Apply(new ItemEditResult(pins, [.. added.Select(pin => pin.Id)]));
    }

    // ---- adding ------------------------------------------------------------------------------

    /// <summary>Builds the Add dropdown from the same presets the dock's own menu offers.</summary>
    private void BuildAddMenu()
    {
        var menu = new ContextMenu();
        AddPresetEntries(menu.Items);
        AddButton.ContextMenu = menu;
    }

    /// <summary>The Add menu's entries, for the dropdown and for the rows' menu alike.</summary>
    private void AddPresetEntries(ItemCollection items)
    {
        // A preset the list has already is greyed: each goes on the dock once.
        var onDock = DockPresets.OnDock(_pinned.Concat(_pinned.SelectMany(pin => pin.Items ?? [])));
        foreach (var group in DockPresets.Menu())
        {
            if (items.Count > 0)
            {
                items.Add(new Separator());
            }

            foreach (var preset in group)
            {
                var key = preset.Key;
                var there = onDock.Contains(key);
                var entry = new MenuEntry
                {
                    Header = preset.Label,
                    Icon = MenuIcons.For(preset, there),
                    IsEnabled = !there
                };
                entry.Click += (_, _) => AddPreset(key);
                items.Add(entry);
            }
        }
    }

    /// <summary>Adds a preset, or browses or searches for targets when that is what was chosen.</summary>
    private void AddPreset(string key)
    {
        IReadOnlyList<PinnedAppSetting> pins = key switch
        {
            DockPresets.BrowseKey => BrowseForPin() is { } chosen ? [chosen] : [],
            DockPresets.SearchAppsKey => SearchForPins(ScanKind.Apps),
            DockPresets.SearchGamesKey => SearchForPins(ScanKind.Games),
            _ => DockPresets.Create(key) is { } preset ? [preset] : []
        };

        // A new group is named apart from the others, as the dock names one.
        foreach (var pin in pins.Where(pin => pin.IsGroup))
        {
            pin.Label = DockPresets.NextGroupLabel(_pinned);
        }

        AddPins(pins);
    }

    /// <summary>
    /// Offers what is pinned to Windows' taskbar, each ticked, and adds the ones left ticked —
    /// or says there is nothing to offer. The taskbar keeps its pins: see <see cref="TaskbarPins"/>.
    /// </summary>
    private void AddFromTaskbar()
    {
        if (ContentsLocked)
        {
            return;
        }

        var found = TaskbarPins.FindAll(_pinned.Concat(_pinned.SelectMany(pin => pin.Items ?? [])));
        if (found.Count == 0)
        {
            Inform(Localizer.Get("Settings.Items.AddFromTaskbar.None"));
            return;
        }

        var pick = new TaskbarPickWindow(found, IconSetLibrary.Installed.Find(SelectedIconSet)) { Owner = this };
        if (pick.ShowDialog() == true)
        {
            AddPins(pick.Chosen);
        }
    }

    /// <summary>
    /// Adds pins after the last selected row — into its group, for a row in one — or at the end:
    /// all of them, or none if the dock has no room for them on its display.
    /// </summary>
    private void AddPins(IReadOnlyList<PinnedAppSetting> pins)
    {
        if (pins.Count == 0 || ContentsLocked)
        {
            return;
        }

        // Each stamped as it is added, for the row's New mark (PinnedAppSetting.AddedAt).
        var now = DateTimeOffset.UtcNow;
        foreach (var pin in pins.Where(pin => !pin.IsSeparator))
        {
            pin.AddedAt = now;
        }

        Apply(ItemEdits.Insert(_pinned, pins, SelectedRows().LastOrDefault()?.Id, RoomFor));
    }

    private PinnedAppSetting? BrowseForPin()
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get("Pin.Browse.Title"),
            Filter = FileFilters.Pinnable,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };

        return dialog.ShowDialog(this) == true ? PinnedAppsService.CreateChosenPin(dialog.FileName) : null;
    }

    /// <summary>
    /// Looks through the apps — or the games — on this machine, and makes a pin of each one
    /// ticked; the Exclusions page's scan, put to the dock's use.
    /// </summary>
    private List<PinnedAppSetting> SearchForPins(ScanKind kind)
    {
        var scan = new ScanWindow(kind, PinnedAppsService.TargetPaths(_pinned), ScanPurpose.Pin) { Owner = this };
        return scan.ShowDialog() == true ? PinnedAppsService.CreateFoundPins(scan.ChosenPins) : [];
    }

    // ---- editing -----------------------------------------------------------------------------

    /// <summary>Opens the item editor for the selected item, on the dock or in a group.</summary>
    private void EditSelected()
    {
        // The lock is checked here rather than only on the button, because double-clicking a
        // row is the other way in and would otherwise walk straight past a greyed button.
        if (ContentsLocked
            || SelectedRows() is not [var row]
            || !row.IsEditable)
        {
            return;
        }

        var selected = row.Pin;
        var edited = PinnedAppsService.ToDockItem(selected);
        var editor = new EditPinWindow(edited, IconSetLibrary.Installed.Find(SelectedIconSet)) { Owner = this };

        // The dock shows the label being edited, exactly as it does when the same editor is
        // opened from the dock's own menu. An item in a group is not on the dock; its group is
        // held up instead, under its own name.
        var group = row.GroupId is { } groupId ? _pinned.FirstOrDefault(pin => pin.Id == groupId) : null;
        if (group is null)
        {
            editor.PreviewChanged += (_, _) =>
            {
                ItemLabelPreviewed?.Invoke(this, editor.EditedLabel);
                ItemLookPreviewed?.Invoke(this, (selected.Id, editor.PreviewedUseIcon, editor.PreviewedFileTypeMark, editor.PreviewedHideDriveSpace, editor.PreviewedHideDriveLetter));
            };
        }

        bool saved;
        ItemBeingEdited?.Invoke(this, group is null ? edited : PinnedAppsService.ToDockItem(group));
        try
        {
            saved = editor.ShowDialog() == true;
        }
        finally
        {
            // Released whichever way the dialog went, including if it threw; a save is shown
            // when the edited list is applied, below.
            ItemBeingEdited?.Invoke(this, null);
            ItemLookPreviewEnded?.Invoke(this, selected.Id);
        }

        if (saved)
        {
            // Replaced rather than mutated: the pins in this list are the very objects the
            // store is holding, so editing one in place would survive Cancel.
            Apply(ItemEdits.Replace(_pinned, Edited(selected, editor)));
        }
    }

    /// <summary>A copy of a pin carrying what the item editor has for it.</summary>
    private static PinnedAppSetting Edited(PinnedAppSetting source, EditPinWindow editor) =>
        new()
        {
            Id = source.Id,
            Label = editor.EditedLabel,
            TargetPath = editor.EditedTargetPath,
            Aumid = editor.EditedAumid,
            IconPath = editor.EditedIconPath,
            UseIconNotThumbnail = editor.EditedUseIconNotThumbnail,
            HideDriveSpace = editor.EditedHideDriveSpace,
            HideDriveLetter = editor.EditedHideDriveLetter,
            FileType = editor.EditedFileType,
            FolderColor = editor.EditedFolderColor,
            FolderSymbol = editor.EditedFolderSymbol,
            FolderText = editor.EditedFolderText,
            FolderSymbolTone = editor.EditedFolderSymbolTone,
            RunAsAdministrator = editor.EditedRunAsAdministrator,
            OpenWith = editor.EditedOpenWith,
            IsSeparator = source.IsSeparator,

            // Edited is not added: a pin stays as new, or as old, as it was.
            AddedAt = source.AddedAt,

            // What a group holds is not the editor's: it goes on as it was, copied, not shared.
            Items = source.Clone().Items
        };

    // ---- the buttons, the hint and the locks -------------------------------------------------

    /// <summary>
    /// Enables only the buttons that have something to act on, and names the group button for
    /// what it would do.
    /// </summary>
    private void UpdateItemButtons()
    {
        var rows = SelectedRows();
        var ids = rows.Select(row => row.Id).ToList();

        // Editing survives the order lock — rearranging is not renaming — but not the contents
        // lock, which the dock's own menu also takes Edit item… away for.
        ItemSettingsButton.IsEnabled = !ContentsLocked && rows is [{ IsEditable: true }];

        AddButton.IsEnabled = !ContentsLocked;
        AddFromTaskbarButton.IsEnabled = !ContentsLocked;
        RemoveButton.IsEnabled = !ContentsLocked && rows.Count > 0;

        var ungroup = AllGroups(rows);
        GroupButton.Content = Localizer.Get(ungroup ? "Settings.Items.Ungroup" : "Settings.Items.Group");
        GroupButton.ToolTip = Localizer.Get(ungroup ? "Settings.Items.Ungroup.Tip" : "Settings.Items.Group.Tip");
        MenuIcons.SetGlyph(GroupButton, ungroup ? MenuGlyph.Ungroup : MenuGlyph.NewGroup);
        GroupButton.IsEnabled = !ContentsLocked && rows.Count > 0
            && (ungroup || rows.All(row => PinnedAppsService.CanGoInGroup(row.Pin)));

        var canMove = !OrderLocked && !Filtering && rows.Count > 0;
        MoveUpButton.IsEnabled = canMove && ItemEdits.Move(_pinned, ids, -1).Changed;
        MoveDownButton.IsEnabled = canMove && ItemEdits.Move(_pinned, ids, 1).Changed;

        UndoButton.IsEnabled = CanUndoItems;
    }

    /// <summary>
    /// Tells the dock which item to hold up: the selected row while the Items page is open — its
    /// group, for an item in one, which is where it is on the dock — an item with a label while
    /// the Icons page is, and none otherwise.
    /// </summary>
    /// <remarks>
    /// By id, and announced as soon as the row is selected — which can be before the dock has
    /// the item, since an addition is selected first and previewed after. The dock looks for it
    /// again whenever its contents change, so it does not have to be told twice.
    /// </remarks>
    private void AnnounceSelectedItem()
    {
        var id = Tabs.SelectedItem == ItemsPage && PrimaryRow is { } row
            ? row.GroupId ?? row.Id
            : Tabs.SelectedItem == IconsPage
                ? LabelledPin()?.Id
                : null;

        if (id == _selectedItemId)
        {
            return;
        }

        _selectedItemId = id;
        ItemSelected?.Invoke(this, id);
    }

    /// <summary>
    /// The item the Icons page holds up on the dock: the one selected on the Items page — its
    /// group, for an item in one — or the one nearest the middle, where the dock holds its wave
    /// with nothing selected, so long as it has a label to show.
    /// </summary>
    /// <remarks>
    /// Held as a selected row is, which labels it as a hovered icon is labelled: the page's
    /// lettering has nothing to be judged on otherwise, the pointer being on the dialog. Never
    /// a separator, which has no label, and so would show nothing.
    /// </remarks>
    private PinnedAppSetting? LabelledPin()
    {
        if (PrimaryRow is { } row
            && (row.GroupId is { } groupId ? _pinned.FirstOrDefault(pin => pin.Id == groupId) : row.Pin) is { } selected
            && HasLabel(selected))
        {
            return selected;
        }

        var middle = _pinned.Count / 2;
        for (var distance = 0; distance <= middle; distance++)
        {
            foreach (var index in (ReadOnlySpan<int>)[middle - distance, middle + distance])
            {
                if (index >= 0 && index < _pinned.Count && HasLabel(_pinned[index]))
                {
                    return _pinned[index];
                }
            }
        }

        return null;

        static bool HasLabel(PinnedAppSetting pin) => !pin.IsSeparator && !string.IsNullOrWhiteSpace(pin.Label);
    }

    /// <summary>
    /// Puts the Items page's selection down when a press lands on nothing in particular — the
    /// page around the list, or the list below its last row — as a click on empty space does in
    /// Explorer. The dock lets go of the item it was holding up along with it.
    /// </summary>
    /// <remarks>
    /// Never on a control: the buttons beside the list act on the selection, and must find it
    /// still there. Inside the list, only below the last row: the rows stand a couple of pixels
    /// apart, and a press in the gap between two is a near miss for one of them.
    /// </remarks>
    private void OnPressOutsideItems(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)
            || Tabs.SelectedItem != ItemsPage
            || PinnedList.SelectedItems.Count == 0)
        {
            return;
        }

        for (var at = e.OriginalSource as DependencyObject; at is not null; at = PressParent(at))
        {
            if (at is ListBoxItem or ButtonBase or Thumb or ScrollBar or TextBoxBase or ComboBox
                or Slider or TabItem or MenuItem or Hyperlink)
            {
                return;
            }

            if (ReferenceEquals(at, PinnedList) && !IsBelowLastRow(e.GetPosition(PinnedList)))
            {
                return;
            }

            // Reached only by a press in this window. One in a popup — the Add menu's — ends
            // its climb at the popup, and is not a press on the page.
            if (ReferenceEquals(at, this))
            {
                PinnedList.UnselectAll();
                return;
            }
        }
    }

    /// <summary>Whether a point in the list lies below its last row, where there is nothing.</summary>
    private bool IsBelowLastRow(Point point) =>
        _rows.Count > 0
        && RowContainer(_rows[^1]) is { } last
        && point.Y > last.TranslatePoint(new Point(0, last.ActualHeight), PinnedList).Y;

    /// <summary>
    /// The next element up from where a press landed: the visual parent, or for text — a run
    /// inside a text block — the logical one, which is where its visual tree begins.
    /// </summary>
    private static DependencyObject? PressParent(DependencyObject child) =>
        child is Visual ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);

    /// <summary>
    /// Reads the Recycle Bin's row icon again, when the dock says the bin's icon has changed by
    /// itself — emptied, or given something, wherever that was done.
    /// </summary>
    /// <remarks>
    /// A row asks for its icon once, when it is made. Only that row's binding is run again: the
    /// list is not rebuilt, so the selection and the scroll stay where they were.
    /// </remarks>
    public void RefreshRecycleBinRows()
    {
        RefreshRows(pin => DockPresets.IsRecycleBin(pin.TargetPath));
    }

    /// <summary>
    /// Reads the icon again of each row that is the light and dark switch, or holds it in a group,
    /// when Windows has changed mode — see <see cref="ThemeSwitch"/>.
    /// </summary>
    public void RefreshThemeRows()
    {
        static bool Shows(PinnedAppSetting pin) => DockCommands.IsThemeSwitch(pin.TargetPath);
        RefreshRows(pin => Shows(pin) || pin.Items?.Any(Shows) == true);

        // Its name is the mode's as well.
        foreach (var row in _rows.Where(row => Shows(row.Pin)))
        {
            row.Relabel();
        }
    }

    /// <summary>
    /// Reads the icon again of each row that is the weather, or holds it in a group, when the
    /// weather has changed — see <see cref="WeatherService"/>.
    /// </summary>
    public void RefreshWeatherRows()
    {
        static bool Shows(PinnedAppSetting pin) => DockCommands.IsWeather(pin.TargetPath);
        RefreshRows(pin => Shows(pin) || pin.Items?.Any(Shows) == true);

        // Its name is the weather's as well.
        foreach (var row in _rows.Where(row => Shows(row.Pin)))
        {
            row.Relabel();
        }
    }

    /// <summary>
    /// Reads the icon again of each row that shows a file, or holds it in a group, when the dock
    /// has drawn the file's thumbnail (<see cref="PinnedAppsService.ThumbnailDrawn"/>) — or, for
    /// null, of every row, when file associations have changed.
    /// </summary>
    public void RefreshRowsShowing(string? path)
    {
        bool Shows(PinnedAppSetting pin) => path is null || string.Equals(pin.TargetPath, path, StringComparison.OrdinalIgnoreCase);
        RefreshRows(pin => Shows(pin) || pin.Items?.Any(Shows) == true);
    }

    /// <summary>Runs again the icon binding of the rows whose pins match, and the Hotkeys page's icons.</summary>
    private void RefreshRows(Func<PinnedAppSetting, bool> matches)
    {
        // The Hotkeys page shows them too, for the first nine.
        SchedulePlaceIcons();

        foreach (var row in _rows)
        {
            if (matches(row.Pin)
                && RowContainer(row) is { } container
                && FindRowIcon(container) is { } icon)
            {
                System.Windows.Data.BindingOperations
                    .GetMultiBindingExpression(icon, Image.SourceProperty)?.UpdateTarget();
            }
        }
    }

    /// <summary>The row template's icon, <c>ItemIcon</c>, somewhere under a row's container.</summary>
    private static Image? FindRowIcon(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Image { Name: "ItemIcon" } icon)
            {
                return icon;
            }

            if (FindRowIcon(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Whether the order is fixed, as the checkbox has it right now.</summary>
    /// <remarks>
    /// Read from the control rather than from the settings, because this dialog previews
    /// without saving: the lock has to bite here the moment it is ticked, not once Save has
    /// been pressed.
    /// </remarks>
    private bool OrderLocked => LockOrderCheck.IsChecked == true;

    /// <summary>
    /// Whether the dock is closed to changes — additions, removals, edits, and what the groups
    /// hold. Read the same way, and for the same reason.
    /// </summary>
    private bool ContentsLocked => LockContentsCheck.IsChecked == true;

    private void OnItemLockChanged()
    {
        UpdateItemLocks();
        Preview();
    }

    /// <summary>Puts the Items page in step with both locks: the buttons, and the hint under the list.</summary>
    private void UpdateItemLocks()
    {
        ItemsHint.Text = Localizer.Get((OrderLocked, ContentsLocked) switch
        {
            (true, true) => "Settings.Items.Hint.BothLocked",
            (true, false) => "Settings.Items.Hint.OrderLocked",
            (false, true) => "Settings.Items.Hint.ContentsLocked",
            _ => "Settings.Items.Hint.Reorder"
        });

        UpdateItemButtons();
    }

    // ---- the menus ---------------------------------------------------------------------------

    private static void OpenBelow(Button button, ContextMenu? menu)
    {
        if (menu is null)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static MenuEntry Entry(string key, MenuGlyph glyph, Action action, bool enabled = true, string? keys = null)
    {
        var entry = new MenuEntry
        {
            Header = Localizer.Get(key),
            Icon = MenuIcons.Glyph(glyph),
            IsEnabled = enabled,
            InputGestureText = keys ?? ""
        };
        entry.Click += (_, _) => action();
        return entry;
    }

    /// <summary>The rows' menu: what can be done with the selection, as things stand.</summary>
    private void BuildRowMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        var rows = SelectedRows();
        var open = !ContentsLocked;

        if (rows.Count > 0)
        {
            menu.Items.Add(Entry("Settings.Items.ItemSettings", MenuGlyph.Edit, EditSelected,
                open && rows is [{ IsEditable: true }], Localizer.Get("Settings.Items.Keys.Edit")));
            var remove = Entry("Common.Remove", MenuGlyph.Unpin, RemoveSelected, open, Localizer.Get("Settings.Items.Keys.Remove"));
            remove.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
            menu.Items.Add(remove);
            menu.Items.Add(new Separator());

            var groupable = rows.All(row => PinnedAppsService.CanGoInGroup(row.Pin));
            if (AllGroups(rows))
            {
                menu.Items.Add(Entry("Settings.Items.Ungroup", MenuGlyph.Ungroup, UngroupSelected, open, "Ctrl+Shift+G"));
            }
            else
            {
                menu.Items.Add(Entry("Settings.Items.Group", MenuGlyph.NewGroup, GroupSelected, open && groupable, "Ctrl+G"));
            }

            // Every group by its picture and name, less the one they are all in already, then a
            // new one — as the dock's own Move to group lists them.
            var moveTo = new MenuEntry
            {
                Header = Localizer.Get("Menu.MoveToGroup"),
                Icon = MenuIcons.Glyph(MenuGlyph.MoveToGroup),
                IsEnabled = open && groupable
            };
            var allIn = rows.Select(row => row.GroupId).Distinct().ToList() is [{ } only] ? only : null;
            var set = IconSetLibrary.Installed.Find(SelectedIconSet);
            foreach (var group in _pinned.Where(pin => pin.IsGroup && pin.Id != allIn))
            {
                var id = group.Id;
                var entry = new MenuEntry
                {
                    Header = group.Label,
                    Icon = MenuIcons.Picture(PinnedAppsService.LoadIcon(PinnedAppsService.ToDockItem(group), set))
                };
                entry.Click += (_, _) => MoveSelectedToGroup(id);
                moveTo.Items.Add(entry);
            }

            if (moveTo.Items.Count > 0)
            {
                moveTo.Items.Add(new Separator());
            }

            moveTo.Items.Add(Entry("Menu.NewGroup", MenuGlyph.NewGroup, GroupSelected));
            menu.Items.Add(moveTo);

            if (rows.Any(row => row.IsChild))
            {
                menu.Items.Add(Entry("Menu.MoveOutOfGroup", MenuGlyph.MoveOutOfGroup, MoveSelectedOutOfGroup, open));
            }

            menu.Items.Add(new Separator());
        }

        menu.Items.Add(Entry("Settings.Items.SortByName", MenuGlyph.Sort, SortSelected, !OrderLocked));
        menu.Items.Add(Entry("Settings.Items.ExpandAll", MenuGlyph.Expand, () => ExpandAll(true)));
        menu.Items.Add(Entry("Settings.Items.CollapseAll", MenuGlyph.Collapse, () => ExpandAll(false)));
        menu.Items.Add(new Separator());

        var add = new MenuEntry
        {
            Header = Localizer.Get("Settings.Items.Add"),
            Icon = MenuIcons.Glyph(MenuGlyph.Add),
            IsEnabled = open
        };
        AddPresetEntries(add.Items);
        menu.Items.Add(add);
    }

    /// <summary>The More dropdown: everything the page does that is not a button of its own.</summary>
    private ContextMenu BuildMoreMenu()
    {
        var menu = new ContextMenu();
        var open = !ContentsLocked;

        menu.Items.Add(Entry("Settings.Items.Redo", MenuGlyph.Redo, Redo, CanRedoItems, "Ctrl+Y"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Settings.Items.SortByName", MenuGlyph.Sort, SortSelected, !OrderLocked));
        menu.Items.Add(Entry("Settings.Items.ExpandAll", MenuGlyph.Expand, () => ExpandAll(true)));
        menu.Items.Add(Entry("Settings.Items.CollapseAll", MenuGlyph.Collapse, () => ExpandAll(false)));

        var problems = new MenuEntry
        {
            Header = Localizer.Format("Settings.Items.SelectProblems", _problems.Count),
            Icon = MenuIcons.Glyph(MenuGlyph.Problem),
            IsEnabled = _problems.Count > 0
        };
        problems.Click += (_, _) => SelectProblems();
        menu.Items.Add(problems);

        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Settings.Items.SaveToFile", MenuGlyph.Save, SaveItemsToFile, _pinned.Count > 0));
        menu.Items.Add(Entry("Settings.Items.AddFromFile", MenuGlyph.Open, () => LoadItemsFromFile(replace: false), open));
        menu.Items.Add(Entry("Settings.Items.ReplaceFromFile", MenuGlyph.Open, () => LoadItemsFromFile(replace: true), open));
        menu.Items.Add(Entry("Settings.Items.ExportShortcuts", MenuGlyph.Shortcut, ExportShortcuts, _pinned.Count > 0));

        menu.Items.Add(new Separator());
        var defaults = Entry("Settings.Items.AddDefaults", MenuGlyph.Defaults, AddDefaults, open);
        defaults.ToolTip = Localizer.Get("Settings.Items.AddDefaults.Tip");
        menu.Items.Add(defaults);
        var clear = Entry("Settings.Items.ClearAll", MenuGlyph.ClearAll, ClearItems, open && _pinned.Count > 0);
        clear.SetResourceReference(ForegroundProperty, "SystemFillColorCriticalBrush");
        menu.Items.Add(clear);

        return menu;
    }

    // ---- the keyboard ------------------------------------------------------------------------

    /// <summary>The list's keys: the commands, and opening and closing groups as a tree does.</summary>
    private void OnItemsKey(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var row = (Keyboard.FocusedElement as ListBoxItem)?.DataContext as ItemRow ?? PrimaryRow;

        switch (key)
        {
            case Key.Delete when modifiers == ModifierKeys.None:
                RemoveSelected();
                break;

            // Enter edits, as F2 does, and goes no further: Enter anywhere else in the dialog is
            // Save, and a key meant for a row must not write the settings.
            case Key.F2 when modifiers == ModifierKeys.None:
            case Key.Enter when modifiers == ModifierKeys.None:
                EditSelected();
                break;

            case Key.Up when modifiers == ModifierKeys.Alt:
                MoveSelected(-1);
                break;

            case Key.Down when modifiers == ModifierKeys.Alt:
                MoveSelected(1);
                break;

            case Key.G when modifiers == ModifierKeys.Control:
                GroupSelected();
                break;

            case Key.G when modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                UngroupSelected();
                break;

            case Key.Right when modifiers == ModifierKeys.None && row is { IsGroup: true }:
                if (!row.IsExpanded)
                {
                    ToggleExpanded(row);
                }
                else if (_rows.IndexOf(row) + 1 < _rows.Count && _rows[_rows.IndexOf(row) + 1].IsChild)
                {
                    FocusRow(_rows[_rows.IndexOf(row) + 1]);
                }

                break;

            case Key.Left when modifiers == ModifierKeys.None && row is not null:
                if (row is { IsGroup: true, IsExpanded: true })
                {
                    ToggleExpanded(row);
                }
                else if (row.GroupId is { } groupId && _rowCache.TryGetValue(groupId, out var group))
                {
                    FocusRow(group);
                }

                break;

            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>The page's keys, wherever on it the keyboard is: the search, and Undo and Redo.</summary>
    private void OnItemsPageKey(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.F && modifiers == ModifierKeys.Control)
        {
            ItemSearchBox.Focus();
            ItemSearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        // A text box has an undo of its own.
        if (Keyboard.FocusedElement is TextBoxBase)
        {
            return;
        }

        if (e.Key == Key.Z && modifiers == ModifierKeys.Control)
        {
            Undo();
            e.Handled = true;
        }
        else if ((e.Key == Key.Y && modifiers == ModifierKeys.Control)
            || (e.Key == Key.Z && modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            Redo();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Empties the search box when Escape is pressed in it, rather than closing the dialog — as
    /// any search box does. Returns whether it did.
    /// </summary>
    private bool ClearItemSearch()
    {
        if (!ItemSearchBox.IsKeyboardFocusWithin || ItemSearchBox.Text.Length == 0)
        {
            return false;
        }

        ItemSearchBox.Clear();
        return true;
    }

    // ---- problems ----------------------------------------------------------------------------

    /// <summary>
    /// Looks for what is wrong with the items — a file or folder that is gone, an item twice —
    /// away from the window's thread, since a path on a network drive can take seconds to answer,
    /// and marks the rows when it has.
    /// </summary>
    private void CheckProblems()
    {
        var pins = _pinned.ToList();
        var of = string.Join("\u001e", pins.Concat(pins.SelectMany(pin => pin.Items ?? []))
            .Select(pin => string.Join("\u001f", pin.Id, pin.TargetPath, pin.Aumid)));
        if (of == _problemsOf)
        {
            return;
        }

        _problemsOf = of;
        var look = ++_problemsLook;
        Task.Run(() => ItemEdits.Problems(pins, path => File.Exists(path) || Directory.Exists(path)))
            .ContinueWith(
                found => Dispatcher.BeginInvoke(() =>
                {
                    if (look != _problemsLook || found.IsFaulted)
                    {
                        return;
                    }

                    _problems = found.Result;
                    foreach (var row in _rows)
                    {
                        DescribeRow(row);
                    }
                }),
                TaskScheduler.Default);
    }

    // ---- files -------------------------------------------------------------------------------

    /// <summary>
    /// Writes the items to a file — what each group holds as well, and nothing else of the
    /// settings — to load on another dock, or this one later.
    /// </summary>
    /// <remarks>
    /// A settings file with only the items in it, so it is read the way a settings file is
    /// (<see cref="SettingsStore.Import"/>), version and all, and a whole settings export can be
    /// loaded as items too.
    /// </remarks>
    private void SaveItemsToFile()
    {
        var dialog = new SaveFileDialog
        {
            Title = Localizer.Get("Settings.Items.SaveToFile.Title"),
            FileName = $"ArtDock-items-{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExt = ".json",
            Filter = FileFilters.Settings,
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var file = new JsonObject
        {
            [nameof(DockSettings.Version)] = DockSettings.CurrentVersion,
            [nameof(DockSettings.PinnedApps)] = JsonSerializer.SerializeToNode(
                _pinned.ToList(), DockSettingsContext.Default.ListPinnedAppSetting)
        };

        try
        {
            File.WriteAllText(dialog.FileName, file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Complain(Localizer.Format("Settings.Export.Failed", e.Message));
        }
    }

    /// <summary>
    /// Takes the items from a file — saved here, or a whole settings export — added after what
    /// the dock has, less what it has already, or in place of everything. Undo takes it back;
    /// nothing is written until Save.
    /// </summary>
    private void LoadItemsFromFile(bool replace)
    {
        if (ContentsLocked)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Localizer.Get(replace ? "Settings.Items.ReplaceFromFile.Title" : "Settings.Items.AddFromFile.Title"),
            DefaultExt = ".json",
            Filter = FileFilters.Settings,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        List<PinnedAppSetting> incoming;
        try
        {
            incoming = SettingsStore.Import(dialog.FileName).PinnedApps;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {
            Complain(Localizer.Format("Settings.Import.Failed", e.Message));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (replace)
        {
            Apply(ItemEdits.ReplaceAll(_pinned, ItemEdits.Fresh(incoming, [], skipDuplicates: false, now), RoomFor));
            return;
        }

        var adding = ItemEdits.Fresh(incoming, _pinned, skipDuplicates: true, now);
        if (adding.All(pin => pin.IsSeparator))
        {
            Inform(Localizer.Get("Settings.Items.AddFromFile.AllThere"));
            return;
        }

        Apply(ItemEdits.Insert(_pinned, adding, null, RoomFor));
    }

    /// <summary>
    /// Writes the items as shortcuts into a folder named after the dock, a group as a folder of
    /// its own (<see cref="ShortcutExport"/>), under a folder the user picks — the desktop, to
    /// begin with — and shows it.
    /// </summary>
    private void ExportShortcuts()
    {
        var dialog = new OpenFolderDialog
        {
            Title = Localizer.Get("Settings.Items.ExportShortcuts.Title"),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var folder = ShortcutExport.Write(_pinned, dialog.FolderName);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Complain(Localizer.Format("Settings.Items.ExportShortcuts.Failed", e.Message));
        }
    }

    // ---- dragging rows -----------------------------------------------------------------------
    //
    // The rows are lifted out under the pointer and the rest of the list reorders around them as
    // they move, so the order about to be had is the order already on screen — between the
    // items of an open group as well, which is how an item goes into one and out again. Held
    // over the middle of a closed group's row, they drop into it.

    /// <summary>
    /// The private clipboard format the rows are dragged as, so the list accepts its own rows and
    /// nothing else — a file dragged in from Explorer is not a reorder.
    /// </summary>
    private const string PinDragFormat = "ArtDock.PinnedApp";

    /// <summary>The row the left button went down on, or null. Cleared once a drag starts.</summary>
    private ItemRow? _pressedRow;

    /// <summary>
    /// A selected row pressed among others, whose selecting alone is put off until the button
    /// comes up, so the press can start a drag of all of them.
    /// </summary>
    private ItemRow? _selectOnRelease;

    /// <summary>Where the button went down, for telling a click from the start of a drag.</summary>
    private Point _pinPressPoint;

    /// <summary>The items being dragged, or null.</summary>
    private List<string>? _dragIds;

    /// <summary>The list before the drag, to go back to if it is abandoned, and for Undo if not.</summary>
    private List<PinnedAppSetting> _beforeDrag = [];

    /// <summary>The closed group the rows would drop into now, lit.</summary>
    private ItemRow? _dropGroup;

    /// <summary>What a drop into a group was turned down for, said once the drag is over.</summary>
    private string? _dragRefusal;

    /// <summary>The picture of the rows that follows the pointer.</summary>
    private DragGhost? _ghost;

    /// <summary>The panel the rows stand in, which the drag measures against, scrolled or not.</summary>
    private FrameworkElement? _rowsHost;

    /// <summary>
    /// The top of the first row and the height of one, measured once when the drag starts — from
    /// the layout, not from a row mid-slide, which would feed the animation back into the
    /// arithmetic that drives it.
    /// </summary>
    private double _rowTop;

    private double _rowHeight;

    /// <summary>True while rows are being dragged, which nothing else should disturb.</summary>
    private bool IsDraggingRow => _dragIds is not null;

    private void OnPinnedPress(object sender, MouseButtonEventArgs e)
    {
        _pinPressPoint = e.GetPosition(PinnedList);
        var source = e.OriginalSource as DependencyObject;
        _pressedRow = IsOnChevron(source) ? null : RowUnder(source);
        _selectOnRelease = null;

        // A press on one of several selected rows keeps them all selected, so they can be
        // dragged together; let go without dragging, and it is selected alone, as in Explorer.
        if (_pressedRow is { } row && Keyboard.Modifiers == ModifierKeys.None
            && PinnedList.SelectedItems.Count > 1 && PinnedList.SelectedItems.Contains(row))
        {
            _selectOnRelease = row;
            (RowContainer(row) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void OnPinnedRelease(object sender, MouseButtonEventArgs e)
    {
        if (_selectOnRelease is { } row && !IsDraggingRow)
        {
            FocusRow(row);
        }

        _selectOnRelease = null;
        _pressedRow = null;
    }

    /// <summary>Promotes a held press into a drag once the pointer has gone far enough — the system's own distance.</summary>
    private void OnPinnedMove(object sender, MouseEventArgs e)
    {
        if (_pressedRow is not { } pressed || IsDraggingRow || OrderLocked || Filtering
            || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var moved = e.GetPosition(PinnedList) - _pinPressPoint;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressedRow = null;
        _selectOnRelease = null;

        // A group still folding shut is shut first: the rows must stand still to be measured.
        FinishFold();
        if (RowContainer(pressed) is not ListBoxItem container
            || FindVisualChild<AnimatedRowPanel>(PinnedList) is not { } host)
        {
            return;
        }

        // The row held is the selection, or becomes it — so what is held is what the buttons
        // beside the list are talking about, and what is still selected after the drop.
        if (!PinnedList.SelectedItems.Contains(pressed))
        {
            FocusRow(pressed);
        }

        BeginRowDrag(container, host, e.GetPosition(PinnedList));
        try
        {
            // Blocks until the drop. Escape ends it with no effect, which is the one case that
            // has to put the list back.
            var result = DragDrop.DoDragDrop(PinnedList, new DataObject(PinDragFormat, "rows"), DragDropEffects.Move);
            if (result == DragDropEffects.None)
            {
                SetPins(_beforeDrag);
                Preview();
            }
            else if (!_beforeDrag.SequenceEqual(_pinned))
            {
                _history.Record(_beforeDrag);
                _pinsEdited = true;
                UpdateItemButtons();
            }
        }
        finally
        {
            EndRowDrag();
        }

        if (_dragRefusal is { } refusal)
        {
            _dragRefusal = null;
            Inform(refusal);
        }
    }

    private void BeginRowDrag(ListBoxItem container, FrameworkElement host, Point pointer)
    {
        _dragIds = SelectedIds();
        _beforeDrag = [.. _pinned];
        _rowsHost = host;

        var index = _rows.IndexOf((ItemRow)container.DataContext);
        _rowHeight = container.ActualHeight;
        _rowTop = container.TranslatePoint(new Point(0, 0), host).Y - (index * _rowHeight);

        if (AdornerLayer.GetAdornerLayer(PinnedList) is { } layer)
        {
            _ghost = new DragGhost(PinnedList, container, pointer, _dragIds.Count);
            layer.Add(_ghost);
        }

        MarkDragged();
    }

    /// <summary>Dims the rows being dragged — and what an open group among them holds, which goes with it.</summary>
    private void MarkDragged()
    {
        foreach (var row in _rows)
        {
            row.IsDragged = _dragIds is { } ids && (ids.Contains(row.Id) || (row.GroupId is { } group && ids.Contains(group)));
        }
    }

    private void EndRowDrag()
    {
        if (_ghost is { } ghost)
        {
            AdornerLayer.GetAdornerLayer(PinnedList)?.Remove(ghost);
            _ghost = null;
        }

        SetDropGroup(null);
        _dragIds = null;
        _beforeDrag = [];
        MarkDragged();
    }

    private void SetDropGroup(ItemRow? row)
    {
        if (ReferenceEquals(_dropGroup, row))
        {
            return;
        }

        if (_dropGroup is { } old)
        {
            old.IsDropTarget = false;
        }

        _dropGroup = row;
        if (row is not null)
        {
            row.IsDropTarget = true;
        }
    }

    /// <summary>
    /// Moves the dragged rows to wherever the pointer now is — between two rows, the upper half
    /// of a row being before it and the lower after — or, over the middle of a closed group,
    /// lights the group for the drop.
    /// </summary>
    /// <remarks>
    /// The move happens here rather than on the drop, so the list shows the order it is about to
    /// have, and the dock is told at the same time. A move the dock has no room for, out of a
    /// group, is simply not made: nothing is said in the middle of a drag.
    /// </remarks>
    private void OnPinnedDragOver(object sender, DragEventArgs e)
    {
        if (_dragIds is not { } ids || !e.Data.GetDataPresent(PinDragFormat) || _rowsHost is null)
        {
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        var pointer = e.GetPosition(PinnedList);
        _ghost?.MoveTo(pointer);
        ScrollNearEdges(pointer);

        if (_rowHeight <= 0 || _rows.Count == 0)
        {
            return;
        }

        var slot = (e.GetPosition(_rowsHost).Y - _rowTop) / _rowHeight;
        string? groupId;
        string? beforeId;

        if (slot >= _rows.Count)
        {
            // Below the last row is the end of the dock, even when the last row is in a group.
            SetDropGroup(null);
            (groupId, beforeId) = (null, null);
        }
        else
        {
            var index = Math.Max(0, (int)Math.Floor(slot));
            var lower = slot - index >= 0.5;
            var row = _rows[index];

            if (row.IsDragged)
            {
                SetDropGroup(null);
                return;
            }

            var groupable = ids.All(id => PinOf(id) is { } pin && PinnedAppsService.CanGoInGroup(pin));
            var middle = slot - index is > 0.25 and < 0.75;
            if (row is { IsGroup: true, IsExpanded: false } && middle && groupable)
            {
                SetDropGroup(row);
                return;
            }

            SetDropGroup(null);
            if (!lower)
            {
                (groupId, beforeId) = (row.GroupId, row.Id);
            }
            else if (row is { IsGroup: true, IsExpanded: true })
            {
                (groupId, beforeId) = (row.Id, NextUndragged(row.Id, null, ids));
            }
            else
            {
                (groupId, beforeId) = (row.GroupId, NextUndragged(row.GroupId, row.Id, ids));
            }

            // Somewhere in a group, for something no group can hold: beside the group instead.
            if (groupId is not null && !groupable)
            {
                (groupId, beforeId) = (null, lower ? NextUndragged(null, groupId, ids) : groupId);
            }
        }

        var result = ItemEdits.MoveTo(_pinned, ids, groupId, beforeId, RoomFor);
        if (result.Pins is not { } pins)
        {
            return;
        }

        SetPins(pins, ids);
        MarkDragged();
        _pinsEdited = true;
        Preview();
    }

    /// <summary>
    /// The first item after <paramref name="afterId"/> — or the first of all, given null — in a
    /// group, or on the dock for a null group, that is not being dragged; null for the end.
    /// </summary>
    private string? NextUndragged(string? groupId, string? afterId, IReadOnlyCollection<string> dragged)
    {
        IReadOnlyList<PinnedAppSetting> list = groupId is null
            ? _pinned
            : _pinned.FirstOrDefault(pin => pin.Id == groupId)?.Items ?? [];
        var start = afterId is null ? 0 : list.ToList().FindIndex(pin => pin.Id == afterId) + 1;
        return list.Skip(start).FirstOrDefault(pin => !dragged.Contains(pin.Id))?.Id;
    }

    /// <summary>The list scrolls while the pointer is held near its top or bottom, so a long list can be dragged along.</summary>
    private void ScrollNearEdges(Point pointer)
    {
        if (FindVisualChild<ScrollViewer>(PinnedList) is not { } scroller)
        {
            return;
        }

        const double zone = 24;
        if (pointer.Y < zone)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset - 8);
        }
        else if (pointer.Y > PinnedList.ActualHeight - zone)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 8);
        }
    }

    /// <summary>A drop on a closed group puts the rows in it; anywhere else the list is in order already.</summary>
    private void OnPinnedDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(PinDragFormat))
        {
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        if (_dropGroup is { } group && _dragIds is { } ids)
        {
            var result = ItemEdits.MoveTo(_pinned, ids, group.Id, null, RoomFor);
            if (result.Refusal is { } refusal)
            {
                _dragRefusal = refusal;
            }
            else if (result.Pins is { } pins)
            {
                SetPins(pins, [group.Id]);
                _pinsEdited = true;
                Preview();
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                return found;
            }

            if (FindVisualChild<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    /// <summary>
    /// The dragged row, drawn under the pointer — with how many are held, when it is more than
    /// one.
    /// </summary>
    /// <remarks>
    /// A snapshot rather than a live <see cref="VisualBrush"/> of the row. The row is being moved
    /// and animated for the length of the drag, and a brush pointing at it would show the ghost
    /// doing the same — the ghost has to be the one still thing on screen.
    /// </remarks>
    private sealed class DragGhost : Adorner
    {
        private readonly ImageSource _row;
        private readonly Size _size;
        private readonly Vector _grab;
        private readonly int _count;
        private Point _pointer;

        public DragGhost(FrameworkElement adorned, FrameworkElement row, Point pointer, int count)
            : base(adorned)
        {
            IsHitTestVisible = false;

            _size = new Size(row.ActualWidth, row.ActualHeight);
            _grab = pointer - row.TranslatePoint(new Point(0, 0), adorned);
            _pointer = pointer;
            _count = count;

            var dpi = VisualTreeHelper.GetDpi(row);
            var snapshot = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Round(_size.Width * dpi.DpiScaleX)),
                Math.Max(1, (int)Math.Round(_size.Height * dpi.DpiScaleY)),
                dpi.PixelsPerInchX,
                dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);

            snapshot.Render(row);
            snapshot.Freeze();
            _row = snapshot;
        }

        public void MoveTo(Point pointer)
        {
            if ((pointer - _pointer).Length < 0.5)
            {
                return;
            }

            _pointer = pointer;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            // Held at the grab point, so the row does not jump under the pointer the moment
            // it is picked up.
            var origin = _pointer - _grab;
            var bounds = new Rect(origin.X, origin.Y, _size.Width, _size.Height);

            drawingContext.PushOpacity(0.75);
            drawingContext.DrawImage(_row, bounds);
            drawingContext.Pop();

            if (_count < 2)
            {
                return;
            }

            // The count in the accent, on the row's right end, as Explorer counts what it drags.
            // Colours read out of the theme, which cannot be frozen (CLAUDE.md).
            var accent = (TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color ?? Colors.SteelBlue;
            var onAccent = (TryFindResource("TextOnAccentFillColorPrimaryBrush") as SolidColorBrush)?.Color ?? Colors.White;
            var text = new FormattedText(
                _count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI Variable Text, Segoe UI"),
                11,
                new SolidColorBrush(onAccent),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var width = Math.Max(text.Width + 12, 20);
            var badge = new Rect(bounds.Right - width - 8, bounds.Top + ((bounds.Height - 18) / 2), width, 18);
            drawingContext.DrawRoundedRectangle(new SolidColorBrush(accent), null, badge, 9, 9);
            drawingContext.DrawText(text, new Point(badge.Left + ((badge.Width - text.Width) / 2), badge.Top + ((badge.Height - text.Height) / 2)));
        }
    }

    // ---- following the dock ------------------------------------------------------------------

    /// <summary>
    /// Takes a change made outside this dialog while it is open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reorder on the dock is the case this exists for. It arrives as the same items in a
    /// different order, and is applied to the rows already here rather than replacing them — so
    /// a name typed into the item editor and not yet saved survives a reorder made behind it,
    /// and the rows slide into their new places instead of appearing in them.
    /// </para>
    /// <para>
    /// A change to the <i>set</i> of items — something pinned or unpinned on the dock — is taken
    /// only when the list here has not been edited. If it has, the user has unsaved work in
    /// front of them and it is theirs that Save should write; adopting silently would discard it.
    /// Either way the page's history goes: an undo after it would take back the dock's change.
    /// </para>
    /// </remarks>
    private void OnStoreChanged(object? sender, DockSettings settings)
    {
        // Nothing may move under a drag in progress, and the load is not a change.
        if (_loading || IsDraggingRow)
        {
            return;
        }

        Dispatcher.Invoke(() =>
        {
            if (HasSamePins(settings.PinnedApps))
            {
                _loading = true;
                ApplyOrder(settings.PinnedApps);
                AdoptGroupContents(settings.PinnedApps);
                _loading = false;
                _history.Clear();
                RefreshRows();
                CheckProblems();
                return;
            }

            if (_pinsEdited)
            {
                return;
            }

            _loading = true;
            SetPins(settings.PinnedApps);
            _history.Clear();
            _loading = false;
            UpdateItemButtons();
        });
    }

    /// <summary>True when a list holds the same items as this one, in any order.</summary>
    private bool HasSamePins(IReadOnlyList<PinnedAppSetting> other) =>
        other.Count == _pinned.Count && other.All(pin => IndexOfPin(pin.Id) >= 0);

    /// <summary>Reorders the list to match, moving items rather than replacing them.</summary>
    /// <remarks>
    /// Moved so each keeps its own object — which is what lets an order arriving from the dock
    /// be applied over an unsaved rename without undoing it.
    /// </remarks>
    private void ApplyOrder(IReadOnlyList<PinnedAppSetting> order)
    {
        for (var target = 0; target < order.Count; target++)
        {
            var current = IndexOfPin(order[target].Id);
            if (current >= 0 && current != target)
            {
                _pinned.Move(current, target);
            }
        }
    }

    /// <summary>
    /// Takes what the dock's groups hold now into this list's groups, where it differs — an
    /// item moved out of one, renamed or removed in one from the dock while this dialog is open,
    /// none of which changes the list's own items. Each keeps everything else of its own, so an
    /// unsaved rename of the group survives.
    /// </summary>
    private void AdoptGroupContents(IReadOnlyList<PinnedAppSetting> stored)
    {
        foreach (var group in stored.Where(pin => pin.IsGroup))
        {
            var index = IndexOfPin(group.Id);
            if (index < 0 || ContentsKey(_pinned[index]) == ContentsKey(group))
            {
                continue;
            }

            var copy = _pinned[index].Clone();
            copy.Items = group.Clone().Items;
            _pinned[index] = copy;
        }
    }

    /// <summary>What a group holds, as one string, for telling whether two copies of it hold the same.</summary>
    private static string ContentsKey(PinnedAppSetting group) =>
        string.Join("\u001e", (group.Items ?? []).Select(item => string.Join(
            "\u001f", item.Id, item.Label, item.TargetPath, item.Aumid, item.IconPath, item.FolderColor,
            item.FolderSymbol, item.FolderText, item.FolderSymbolTone, item.UseIconNotThumbnail, item.HideDriveSpace, item.HideDriveLetter, item.FileType, item.RunAsAdministrator,
            OpenWithApp.KeyOf(item.OpenWith))));
}
