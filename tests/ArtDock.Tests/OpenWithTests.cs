using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Interop;
using ArtDock.Services;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Covers the apps a file on the dock can be set to open with: how a pin keeps them, how one is
/// found again on Windows' list, which files are offered them, and where the fan of them stands
/// round the file's icon.
/// </summary>
public class OpenWithTests
{
    private static OpenWithApp App(string name, string program) => new() { Name = name, Program = program };

    // ---- how a pin keeps them ----------------------------------------------------------------

    [Fact]
    public void APin_KeepsAtMostFour_InOrder()
    {
        var pin = new PinnedAppSetting
        {
            OpenWith =
            [
                App("One", @"C:\One.exe"), App("Two", @"C:\Two.exe"), App("Three", @"C:\Three.exe"),
                App("Four", @"C:\Four.exe"), App("Five", @"C:\Five.exe")
            ]
        };

        Assert.Equal(["One", "Two", "Three", "Four"], pin.OpenWith!.Select(app => app.Name));
        Assert.Equal(4, PinnedAppSetting.MostOpenWith);
    }

    [Fact]
    public void APin_LeavesOut_AppsWithNothingToStart_AndOnesThereAlready()
    {
        var pin = new PinnedAppSetting
        {
            OpenWith =
            [
                App("Blank", "  "), App("Notepad++", @"C:\Program Files\Notepad++\notepad++.exe"),
                App("Again", @"c:\program files\notepad++\NOTEPAD++.EXE"), App("Photos", "Photo Viewer")
            ]
        };

        Assert.Equal(["Notepad++", "Photos"], pin.OpenWith!.Select(app => app.Name));
    }

    [Fact]
    public void NoneLeft_IsNone_AndIsLeftOutOfTheFile()
    {
        var pin = new PinnedAppSetting { Label = "Notes", TargetPath = @"C:\Notes.txt", OpenWith = [App("Blank", "")] };

        Assert.Null(pin.OpenWith);
        Assert.DoesNotContain("OpenWith", JsonSerializer.Serialize(pin));
    }

    [Fact]
    public void ThePinsApps_GoThroughTheFile_AndAreTidiedOnTheWayIn()
    {
        var pin = new PinnedAppSetting
        {
            Label = "Notes",
            TargetPath = @"C:\Notes.txt",
            OpenWith = [App("Code", @"C:\Code.exe"), App("Photos", "Photo Viewer")]
        };

        var back = JsonSerializer.Deserialize<PinnedAppSetting>(JsonSerializer.Serialize(pin))!;
        Assert.Equal(["Code", "Photos"], back.OpenWith!.Select(app => app.Name));
        Assert.Equal(["C:\\Code.exe", "Photo Viewer"], back.OpenWith!.Select(app => app.Program));

        // A file edited by hand to hold more is cut to four as it is read.
        var many = """{"Label":"Notes","OpenWith":[{"Name":"A","Program":"a"},{"Name":"B","Program":"b"},{"Name":"C","Program":"c"},{"Name":"D","Program":"d"},{"Name":"E","Program":"e"}]}""";
        Assert.Equal(4, JsonSerializer.Deserialize<PinnedAppSetting>(many)!.OpenWith!.Count);
    }

    /// <summary>Through the settings file as the dock writes and reads it: its own serialiser, made at build time.</summary>
    [Fact]
    public void ThePinsApps_GoThroughTheDocksOwnSettingsFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ArtDockTests-{Guid.NewGuid():n}.json");
        try
        {
            var settings = new DockSettings
            {
                PinnedApps =
                [
                    new PinnedAppSetting { Id = "n", Label = "Notes", TargetPath = @"C:\Notes.txt", OpenWith = [App("Code", @"C:\Code.exe"), App("Photos", "Photo Viewer")] },
                    new PinnedAppSetting { Id = "p", Label = "Paint", TargetPath = @"C:\Paint.exe" }
                ]
            };

            SettingsStore.Export(settings, path);
            var written = File.ReadAllText(path);
            var back = SettingsStore.Import(path);

            Assert.Equal(["Code", "Photos"], back.PinnedApps[0].OpenWith!.Select(app => app.Name));
            Assert.Equal(["C:\\Code.exe", "Photo Viewer"], back.PinnedApps[0].OpenWith!.Select(app => app.Program));
            Assert.Null(back.PinnedApps[1].OpenWith);
            Assert.Equal(1, written.Split("\"OpenWith\"").Length - 1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ACopyOfAPin_HasItsOwnApps()
    {
        var pin = new PinnedAppSetting { OpenWith = [App("Code", @"C:\Code.exe")] };
        var copy = pin.Clone();

        copy.OpenWith![0].Name = "Changed";
        copy.OpenWith.Add(App("More", @"C:\More.exe"));

        Assert.Equal("Code", pin.OpenWith![0].Name);
        Assert.Single(pin.OpenWith);
    }

    [Fact]
    public void TheAppsKey_TellsOrderAndChoiceApart()
    {
        List<OpenWithApp> one = [App("A", "a"), App("B", "b")];
        List<OpenWithApp> swapped = [App("B", "b"), App("A", "a")];

        Assert.Equal(OpenWithApp.KeyOf(one), OpenWithApp.KeyOf([App("A", "a"), App("B", "b")]));
        Assert.NotEqual(OpenWithApp.KeyOf(one), OpenWithApp.KeyOf(swapped));
        Assert.Null(OpenWithApp.KeyOf(null));
    }

    // ---- finding one again on Windows' list ---------------------------------------------------

    [Fact]
    public void AnApp_IsFoundByItsProgram_WhateverTheCase() =>
        Assert.True(OpenWithApps.Matches(
            App("Notepad++", @"C:\Program Files\Notepad++\notepad++.exe"),
            "Notepad++ (renamed)",
            @"c:\program files\notepad++\NOTEPAD++.exe"));

    [Fact]
    public void AStoreApp_IsFoundAgain_AfterAnUpdateHasMovedIt()
    {
        var kept = App("Notepad", @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe");
        const string updated = @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2611.4.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe";

        Assert.True(OpenWithApps.Matches(kept, "Notepad", updated));

        // Another app's program of the same file name is not it.
        Assert.False(OpenWithApps.Matches(kept, "Notepad++", @"C:\Tools\Notepad.exe"));
    }

    [Fact]
    public void AStoreApp_WithNoProgram_IsFoundByItsName()
    {
        Assert.True(OpenWithApps.Matches(App("Photo Viewer", "Photo Viewer"), "Photo Viewer", "Photo Viewer"));
        Assert.False(OpenWithApps.Matches(App("Photo Viewer", "Photo Viewer"), "Photo Viewer", "Media Player"));
    }

    [Theory]
    [InlineData("Microsoft Edge", @"C:\Edge\msedge.exe", @"c:\edge\MSEDGE.EXE", "Edge", true)]
    [InlineData("Photo Viewer", "Photo Viewer", null, "Photo Viewer", true)]
    [InlineData("Paint", @"C:\Paint\mspaint.exe", null, "Photo Viewer", false)]
    [InlineData("Paint", @"C:\Paint\mspaint.exe", null, null, false)]
    public void TheDefault_IsTheAppTheAssociationNames(
        string name, string program, string? defaultProgram, string? defaultName, bool isDefault) =>
        Assert.Equal(isDefault, OpenWithApps.IsDefaultFor(name, program, defaultProgram, defaultName));

    private static readonly OpenWithChoice WindowsOwn =
        new("Notepad++", @"C:\Program Files\Notepad++\notepad++.exe", null, IsRecommended: true, IsDefault: true);

    [Fact]
    public void TheEditorsList_StartsWithWindowsOwn_WhenThePinKeepsNone()
    {
        // Windows' own as it is set at the time — not the app it is set to now.
        Assert.Equal([true], OpenWithApps.StartingList(null, WindowsOwn).Select(app => app.Default));
        Assert.Equal([true], OpenWithApps.StartingList([], WindowsOwn).Select(app => app.Default));
        Assert.Equal([""], OpenWithApps.StartingList(null, WindowsOwn).Select(app => app.Program));

        // What the pin keeps is the list, Windows' own among it or not.
        Assert.Equal(["code"], OpenWithApps.StartingList([App("Code", "code")], WindowsOwn).Select(app => app.Program));

        // A type Windows has no app for starts with none.
        Assert.Empty(OpenWithApps.StartingList(null, null));
    }

    [Fact]
    public void OnlyWindowsOwn_IsKeptAsNone_SoTheFileFollowsWindows()
    {
        Assert.Null(OpenWithApps.ToKeep([OpenWithApp.WindowsDefault()], WindowsOwn));
        Assert.Null(OpenWithApps.ToKeep([OpenWithApp.WindowsDefault()], null));

        // The app Windows has now, chosen by name and alone, is the same thing today.
        Assert.Null(OpenWithApps.ToKeep([WindowsOwn.ToApp()], WindowsOwn));

        // Beside another, Windows' own is kept, in its place, as Windows' own.
        var kept = OpenWithApps.ToKeep([OpenWithApp.WindowsDefault(), App("Code", "code")], WindowsOwn)!;
        Assert.Equal([true, false], kept.Select(app => app.Default));
        Assert.Equal("code", kept[1].Program);

        // Another app alone is kept; so is any, for a type Windows has no app for.
        Assert.Equal(["code"], OpenWithApps.ToKeep([App("Code", "code")], WindowsOwn)!.Select(app => app.Program));
        Assert.Equal(["code"], OpenWithApps.ToKeep([App("Code", "code")], null)!.Select(app => app.Program));
    }

    [Fact]
    public void WindowsOwn_IsKeptAsWhatItIs_NotAsTheAppItIsNow()
    {
        // Once, whatever a hand-edited file says.
        var tidy = OpenWithApp.Tidy([OpenWithApp.WindowsDefault(), App("Code", "code"), OpenWithApp.WindowsDefault()])!;
        Assert.Equal([true, false], tidy.Select(app => app.Default));

        var path = Path.Combine(Path.GetTempPath(), $"ArtDockTests-{Guid.NewGuid():n}.json");
        try
        {
            SettingsStore.Export(new DockSettings
            {
                PinnedApps = [new PinnedAppSetting { Id = "n", Label = "Notes", TargetPath = @"C:\Notes.txt", OpenWith = tidy }]
            }, path);

            var written = File.ReadAllText(path);
            Assert.Contains("\"Default\": true", written);

            var back = SettingsStore.Import(path).PinnedApps[0].OpenWith!;
            Assert.Equal([true, false], back.Select(app => app.Default));
            Assert.Equal("", back[0].Program);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.NotEqual(OpenWithApp.KeyOf([OpenWithApp.WindowsDefault()]), OpenWithApp.KeyOf([WindowsOwn.ToApp()]));
    }

    /// <summary>
    /// Windows' own is whichever app Windows has: set to another, the dock offers that one — and an
    /// app chosen by name that Windows has since made its default is offered once, not twice.
    /// </summary>
    [Fact]
    public void WindowsOwn_FollowsTheAppWindowsHasNow()
    {
        var notepad = new OpenWithChoice("Notepad++", @"C:\Notepad++\notepad++.exe", null, IsRecommended: true, IsDefault: true);
        var code = new OpenWithChoice("Visual Studio Code", @"C:\Code\Code.exe", null, IsRecommended: true, IsDefault: true);
        List<OpenWithApp> chosen = [OpenWithApp.WindowsDefault(), App("Visual Studio Code", @"C:\Code\Code.exe")];

        var before = OpenWithApps.Effective(chosen, notepad);
        Assert.Equal(["Notepad++", "Visual Studio Code"], before.Select(app => app.Name));
        Assert.True(before[0].Default);

        // Windows set to Code: Windows' own is Code now, and Code by name is the same app.
        var after = OpenWithApps.Effective(chosen, code);
        Assert.Equal(["Visual Studio Code"], after.Select(app => app.Name));
        Assert.True(after[0].Default);

        // Windows with no app for it: Windows' own has nothing to offer.
        Assert.Equal(["Visual Studio Code"], OpenWithApps.Effective(chosen, (OpenWithChoice?)null).Select(app => app.Name));
    }

    /// <summary>
    /// Asked of this machine: <c>.txt</c> is Windows' own type, and every install has an app for it.
    /// The default, where Windows has one, comes first, and only once.
    /// </summary>
    [Fact]
    public void WindowsList_PutsTheDefaultFirst()
    {
        IReadOnlyList<OpenWithChoice> list = [];
        RunOnSta(() => list = OpenWithApps.For(".txt"));

        Assert.NotEmpty(list);
        Assert.True(list.Count(choice => choice.IsDefault) <= 1);
        Assert.True(list.Skip(1).All(choice => !choice.IsDefault), "the default is not first");
        Assert.All(list, choice => Assert.False(string.IsNullOrWhiteSpace(choice.Program)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("txt")]
    public void NoExtension_HasNoList(string? extension) => Assert.Empty(OpenWithApps.For(extension));

    // ---- which files are offered them ----------------------------------------------------------

    [Fact]
    public void AFile_IsADocument_AndAProgramAFolderOrAMissingFileIsNot()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        try
        {
            var notes = Path.Combine(folder, "notes.txt");
            var program = Path.Combine(folder, "tool.exe");
            File.WriteAllText(notes, "x");
            File.WriteAllText(program, "x");

            Assert.Equal(notes, PinnedAppsService.DocumentFile(notes, null));
            Assert.Null(PinnedAppsService.DocumentFile(program, null));
            Assert.Null(PinnedAppsService.DocumentFile(folder, null));
            Assert.Null(PinnedAppsService.DocumentFile(Path.Combine(folder, "gone.txt"), null));
            Assert.Null(PinnedAppsService.DocumentFile("https://example.com/notes.txt", null));

            // A shortcut opens what it points at.
            Assert.Equal(notes, PinnedAppsService.DocumentFile(Path.Combine(folder, "notes.lnk"), notes));

            // The dock's item carries the apps for a file only.
            var pin = new PinnedAppSetting { Id = "n", Label = "Notes", TargetPath = notes, OpenWith = [App("Code", @"C:\Code.exe")] };
            var item = PinnedAppsService.ToDockItem(pin);
            Assert.Equal(notes, item.OpensDocument);
            Assert.Single(item.OpenWith);

            var tool = PinnedAppsService.ToDockItem(new PinnedAppSetting
            {
                Id = "t", Label = "Tool", TargetPath = program, OpenWith = [App("Code", @"C:\Code.exe")]
            });
            Assert.Null(tool.OpensDocument);
            Assert.Empty(tool.OpenWith);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---- dragging a row to another place --------------------------------------------------------

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 20, 0)]
    [InlineData(0, 25, 1)]
    [InlineData(0, 70, 1)]
    [InlineData(0, 80, 2)]
    [InlineData(0, 500, 2)]
    [InlineData(2, -80, 0)]
    [InlineData(2, -500, 0)]
    [InlineData(1, -30, 0)]
    [InlineData(1, 30, 2)]
    public void ARowLetGo_GoesToThePlaceItIsNearer_NeverPastAnEnd(int from, double offset, int place) =>
        Assert.Equal(place, EditPinWindow.DropPlace(from, offset, step: 48, count: 3));

    [Fact]
    public void TheRowsBetween_MakeWay_TowardsTheDraggedOnesPlace()
    {
        // The first dragged to the last: the other two each up a row.
        Assert.Equal([0, -48, -48], Enumerable.Range(0, 3).Select(i => i == 0 ? 0 : EditPinWindow.MadeWayBy(i, 0, 2, 48)));

        // The last dragged to the middle: the middle one down a row, the first where it is.
        Assert.Equal([0, 48], Enumerable.Range(0, 2).Select(i => EditPinWindow.MadeWayBy(i, 2, 1, 48)));

        // Back over its own place: nobody moves.
        Assert.All(Enumerable.Range(0, 3), i => Assert.Equal(0, EditPinWindow.MadeWayBy(i, 1, 1, 48)));
    }

    // ---- the apps' icons on the file -----------------------------------------------------------

    [Fact]
    public void OneApp_TakesTheTypeIconsPlace()
    {
        var corner = new Rect(50, 60, 40, 40);
        Assert.Equal([corner], ThumbnailBadge.AppsIn(corner, 1));
        Assert.Empty(ThumbnailBadge.AppsIn(corner, 0));
    }

    [Fact]
    public void MoreApps_RunLeftFromTheCorner_SmallerAndOverlapping_TheFirstAtTheLeft()
    {
        var corner = new Rect(50, 60, 40, 40);
        var places = ThumbnailBadge.AppsIn(corner, 3);

        Assert.Equal(3, places.Count);

        // The last in the type icon's corner, all as big, a little smaller than it.
        Assert.Equal(corner.Right, places[2].Right, 6);
        Assert.Equal(corner.Bottom, places[2].Bottom, 6);
        Assert.All(places, place => Assert.Equal(40 * ThumbnailBadge.AppShare, place.Width, 6));
        Assert.All(places, place => Assert.Equal(corner.Bottom, place.Bottom, 6));

        // Leftwards in order, each overlapping the next.
        for (var i = 1; i < places.Count; i++)
        {
            Assert.True(places[i - 1].Left < places[i].Left);
            Assert.True(places[i - 1].Right > places[i].Left, "two icons do not overlap");
        }
    }

    /// <summary>
    /// The apps' icons are what the item editor's <em>App</em> shows for a file with apps chosen,
    /// in place of the type's icon, and what <em>File type</em> chooses holds for a file with apps
    /// as for one without.
    /// </summary>
    [Theory]
    [InlineData(null, true, "apps")]
    [InlineData("Icon", true, "apps")]
    [InlineData("Badge", true, "badge")]
    [InlineData("Hidden", true, "none")]
    [InlineData("Icon", false, "icon")]
    [InlineData(null, false, "badge")]
    [InlineData("Hidden", false, "none")]
    public void TheFileTypeChosen_Holds_WithAppsOrWithout(string? fileType, bool withApps, string shown)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        try
        {
            // A file with no extension Windows draws a thumbnail for, so its own mark is the badge.
            var notes = Path.Combine(folder, "notes.artdocktest");
            File.WriteAllText(notes, "x");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            RunOnSta(() =>
            {
                var item = PinnedAppsService.ToDockItem(new PinnedAppSetting
                {
                    Id = "n", Label = "Notes", TargetPath = notes, FileType = fileType,
                    OpenWith = withApps ? [App("Explorer", Path.Combine(windows, "explorer.exe"))] : null
                });
                PinnedAppsService.LoadIcon(item);

                var actual = item.OpenWithIcons.Count > 0 ? "apps"
                    : item.TypeLabel is not null ? "badge"
                    : item.TypeIcon is not null ? "icon"
                    : "none";
                Assert.Equal(shown, actual);

                // Never two marks at once.
                Assert.True((item.OpenWithIcons.Count > 0 ? 1 : 0) + (item.TypeLabel is null ? 0 : 1) + (item.TypeIcon is null ? 0 : 1) <= 1);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// With no apps chosen, <em>App</em> shows the app Windows opens the file with — its own icon,
    /// as a file with apps shows theirs — not the type's document icon; and the type's icon where
    /// Windows has no app for it.
    /// </summary>
    [Fact]
    public void App_WithNoneChosen_ShowsTheAppWindowsOpensItWith()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        try
        {
            var notes = Path.Combine(folder, "notes.txt");
            var unknown = Path.Combine(folder, "notes.artdocktest");
            File.WriteAllText(notes, "x");
            File.WriteAllText(unknown, "x");

            RunOnSta(() =>
            {
                var item = PinnedAppsService.ToDockItem(new PinnedAppSetting { Id = "n", Label = "Notes", TargetPath = notes, FileType = "Icon" });
                PinnedAppsService.LoadIcon(item);
                var windows = OpenWithApps.DefaultFor(".txt");
                Assert.NotNull(windows);
                Assert.Same(OpenWithApps.IconOf(windows!), item.TypeIcon);

                var other = PinnedAppsService.ToDockItem(new PinnedAppSetting { Id = "u", Label = "Notes", TargetPath = unknown, FileType = "Icon" });
                PinnedAppsService.LoadIcon(other);
                Assert.Null(OpenWithApps.DefaultFor(".artdocktest"));
                Assert.NotNull(other.TypeIcon);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FourApps_FitAlongTheFilesIcon_SmallerWhereTheyMust()
    {
        var corner = new Rect(62, 72, 40, 40);
        var room = corner.Right - 0;
        var four = ThumbnailBadge.AppsIn(corner, 4, room);

        Assert.Equal(4, four.Count);
        Assert.True(four[0].Left >= -1e-6, "the row runs off the item's left edge");
        Assert.Equal(corner.Right, four[3].Right, 6);
        Assert.True(four[0].Width <= 40 * ThumbnailBadge.AppShare);

        // Three that fit are not made smaller for it.
        Assert.Equal(40 * ThumbnailBadge.AppShare, ThumbnailBadge.AppsIn(corner, 3, room)[0].Width, 6);
    }

    [Fact]
    public void AFileSetToOpenWithApps_CarriesTheirIcons_AndAnotherNone()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        try
        {
            var notes = Path.Combine(folder, "notes.txt");
            File.WriteAllText(notes, "x");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            RunOnSta(() =>
            {
                var item = PinnedAppsService.ToDockItem(new PinnedAppSetting
                {
                    Id = "n", Label = "Notes", TargetPath = notes,
                    OpenWith = [App("Explorer", Path.Combine(windows, "explorer.exe")), App("Registry Editor", Path.Combine(windows, "regedit.exe"))]
                });
                PinnedAppsService.LoadIcon(item);
                Assert.Equal(2, item.OpenWithIcons.Count);

                var plain = PinnedAppsService.ToDockItem(new PinnedAppSetting { Id = "p", Label = "Notes", TargetPath = notes });
                PinnedAppsService.LoadIcon(plain);
                Assert.Empty(plain.OpenWithIcons);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---- the fan -------------------------------------------------------------------------------

    [Fact]
    public void ThreeApps_StandOnAnOval_TheMiddleOneStraightUp()
    {
        var offsets = OpenWithFan.Offsets(3, 100);

        Assert.Equal(3, offsets.Count);
        Assert.Equal(0, offsets[1].X, 6);
        Assert.Equal(-100, offsets[1].Y, 6);

        // The first at the left, the last at the right, alike.
        Assert.True(offsets[0].X < 0 && offsets[2].X > 0);
        Assert.Equal(-offsets[0].X, offsets[2].X, 6);
        Assert.Equal(offsets[0].Y, offsets[2].Y, 6);

        // All above the icon's middle, on the top of an oval wider than it is tall: the ones at
        // the sides further out than on a circle as high.
        Assert.All(offsets, offset => Assert.True(offset.Y < 0));
        Assert.All(offsets, offset => Assert.Equal(1, OnOval(offset, 100), 6));
        Assert.True(OpenWithFan.Oval > 1);
        Assert.True(offsets[2].X > 100 * Math.Cos(Math.PI / 6) + 1);
    }

    [Fact]
    public void TwoApps_StandEitherSideOfStraightUp_OnTheOval()
    {
        var offsets = OpenWithFan.Offsets(2, 100);

        Assert.Equal(-offsets[0].X, offsets[1].X, 6);
        Assert.Equal(offsets[0].Y, offsets[1].Y, 6);
        Assert.True(offsets[0].X < 0);
        Assert.All(offsets, offset => Assert.Equal(1, OnOval(offset, 100), 6));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void WithTheBarWellBelow_TheButtonsStandWhereTheyWould(int count)
    {
        var plain = OpenWithFan.Offsets(count, OpenWithFan.RadiusFor(76, count));
        Assert.Equal(plain, OpenWithFan.Arrange(count, 76));
        Assert.Equal(plain, OpenWithFan.Arrange(count, 76, floor: 200));
    }

    /// <summary>
    /// The bar's top above a magnified icon's middle, as on a dock whose icons grow by half — 48
    /// to 72 puts it 18 up, 6 more with the bar's padding: the buttons at the sides rise, closer
    /// round the oval, clear of the bar, and nothing else gives. Where they can come no closer and
    /// still sit on the bar, the oval is made higher.
    /// </summary>
    [Theory]
    [InlineData(72, -18)]
    [InlineData(72, -24)]
    [InlineData(76, -20)]
    [InlineData(96, -30)]
    [InlineData(48, -24)]
    [InlineData(64, -40)]
    public void WithTheBarJustBelow_TheButtonsAtTheSidesRise_ClearOfIt_StillOnTheOval(double iconSize, double floor)
    {
        var offsets = OpenWithFan.Arrange(3, iconSize, floor);
        var up = -offsets[1].Y;

        // Clear of the bar, with room to spare.
        Assert.All(offsets, offset => Assert.True(
            offset.Y + (OpenWithFan.ButtonSize / 2) <= floor - OpenWithFan.FloorGap + 1e-6,
            $"a button at {offset} comes down onto a bar {floor} below the icon's middle"));

        // The middle one straight up; the others either side of it alike, on the same oval.
        Assert.Equal(0, offsets[1].X, 6);
        Assert.Equal(-offsets[0].X, offsets[2].X, 6);
        Assert.All(offsets, offset => Assert.Equal(1, OnOval(offset, up), 6));

        // Raised, not left where they were.
        var plain = OpenWithFan.Offsets(3, OpenWithFan.RadiusFor(iconSize, 3));
        Assert.True(offsets[0].Y < plain[0].Y);

        // Still over none of the icon, nor each other.
        var half = iconSize / 2;
        foreach (var offset in offsets)
        {
            var nearest = new Vector(Math.Clamp(offset.X, -half, half), Math.Clamp(offset.Y, -half, half));
            Assert.True((offset - nearest).Length > OpenWithFan.ButtonSize / 2, $"a button at {offset} covers the icon");
        }

        for (var i = 1; i < offsets.Count; i++)
        {
            Assert.True((offsets[i] - offsets[i - 1]).Length > OpenWithFan.ButtonSize, "two buttons overlap");
        }
    }

    [Fact]
    public void FourApps_StandOnTheOval_EitherSideOfStraightUp_AllAboveTheIcon()
    {
        var offsets = OpenWithFan.Arrange(4, 76);

        Assert.Equal(4, offsets.Count);
        Assert.Equal(-offsets[0].X, offsets[3].X, 6);
        Assert.Equal(-offsets[1].X, offsets[2].X, 6);
        Assert.Equal(offsets[0].Y, offsets[3].Y, 6);
        Assert.Equal(offsets[1].Y, offsets[2].Y, 6);
        Assert.True(offsets[0].X < offsets[1].X && offsets[1].X < 0);

        // No lower at the sides than three put theirs: closer round the oval, not further down it.
        Assert.Equal(OpenWithFan.Offsets(3, 100)[0].Y, OpenWithFan.Offsets(4, 100)[0].Y, 6);

        // All on one oval, above the icon's middle.
        var radius = OpenWithFan.RadiusFor(76, 4);
        Assert.All(offsets, offset => Assert.Equal(1, OnOval(offset, radius), 6));
        Assert.All(offsets, offset => Assert.True(offset.Y < 0));
    }

    [Theory]
    [InlineData(72, -18)]
    [InlineData(48, -24)]
    [InlineData(96, -30)]
    public void FourApps_WithTheBarJustBelow_StandClearOfIt_ApartFromEachOther(double iconSize, double floor)
    {
        var offsets = OpenWithFan.Arrange(4, iconSize, floor);

        Assert.All(offsets, offset => Assert.True(
            offset.Y + (OpenWithFan.ButtonSize / 2) <= floor - OpenWithFan.FloorGap + 1e-6,
            $"a button at {offset} comes down onto a bar {floor} below the icon's middle"));

        var half = iconSize / 2;
        foreach (var offset in offsets)
        {
            var nearest = new Vector(Math.Clamp(offset.X, -half, half), Math.Clamp(offset.Y, -half, half));
            Assert.True((offset - nearest).Length > OpenWithFan.ButtonSize / 2, $"a button at {offset} covers the icon");
        }

        for (var i = 1; i < offsets.Count; i++)
        {
            Assert.True((offsets[i] - offsets[i - 1]).Length >= OpenWithFan.ButtonSize + OpenWithFan.ButtonGap - 1e-6, "two buttons too close");
        }
    }

    /// <summary>Where a point is against the fan's oval of height <paramref name="up"/>: 1 on it.</summary>
    private static double OnOval(Vector offset, double up) =>
        Math.Pow(offset.X / (up * OpenWithFan.Oval), 2) + Math.Pow(offset.Y / up, 2);

    [Theory]
    [InlineData(2, 48)]
    [InlineData(3, 48)]
    [InlineData(2, 96)]
    [InlineData(3, 96)]
    [InlineData(4, 48)]
    [InlineData(4, 96)]
    public void NoButton_CoversTheIcon_OrAnother(int count, double iconSize)
    {
        var offsets = OpenWithFan.Arrange(count, iconSize);
        var half = iconSize / 2;
        var buttonHalf = OpenWithFan.ButtonSize / 2;

        foreach (var offset in offsets)
        {
            // The square of the icon and the button's disc: the nearest point of the square to
            // the disc's middle is further off than the disc reaches.
            var nearest = new Vector(Math.Clamp(offset.X, -half, half), Math.Clamp(offset.Y, -half, half));
            Assert.True((offset - nearest).Length > buttonHalf, $"a button at {offset} covers a {iconSize} icon");
        }

        for (var i = 1; i < offsets.Count; i++)
        {
            Assert.True((offsets[i] - offsets[i - 1]).Length > OpenWithFan.ButtonSize, "two buttons overlap");
        }
    }

    /// <summary>
    /// The fan's window is see-through, and Windows hands a click on a wholly clear pixel to what is
    /// behind it: a button, and the icon under the fan — which folds it back — must not be clear.
    /// </summary>
    [Fact]
    public void TheButtons_AndTheIconUnderThem_TakeTheClick()
    {
        RunOnSta(() =>
        {
            var square = new DrawingImage(new GeometryDrawing(Brushes.Crimson, null, new RectangleGeometry(new Rect(0, 0, 64, 64))));
            square.Freeze();
            var fan = new OpenWithFan(
                [(App("One", "one"), square), (App("Two", "two"), null), (App("Three", "three"), square)],
                iconSize: 80,
                animate: false);

            var root = (FrameworkElement)fan.Popup.Child;
            root.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml")
            });
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();

            var picture = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            picture.Render(root);

            // The icon's middle: the arc's, BelowMiddle up from the foot.
            var middle = new Point(root.ActualWidth / 2, root.ActualHeight - fan.BelowMiddle);
            Assert.True(AlphaAt(picture, middle) > 0, "the icon under the fan is clear, and passes the click by");

            var offsets = OpenWithFan.Offsets(3, OpenWithFan.RadiusFor(80, 3));
            foreach (var offset in offsets)
            {
                // Inside the disc, clear of the icon on it: the button's own ground.
                var onGround = middle + offset + new Vector(0, (OpenWithFan.ButtonSize / 2) - 6);
                Assert.True(AlphaAt(picture, onGround) > 0, $"the button at {offset} is clear, and passes the click by");
            }

            // Between the icon and the buttons, nothing to take a click.
            var between = middle + new Vector(0, -(40 + 4));
            Assert.Equal(0, AlphaAt(picture, between));
        });
    }

    private static byte AlphaAt(BitmapSource picture, Point at)
    {
        var x = Math.Clamp((int)at.X, 0, picture.PixelWidth - 1);
        var y = Math.Clamp((int)at.Y, 0, picture.PixelHeight - 1);
        var pixel = new byte[4];
        picture.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[3];
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
