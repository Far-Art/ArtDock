using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ArtDock.Services;

/// <summary>
/// Answers about files that may take long to give — whether one is there, where a shortcut
/// points, the icon the shell has for it — for a path on a network share or drive, or a disc:
/// read on a thread of their own, never the asker's.
/// </summary>
/// <remarks>
/// <para>
/// A share that does not answer takes Windows many seconds to give up on, for every question
/// asked of it, and the dock asks several of each pin as it reads its items — on its own thread,
/// where each of them stopped the dock until it was answered. So a question about such a path is
/// answered at once with what was last read, or with the asker's own word for "not known yet"
/// the first time, and the reading is made behind it; <see cref="Read"/> says when an answer has
/// come that is not the one given out, and whoever asked asks again.
/// </para>
/// <para>
/// What was read is read again when it is next asked for, once it is older than
/// <see cref="Fresh"/> — still behind the asker, who is given the old answer meanwhile. An answer
/// asked for with <see cref="AskOnce{T}"/>, a picture, is kept for as long as it has something
/// to show, as the dock keeps every other icon.
/// </para>
/// <para>
/// One thread a server or drive, started when there is something to ask it and gone when there
/// is not, so a share that has stopped answering holds up only what is asked of it.
/// </para>
/// </remarks>
public sealed class SlowPaths
{
    /// <summary>How long an answer stands before the next asking has it read again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    /// <summary>The dock's own.</summary>
    public static SlowPaths Shared { get; } = new();

    private readonly TimeSpan _fresh;

    /// <param name="fresh">How long an answer stands, for the tests; null for <see cref="Fresh"/>.</param>
    public SlowPaths(TimeSpan? fresh = null) => _fresh = fresh ?? Fresh;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _answers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Lane> _lanes = new(StringComparer.OrdinalIgnoreCase);
    private long _version;

    [ThreadStatic]
    private static int _misses;

    /// <summary>
    /// How many times this thread has been told "not known yet": compared before and after a
    /// piece of work, it says whether the work was done on answers still to come.
    /// </summary>
    public static int Misses => _misses;

    /// <summary>
    /// Raised, on the thread that read it, when an answer has come that differs from the one
    /// last given out for the question.
    /// </summary>
    public event Action? Read;

    /// <summary>Counts the answers that have changed: what was made from them at another count is out of date.</summary>
    public long Version
    {
        get
        {
            lock (_gate)
            {
                return _version;
            }
        }
    }

    /// <summary>
    /// Whether a path is one that may take long to answer for: on another machine
    /// (<c>\\server\share</c>), or on a drive that is a network drive or a disc drive.
    /// </summary>
    /// <remarks>
    /// Asked of Windows' table of drive letters, which is kept in memory: nothing is asked of
    /// the drive itself. A drive on this machine is not slow, a removable one included — a card
    /// reader with no card says so at once — and neither is anything that is not a path at all:
    /// a web address, a command, a place the shell names.
    /// </remarks>
    public static bool IsSlow(string? path) => IsSlow(path, root => GetDriveType(root));

    /// <summary><see cref="IsSlow(string?)"/>, with the drives' kinds given: <c>GetDriveType</c>'s numbers.</summary>
    public static bool IsSlow(string? path, Func<string, uint> driveType)
    {
        if (RootOf(path) is not { } root)
        {
            return false;
        }

        return root.StartsWith('\\') || driveType(root + "\\") is DriveRemote or DriveDisc;
    }

    /// <summary>
    /// The server or the drive a path is on — <c>\\server</c> or <c>C:</c> — or null for what is
    /// not a path on either: a device, a relative path, an address.
    /// </summary>
    public static string? RootOf(string? path)
    {
        if (path is not { Length: >= 2 })
        {
            return null;
        }

        var rest = path.AsSpan().Trim();
        if (rest.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest[8..];
            return Server(rest);
        }

        if (rest.StartsWith(@"\\?\"))
        {
            rest = rest[4..];
        }
        else if (rest.StartsWith(@"\\.\"))
        {
            return null;
        }
        else if (rest.StartsWith(@"\\") || rest.StartsWith("//"))
        {
            return Server(rest[2..]);
        }

        return rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':'
            ? $"{char.ToUpperInvariant(rest[0])}:"
            : null;

        static string? Server(ReadOnlySpan<char> from)
        {
            var end = from.IndexOfAny('\\', '/');
            var name = end < 0 ? from : from[..end];
            return name.Length == 0 ? null : @"\\" + name.ToString();
        }
    }

    /// <summary>
    /// The answer to a question about a path, as last read, or <paramref name="unread"/> while
    /// it has not been — read behind the asker either way, the first time and again once the
    /// answer is older than <see cref="Fresh"/>.
    /// </summary>
    /// <param name="question">Which question: the same one must always be read the same way.</param>
    /// <param name="path">The path it is asked of, which the answer is kept under.</param>
    /// <param name="read">Reads the answer, on a thread of this class's — an STA thread.</param>
    /// <param name="unread">What to say while there is no answer, and what a reading that throws comes to.</param>
    /// <param name="via">The slow path behind <paramref name="path"/>, when it is not slow itself: a shortcut on this machine to a file on a share.</param>
    public T Ask<T>(string question, string path, Func<string, T> read, T unread, string? via = null) =>
        Ask(question, path, read, unread, via, kept: false);

    /// <summary>
    /// As <see cref="Ask{T}"/>, for an answer that is kept once it is anything but null — a picture.
    /// </summary>
    public T? AskOnce<T>(string question, string path, Func<string, T?> read, string? via = null)
        where T : class =>
        Ask<T?>(question, path, read, null, via, kept: true);

    private T Ask<T>(string question, string path, Func<string, T> read, T unread, string? via, bool kept)
    {
        var key = question + "|" + path;
        lock (_gate)
        {
            if (!_answers.TryGetValue(key, out var entry))
            {
                entry = new Entry(key, path, RootOf(via) ?? RootOf(path) ?? string.Empty, asked => read(asked), unread);
                _answers[key] = entry;
                Queue(entry);
            }
            else if (entry.Answered)
            {
                if ((!kept || entry.Value is null) && Stopwatch.GetElapsedTime(entry.At) >= _fresh)
                {
                    Queue(entry);
                }

                return entry.Value is null ? default! : (T)entry.Value;
            }
        }

        _misses++;
        return unread;
    }

    /// <summary>
    /// Has what is known of a path read again now — or of every path, for null — the old answers
    /// given out meanwhile: for a file heard to have changed.
    /// </summary>
    public void ReadAgain(string? path = null)
    {
        lock (_gate)
        {
            foreach (var entry in _answers.Values)
            {
                if (path is null || string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    Queue(entry);
                }
            }
        }
    }

    /// <summary>Forgets every answer, so each is "not known yet" until read again.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _answers.Clear();
            _version++;
        }
    }

    /// <summary>Queues a question for its server's or drive's thread, starting one if none is at work. Under the lock.</summary>
    private void Queue(Entry entry)
    {
        if (entry.Queued)
        {
            return;
        }

        entry.Queued = true;
        if (!_lanes.TryGetValue(entry.Root, out var lane))
        {
            lane = new Lane();
            _lanes[entry.Root] = lane;
        }

        lane.Waiting.Enqueue(entry);
        if (lane.Working)
        {
            return;
        }

        lane.Working = true;
        var thread = new Thread(() => Work(lane))
        {
            IsBackground = true,
            Name = "ArtDock slow paths " + entry.Root
        };

        // The shell is asked on it, and WPF's images are made on it.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Reads what is queued for one server or drive, and ends when nothing is.</summary>
    private void Work(Lane lane)
    {
        while (true)
        {
            Entry entry;
            lock (_gate)
            {
                if (lane.Waiting.Count == 0)
                {
                    lane.Working = false;
                    return;
                }

                // From here it can be queued again: a change heard while it is being read is
                // one this reading may have missed.
                entry = lane.Waiting.Dequeue();
                entry.Queued = false;
            }

            object? value;
            try
            {
                value = entry.Reader(entry.Path);
            }
            catch (Exception)
            {
                // A question that cannot be answered is one with no answer; an exception on
                // this thread, where nothing would catch it, would take the dock down.
                value = entry.Unread;
            }

            bool changed;
            lock (_gate)
            {
                if (!_answers.TryGetValue(entry.Key, out var kept) || !ReferenceEquals(kept, entry))
                {
                    // Forgotten while it was being read.
                    continue;
                }

                changed = !Equals(value, entry.Answered ? entry.Value : entry.Unread);
                entry.Value = value;
                entry.Answered = true;
                entry.At = Stopwatch.GetTimestamp();
                if (changed)
                {
                    _version++;
                }
            }

            if (changed)
            {
                Announce();
            }
        }
    }

    /// <summary>Tells each listener, one at a time, so one that throws keeps it from none of the rest.</summary>
    private void Announce()
    {
        foreach (var listener in Read?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)listener)();
            }
            catch (Exception)
            {
                // A listener's own failure is its own: the answer is kept, and asked for again.
            }
        }
    }

    /// <summary>One question of one path: how to read it, and what was last read.</summary>
    private sealed class Entry(string key, string path, string root, Func<string, object?> reader, object? unread)
    {
        public string Key { get; } = key;

        public string Path { get; } = path;

        public string Root { get; } = root;

        public Func<string, object?> Reader { get; } = reader;

        public object? Unread { get; } = unread;

        public object? Value { get; set; }

        public bool Answered { get; set; }

        public long At { get; set; }

        public bool Queued { get; set; }
    }

    /// <summary>The questions waiting for one server or drive, and whether a thread is reading them.</summary>
    private sealed class Lane
    {
        public Queue<Entry> Waiting { get; } = new();

        public bool Working { get; set; }
    }

    /// <summary><c>DRIVE_REMOTE</c>: a network drive.</summary>
    private const uint DriveRemote = 4;

    /// <summary><c>DRIVE_CDROM</c>: a disc drive, which spins up before it answers.</summary>
    private const uint DriveDisc = 5;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
    private static extern uint GetDriveType(string root);
}
