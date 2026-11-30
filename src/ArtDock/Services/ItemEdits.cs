using System.IO;
using ArtDock.Localization;

namespace ArtDock.Services;

/// <summary>
/// What an edit of the settings dialog's item list came to: the new list, or nothing.
/// </summary>
/// <param name="Pins">The list after the edit, or null when nothing changed.</param>
/// <param name="Selection">The ids to select afterwards, in order.</param>
/// <param name="Refusal">Why the edit was turned down, to tell the user; null when it was not, or when there is nothing worth saying.</param>
public sealed record ItemEditResult(
    IReadOnlyList<PinnedAppSetting>? Pins,
    IReadOnlyList<string> Selection,
    string? Refusal = null)
{
    /// <summary>Nothing to do, and nothing to say about it.</summary>
    public static ItemEditResult Nothing { get; } = new(null, []);

    /// <summary>Turned down, for a reason the user is told.</summary>
    public static ItemEditResult Refused(string reason) => new(null, [], reason);

    /// <summary>Whether there is a new list to take.</summary>
    public bool Changed => Pins is not null;
}

/// <summary>Something found wrong with an item, for its row's warning mark.</summary>
public enum ItemProblem
{
    /// <summary>The file or folder it opens is not there.</summary>
    Missing,

    /// <summary>Another item before it opens the same thing.</summary>
    Duplicate
}

/// <summary>
/// The edits the settings dialog's Items page makes to the list of pins: removing, moving,
/// grouping, sorting, adding — on the dock and inside its groups alike.
/// </summary>
/// <remarks>
/// <para>
/// Pure: each takes the list as it stands and gives back a new one, or nothing, and changes no
/// pin. The pins are the store's own objects (see <c>SettingsWindow.EditSelected</c>), so a
/// group whose contents change is replaced by a copy holding the new contents, never altered —
/// otherwise Cancel would keep the change. A pin nothing happened to is the same object in the
/// new list, which is how the page tells which rows to leave alone.
/// </para>
/// <para>
/// Items are named by id, since the same pin can be shown in two places while a drag is live.
/// The rules are the dock's: groups are one level deep and hold no separators
/// (<see cref="PinnedAppsService.CanGoInGroup"/>), and whatever puts more items on the dock
/// itself is all or nothing against the room its display leaves, as the dock's own adds are.
/// </para>
/// </remarks>
public static class ItemEdits
{
    /// <summary>Takes the items off the dock, or out of their groups.</summary>
    public static ItemEditResult Remove(IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string> ids)
    {
        var tree = new Tree(pins);
        var removing = tree.Outermost(ids);
        if (removing.Count == 0)
        {
            return ItemEditResult.Nothing;
        }

        // The selection stays where the first of them was, so several can be cleared without
        // going back to the list between each: the next item beside it, or the one before, or
        // its group.
        var (first, firstGroup) = tree.Find(removing[0]);
        var index = first!.FindIndex(pin => pin.Id == removing[0]);

        foreach (var id in removing)
        {
            tree.Take(id);
        }

        var after = first.Skip(index).FirstOrDefault()?.Id
            ?? first.Take(index).LastOrDefault()?.Id
            ?? firstGroup;

        return tree.Finish(pins, after is null ? [] : [after]);
    }

    /// <summary>
    /// Moves the items one place up (<paramref name="delta"/> −1) or down (+1) among those
    /// beside them — on the dock, or inside their group. Only items that stand side by side in
    /// one place move together; a selection across a group and the dock moves nothing.
    /// </summary>
    public static ItemEditResult Move(IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string> ids, int delta)
    {
        var tree = new Tree(pins);
        var moving = tree.Outermost(ids);
        if (moving.Count == 0 || delta == 0 || tree.SharedContainer(moving) is not { } list)
        {
            return ItemEditResult.Nothing;
        }

        var indices = moving.Select(id => list.FindIndex(pin => pin.Id == id)).Order().ToList();
        if (delta < 0)
        {
            if (indices[0] == 0)
            {
                return ItemEditResult.Nothing;
            }

            foreach (var i in indices)
            {
                (list[i - 1], list[i]) = (list[i], list[i - 1]);
            }
        }
        else
        {
            if (indices[^1] == list.Count - 1)
            {
                return ItemEditResult.Nothing;
            }

            foreach (var i in Enumerable.Reverse(indices))
            {
                (list[i + 1], list[i]) = (list[i], list[i + 1]);
            }
        }

        return tree.Finish(pins, moving);
    }

    /// <summary>
    /// Moves the items to one place: into the group <paramref name="groupId"/>, or onto the dock
    /// when it is null — before the item <paramref name="beforeId"/> there, or at the end.
    /// </summary>
    /// <param name="roomFor">How many more items the dock has room for, given how many it has; null for no limit.</param>
    public static ItemEditResult MoveTo(
        IReadOnlyList<PinnedAppSetting> pins,
        IEnumerable<string> ids,
        string? groupId,
        string? beforeId,
        Func<int, int>? roomFor)
    {
        var tree = new Tree(pins);
        var moving = tree.Outermost(ids);
        if (moving.Count == 0
            || (beforeId is not null && moving.Contains(beforeId))
            || (groupId is not null && (moving.Contains(groupId) || !tree.Groups.ContainsKey(groupId))))
        {
            return ItemEditResult.Nothing;
        }

        if (groupId is not null && moving.Any(id => !PinnedAppsService.CanGoInGroup(tree.Pin(id)!)))
        {
            return ItemEditResult.Refused(Localizer.Get("Settings.Items.Group.CannotHold"));
        }

        var taken = moving.Select(tree.Take).OfType<PinnedAppSetting>().ToList();
        var target = groupId is null ? tree.Top : tree.Groups[groupId];
        var at = beforeId is null ? -1 : target.FindIndex(pin => pin.Id == beforeId);
        target.InsertRange(at < 0 ? target.Count : at, taken);

        return tree.Finish(pins, moving, roomFor);
    }

    /// <summary>
    /// Puts the items in a new group, which stands where the first of them stood — or, for one
    /// taken out of a group, just after that group.
    /// </summary>
    /// <returns>The new group selected, alone.</returns>
    public static ItemEditResult Group(
        IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string> ids, Func<int, int>? roomFor)
    {
        var tree = new Tree(pins);
        var moving = tree.Outermost(ids);
        if (moving.Count == 0)
        {
            return ItemEditResult.Nothing;
        }

        if (moving.Any(id => !PinnedAppsService.CanGoInGroup(tree.Pin(id)!)))
        {
            return ItemEditResult.Refused(Localizer.Get("Settings.Items.Group.CannotHold"));
        }

        var group = DockPresets.CreateGroup();
        group.Label = DockPresets.NextGroupLabel(pins);

        // Placed before anything is taken, beside the first item, so it is found by an item
        // that is still there.
        var (_, firstGroup) = tree.Find(moving[0]);
        var anchor = firstGroup ?? moving[0];
        var at = tree.Top.FindIndex(pin => pin.Id == anchor);
        tree.Top.Insert(firstGroup is null ? at : at + 1, group);

        var held = new List<PinnedAppSetting>();
        tree.Groups[group.Id] = held;
        held.AddRange(moving.Select(tree.Take).OfType<PinnedAppSetting>());

        return tree.Finish(pins, [group.Id], roomFor);
    }

    /// <summary>
    /// Puts what each of the groups holds in its place on the dock, and takes the group off —
    /// less anything a group cannot hold, as <see cref="DockSettings.Ungroup"/> does.
    /// </summary>
    /// <returns>What came out of them, selected.</returns>
    public static ItemEditResult Ungroup(
        IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string> ids, Func<int, int>? roomFor)
    {
        var tree = new Tree(pins);
        var groups = tree.Outermost(ids).Where(tree.Groups.ContainsKey).ToList();
        if (groups.Count == 0)
        {
            return ItemEditResult.Nothing;
        }

        var released = new List<string>();
        foreach (var id in groups)
        {
            var at = tree.Top.FindIndex(pin => pin.Id == id);
            var held = tree.Groups[id].Where(PinnedAppsService.CanGoInGroup).ToList();
            tree.Top.RemoveAt(at);
            tree.Top.InsertRange(at, held);
            tree.Groups.Remove(id);
            released.AddRange(held.Select(pin => pin.Id));
        }

        return tree.Finish(pins, released, roomFor);
    }

    /// <summary>
    /// Puts items in order of their names. Two or more side by side in one place are sorted
    /// among the places they hold; a group alone, what it holds; one item alone, the run it is in
    /// between separators; and nothing, every run on the dock — so the sections the separators
    /// make stay as the user made them. A separator never moves.
    /// </summary>
    public static ItemEditResult SortByName(IReadOnlyList<PinnedAppSetting> pins, IEnumerable<string> ids)
    {
        var tree = new Tree(pins);
        var chosen = tree.Outermost(ids);

        if (chosen.Count >= 2)
        {
            if (tree.SharedContainer(chosen) is not { } list)
            {
                return ItemEditResult.Nothing;
            }

            var places = chosen
                .Select(id => list.FindIndex(pin => pin.Id == id))
                .Where(i => !list[i].IsSeparator)
                .Order()
                .ToList();
            SortAt(list, places);
            return tree.Finish(pins, chosen);
        }

        if (chosen.Count == 1 && tree.Groups.TryGetValue(chosen[0], out var held))
        {
            SortAt(held, [.. Enumerable.Range(0, held.Count)]);
            return tree.Finish(pins, chosen);
        }

        if (chosen.Count == 1)
        {
            var (list, _) = tree.Find(chosen[0]);
            var index = list!.FindIndex(pin => pin.Id == chosen[0]);
            var start = list.FindLastIndex(index, pin => pin.IsSeparator) + 1;
            var end = list.FindIndex(index, pin => pin.IsSeparator);
            SortAt(list, [.. Enumerable.Range(start, (end < 0 ? list.Count : end) - start)]);
            return tree.Finish(pins, chosen);
        }

        for (var start = 0; start < tree.Top.Count;)
        {
            var end = tree.Top.FindIndex(start, pin => pin.IsSeparator);
            end = end < 0 ? tree.Top.Count : end;
            SortAt(tree.Top, [.. Enumerable.Range(start, end - start)]);
            start = end + 1;
        }

        return tree.Finish(pins, []);
    }

    /// <summary>Puts a pin carrying the same id in the place of the one there now, wherever it is.</summary>
    public static ItemEditResult Replace(IReadOnlyList<PinnedAppSetting> pins, PinnedAppSetting pin)
    {
        var tree = new Tree(pins);
        var (list, _) = tree.Find(pin.Id);
        if (list is null)
        {
            return ItemEditResult.Nothing;
        }

        list[list.FindIndex(existing => existing.Id == pin.Id)] = pin;
        if (pin.IsGroup)
        {
            tree.Groups[pin.Id] = [.. pin.Items ?? []];
        }

        return tree.Finish(pins, [pin.Id]);
    }

    /// <summary>
    /// Adds new pins after the item <paramref name="afterId"/>, or at the end of the dock. After
    /// an item in a group they go into the group, when a group can hold them all; otherwise after
    /// the group.
    /// </summary>
    /// <returns>The new pins selected.</returns>
    public static ItemEditResult Insert(
        IReadOnlyList<PinnedAppSetting> pins,
        IReadOnlyList<PinnedAppSetting> adding,
        string? afterId,
        Func<int, int>? roomFor)
    {
        if (adding.Count == 0)
        {
            return ItemEditResult.Nothing;
        }

        var tree = new Tree(pins);
        var (list, groupId) = afterId is null ? (null, null) : tree.Find(afterId);
        var anchor = list is null ? null : afterId;

        if (groupId is not null && !adding.All(PinnedAppsService.CanGoInGroup))
        {
            (list, anchor) = (tree.Top, groupId);
        }

        list ??= tree.Top;
        var at = anchor is null ? list.Count : list.FindIndex(pin => pin.Id == anchor) + 1;
        list.InsertRange(at, adding);
        foreach (var pin in adding.Where(pin => pin.IsGroup))
        {
            tree.Groups[pin.Id] = [.. pin.Items ?? []];
        }

        return tree.Finish(pins, [.. adding.Select(pin => pin.Id)], roomFor);
    }

    /// <summary>Puts other pins in the place of every one there is — for an import that replaces, and for clearing.</summary>
    public static ItemEditResult ReplaceAll(
        IReadOnlyList<PinnedAppSetting> pins, IReadOnlyList<PinnedAppSetting> replacing, Func<int, int>? roomFor)
    {
        if (pins.Count == 0 && replacing.Count == 0)
        {
            return ItemEditResult.Nothing;
        }

        if (roomFor is not null && replacing.Count > pins.Count && replacing.Count > roomFor(0))
        {
            return ItemEditResult.Refused(Localizer.Format("Overflow.Full", roomFor(0), replacing.Count));
        }

        return new ItemEditResult([.. replacing], []);
    }

    /// <summary>
    /// Pins from somewhere else — a file — made ready to go on this dock: each with a new id, so
    /// none is mistaken for one already here, and stamped as added. With
    /// <paramref name="skipDuplicates"/>, anything the dock has already is left out, as a drop of
    /// it would be refused; a group keeps what it holds less those.
    /// </summary>
    public static List<PinnedAppSetting> Fresh(
        IEnumerable<PinnedAppSetting> incoming,
        IEnumerable<PinnedAppSetting> existing,
        bool skipDuplicates,
        DateTimeOffset now)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (skipDuplicates)
        {
            foreach (var pin in Every(existing))
            {
                if (KeyOf(pin) is { } key)
                {
                    seen.Add(key);
                }
            }
        }

        bool Wanted(PinnedAppSetting pin) =>
            !skipDuplicates || KeyOf(pin) is not { } key || seen.Add(key);

        PinnedAppSetting Renewed(PinnedAppSetting pin)
        {
            var copy = pin.Clone();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.AddedAt = pin.IsSeparator ? null : now;
            copy.Items = pin.IsGroup
                ? [.. PinnedAppsService.GroupContents(pin).Where(Wanted).Select(Renewed)]
                : null;
            return copy;
        }

        return [.. incoming.Where(pin => pin.IsSeparator || pin.IsGroup || Wanted(pin)).Select(Renewed)];
    }

    /// <summary>
    /// What is wrong with any of the items: one whose file or folder is not there, and one that
    /// opens the same as an item before it — the later of two, so taking it off leaves one.
    /// </summary>
    /// <param name="exists">Whether a file or folder is at a path; given, so a test need not touch the disk.</param>
    public static Dictionary<string, ItemProblem> Problems(
        IEnumerable<PinnedAppSetting> pins, Func<string, bool> exists)
    {
        var problems = new Dictionary<string, ItemProblem>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pin in Every(pins))
        {
            if (KeyOf(pin) is { } key && !seen.Add(key))
            {
                problems[pin.Id] = ItemProblem.Duplicate;
                continue;
            }

            if (LocalPath(pin) is { } path && !exists(path))
            {
                problems[pin.Id] = ItemProblem.Missing;
            }
        }

        return problems;
    }

    /// <summary>
    /// The file or folder a pin opens, when it is one on disk that can be looked for — not an
    /// app by its ID, a shell place, a web address or one of the dock's own commands.
    /// </summary>
    public static string? LocalPath(PinnedAppSetting pin)
    {
        if (pin.IsSeparator || pin.IsGroup || pin.Aumid is { Length: > 0 }
            || pin.TargetPath is not { Length: > 0 } target)
        {
            return null;
        }

        var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || DockCommands.IsCommand(path)
            || path.Contains("://", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        return path;
    }

    /// <summary>What makes two items the same, as a duplicate drop is told; null for a separator or a group.</summary>
    private static string? KeyOf(PinnedAppSetting pin) =>
        pin.IsSeparator || pin.IsGroup ? null : DroppedItems.Key(pin.TargetPath, pin.Aumid);

    /// <summary>Every pin, and after a group what it holds.</summary>
    private static IEnumerable<PinnedAppSetting> Every(IEnumerable<PinnedAppSetting> pins)
    {
        foreach (var pin in pins)
        {
            yield return pin;
            foreach (var item in pin.Items ?? [])
            {
                yield return item;
            }
        }
    }

    /// <summary>Sorts the pins at these places of a list by name, among those places only.</summary>
    private static void SortAt(List<PinnedAppSetting> list, IReadOnlyList<int> places)
    {
        var sorted = places
            .Where(i => !list[i].IsSeparator)
            .Select(i => list[i])
            .OrderBy(pin => pin.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var next = 0;
        foreach (var i in places.Where(i => !list[i].IsSeparator).ToList())
        {
            list[i] = sorted[next++];
        }
    }

    /// <summary>
    /// The list taken apart to be worked on: the dock's own items, and what each group holds, in
    /// lists of their own that can be changed without changing a pin.
    /// </summary>
    private sealed class Tree
    {
        public List<PinnedAppSetting> Top { get; }

        public Dictionary<string, List<PinnedAppSetting>> Groups { get; } = new(StringComparer.Ordinal);

        public Tree(IReadOnlyList<PinnedAppSetting> pins)
        {
            Top = [.. pins];
            foreach (var pin in pins.Where(pin => pin.IsGroup))
            {
                Groups[pin.Id] = [.. pin.Items ?? []];
            }
        }

        public PinnedAppSetting? Pin(string id)
        {
            var (list, _) = Find(id);
            return list?.Find(pin => pin.Id == id);
        }

        /// <summary>The list an item is in, and the group that list belongs to — null for the dock's own.</summary>
        public (List<PinnedAppSetting>? List, string? GroupId) Find(string id)
        {
            if (Top.Any(pin => pin.Id == id))
            {
                return (Top, null);
            }

            foreach (var (groupId, held) in Groups)
            {
                if (held.Any(pin => pin.Id == id))
                {
                    return (held, groupId);
                }
            }

            return (null, null);
        }

        /// <summary>
        /// The ids that name an item, in the order the list shows them — the dock's items, each
        /// followed by what it holds — less any inside a group that is among them, which goes
        /// wherever its group goes.
        /// </summary>
        public List<string> Outermost(IEnumerable<string> ids)
        {
            var wanted = ids.ToHashSet(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var pin in Top)
            {
                if (wanted.Contains(pin.Id))
                {
                    result.Add(pin.Id);
                    continue;
                }

                if (Groups.TryGetValue(pin.Id, out var held))
                {
                    result.AddRange(held.Where(item => wanted.Contains(item.Id)).Select(item => item.Id));
                }
            }

            return result;
        }

        /// <summary>The one list every item is in, or null when they are in more than one.</summary>
        public List<PinnedAppSetting>? SharedContainer(IReadOnlyList<string> ids)
        {
            var lists = ids.Select(id => Find(id).List).Distinct().ToList();
            return lists is [{ } list] ? list : null;
        }

        /// <summary>Takes an item out of whichever list it is in.</summary>
        public PinnedAppSetting? Take(string id)
        {
            var (list, _) = Find(id);
            if (list is null)
            {
                return null;
            }

            var index = list.FindIndex(pin => pin.Id == id);
            var pin = list[index];
            list.RemoveAt(index);
            return pin;
        }

        /// <summary>
        /// Puts the list back together — a group whose contents changed as a copy holding them,
        /// everything else as it was — or nothing, when nothing changed or the dock has not the
        /// room for what was added to it.
        /// </summary>
        public ItemEditResult Finish(
            IReadOnlyList<PinnedAppSetting> before, IReadOnlyList<string> selection, Func<int, int>? roomFor = null)
        {
            var after = new List<PinnedAppSetting>(Top.Count);
            foreach (var pin in Top)
            {
                if (pin.IsGroup && Groups.TryGetValue(pin.Id, out var held)
                    && !held.SequenceEqual(pin.Items ?? [], ReferenceComparer.Instance))
                {
                    var copy = pin.Clone();
                    copy.Items = [.. held];
                    after.Add(copy);
                }
                else
                {
                    after.Add(pin);
                }
            }

            if (after.SequenceEqual(before, ReferenceComparer.Instance))
            {
                return ItemEditResult.Nothing;
            }

            var grows = after.Count - before.Count;
            if (grows > 0 && roomFor?.Invoke(before.Count) is { } room && grows > room)
            {
                return ItemEditResult.Refused(Localizer.Format("Overflow.Full", room, grows));
            }

            return new ItemEditResult(after, selection);
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<PinnedAppSetting>
    {
        public static ReferenceComparer Instance { get; } = new();

        public bool Equals(PinnedAppSetting? x, PinnedAppSetting? y) => ReferenceEquals(x, y);

        public int GetHashCode(PinnedAppSetting obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>
/// The Items page's undo and redo: the whole list as it stood before each edit.
/// </summary>
/// <remarks>
/// Copies, not the pins themselves, so nothing done to the store's objects afterwards can reach
/// back into the history. A list is a few dozen small objects; a hundred of them is nothing.
/// </remarks>
public sealed class ItemHistory
{
    /// <summary>How many edits back the history reaches.</summary>
    public const int Limit = 100;

    private readonly List<List<PinnedAppSetting>> _undo = [];
    private readonly List<List<PinnedAppSetting>> _redo = [];

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Keeps the list as it was before an edit, and forgets anything undone before it.</summary>
    public void Record(IEnumerable<PinnedAppSetting> before)
    {
        _undo.Add(Snapshot(before));
        if (_undo.Count > Limit)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
    }

    /// <summary>The list before the last edit, or null; <paramref name="current"/> is kept to redo.</summary>
    public List<PinnedAppSetting>? Undo(IEnumerable<PinnedAppSetting> current) => Step(_undo, _redo, current);

    /// <summary>The list an undo went back from, or null; <paramref name="current"/> is kept to undo.</summary>
    public List<PinnedAppSetting>? Redo(IEnumerable<PinnedAppSetting> current) => Step(_redo, _undo, current);

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    private static List<PinnedAppSetting>? Step(
        List<List<PinnedAppSetting>> from, List<List<PinnedAppSetting>> to, IEnumerable<PinnedAppSetting> current)
    {
        if (from.Count == 0)
        {
            return null;
        }

        to.Add(Snapshot(current));
        var list = from[^1];
        from.RemoveAt(from.Count - 1);
        return Snapshot(list);
    }

    private static List<PinnedAppSetting> Snapshot(IEnumerable<PinnedAppSetting> pins) =>
        [.. pins.Select(pin => pin.Clone())];
}
