using System.Diagnostics;

namespace NameScreening.Pipeline;

/// <summary>
/// Collects per-item durations for one pipeline stage. Each worker owns its own recorder
/// (no locking on the hot path); recorders are merged when the run finishes.
/// </summary>
public sealed class LatencyRecorder
{
    private readonly List<long> _ticks = new(capacity: 1024);

    public void Record(long elapsedTicks) => _ticks.Add(elapsedTicks);

    public static LatencySummary Summarize(string stage, IEnumerable<LatencyRecorder> recorders)
    {
        var all = recorders.SelectMany(r => r._ticks).ToArray();
        if (all.Length == 0)
        {
            return new LatencySummary(stage, 0, 0, 0, 0, 0);
        }

        Array.Sort(all);
        return new LatencySummary(
            stage,
            all.Length,
            ToMicroseconds(Percentile(all, 0.50)),
            ToMicroseconds(Percentile(all, 0.95)),
            ToMicroseconds(Percentile(all, 0.99)),
            ToMicroseconds(all[^1]));
    }

    private static long Percentile(long[] sorted, double p)
    {
        var rank = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }

    private static double ToMicroseconds(long ticks) =>
        Math.Round(ticks * 1_000_000.0 / Stopwatch.Frequency, 1);
}

public sealed record LatencySummary(string Stage, int Count, double P50Us, double P95Us, double P99Us, double MaxUs);
