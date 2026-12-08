using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The Items page's edits (<see cref="ItemEdits"/>): each gives back a new list, or nothing, and
/// never changes a pin — the pins are the store's own objects, and a change made to one would
/// survive Cancel.
/// </summary>
public sealed class ItemEditsTests
{
    private static PinnedAppSetting Pin(string id) => new() { Id = id, Label = id, TargetPath = $@"C:\Apps\{id}.exe" };

    private static PinnedAppSetting Separator(string id) => new() { Id = id, Label = "Separator", IsSeparator = true };

    private static PinnedAppSetting Group(string id, params PinnedAppSetting[] items) => new()
    {
        Id = id,
        Label = id,
        TargetPath = DockCommands.GroupTarget,
        Items = [.. items]
    };

    /// <summary>The list as one line — the dock's ids, a group's in brackets after it.</summary>
    private static string Shape(IEnumerable<PinnedAppSetting>? pins) =>
        pins is null
            ? "(nothing)"
            : string.Join(" ", pins.Select(pin => pin.IsGroup
                ? $"{pin.Id}[{string.Join(" ", (pin.Items ?? []).Select(item => item.Id))}]"
                : pin.Id));

    private static List<PinnedAppSetting> Dock() =>
        [Pin("a"), Pin("b"), Separator("s"), Group("g", Pin("x"), Pin("y")), Pin("c")];

    private static PinnedAppSetting Switch(string id) => new() { Id = id, Label = id, TargetPath = DockCommands.ThemeTarget };

    private static PinnedAppSetting Weather(string id) => new() { Id = id, Label = id, TargetPath = DockCommands.WeatherTarget };

    [Fact]
    public void TheLightAndDarkSwitch_AndTheWeather_CannotGoInAGroup_ByAnyEdit()
    {
        List<PinnedAppSetting> dock = [Pin("a"), Switch("t"), Weather("w"), Group("g", Pin("x"))];

        Assert.False(PinnedAppsService.CanGoInGroup(Switch("t")));
        Assert.False(PinnedAppsService.CanGoInGroup(Weather("w")));
        Assert.NotNull(ItemEdits.MoveTo(dock, ["t"], "g", null, null).Refusal);
        Assert.NotNull(ItemEdits.MoveTo(dock, ["w"], "g", null, null).Refusal);
        Assert.NotNull(ItemEdits.Group(dock, ["a", "t"], null).Refusal);
        Assert.NotNull(ItemEdits.Group(dock, ["a", "w"], null).Refusal);

        // Added after an item in a group, it goes on the dock after the group instead.
        Assert.Equal("a t w g[x] n", Shape(ItemEdits.Insert(dock, [Switch("n")], "x", null).Pins));
        Assert.Equal("a t w g[x] n", Shape(ItemEdits.Insert(dock, [Weather("n")], "x", null).Pins));
    }

    [Fact]
    public void ASwitchOrWeatherAlreadyInAGroup_IsLiftedOntoTheDock_JustAfterIt()
    {
        var settings = new DockSettings
        {
            PinnedApps = [Pin("a"), Group("g", Pin("x"), Switch("t"), Separator("s"), Weather("w")), Pin("c")]
        };

        Assert.True(settings.LiftOutOfGroups());
        Assert.Equal("a g[x s] t w c", Shape(settings.PinnedApps));
        Assert.False(settings.LiftOutOfGroups());
    }

    [Fact]
    public void Remove_TakesItems_FromTheDockAndFromGroups_AndSelectsTheNextOne()
    {
        var dock = Dock();
        var result = ItemEdits.Remove(dock, ["b", "x"]);

        Assert.Equal("a s g[y] c", Shape(result.Pins));
        Assert.Equal(["s"], result.Selection);
    }

    [Fact]
    public void Remove_OfAGroup_TakesWhatItHoldsWithIt()
    {
        var result = ItemEdits.Remove(Dock(), ["g", "x"]);
        Assert.Equal("a b s c", Shape(result.Pins));
    }

    [Fact]
    public void AnEdit_ChangesNoPin_AndCopiesOnlyTheGroupItChanged()
    {
        var dock = Dock();
        var group = dock[3];
        var result = ItemEdits.Remove(dock, ["x"]);

        // The group the dialog holds is the store's, and still holds both.
        Assert.Equal(2, group.Items!.Count);
        Assert.NotSame(group, result.Pins![3]);

        // Everything else is the very same object, which is how the page leaves its rows alone.
        Assert.Same(dock[0], result.Pins[0]);
        Assert.Same(dock[4], result.Pins[4]);
        Assert.Same(group.Items[1], result.Pins[3].Items![0]);
    }

    [Fact]
    public void Move_MovesSideBySideItems_TogetherAndWithinTheirPlace()
    {
        Assert.Equal("b a s g[x y] c", Shape(ItemEdits.Move(Dock(), ["a"], 1).Pins));
        Assert.Equal("a b s g[y x] c", Shape(ItemEdits.Move(Dock(), ["y"], -1).Pins));
        Assert.Equal("s a b g[x y] c", Shape(ItemEdits.Move(Dock(), ["a", "b"], 1).Pins));

        // Already at the end of their place, or across two places: nothing.
        Assert.False(ItemEdits.Move(Dock(), ["y"], 1).Changed);
        Assert.False(ItemEdits.Move(Dock(), ["a"], -1).Changed);
        Assert.False(ItemEdits.Move(Dock(), ["a", "x"], 1).Changed);
    }

    [Fact]
    public void MoveTo_PutsItemsInAGroup_OrOnTheDock_BeforeAnItemOrAtTheEnd()
    {
        Assert.Equal("b s g[x a y] c", Shape(ItemEdits.MoveTo(Dock(), ["a"], "g", "y", null).Pins));
        Assert.Equal("a b s g[x y c]", Shape(ItemEdits.MoveTo(Dock(), ["c"], "g", null, null).Pins));
        Assert.Equal("x a b s g[y] c", Shape(ItemEdits.MoveTo(Dock(), ["x"], null, "a", null).Pins));
        Assert.Equal("a b s g[y] c x", Shape(ItemEdits.MoveTo(Dock(), ["x"], null, null, null).Pins));
    }

    [Fact]
    public void MoveTo_RefusesASeparatorOrAGroup_InAGroup()
    {
        var dock = new List<PinnedAppSetting>(Dock()) { Group("h") };

        Assert.NotNull(ItemEdits.MoveTo(dock, ["s"], "g", null, null).Refusal);
        Assert.NotNull(ItemEdits.MoveTo(dock, ["h"], "g", null, null).Refusal);
    }

    [Fact]
    public void MoveTo_OutOfAGroup_NeedsRoomOnTheDock()
    {
        var result = ItemEdits.MoveTo(Dock(), ["x", "y"], null, null, roomFor: _ => 1);

        Assert.False(result.Changed);
        Assert.NotNull(result.Refusal);

        // Within the dock, or into a group, takes no room.
        Assert.True(ItemEdits.MoveTo(Dock(), ["a"], "g", null, roomFor: _ => 0).Changed);
    }

    [Fact]
    public void AMoveThatChangesNothing_IsNothing() =>
        Assert.Equal(ItemEditResult.Nothing, ItemEdits.MoveTo(Dock(), ["a"], null, "b", null));

    [Fact]
    public void Group_PutsItemsInANewGroup_WhereTheFirstStood_NamedApartFromTheOthers()
    {
        var dock = Dock();
        var result = ItemEdits.Group(dock, ["b", "c"], null);

        Assert.True(result.Changed);
        var group = result.Pins!.Single(pin => pin.Id == result.Selection[0]);
        Assert.Equal(["a", group.Id, "s", "g"], result.Pins!.Select(pin => pin.Id));
        Assert.Equal(["b", "c"], group.Items!.Select(item => item.Id));
        Assert.Equal(DockPresets.NextGroupLabel(dock), group.Label);
    }

    [Fact]
    public void Group_OfItemsFromAGroup_StandsAfterIt()
    {
        var result = ItemEdits.Group(Dock(), ["x"], null);
        var ids = result.Pins!.Select(pin => pin.Id).ToList();

        Assert.Equal(ids.IndexOf("g") + 1, ids.IndexOf(result.Selection[0]));
        Assert.Equal("y", Assert.Single(result.Pins!.Single(pin => pin.Id == "g").Items!).Id);
    }

    [Fact]
    public void Group_RefusesSeparatorsAndGroups() =>
        Assert.NotNull(ItemEdits.Group(Dock(), ["a", "s"], null).Refusal);

    [Fact]
    public void Ungroup_PutsWhatAGroupHolds_InItsPlace()
    {
        var result = ItemEdits.Ungroup(Dock(), ["g"], null);

        Assert.Equal("a b s x y c", Shape(result.Pins));
        Assert.Equal(["x", "y"], result.Selection);
        Assert.NotNull(ItemEdits.Ungroup(Dock(), ["g"], roomFor: _ => 0).Refusal);
    }

    [Fact]
    public void SortByName_SortsEachRunBetweenSeparators_AndLeavesTheSeparators()
    {
        List<PinnedAppSetting> dock = [Pin("d"), Pin("b"), Separator("s"), Pin("z"), Pin("c")];

        Assert.Equal("b d s c z", Shape(ItemEdits.SortByName(dock, []).Pins));

        // One item: the run it is in; the other run stays.
        Assert.Equal("d b s c z", Shape(ItemEdits.SortByName(dock, ["z"]).Pins));
    }

    [Fact]
    public void SortByName_OfAGroup_SortsWhatItHolds()
    {
        List<PinnedAppSetting> dock = [Group("g", Pin("y"), Pin("x"))];
        Assert.Equal("g[x y]", Shape(ItemEdits.SortByName(dock, ["g"]).Pins));
    }

    [Fact]
    public void Insert_AddsAfterTheItem_IntoItsGroup_WhenAGroupCanHoldThem()
    {
        Assert.Equal("a n b s g[x y] c", Shape(ItemEdits.Insert(Dock(), [Pin("n")], "a", null).Pins));
        Assert.Equal("a b s g[x n y] c", Shape(ItemEdits.Insert(Dock(), [Pin("n")], "x", null).Pins));

        // A separator after an item in a group goes after the group.
        Assert.Equal("a b s g[x y] n c", Shape(ItemEdits.Insert(Dock(), [Separator("n")], "x", null).Pins));

        // Nothing selected, or one that is gone: the end.
        Assert.Equal("a b s g[x y] c n", Shape(ItemEdits.Insert(Dock(), [Pin("n")], null, null).Pins));
        Assert.Equal("a b s g[x y] c n", Shape(ItemEdits.Insert(Dock(), [Pin("n")], "gone", null).Pins));
    }

    [Fact]
    public void Insert_IsAllOrNothing_AgainstTheRoom() =>
        Assert.NotNull(ItemEdits.Insert(Dock(), [Pin("n"), Pin("m")], null, roomFor: _ => 1).Refusal);

    [Fact]
    public void Replace_PutsTheEditedPinInItsPlace_InAGroupToo()
    {
        var edited = Pin("x");
        edited.Label = "Renamed";
        var result = ItemEdits.Replace(Dock(), edited);

        Assert.Same(edited, result.Pins!.Single(pin => pin.Id == "g").Items![0]);
    }

    [Fact]
    public void Fresh_GivesNewIds_StampsThem_AndLeavesOutWhatTheDockHas()
    {
        var now = DateTimeOffset.UtcNow;
        List<PinnedAppSetting> incoming = [Pin("a"), Pin("n"), Group("h", Pin("b"), Pin("m")), Separator("t")];

        var fresh = ItemEdits.Fresh(incoming, Dock(), skipDuplicates: true, now);

        Assert.Equal(["n", "h", "Separator"], fresh.Select(pin => pin.Label));
        Assert.DoesNotContain(fresh, pin => pin.Id is "n" or "h" or "t");
        Assert.Equal(["m"], fresh[1].Items!.Select(item => item.Label));
        Assert.Equal(now, fresh[0].AddedAt);
        Assert.Null(fresh[2].AddedAt);

        // The file's own pins are not changed.
        Assert.Equal("n", incoming[1].Id);
    }

    [Fact]
    public void Problems_FindsWhatIsMissing_AndTheLaterOfTwo()
    {
        List<PinnedAppSetting> dock =
        [
            Pin("a"),
            Group("g", Pin("b"), new PinnedAppSetting { Id = "a2", Label = "a again", TargetPath = @"C:\Apps\a.exe" }),
            new PinnedAppSetting { Id = "web", Label = "Web", TargetPath = "https://example.com" },
            new PinnedAppSetting { Id = "dl", Label = "Downloads", TargetPath = "shell:Downloads" },
            new PinnedAppSetting { Id = "calc", Label = "Calculator", Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" }
        ];

        var problems = ItemEdits.Problems(dock, path => !path.EndsWith("b.exe", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ItemProblem.Duplicate, problems["a2"]);
        Assert.Equal(ItemProblem.Missing, problems["b"]);
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void History_UndoesAndRedoes_ToCopies()
    {
        var history = new ItemHistory();
        var before = Dock();
        var after = ItemEdits.Remove(before, ["a"]).Pins!;

        history.Record(before);
        var undone = history.Undo(after)!;
        Assert.Equal(Shape(before), Shape(undone));
        Assert.NotSame(before[0], undone[0]);

        var redone = history.Redo(undone)!;
        Assert.Equal(Shape(after), Shape(redone));
        Assert.False(history.CanRedo);

        // A new edit forgets what was undone.
        history.Undo(redone);
        history.Record(redone);
        Assert.False(history.CanRedo);
    }
}
