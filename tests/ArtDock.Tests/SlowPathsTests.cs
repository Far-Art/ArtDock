using System.IO;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers what is asked about a pin on a share being read off the asker's thread: which paths
/// count, the answer given meanwhile, the telling when the real one is in, and the dock's pins
/// being read without the share being asked.
/// </summary>
public sealed class SlowPathsTests
{
    private const uint Fixed = 3;
    private const uint Remote = 4;
    private const uint Disc = 5;
    private const uint Removable = 2;

    /// <summary>C: is this machine's, Z: a network drive, D: a disc drive, E: a card reader.</summary>
    private static uint KindOf(string root) => root switch
    {
        @"Z:\" => Remote,
        @"D:\" => Disc,
        @"E:\" => Removable,
        _ => Fixed
    };

    [Theory]
    [InlineData(@"\\server\share\file.txt", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"//server/share/file.txt", true)]
    [InlineData(@"\\?\UNC\server\share\file.txt", true)]
    [InlineData(@"Z:\work\file.txt", true)]
    [InlineData(@"z:", true)]
    [InlineData(@"\\?\Z:\work\file.txt", true)]
    [InlineData(@"D:\setup.exe", true)]
    [InlineData(@"C:\Windows\notepad.exe", false)]
    [InlineData(@"\\?\C:\Windows\notepad.exe", false)]
    [InlineData(@"E:\photo.jpg", false)]
    [InlineData(@"\\.\pipe\name", false)]
    [InlineData("notepad.exe", false)]
    [InlineData("https://example.com/picture.png", false)]
    [InlineData("shell:Downloads", false)]
    [InlineData(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", false)]
    [InlineData("artdock:start", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void APathOnAShareOrANetworkOrDiscDrive_IsSlow_AndNothingElseIs(string? path, bool slow) =>
        Assert.Equal(slow, SlowPaths.IsSlow(path, KindOf));

    [Theory]
    [InlineData(@"\\server\share\file.txt", @"\\server")]
    [InlineData(@"\\?\UNC\Server\share", @"\\Server")]
    [InlineData(@"z:\work", "Z:")]
    [InlineData("notepad.exe", null)]
    public void APathsRoot_IsItsServerOrItsDrive(string path, string? root) =>
        Assert.Equal(root, SlowPaths.RootOf(path));

    private static bool Within(Func<bool> met, int milliseconds = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            if (met())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return met();
    }

    [Fact]
    public void AQuestion_IsAnsweredNotKnownAtOnce_ReadOnAnotherThread_AndToldOfWhenRead()
    {
        var paths = new SlowPaths();
        using var let = new ManualResetEventSlim();
        var told = 0;
        paths.Read += () => Interlocked.Increment(ref told);
        var asker = Environment.CurrentManagedThreadId;
        var reader = 0;
        var apartment = ApartmentState.Unknown;

        string? Read(string path)
        {
            reader = Environment.CurrentManagedThreadId;
            apartment = Thread.CurrentThread.GetApartmentState();
            let.Wait();
            return "read:" + path;
        }

        var misses = SlowPaths.Misses;
        Assert.Null(paths.Ask<string?>("q", @"\\server\share\a", Read, null));
        Assert.Equal(misses + 1, SlowPaths.Misses);

        // Asked again while it is being read: still not known, and not read twice.
        Assert.Null(paths.Ask<string?>("q", @"\\server\share\a", Read, null));
        Assert.Equal(0, told);

        let.Set();
        Assert.True(Within(() => told == 1), "the answer was never told of");
        Assert.Equal(@"read:\\server\share\a", paths.Ask<string?>("q", @"\\SERVER\share\A", Read, null));
        Assert.Equal(misses + 2, SlowPaths.Misses);
        Assert.NotEqual(asker, reader);
        Assert.Equal(ApartmentState.STA, apartment);
    }

    /// <summary>A file that is not there, asked whether it is: the answer read is the one given, and nobody is told.</summary>
    [Fact]
    public void AnAnswerThatIsWhatWasGivenOut_IsNotToldOf()
    {
        var paths = new SlowPaths();
        var told = 0;
        var read = 0;
        paths.Read += () => Interlocked.Increment(ref told);

        Assert.False(paths.Ask("there", @"\\server\share\a", _ => { Interlocked.Increment(ref read); return false; }, false));

        Assert.True(Within(() => read == 1));
        Thread.Sleep(100);
        Assert.Equal(0, told);
        Assert.Equal(0, paths.Version);
    }

    [Fact]
    public void AShareThatDoesNotAnswer_HoldsUpOnlyWhatIsAskedOfIt()
    {
        var paths = new SlowPaths();
        using var never = new ManualResetEventSlim();
        try
        {
            paths.Ask<string?>("q", @"\\dead\share\a", _ => { never.Wait(); return "late"; }, null);
            paths.Ask<string?>("q", @"\\alive\share\a", _ => "here", null);

            Assert.True(
                Within(() => paths.Ask<string?>("q", @"\\alive\share\a", _ => "here", null) == "here"),
                "a share that answers was held up by one that does not");
            Assert.Null(paths.Ask<string?>("q", @"\\dead\share\a", _ => "late", null));
        }
        finally
        {
            never.Set();
        }
    }

    /// <summary>A reading that throws is one with no answer — and the thread it was on goes on to the next.</summary>
    [Fact]
    public void AReadingThatThrows_ComesToNotKnown_AndTheNextIsStillRead()
    {
        var paths = new SlowPaths();
        paths.Ask<string?>("q", @"\\server\share\a", _ => throw new InvalidOperationException(), null);
        paths.Ask<string?>("q", @"\\server\share\b", _ => "b", null);

        Assert.True(Within(() => paths.Ask<string?>("q", @"\\server\share\b", _ => "b", null) == "b"));
        Assert.Null(paths.Ask<string?>("q", @"\\server\share\a", _ => "a", null));
    }

    [Fact]
    public void AnAnswer_IsReadAgainOnceItIsOld_AndTheOldOneGivenMeanwhile()
    {
        var paths = new SlowPaths(fresh: TimeSpan.Zero);
        var read = 0;
        string? Read(string path) => "answer " + Interlocked.Increment(ref read);

        paths.Ask<string?>("q", @"\\server\share\a", Read, null);
        Assert.True(Within(() => paths.Version == 1));

        Assert.Equal("answer 1", paths.Ask<string?>("q", @"\\server\share\a", Read, null));
        Assert.True(Within(() => paths.Version == 2), "an old answer was not read again");
    }

    [Fact]
    public void AnAnswerStillFresh_IsNotReadAgain()
    {
        var paths = new SlowPaths();
        var read = 0;
        string? Read(string path) => "answer " + Interlocked.Increment(ref read);

        paths.Ask<string?>("q", @"\\server\share\a", Read, null);
        Assert.True(Within(() => paths.Version == 1));
        Assert.Equal("answer 1", paths.Ask<string?>("q", @"\\server\share\a", Read, null));
        Thread.Sleep(100);
        Assert.Equal(1, read);
    }

    /// <summary>A picture is kept however old; one that came to nothing is asked for again.</summary>
    [Fact]
    public void APicture_IsKeptOnceRead_AndNothingIsAskedForAgain()
    {
        var paths = new SlowPaths(fresh: TimeSpan.Zero);
        var kept = 0;
        var none = 0;
        string? Picture(string path) => "picture " + Interlocked.Increment(ref kept);
        string? Nothing(string path)
        {
            Interlocked.Increment(ref none);
            return null;
        }

        paths.AskOnce("icon", @"\\server\share\a", Picture);
        paths.AskOnce("icon", @"\\server\share\b", Nothing);
        Assert.True(Within(() => kept == 1 && none == 1));
        Assert.True(Within(() => paths.AskOnce("icon", @"\\server\share\a", Picture) == "picture 1"));

        paths.AskOnce("icon", @"\\server\share\a", Picture);
        paths.AskOnce("icon", @"\\server\share\b", Nothing);
        Assert.True(Within(() => none == 2), "an icon that came to nothing was not asked for again");
        Thread.Sleep(100);
        Assert.Equal(1, kept);
    }

    [Fact]
    public void AFileHeardToHaveChanged_IsReadAgainAtOnce_AndToldOfWhenItDiffers()
    {
        var paths = new SlowPaths();
        var read = 0;
        var told = 0;
        paths.Read += () => Interlocked.Increment(ref told);
        string? Read(string path) => "answer " + Interlocked.Increment(ref read);

        paths.Ask<string?>("q", @"\\server\share\a", Read, null);
        paths.Ask<string?>("q", @"\\server\share\other", _ => "other", null);
        Assert.True(Within(() => told == 2));

        paths.ReadAgain(@"\\server\share\a");
        Assert.True(Within(() => told == 3), "the changed file was not read again");
        Assert.Equal("answer 2", paths.Ask<string?>("q", @"\\server\share\a", Read, null));
        Assert.Equal(2, read);
    }

    /// <summary>
    /// A pin on a share is made, and its icon read, with nothing asked of the share on the
    /// caller's thread: every question comes back "not known yet", the pin is drawn as a plain
    /// document meanwhile, and what the disk would have to say — that it is a document — waits.
    /// </summary>
    [Fact]
    public void APinOnAShare_IsReadWithoutTheShareBeingAsked()
    {
        // No machine has this name: whatever is asked of it is still being asked when the test ends.
        var path = $@"\\artdock-tests.invalid\share\{Guid.NewGuid():N}.pdf";
        var pin = new PinnedAppSetting { Id = "pin", Label = "Report", TargetPath = path };
        var misses = SlowPaths.Misses;
        var item = new DockItem { Id = "none", Label = "none" };
        System.Windows.Media.ImageSource? icon = null;

        var thread = new Thread(() =>
        {
            misses = SlowPaths.Misses;
            item = PinnedAppsService.ToDockItem(pin);
            icon = PinnedAppsService.LoadIcon(item);
            misses = SlowPaths.Misses - misses;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.True(misses >= 2, $"the share was asked on the caller's thread: {misses} questions put off");
        Assert.Null(item.Document);
        Assert.Null(item.ExplorerFolder);
        Assert.NotNull(icon);
    }

    /// <summary>The same for a shortcut on a share: where it points is not asked on the caller's thread either.</summary>
    [Fact]
    public void AShortcutOnAShare_IsNotOpenedOnTheCallersThread()
    {
        var path = $@"\\artdock-tests.invalid\share\{Guid.NewGuid():N}.lnk";
        var misses = 0;
        string? target = "unset";

        var thread = new Thread(() =>
        {
            misses = SlowPaths.Misses;
            target = PinnedAppsService.ResolveLinkTarget(path);
            misses = SlowPaths.Misses - misses;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Equal(1, misses);
        Assert.Null(target);
    }

    /// <summary>A pin on this machine is read as it always was: at once, on the caller's thread.</summary>
    [Fact]
    public void APinOnThisMachine_IsStillReadAtOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "notes.txt");
            File.WriteAllText(path, "notes");
            var misses = -1;
            DockItem? item = null;

            var thread = new Thread(() =>
            {
                misses = SlowPaths.Misses;
                item = PinnedAppsService.ToDockItem(new PinnedAppSetting { Id = "pin", Label = "Notes", TargetPath = path });
                PinnedAppsService.LoadIcon(item);
                misses = SlowPaths.Misses - misses;
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.Equal(0, misses);
            Assert.Equal("notes.txt", item!.Document?.Document);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
