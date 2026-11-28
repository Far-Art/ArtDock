using System.Globalization;
using System.IO;

namespace ArtDock.Services;

/// <summary>One crash the dock wrote down, as the next start finds it.</summary>
/// <param name="Path">The file it is in.</param>
/// <param name="When">When the dock went down, in local time.</param>
/// <param name="Text">What the file says: the version, and the exception with its stack.</param>
public sealed record CrashRecord(string Path, DateTime When, string Text);

/// <summary>
/// Writes down an exception that takes the dock down, so the next start can offer to report it.
/// </summary>
/// <remarks>
/// <para>
/// One handler, on the app domain, from the first line of <c>Main</c>. An exception the
/// dispatcher does not handle leaves <c>Application.Run</c> and arrives there as well, as does
/// one from any other thread, so nothing needs a handler of its own — and nothing is caught:
/// the dock goes down as it always has, only with a note left behind.
/// </para>
/// <para>
/// In a folder of its own beside the settings, one file a crash, the newest few kept. A crash
/// is <em>pending</em> until a start has offered it, then <em>seen</em>, so it is offered once
/// and still there for the feedback dialog to attach afterwards. Nothing here goes anywhere:
/// the file is sent, if at all, by the user, through the feedback dialog.
/// </para>
/// </remarks>
public sealed class CrashLog
{
    private const string Prefix = "crash-";
    private const string PendingExtension = ".txt";
    private const string SeenExtension = ".seen.txt";
    private const string StampFormat = "yyyyMMdd-HHmmss";

    /// <summary>How many crash files are kept; the oldest go first.</summary>
    public const int Kept = 5;

    /// <summary>How long a crash is still offered for attaching to a bug report.</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromDays(14);

    private static int _installed;

    public CrashLog(string folder) => Folder = folder;

    /// <summary>The dock's own: <c>%LOCALAPPDATA%\ArtDock\crashes</c>.</summary>
    public static CrashLog Default { get; } = new(Path.Combine(SettingsStore.Folder, "crashes"));

    public string Folder { get; }

    /// <summary>Starts writing down whatever takes the process down. Once; a second call does nothing.</summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
            {
                Default.Write(exception, DateTime.Now);
            }
        };
    }

    /// <summary>Writes <paramref name="exception"/> down, and never throws: the process is on its way out.</summary>
    /// <returns>The file written, or null when it could not be.</returns>
    public string? Write(Exception exception, DateTime when)
    {
        try
        {
            Directory.CreateDirectory(Folder);

            var path = Path.Combine(Folder, Prefix + when.ToString(StampFormat, CultureInfo.InvariantCulture) + PendingExtension);
            var text =
                $"ArtDock {FeedbackReport.AppVersion} · Windows {Environment.OSVersion.Version} · .NET {Environment.Version}\n" +
                $"{when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\n\n" +
                exception;

            File.WriteAllText(path, text);
            Prune();
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The newest crash not yet offered, if any.</summary>
    public CrashRecord? Pending() => All().FirstOrDefault(c => !IsSeen(c.Path));

    /// <summary>The newest crash within <see cref="Recent"/> of <paramref name="now"/>, offered or not.</summary>
    public CrashRecord? Latest(DateTime now) => All().FirstOrDefault(c => now - c.When <= Recent);

    /// <summary>Marks <paramref name="crash"/> as offered, so the next start does not ask about it again.</summary>
    /// <remarks>Every crash as old or older goes with it: one offer covers the lot.</remarks>
    public void MarkSeen(CrashRecord crash)
    {
        foreach (var older in All().Where(c => c.When <= crash.When && !IsSeen(c.Path)))
        {
            try
            {
                File.Move(older.Path, older.Path[..^PendingExtension.Length] + SeenExtension, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Offered again next time, which is the worse of two harmless outcomes.
            }
        }
    }

    /// <summary>Every crash written down, newest first.</summary>
    public IReadOnlyList<CrashRecord> All()
    {
        try
        {
            if (!Directory.Exists(Folder))
            {
                return [];
            }

            return Directory.EnumerateFiles(Folder, Prefix + "*" + PendingExtension)
                .Select(Read)
                .OfType<CrashRecord>()
                .OrderByDescending(c => c.When)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static CrashRecord? Read(string path)
    {
        var name = Path.GetFileName(path);
        var stamp = name[Prefix.Length..].Split('.')[0];
        if (!DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
        {
            return null;
        }

        try
        {
            return new CrashRecord(path, when, File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsSeen(string path) => path.EndsWith(SeenExtension, StringComparison.OrdinalIgnoreCase);

    private void Prune()
    {
        foreach (var old in All().Skip(Kept))
        {
            try
            {
                File.Delete(old.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept one more than asked; tried again at the next crash.
            }
        }
    }
}
