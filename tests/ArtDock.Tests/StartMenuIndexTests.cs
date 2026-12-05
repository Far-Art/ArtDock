using System.IO;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the Start menu's shortcuts being read once, ahead and off the caller's thread, and
/// read again when the Start menu changes.
/// </summary>
public sealed class StartMenuIndexTests : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("N"));

    private int _readings;
    private int _reader;

    public StartMenuIndexTests() => Directory.CreateDirectory(_folder);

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

    /// <summary>A reading of the folder's files as they stand, counted, with the thread it was made on.</summary>
    private IReadOnlyList<TaskbarPins.StartShortcut> Read()
    {
        Interlocked.Increment(ref _readings);
        _reader = Environment.CurrentManagedThreadId;
        return [.. Directory.EnumerateFiles(_folder).Select(file => new TaskbarPins.StartShortcut(file, null, null))];
    }

    private StartMenuIndex Index() => new(Read, [(_folder, true)]);

    private static bool Within(Func<bool> met, int milliseconds = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            if (met())
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return met();
    }

    [Fact]
    public void TheShortcuts_AreReadOnce_AndGivenAgainFromThat()
    {
        File.WriteAllText(Path.Combine(_folder, "App.lnk"), "");
        using var index = Index();

        Assert.Null(index.Current);
        var first = index.Get();
        var second = index.Get();

        Assert.Single(first);
        Assert.Same(first, second);
        Assert.Same(first, index.Current);
        Assert.Equal(1, _readings);
    }

    [Fact]
    public void ReadAhead_TheyAreReadOnAnotherThread_AndThereForTheCaller()
    {
        File.WriteAllText(Path.Combine(_folder, "App.lnk"), "");
        using var index = Index();

        index.Warm();

        Assert.True(Within(() => index.Current is not null), "the shortcuts were never read ahead");
        Assert.NotEqual(Environment.CurrentManagedThreadId, _reader);
        Assert.Single(index.Get());
        Assert.Equal(1, _readings);
    }

    /// <summary>An app installed: the reading made before it is not given out after, and a new one is made unasked.</summary>
    [Fact]
    public void AShortcutAdded_PutsTheReadingOutOfDate_AndHasItReadAgain()
    {
        using var index = Index();
        index.Warm();
        Assert.True(Within(() => index.Current is not null));
        Assert.Empty(index.Current!);

        File.WriteAllText(Path.Combine(_folder, "New app.lnk"), "");

        Assert.True(Within(() => index.Current is null or { Count: 1 }), "the change was not heard");
        Assert.True(Within(() => index.Current is { Count: 1 }), "the shortcuts were not read again");
        Assert.Single(index.Get());
    }

    /// <summary>Asked for between the change and the reading that follows it, they are read there and then.</summary>
    [Fact]
    public void AskedForWhileOutOfDate_TheyAreReadForTheCaller()
    {
        using var index = Index();
        index.Warm();
        Assert.True(Within(() => index.Current is not null));

        File.WriteAllText(Path.Combine(_folder, "New app.lnk"), "");
        Assert.True(Within(() => index.Current is null or { Count: 1 }));

        Assert.Single(index.Get());
    }
}
