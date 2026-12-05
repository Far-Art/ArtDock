using System.Collections.Concurrent;
using System.IO;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the dock hearing its pinned files change on disk: a watched file's saves are heard,
/// its neighbours' are not, and a folder no pinned file is in any more is let go.
/// </summary>
public sealed class PinnedFileWatchTests : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("N"));

    public PinnedFileWatchTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A stray folder in %TEMP% is not a failure of anything under test.
        }
    }

    private string FileIn(string name, string text = "first")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Waits a little for what is heard, as the system reports on its own time.</summary>
    private static bool HeardWithin(ConcurrentQueue<string> heard, string path, int milliseconds = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            if (heard.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return false;
    }

    [Fact]
    public void AWatchedFile_IsHeardWhenSaved_AndItsNeighbourIsNot()
    {
        var pinned = FileIn("pinned.txt");
        var neighbour = FileIn("neighbour.txt");
        var heard = new ConcurrentQueue<string>();
        using var watch = new PinnedFileWatch(heard.Enqueue);
        watch.Watch([pinned]);

        File.WriteAllText(neighbour, "changed");
        File.WriteAllText(pinned, "changed");

        Assert.True(HeardWithin(heard, pinned), "the pinned file's save was not heard");
        Assert.DoesNotContain(neighbour, heard, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>An app that saves by writing a new file and putting it in the old one's place is heard too.</summary>
    [Fact]
    public void AFileReplacedByARename_IsHeard()
    {
        var pinned = FileIn("replaced.txt");
        var heard = new ConcurrentQueue<string>();
        using var watch = new PinnedFileWatch(heard.Enqueue);
        watch.Watch([pinned]);

        var temporary = FileIn("replaced.txt.tmp", "second");
        File.Move(temporary, pinned, overwrite: true);

        Assert.True(HeardWithin(heard, pinned), "the file put in place by a rename was not heard");
    }

    [Fact]
    public void AFolderWithNoPinnedFileLeft_IsLetGo_AndWhatIsNoFileIsPassedOver()
    {
        var first = FileIn("first.txt");
        var other = Path.Combine(_folder, "inner");
        Directory.CreateDirectory(other);
        var second = Path.Combine(other, "second.txt");
        File.WriteAllText(second, "x");

        using var watch = new PinnedFileWatch(_ => { });
        watch.Watch([first, second, "https://example.com/page.pdf", "notes.txt", ""]);
        Assert.Equal(2, watch.Folders.Count);

        watch.Watch([second]);
        Assert.Equal([other], watch.Folders, StringComparer.OrdinalIgnoreCase);

        // A folder that is not there is not watched, and takes nothing else down with it.
        watch.Watch([second, Path.Combine(_folder, "gone", "lost.txt")]);
        Assert.Equal([other], watch.Folders, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A folder on a share is opened off the caller's thread, since a share that does not answer
    /// keeps whoever opens it waiting: it counts as watched from the start, is heard once it has
    /// been opened, and is let go like any other.
    /// </summary>
    [Fact]
    public void AFolderOnAShare_TakenUpBehindTheCaller_IsStillHeard_AndLetGo()
    {
        var pinned = FileIn("shared.txt");
        var heard = new ConcurrentQueue<string>();

        using var watch = new PinnedFileWatch(heard.Enqueue, isSlow: _ => true);
        watch.Watch([pinned]);
        Assert.Equal([_folder], watch.Folders, StringComparer.OrdinalIgnoreCase);

        // Taken up on its own time: a save is heard once it has been.
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && !HeardWithin(heard, pinned, 200))
        {
            File.WriteAllText(pinned, Guid.NewGuid().ToString());
        }

        Assert.Contains(pinned, heard, StringComparer.OrdinalIgnoreCase);

        watch.Watch([]);
        Assert.Empty(watch.Folders);
    }
}
