using System.IO;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the crash log: what is written down, that a crash is offered once, and that only the
/// newest few are kept. Every test works in a temporary folder, never the dock's own.
/// </summary>
public sealed class CrashLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Not made, or left over: neither is worth failing a test run over.
        }
    }

    private static Exception Thrown()
    {
        try
        {
            throw new InvalidOperationException("Something broke");
        }
        catch (InvalidOperationException e)
        {
            return e;
        }
    }

    [Fact]
    public void ACrash_IsWrittenDownWithItsStack()
    {
        var log = new CrashLog(_dir);
        var when = new DateTime(2026, 11, 28, 14, 30, 5);

        Assert.NotNull(log.Write(Thrown(), when));

        var crash = Assert.Single(log.All());
        Assert.Equal(when, crash.When);
        Assert.Contains("Something broke", crash.Text);
        Assert.Contains(nameof(Thrown), crash.Text);
    }

    [Fact]
    public void ACrash_IsOfferedOnce()
    {
        var log = new CrashLog(_dir);
        log.Write(Thrown(), new DateTime(2026, 11, 1, 9, 0, 0));
        log.Write(Thrown(), new DateTime(2026, 11, 2, 9, 0, 0));

        var pending = log.Pending();
        Assert.NotNull(pending);
        Assert.Equal(new DateTime(2026, 11, 2, 9, 0, 0), pending.When);

        // One offer covers the older one too.
        log.MarkSeen(pending);
        Assert.Null(log.Pending());

        // And it is still there to be attached by hand.
        Assert.Equal(2, log.All().Count);
    }

    [Fact]
    public void OnlyARecentCrash_IsOfferedForAttaching()
    {
        var log = new CrashLog(_dir);
        log.Write(Thrown(), new DateTime(2026, 11, 1, 9, 0, 0));

        Assert.NotNull(log.Latest(new DateTime(2026, 11, 10)));
        Assert.Null(log.Latest(new DateTime(2026, 12, 31)));
    }

    [Fact]
    public void OnlyTheNewest_AreKept()
    {
        var log = new CrashLog(_dir);
        for (var day = 1; day <= CrashLog.Kept + 3; day++)
        {
            log.Write(Thrown(), new DateTime(2026, 11, day, 9, 0, 0));
        }

        var kept = log.All();
        Assert.Equal(CrashLog.Kept, kept.Count);
        Assert.Equal(new DateTime(2026, 11, CrashLog.Kept + 3, 9, 0, 0), kept[0].When);
    }

    [Fact]
    public void NoFolder_IsNoCrash()
    {
        var log = new CrashLog(Path.Combine(_dir, "missing"));

        Assert.Empty(log.All());
        Assert.Null(log.Pending());
    }

    [Fact]
    public void AFileOfAnotherName_IsIgnored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "crash-notes.txt"), "not a crash");

        Assert.Empty(new CrashLog(_dir).All());
    }
}
