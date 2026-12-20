namespace Couch.Core.Browse;

/// <summary>
/// A game on the person's store wishlist, with what the store says about its release.
/// </summary>
/// <param name="ReleaseUtc">The store's release date, or null when it gives none.</param>
/// <param name="ComingSoon">Not out yet, by the store's own word.</param>
/// <param name="ExactDate">The store knows the day (not only "2027" or "Q1 2027"); a game already out counts as exact.</param>
/// <param name="PosterUrl">The tall library picture (600x900), or null.</param>
/// <param name="WideUrl">The wide store picture (the 616x353 capsule, else the header), or null.</param>
public sealed record WishlistGame(string AppId, string Name, DateTime? ReleaseUtc, bool ComingSoon, bool ExactDate, string? PosterUrl = null, string? WideUrl = null);

/// <summary>A wishlist game out this week, the day it comes out (local) and the words under it ("Out Friday").</summary>
public sealed record OutThisWeekPick(WishlistGame Game, DateOnly Day, string When);

/// <summary>
/// "Out this week" from the wishlist: the games the
/// person wished for that came out in the last <see cref="DaysEachWay"/> days or come out in the
/// next ones. Only a day the store knows counts: "2027" or "Coming soon" is never "this week".
/// What is out comes first (newest first), then what is coming (soonest first); at most
/// <see cref="Most"/>. Empty means the row is hidden. Pure: the store is read elsewhere.
/// </summary>
public static class OutThisWeek
{
    /// <summary>Days either side of today that count (today and six more each way: one week).</summary>
    public const int DaysEachWay = 6;

    public const int Most = 10;

    /// <summary>
    /// The row's games. A game's day is the store's UTC date: Steam keeps a release day as a time
    /// near midnight UTC, so turned into local time it would be a day early west of Greenwich.
    /// Today is the local date.
    /// </summary>
    public static IReadOnlyList<OutThisWeekPick> Pick(IEnumerable<WishlistGame> wishlist, DateTime nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal);
        var picks = new List<OutThisWeekPick>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in wishlist)
        {
            if (g.ReleaseUtc is not { } release || !seen.Add(g.AppId)) continue;
            if (g.ComingSoon && !g.ExactDate) continue; // only a year, a quarter or a month: no day to count from
            var day = DateOnly.FromDateTime(release.Kind == DateTimeKind.Local ? release.ToUniversalTime() : release);
            int diff = day.DayNumber - today.DayNumber;
            if (Math.Abs(diff) > DaysEachWay) continue;
            if (g.ComingSoon && diff < 0) continue; // its day passed and it is still not out: delayed, not this week's
            picks.Add(new OutThisWeekPick(g, day, When(diff, day)));
        }
        return [.. picks
            .OrderBy(p => p.Day > today ? 1 : 0)
            .ThenBy(p => p.Day > today ? p.Day.DayNumber : -p.Day.DayNumber)
            .ThenBy(p => p.Game.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Most)];
    }

    /// <summary>The words under a game: "Out today", "Out tomorrow", "Out Friday", "Out since yesterday", "Out since Tuesday".</summary>
    public static string When(int daysFromToday, DateOnly day) => daysFromToday switch
    {
        0 => "Out today",
        1 => "Out tomorrow",
        -1 => "Out since yesterday",
        > 1 => "Out " + day.DayOfWeek,
        _ => "Out since " + day.DayOfWeek,
    };
}
