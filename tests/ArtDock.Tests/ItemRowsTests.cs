using System.Collections.ObjectModel;
using System.Collections.Specialized;
using ArtDock.Services;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// How the Items page lists the dock (<see cref="ItemRows"/>): each open group followed by its
/// items, the search, and rows kept and moved rather than made again.
/// </summary>
public sealed class ItemRowsTests
{
    private static PinnedAppSetting Pin(string id, string? label = null) =>
        new() { Id = id, Label = label ?? id, TargetPath = $@"C:\Apps\{id}.exe" };

    private static PinnedAppSetting Group(string id, params PinnedAppSetting[] items) => new()
    {
        Id = id,
        Label = id,
        TargetPath = DockCommands.GroupTarget,
        Items = [.. items]
    };

    private static List<PinnedAppSetting> Dock() =>
        [Pin("a", "Edge"), new() { Id = "s", Label = "Separator", IsSeparator = true }, Group("g", Pin("x", "Steam"), Pin("y", "Epic")), Pin("c", "Code")];

    private static string Shape(IEnumerable<ItemPlace> places) =>
        string.Join(" ", places.Select(place => place.GroupId is null ? place.Pin.Id : $"-{place.Pin.Id}"));

    [Fact]
    public void AGroupsItems_AreListedUnderIt_OnlyWhileItIsOpen()
    {
        Assert.Equal("a s g c", Shape(ItemRows.Flatten(Dock(), new HashSet<string>(), null)));
        Assert.Equal("a s g -x -y c", Shape(ItemRows.Flatten(Dock(), new HashSet<string> { "g" }, null)));
    }

    [Fact]
    public void ASearch_ShowsWhatMatches_AndOpensTheGroupsTheyAreIn()
    {
        Assert.Equal("g -x", Shape(ItemRows.Flatten(Dock(), new HashSet<string>(), "steam")));
        Assert.Equal("c", Shape(ItemRows.Flatten(Dock(), new HashSet<string>(), "code")));

        // By what it opens as well, and never a separator.
        Assert.Equal("a", Shape(ItemRows.Flatten(Dock(), new HashSet<string>(), @"apps\a.")));
        Assert.Empty(ItemRows.Flatten(Dock(), new HashSet<string>(), "separator"));
    }

    [Fact]
    public void Sync_KeepsEachItemsRow_AndMovesItRatherThanMakingItAgain()
    {
        var rows = new ObservableCollection<ItemRow>();
        var cache = new Dictionary<string, ItemRow>();
        var dock = Dock();
        ItemRows.Sync(rows, ItemRows.Flatten(dock, new HashSet<string>(), null), cache);
        var first = rows[0];

        var changes = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action);

        List<PinnedAppSetting> reordered = [dock[3], dock[1], dock[2], dock[0]];
        ItemRows.Sync(rows, ItemRows.Flatten(reordered, new HashSet<string>(), null), cache);

        Assert.Equal(["c", "s", "g", "a"], rows.Select(row => row.Id));
        Assert.Same(first, rows[3]);
        Assert.All(changes, action => Assert.Equal(NotifyCollectionChangedAction.Move, action));
    }

    [Fact]
    public void TheLastItemShownUnderAGroup_IsWhereItsGuideStops()
    {
        var rows = new ObservableCollection<ItemRow>();
        var cache = new Dictionary<string, ItemRow>();
        ItemRows.Sync(rows, ItemRows.Flatten(Dock(), new HashSet<string> { "g" }, null), cache);

        Assert.Equal(["y"], rows.Where(row => row.IsLastChild).Select(row => row.Id));

        // Under a search, the last of those shown.
        ItemRows.Sync(rows, ItemRows.Flatten(Dock(), new HashSet<string>(), "steam"), cache);
        Assert.True(rows.Single(row => row.Id == "x").IsLastChild);
    }

    [Fact]
    public void Sync_GivesARowItsItemsNewPin_AndItsGroup()
    {
        var rows = new ObservableCollection<ItemRow>();
        var cache = new Dictionary<string, ItemRow>();
        var dock = Dock();
        ItemRows.Sync(rows, ItemRows.Flatten(dock, new HashSet<string> { "g" }, null), cache);

        var renamed = Pin("x", "Steam Deck");
        dock[2] = Group("g", renamed, Pin("y"));
        ItemRows.Sync(rows, ItemRows.Flatten(dock, new HashSet<string> { "g" }, null), cache);

        var row = rows.Single(row => row.Id == "x");
        Assert.Same(renamed, row.Pin);
        Assert.Equal("g", row.GroupId);
        Assert.True(row.IsChild);
        Assert.Equal(2, rows.Single(row => row.Id == "g").ChildCount);
    }
}
