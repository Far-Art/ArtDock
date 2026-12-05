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
/// under the pointer and the item the wave is held for (<see cref="Wave"/>). And a line for each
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

        Pending.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"{timeMs:F2}\t{deltaMs:F2}\t{amplitude:F5}\t{target:F0}\t{barLeft:F2}\t{barWidth:F2}\t{workMs:F3}\t{renderMs:F3}"
            + $"\t{Number(wave.Centre)}\t{wave.Lag:F2}\t{wave.Driver}\t{Number(wave.Pointer)}\t{wave.Hovered}\t{wave.HeldFor ?? "-"}\t{Number(wave.Steady)}\t{Now:F2}\n"));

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

        Pending.Append(string.Create(CultureInfo.InvariantCulture, $"# {what}\t{Now:F2}\n"));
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
        if (Path is null || Pending.Length == 0)
        {
            return;
        }

        try
        {
            File.AppendAllText(Path, Pending.ToString());
        }
        catch (IOException)
        {
        }

        Pending.Clear();
    }
}
