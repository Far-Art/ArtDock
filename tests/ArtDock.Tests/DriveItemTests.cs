using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Interop;
using ArtDock.Services;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Covers a pin that opens a whole drive: it is a drive, not a folder, and shows how full it is.
/// </summary>
public class DriveItemTests
{
    private static string SystemRoot => Path.GetPathRoot(Environment.SystemDirectory)!;

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                body();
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

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData("c:", @"C:\")]
    [InlineData(" d:/ ", @"D:\")]
    [InlineData(@"C:\Windows", null)]
    [InlineData(@"\\server\share", null)]
    [InlineData("shell:MyComputerFolder", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void RootOf_NamesOnlyADrivesRoot(string? target, string? root) =>
        Assert.Equal(root, DriveSpace.RootOf(target));

    [Fact]
    public void UsedShare_ReadsTheSystemDrive()
    {
        var used = DriveSpace.UsedShare(SystemRoot);
        Assert.NotNull(used);
        Assert.InRange(used!.Value, 0, 1);
    }

    /// <summary>Not a folder anywhere a folder is offered something: the Items page's mark, the editor's folder, icon sets.</summary>
    [Fact]
    public void ADrive_IsNotAFolder()
    {
        Assert.False(ShellNames.IsFileSystemFolder(SystemRoot));
        Assert.True(ShellNames.IsFileSystemFolder(Environment.SystemDirectory));
        Assert.False(FolderRowMarkConverter.IsFolder(new PinnedAppSetting { Id = "c", Label = "C", TargetPath = SystemRoot }));
        Assert.False(FolderRowMarkConverter.IsFolder(
            new PinnedAppSetting { Id = "c", Label = "C", TargetPath = SystemRoot, FolderColor = "#FFB900" }));
    }

    /// <summary>Named as Explorer names it, "Local Disk (C:)", rather than "C:\".</summary>
    [Fact]
    public void ADrivePin_IsNamedAsExplorerNamesIt()
    {
        var pin = PinnedAppsService.CreatePin(SystemRoot);

        Assert.NotNull(pin);
        Assert.NotEqual(SystemRoot, pin!.Label);
        Assert.Contains(SystemRoot.TrimEnd('\\'), pin.Label, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Its item knows its drive, and keeps its own icon over a folder once drawn for it.</summary>
    [Fact]
    public void ADrivePin_BecomesADriveItem()
    {
        var item = PinnedAppsService.ToDockItem(
            new PinnedAppSetting { Id = "c", Label = "C", TargetPath = SystemRoot, FolderColor = "#FFB900" });

        Assert.Equal(SystemRoot.ToUpperInvariant(), item.DriveRoot);
        Assert.Null(item.FolderColor);
        Assert.Null(PinnedAppsService.ToDockItem(
            new PinnedAppSetting { Id = "w", Label = "W", TargetPath = Environment.SystemDirectory }).DriveRoot);
    }

    /// <summary>The bar comes in, fills to a new reading and turns red near full — over frames, never at once.</summary>
    [Fact]
    public void TheBar_EasesToEachReading() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "c", Label = "C", DriveRoot = @"C:\" };
        var visual = new DockItemVisual(item, 64);
        Assert.False(visual.IsDriveMoving);

        item.DriveUsed = 0.5;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
        Assert.True(visual.AdvanceDrive(60, instant: false));
        while (visual.AdvanceDrive(16, instant: false))
        {
        }

        item.DriveUsed = 0.95;
        visual.SyncDrive(instant: false);
        Assert.True(visual.AdvanceDrive(16, instant: false));
        while (visual.AdvanceDrive(16, instant: false))
        {
        }

        Assert.False(visual.IsDriveMoving);

        item.DriveUsed = null;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
        visual.AdvanceDrive(0, instant: true);
        Assert.False(visual.IsDriveMoving);
    });

    /// <summary>Turned off in the item editor, the bar fades out, and back in when turned on.</summary>
    [Fact]
    public void TheBar_LeavesWhenTurnedOff() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "c", Label = "C", DriveRoot = @"C:\", DriveUsed = 0.5 };
        var visual = new DockItemVisual(item, 64);
        Assert.False(visual.IsDriveMoving);

        item.HideDriveSpace = true;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
        while (visual.AdvanceDrive(16, instant: false))
        {
        }

        item.HideDriveSpace = false;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
    });

    /// <summary>Turned off in the item editor, the letter fades out, and back in when turned on.</summary>
    [Fact]
    public void TheLetter_LeavesWhenTurnedOff() => OnStaThread(() =>
    {
        var item = new DockItem { Id = "c", Label = "C", DriveRoot = @"C:\" };
        var visual = new DockItemVisual(item, 64);
        Assert.False(visual.IsDriveMoving);

        item.HideDriveLetter = true;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
        Assert.True(visual.AdvanceDrive(16, instant: false));
        while (visual.AdvanceDrive(16, instant: false))
        {
        }

        item.HideDriveLetter = false;
        visual.SyncDrive(instant: false);
        Assert.True(visual.IsDriveMoving);
    });

    /// <summary>Both choices kept with the pin, carried by a copy, and left out of the file while off.</summary>
    [Fact]
    public void TheChoices_AreKeptWithThePin()
    {
        var hidden = new PinnedAppSetting
        {
            Id = "c", Label = "C", TargetPath = SystemRoot, HideDriveSpace = true, HideDriveLetter = true
        };
        Assert.True(hidden.Clone().HideDriveSpace);
        Assert.True(hidden.Clone().HideDriveLetter);
        Assert.True(PinnedAppsService.ToDockItem(hidden).HideDriveSpace);
        Assert.True(PinnedAppsService.ToDockItem(hidden).HideDriveLetter);

        var shown = System.Text.Json.JsonSerializer.Serialize(new PinnedAppSetting { Id = "c", Label = "C", TargetPath = SystemRoot });
        Assert.DoesNotContain(nameof(PinnedAppSetting.HideDriveSpace), shown);
        Assert.DoesNotContain(nameof(PinnedAppSetting.HideDriveLetter), shown);

        var read = System.Text.Json.JsonSerializer.Deserialize<PinnedAppSetting>(System.Text.Json.JsonSerializer.Serialize(hidden))!;
        Assert.True(read.HideDriveSpace);
        Assert.True(read.HideDriveLetter);
    }

    /// <summary>A drive read draws a bar at the foot of its icon; one not read draws none.</summary>
    [Fact]
    public void TheBar_IsDrawnAtTheFootOfTheIcon() => OnStaThread(() =>
    {
        const int size = 64;

        BitmapSource Render(double? used)
        {
            var item = new DockItem { Id = "c", Label = "C", DriveRoot = @"C:\", DriveUsed = used, Icon = BlankIcon() };
            var visual = new DockItemVisual(item, size);
            visual.Measure(new Size(size, size));
            visual.Arrange(new Rect(0, 0, size, size));
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }

        static int AlphaAt(BitmapSource bitmap, int x, int y)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return pixel[3];
        }

        // Low in the icon's square, a little in from its left: the bar's track and fill.
        var inset = size * DockItemVisual.IconInset;
        var y = (int)(size - inset - (size * (1 - (2 * DockItemVisual.IconInset)) * DockItemVisual.DriveBarHeight / 2));
        var x = size / 4;

        Assert.Equal(0, AlphaAt(Render(null), x, y));
        Assert.True(AlphaAt(Render(0.5), x, y) > 200);

        // The letter's pill, in the top right corner of the icon's square, read or not.
        var corner = (int)(size - inset - 3);
        Assert.True(AlphaAt(Render(null), corner, (int)(inset + (size * DockItemVisual.DriveLetterHeight / 4))) > 200);
    });

    /// <summary>Only a drive carries a letter: the top right corner of anything else's icon stays as the icon has it.</summary>
    [Fact]
    public void OnlyADrive_CarriesALetter() => OnStaThread(() =>
    {
        const int size = 64;
        var item = new DockItem { Id = "w", Label = "W", Icon = BlankIcon() };
        var visual = new DockItemVisual(item, size);
        visual.Measure(new Size(size, size));
        visual.Arrange(new Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var inset = size * DockItemVisual.IconInset;
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect((int)(size - inset - 3), (int)(inset + 3), 1, 1), pixel, 4, 0);
        Assert.Equal(0, pixel[3]);
    });

    private static ImageSource BlankIcon()
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4);
        bitmap.Freeze();
        return bitmap;
    }
}
