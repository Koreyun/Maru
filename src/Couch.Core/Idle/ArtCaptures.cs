namespace Couch.Core.Idle;

/// <summary>One of the person's own screenshots of a game (Steam, Xbox Game Bar, NVIDIA), with when it was taken.</summary>
public sealed record ArtCapture(string Game, string Path, DateTime TakenUtc);

/// <summary>A capture chosen for the screensaver, and its caption.</summary>
public sealed record ArtCapturePick(ArtCapture Capture, string Caption, bool OnThisDay);

/// <summary>
/// Your own captures in the screensaver: among the library's art,
/// a few of the person's own screenshots, and first of all one taken on this day in an earlier year
/// ("On this day in 2024 · Hades"). At most <see cref="PerGame"/> a game (its newest) and
/// <see cref="Most"/> in all, so a game with hundreds never fills the evening. Pure: the shell
/// finds the files (GameCaptures) and decodes only what comes up.
/// </summary>
public static class ArtCaptures
{
    public const int PerGame = 2, Most = 12;

    /// <summary>The "On this day" pick (if any) first, then the rest newest first; captions in sentence case.</summary>
    public static IReadOnlyList<ArtCapturePick> Pick(IEnumerable<ArtCapture> captures, DateTime nowLocal, Func<DateTime, DateTime> toLocal)
    {
        var all = captures.ToList();
        var today = DateOnly.FromDateTime(nowLocal);
        // On this day: the same month and day, an earlier year; the most recent year wins, then the newest that day.
        var onThisDay = all
            .Select(c => (c, local: toLocal(c.TakenUtc)))
            .Where(x => x.local.Year < today.Year && x.local.Month == today.Month && x.local.Day == today.Day)
            .OrderByDescending(x => x.local)
            .Select(x => x.c)
            .FirstOrDefault();
        var picks = new List<ArtCapturePick>();
        if (onThisDay is not null)
            picks.Add(new ArtCapturePick(onThisDay, $"On this day in {toLocal(onThisDay.TakenUtc).Year} · {onThisDay.Game}", true));
        var rest = all.Where(c => !ReferenceEquals(c, onThisDay))
            .GroupBy(c => c.Game, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.OrderByDescending(c => c.TakenUtc).Take(PerGame))
            .OrderByDescending(c => c.TakenUtc)
            .Take(Most - picks.Count);
        picks.AddRange(rest.Select(c => new ArtCapturePick(c, "Your capture · " + c.Game, false)));
        return picks;
    }
}
