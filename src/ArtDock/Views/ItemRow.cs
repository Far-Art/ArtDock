using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ArtDock.Services;

namespace ArtDock.Views;

/// <summary>
/// One row of the settings dialog's Items page: an item on the dock, or one inside a group,
/// shown beneath its group while the group is open.
/// </summary>
/// <remarks>
/// One row per item for as long as the page is open, found again by the item's id, however
/// often its pin is replaced — an edit is a new pin (see <see cref="ItemEdits"/>). So the
/// list box keeps the row's container, and the row slides to a new place rather than being
/// made again there.
/// </remarks>
public sealed class ItemRow : INotifyPropertyChanged
{
    private PinnedAppSetting _pin;
    private string? _groupId;
    private bool _isExpanded;
    private bool _isLastChild;
    private int _childCount;
    private string? _problem;
    private bool _isDragged;
    private bool _isDropTarget;
    private string _status = "";

    public ItemRow(PinnedAppSetting pin) => _pin = pin;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _pin.Id;

    /// <summary>The item, as it stands in the list now.</summary>
    public PinnedAppSetting Pin
    {
        get => _pin;
        set
        {
            if (!ReferenceEquals(_pin, value))
            {
                _pin = value;
                Changed();
                Changed(nameof(IsGroup));
                Changed(nameof(IsSeparator));
                Changed(nameof(IsEditable));
            }
        }
    }

    /// <summary>The group the item is in, or null for one on the dock itself.</summary>
    public string? GroupId
    {
        get => _groupId;
        set
        {
            if (Set(ref _groupId, value))
            {
                Changed(nameof(IsChild));
            }
        }
    }

    public bool IsChild => _groupId is not null;

    /// <summary>
    /// Whether the row is the last of its group's shown under it — where the group's guide turns
    /// into the row and stops, an L rather than a T.
    /// </summary>
    public bool IsLastChild
    {
        get => _isLastChild;
        set => Set(ref _isLastChild, value);
    }

    public bool IsGroup => _pin.IsGroup;

    public bool IsSeparator => _pin.IsSeparator;

    /// <summary>
    /// Whether the item editor has anything to act on: not for a separator, nor for the light
    /// and dark switch or the weather, whose names and pictures are kept up by the dock.
    /// </summary>
    public bool IsEditable => !IsSeparator && !DockCommands.IsLive(_pin.TargetPath);

    /// <summary>Whether a group's row has its items showing beneath it.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    /// <summary>How many items a group holds.</summary>
    public int ChildCount
    {
        get => _childCount;
        set
        {
            if (Set(ref _childCount, value))
            {
                Changed(nameof(CountText));
            }
        }
    }

    /// <summary>A group's count, in words; empty for anything else.</summary>
    public string CountText => IsGroup ? Localization.Localizer.Format("Settings.Items.Count", _childCount) : "";

    /// <summary>What is wrong with the item, in words, or null when nothing is.</summary>
    public string? Problem
    {
        get => _problem;
        set
        {
            if (Set(ref _problem, value))
            {
                Changed(nameof(HasProblem));
            }
        }
    }

    public bool HasProblem => _problem is not null;

    /// <summary>Whether the row is one being dragged, which dims it.</summary>
    public bool IsDragged
    {
        get => _isDragged;
        set => Set(ref _isDragged, value);
    }

    /// <summary>Whether a drag would drop into this group's row now, which lights it.</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => Set(ref _isDropTarget, value);
    }

    /// <summary>What a screen reader says of the row beside its name: a group's count and state, where it is, what is wrong.</summary>
    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    /// <summary>Has every binding read its words again, after a change of language.</summary>
    public void Relabel()
    {
        Changed(nameof(CountText));
        Changed(nameof(Pin));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Changed(name);
        return true;
    }

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A place in the Items page's list: an item, and the group it is shown in.</summary>
public readonly record struct ItemPlace(PinnedAppSetting Pin, string? GroupId, bool Expanded);

/// <summary>
/// Lays the dock's items out as the Items page lists them — each group followed, while it is
/// open, by what it holds — and keeps the page's rows in step with that.
/// </summary>
public static class ItemRows
{
    /// <summary>
    /// The places, in order: every item on the dock, and after each open group its items. With
    /// a filter, only the items whose name or target holds it, and the groups they are in, open,
    /// whatever was chosen for them — the separators then mark nothing and are left out.
    /// </summary>
    public static List<ItemPlace> Flatten(
        IEnumerable<PinnedAppSetting> pins, IReadOnlySet<string> expanded, string? filter)
    {
        var places = new List<ItemPlace>();
        var filtering = !string.IsNullOrWhiteSpace(filter);

        foreach (var pin in pins)
        {
            var held = PinnedAppsService.GroupContents(pin).ToList();
            if (!filtering)
            {
                var open = pin.IsGroup && expanded.Contains(pin.Id);
                places.Add(new ItemPlace(pin, null, open));
                if (open)
                {
                    places.AddRange(held.Select(item => new ItemPlace(item, pin.Id, false)));
                }

                continue;
            }

            if (pin.IsSeparator)
            {
                continue;
            }

            var matching = held.Where(item => Matches(item, filter!)).ToList();
            if (Matches(pin, filter!))
            {
                var open = pin.IsGroup && (expanded.Contains(pin.Id) || matching.Count > 0);
                places.Add(new ItemPlace(pin, null, open));
                if (open)
                {
                    places.AddRange((matching.Count > 0 ? matching : held).Select(item => new ItemPlace(item, pin.Id, false)));
                }
            }
            else if (matching.Count > 0)
            {
                places.Add(new ItemPlace(pin, null, true));
                places.AddRange(matching.Select(item => new ItemPlace(item, pin.Id, false)));
            }
        }

        return places;
    }

    /// <summary>Whether an item's name, or what it opens, holds the text, whatever its case.</summary>
    public static bool Matches(PinnedAppSetting pin, string filter)
    {
        var text = filter.Trim();
        return Contains(pin.Label) || Contains(pin.TargetPath) || Contains(pin.Aumid);

        bool Contains(string? value) => value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    /// <summary>
    /// Brings the rows to these places by moving, adding and taking away as few as it can, each
    /// item keeping its row (<paramref name="cache"/>, by id) — so the rows that stay slide.
    /// </summary>
    public static void Sync(
        ObservableCollection<ItemRow> rows, IReadOnlyList<ItemPlace> places, Dictionary<string, ItemRow> cache)
    {
        var wanted = places.Select(place => place.Pin.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(rows[i].Id))
            {
                rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < places.Count; i++)
        {
            var place = places[i];
            if (!cache.TryGetValue(place.Pin.Id, out var row))
            {
                row = new ItemRow(place.Pin);
                cache[place.Pin.Id] = row;
            }

            row.Pin = place.Pin;
            row.GroupId = place.GroupId;
            row.IsExpanded = place.Expanded;
            row.IsLastChild = place.GroupId is not null
                && (i + 1 == places.Count || places[i + 1].GroupId != place.GroupId);
            row.ChildCount = PinnedAppsService.GroupContents(place.Pin).Count();

            if (i < rows.Count && ReferenceEquals(rows[i], row))
            {
                continue;
            }

            var at = rows.IndexOf(row);
            if (at > i)
            {
                rows.Move(at, i);
            }
            else
            {
                rows.Insert(i, row);
            }
        }

        while (rows.Count > places.Count)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        // Rows for items that are gone are not kept for ever.
        foreach (var id in cache.Keys.Where(id => !wanted.Contains(id)).ToList())
        {
            cache.Remove(id);
        }
    }
}
