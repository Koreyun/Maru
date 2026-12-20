using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Couch.Core.Design;

/// <summary>
/// A summary of frame times (or any durations in milliseconds) for the navigation profile
/// (<c>Maru.exe --profile-nav</c>): the percentiles by the nearest-rank rule, the worst, and
/// the frames a 60 Hz screen would have missed. A frame of 40 ms on a 60 Hz budget is one
/// shown frame plus one missed (40 / 16.7 rounds to 2); a frame inside the budget misses none.
/// </summary>
public sealed record FrameStats(int Count, double P50, double P95, double P99, double Max, double Mean, int OverBudget, int Dropped)
{
    /// <summary>One frame at 60 Hz, the budget the profile is judged against (p95 at most this).</summary>
    public const double Budget60Hz = 1000.0 / 60.0;

    public static readonly FrameStats Empty = new(0, 0, 0, 0, 0, 0, 0, 0);

    public static FrameStats Of(IEnumerable<double> milliseconds, double budget = Budget60Hz)
    {
        var sorted = milliseconds.Where(v => v >= 0 && !double.IsNaN(v)).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return Empty;
        int over = 0, dropped = 0;
        foreach (var v in sorted)
        {
            if (v > budget) over++;
            dropped += MissedFrames(v, budget);
        }
        return new FrameStats(sorted.Length, Percentile(sorted, 0.50), Percentile(sorted, 0.95), Percentile(sorted, 0.99),
            sorted[^1], sorted.Average(), over, dropped);
    }

    /// <summary>The frames a screen refreshing every <paramref name="budget"/> ms missed while one frame took <paramref name="ms"/>.</summary>
    public static int MissedFrames(double ms, double budget = Budget60Hz) =>
        ms <= budget ? 0 : Math.Max(0, (int)Math.Round(ms / budget, MidpointRounding.AwayFromZero) - 1);

    /// <summary>The nearest-rank percentile of an ascending array (q from 0 to 1).</summary>
    public static double Percentile(IReadOnlyList<double> ascending, double q)
    {
        if (ascending.Count == 0) return 0;
        int rank = (int)Math.Ceiling(q * ascending.Count);
        return ascending[Math.Clamp(rank - 1, 0, ascending.Count - 1)];
    }

    public override string ToString() => Count == 0
        ? "no frames"
        : string.Create(CultureInfo.InvariantCulture,
            $"n={Count} p50 {P50:0.0} ms, p95 {P95:0.0}, p99 {P99:0.0}, max {Max:0.0}, mean {Mean:0.0}; over 16.7 ms: {OverBudget}, dropped at 60 Hz: {Dropped}");
}
