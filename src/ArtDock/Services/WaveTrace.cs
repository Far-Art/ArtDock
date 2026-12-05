using System.Globalization;
using System.IO;
using System.Text;

namespace ArtDock.Services;

/// <summary>
/// A record of the wave, frame by frame, for looking at how it moves: switched on from the
/// environment (<c>ARTDOCK_WAVE_TRACE</c>, a file to append to), never from the settings.
/// </summary>
/// <remarks>
/// One line a frame worked on: the frame's time and the gap before it in ms, the wave's
/// amplitude and where it is heading, the bar's left edge and width in DIPs, and the time the
/// frame's own work and the dock's drawing since the frame before took, in ms; then where the
/// wave is centred, what is left of a handover to it, what drives it, the pointer, the item
/// under the pointer and the item the wave is held for (<see cref="Wave"/>); then how many times
/// the garbage collector has run, for each of its three generations, and how long it has stopped
/// the program for in all, in ms — a frame that came late with that figure moved was held up by
/// it. And a line for each
/// thing that happened to an open group, starting with <c>#</c> (<see cref="Event"/>). Each line
/// ends with the time on the program's own clock, in ms, to put the two side by side. Written
/// out about once a second, so a dock killed while recording loses little.
/// </remarks>
internal static class WaveTrace
{
    public static string? Path { get; } = Environment.GetEnvironmentVariable("ARTDOCK_WAVE_TRACE");

    public static bool On => Path is not null;

    private static readonly StringBuilder Pending = new();

    private static double _flushedAt;

    /// <summary>Where the wave stands this frame, for the next <see cref="Note"/>.</summary>
    public readonly record struct Wave(
        double? Centre, double Lag, string Driver, double? Pointer, int Hovered, string? HeldFor, double? Steady);

    /// <summary>The time on the program's own clock, in ms.</summary>
    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private static string Number(double? value) =>
        value is { } some ? some.ToString("F2", CultureInfo.InvariantCulture) : "-";

    public static void Note(
        double timeMs, double deltaMs, double amplitude, double target, double barLeft, double barWidth, double workMs, double renderMs,
        Wave wave = default)
    {
        if (Path is null)
        {
            return;
        }

        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{timeMs:F2}\t{deltaMs:F2}\t{amplitude:F5}\t{target:F0}\t{barLeft:F2}\t{barWidth:F2}\t{workMs:F3}\t{renderMs:F3}"
            + $"\t{Number(wave.Centre)}\t{wave.Lag:F2}\t{wave.Driver}\t{Number(wave.Pointer)}\t{wave.Hovered}\t{wave.HeldFor ?? "-"}\t{Number(wave.Steady)}"
            + $"\t{GC.CollectionCount(0)}\t{GC.CollectionCount(1)}\t{GC.CollectionCount(2)}\t{GC.GetTotalPauseDuration().TotalMilliseconds:F2}\t{Now:F2}\n");
        lock (Pending)
        {
            Pending.Append(line);
        }

        if (timeMs - _flushedAt > 1000)
        {
            _flushedAt = timeMs;
            Flush();
        }
    }

    /// <summary>Notes something that happened, on a line of its own.</summary>
    public static void Event(string what)
    {
        if (Path is null)
        {
            return;
        }

        Event(what, Now);
    }

    /// <summary>Notes something that happened at a time given, on the program's own clock, in ms.</summary>
    private static void Event(string what, double at)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"# {what}\t{at:F2}\n");

        // The collector's are noted from a thread of the runtime's.
        lock (Pending)
        {
            Pending.Append(line);
        }
    }

    /// <summary>
    /// Notes, as events, every piece of work the dock's thread runs for a millisecond or more:
    /// its priority, what it called, and how long it took — what holds a frame up.
    /// </summary>
    public static void WatchDispatcher(System.Windows.Threading.Dispatcher dispatcher)
    {
        if (Path is null)
        {
            return;
        }

        _collector ??= new CollectorWatch();

        var method = typeof(System.Windows.Threading.DispatcherOperation)
            .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .FirstOrDefault(field => typeof(Delegate).IsAssignableFrom(field.FieldType));
        var started = new Dictionary<System.Windows.Threading.DispatcherOperation, long>();

        dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var at))
            {
                return;
            }

            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            if (ms < 1)
            {
                return;
            }

            var called = method?.GetValue(e.Operation) is Delegate d
                ? $"{d.Method.DeclaringType?.Name}.{d.Method.Name}"
                : "?";
            Event(string.Create(CultureInfo.InvariantCulture, $"op {e.Operation.Priority} {called} {ms:F2}ms"));
        };
    }

    public static void Flush()
    {
        if (Path is null)
        {
            return;
        }

        string text;
        lock (Pending)
        {
            if (Pending.Length == 0)
            {
                return;
            }

            text = Pending.ToString();
            Pending.Clear();
        }

        try
        {
            File.AppendAllText(Path, text);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Held so the watch is not collected itself.</summary>
    private static CollectorWatch? _collector;

    /// <summary>Whether what is allocated is noted too: <c>ARTDOCK_WAVE_TRACE_ALLOCATIONS=1</c>.</summary>
    private static bool Allocations { get; } = Environment.GetEnvironmentVariable("ARTDOCK_WAVE_TRACE_ALLOCATIONS") == "1";

    /// <summary>
    /// Notes, as events, each run of the garbage collector — which generation, why it ran and
    /// whether it ran beside the program or stopped it — and, where <see cref="Allocations"/>
    /// asks, about once for every 100 KB allocated, the type that was being allocated: what the
    /// collector is kept busy by.
    /// </summary>
    /// <remarks>
    /// The runtime's own events, heard in the process. They arrive a little after the fact, on
    /// a thread of the runtime's, so each is noted at the time the runtime gives it.
    /// </remarks>
    private sealed class CollectorWatch : System.Diagnostics.Tracing.EventListener
    {
        /// <summary>The runtime's <c>GC</c> keyword.</summary>
        private const System.Diagnostics.Tracing.EventKeywords Collector = (System.Diagnostics.Tracing.EventKeywords)0x1;

        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly double _startedMs = Now;

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                // The allocations only when asked for: sampling them costs the dock a good deal
                // of what it is there to measure — the same sweep 72% of a core with it, 52 without.
                EnableEvents(
                    source,
                    Allocations ? System.Diagnostics.Tracing.EventLevel.Verbose : System.Diagnostics.Tracing.EventLevel.Informational,
                    Collector);
            }
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.EventName is not { } name || e.Payload is not { } payload || e.PayloadNames is not { } names)
            {
                return;
            }

            object? Of(string field) => names.IndexOf(field) is var at and >= 0 ? payload[at] : null;
            var when = _startedMs + (e.TimeStamp.ToUniversalTime() - _startedUtc).TotalMilliseconds;

            if (name.StartsWith("GCStart", StringComparison.Ordinal))
            {
                Event($"gc start gen{Of("Depth")} reason {Of("Reason")} type {Of("Type")}", when);
            }
            else if (name.StartsWith("GCEnd", StringComparison.Ordinal))
            {
                Event($"gc end gen{Of("Depth")}", when);
            }
            else if (name.StartsWith("GCAllocationTick", StringComparison.Ordinal))
            {
                Event($"alloc {Of("AllocationKind")} {Of("TypeName")}", when);
            }
        }
    }
}
