using System.Numerics;

namespace Couch.Media.Intros;

/// <summary>One episode's prints, with the intro its own chapters mark (if any) for the others to line up on.</summary>
public sealed record IntroPrints(long FileId, ushort[] Prints, IntroSpan? Marked = null);

/// <summary>An intro: from <see cref="Start"/> to <see cref="End"/> in its episode.</summary>
public sealed record IntroSpan(TimeSpan Start, TimeSpan End)
{
    public TimeSpan Length => End - Start;

    public override string ToString() => $"{Start:m\\:ss\\.f} to {End:m\\:ss\\.f}";
}

/// <summary>Sound two episodes share: prints <see cref="From"/> to <see cref="To"/> of the first are prints From + <see cref="Shift"/> on of the second.</summary>
public sealed record SharedRun(int From, int To, int Shift)
{
    public int Length => To - From;
}

/// <summary>What the matcher found for an episode, and how sure it is.</summary>
public sealed record IntroFound(IntroSpan Span, int Agreeing, int Compared, bool LinedUpOnChapters);

/// <summary>The matcher's named values.</summary>
public sealed record IntroMatchRules
{
    /// <summary>Shorter shared sound is a jingle or a logo, not an opening.</summary>
    public TimeSpan MinimumLength { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Longer shared sound is not an opening (a long recap, the same episode twice).</summary>
    public TimeSpan MaximumLength { get; init; } = TimeSpan.FromSeconds(150);

    /// <summary>Two prints are the same sound when no more than this many of their 16 bits differ (unrelated sound differs in about 8).</summary>
    public int MaxBitErrors { get; init; } = 5;

    /// <summary>Over any 3 s of a shared run at least this share of prints must match (music under a line of dialogue still counts).</summary>
    public double MinimumDensity { get; init; } = 0.4;

    /// <summary>
    /// How many other episodes must share the same stretch (fewer when the season has fewer).
    /// One is not enough: an episode's recap shares sound with the episode before it.
    /// </summary>
    public int MinimumAgreeing { get; init; } = 2;

    public static readonly IntroMatchRules Default = new();
}

/// <summary>
/// Finds an episode's opening by the sound it shares with the other episodes of its season, as
/// Jellyfin's intro skipper (GPL-3.0) and Plex do: two episodes' prints are lined up by the
/// offset most of their equal prints agree on, and the longest stretch where they stay alike
/// (15 s to 2.5 min) is the sound they share. A stretch that at least two other episodes share
/// with this one is its opening. When another episode marks its intro with a chapter, the
/// chapter's edges are carried over through the line-up, so the skip lands where the release
/// says the intro ends. Pure, so it is tested on its own (IntroMatcherTests).
/// </summary>
public static class IntroMatcher
{
    private const int ShiftsTried = 8;
    private const int PositionsPerPrint = 20;
    private static readonly int DensityWindow = (int)Math.Round(3 * IntroFingerprint.PrintsPerSecond);

    /// <summary>The longest stretch of sound <paramref name="a"/> and <paramref name="b"/> share within the rules' lengths, or null.</summary>
    public static SharedRun? Shared(ushort[] a, ushort[] b, IntroMatchRules? rules = null)
    {
        var r = rules ?? IntroMatchRules.Default;
        int min = IntroFingerprint.PrintAt(r.MinimumLength), max = IntroFingerprint.PrintAt(r.MaximumLength);
        if (a.Length < min || b.Length < min) return null;

        // Where each print falls in b; then every equal print votes for the offset between them.
        var positions = new Dictionary<ushort, List<int>>();
        for (int j = 0; j < b.Length; j++)
        {
            if (b[j] == 0) continue; // silence prints alike everywhere
            if (!positions.TryGetValue(b[j], out var list)) positions[b[j]] = list = [];
            if (list.Count < PositionsPerPrint) list.Add(j);
        }
        var votes = new Dictionary<int, int>();
        for (int i = 0; i < a.Length; i++)
            if (a[i] != 0 && positions.TryGetValue(a[i], out var list))
                foreach (int j in list) votes[j - i] = votes.GetValueOrDefault(j - i) + 1;

        SharedRun? best = null;
        var tried = new List<int>();
        foreach (int shift in votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).Select(v => v.Key))
        {
            if (tried.Count >= ShiftsTried) break;
            if (tried.Any(t => Math.Abs(t - shift) <= 2)) continue;
            tried.Add(shift);
            if (Longest(a, b, shift, r, min, max) is { } run && (best is null || run.Length > best.Length)) best = run;
        }
        return best;
    }

    /// <summary>The longest dense stretch of alike prints with b lined up <paramref name="shift"/> prints later.</summary>
    private static SharedRun? Longest(ushort[] a, ushort[] b, int shift, IntroMatchRules r, int min, int max)
    {
        int from = Math.Max(0, -shift), to = Math.Min(a.Length, b.Length - shift);
        int n = to - from;
        if (n < min) return null;
        var alike = new bool[n];
        for (int k = 0; k < n; k++) alike[k] = BitOperations.PopCount((uint)(a[from + k] ^ b[from + k + shift])) <= r.MaxBitErrors;

        // A centred moving share of alike prints; the longest run where it stays dense.
        var sum = new int[n + 1];
        for (int k = 0; k < n; k++) sum[k + 1] = sum[k] + (alike[k] ? 1 : 0);
        int half = DensityWindow / 2, bestStart = 0, bestLength = 0, runStart = -1;
        for (int k = 0; k < n; k++)
        {
            int lo = Math.Max(0, k - half), hi = Math.Min(n, k - half + DensityWindow);
            bool dense = sum[hi] - sum[lo] >= r.MinimumDensity * DensityWindow;
            if (dense)
            {
                if (runStart < 0) runStart = k;
                if (k - runStart + 1 > bestLength) (bestStart, bestLength) = (runStart, k - runStart + 1);
            }
            else runStart = -1;
        }
        if (bestLength == 0) return null;
        // The smoothing reaches past the edges: trim to the first and last alike print.
        int s = bestStart, e = bestStart + bestLength - 1;
        while (s < e && !alike[s]) s++;
        while (e > s && !alike[e]) e--;
        int length = e - s + 1;
        if (length < min || length > max) return null;
        return new SharedRun(from + s, from + e + 1, shift);
    }

    /// <summary>
    /// The opening of <paramref name="episode"/>, from what it shares with <paramref name="others"/>
    /// (the rest of its season): the stretch the most of them share, if at least
    /// <see cref="IntroMatchRules.MinimumAgreeing"/> do (or all of them, in a season of two or three).
    /// </summary>
    public static IntroFound? Find(IntroPrints episode, IReadOnlyList<IntroPrints> others, IntroMatchRules? rules = null)
    {
        var r = rules ?? IntroMatchRules.Default;
        var candidates = new List<(IntroSpan Span, bool OnChapter)>();
        foreach (var other in others)
        {
            if (other.FileId == episode.FileId || Shared(episode.Prints, other.Prints, r) is not { } run) continue;
            var start = IntroFingerprint.TimeOf(run.From);
            var end = IntroFingerprint.TimeOf(run.To);
            var span = new IntroSpan(start, end);
            bool onChapter = false;
            // The other episode marks its intro: carry its edges over, inside the shared sound.
            if (other.Marked is { } marked)
            {
                var offset = IntroFingerprint.TimeOf(run.Shift);
                var carried = new IntroSpan(Max(start, marked.Start - offset), Min(end, marked.End - offset));
                if (carried.Length >= r.MinimumLength * 0.66) { span = carried; onChapter = true; }
            }
            candidates.Add((span, onChapter));
        }
        int compared = others.Count(o => o.FileId != episode.FileId);
        int needed = Math.Max(1, Math.Min(r.MinimumAgreeing, compared));

        // The stretch most of them agree on (half of the shorter overlapping counts as the same).
        List<(IntroSpan Span, bool OnChapter)>? bestGroup = null;
        foreach (var c in candidates)
        {
            var group = candidates.Where(o => Overlap(o.Span, c.Span) >= 0.5 * Math.Min(o.Span.Length.TotalSeconds, c.Span.Length.TotalSeconds)).ToList();
            if (bestGroup is null || group.Count > bestGroup.Count) bestGroup = group;
        }
        if (bestGroup is null || bestGroup.Count < needed) return null;
        var chosen = bestGroup.Any(g => g.OnChapter) ? bestGroup.Where(g => g.OnChapter).ToList() : bestGroup;
        var found = new IntroSpan(Median(chosen.Select(g => g.Span.Start)), Median(chosen.Select(g => g.Span.End)));
        if (found.Length < r.MinimumLength * 0.66) return null;
        return new IntroFound(found, bestGroup.Count, compared, chosen[0].OnChapter);
    }

    private static double Overlap(IntroSpan a, IntroSpan b) => Math.Max(0, (Min(a.End, b.End) - Max(a.Start, b.Start)).TotalSeconds);

    private static TimeSpan Median(IEnumerable<TimeSpan> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
