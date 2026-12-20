using System.Globalization;

namespace Couch.Core.Stats;

/// <summary>What was played or watched.</summary>
public enum PlayKind { Game, Film, Episode }

/// <summary>
/// One recorded session: a game Maru launched (library.db's plays, from the exit tracker) or a
/// stretch of a film or an episode (media.db's watch_history, from the player's saves).
/// </summary>
public sealed record PlayRecord(PlayKind Kind, string ItemId, string Title, DateTime StartUtc, TimeSpan Duration)
{
    /// <summary>A film or an episode watched to its end in this session.</summary>
    public bool Finished { get; init; }

    /// <summary>A picture for the recap (a game's hero, a film's backdrop), or null.</summary>
    public string? Art { get; init; }

    public DateTime EndUtc => StartUtc + Duration;
}

/// <summary>
/// Sessions of the same thing close together, as one: a game started again after a crash, a
/// film paused for dinner, the player's saves along a film. <see cref="Played"/> is the time
/// actually played (the gaps are not counted); <see cref="StartUtc"/> to <see cref="EndUtc"/> is
/// the wall-clock span it covers.
/// </summary>
public sealed record PlaySitting(PlayKind Kind, string ItemId, string Title, DateTime StartUtc, DateTime EndUtc, TimeSpan Played, int Parts)
{
    public bool Finished { get; init; }
    public string? Art { get; init; }
}

/// <summary>A game (or film) and how long it was played in a period.</summary>
public sealed record TopItem(string ItemId, string Title, TimeSpan Played, string? Art);

/// <summary>One month's bar: its short name and the time played in it.</summary>
public sealed record MonthBar(int Month, string Label, TimeSpan Played, bool IsCurrent);

/// <summary>A period's numbers (this week, this year).</summary>
public sealed record PeriodSummary(string Name, DateTime FromUtc, DateTime ToUtc)
{
    public TimeSpan Total => Games + Watching;
    public TimeSpan Games { get; init; }
    public TimeSpan Watching { get; init; }
    public IReadOnlyList<TopItem> TopGames { get; init; } = [];
    public int FilmsWatched { get; init; }
    public int EpisodesWatched { get; init; }
    public PlaySitting? Longest { get; init; }
    public bool IsEmpty => Total <= TimeSpan.Zero;
}

/// <summary>
/// The play stats: this week and this year from the recorded
/// sessions, with the most played games, the films and episodes watched to the end, the longest
/// sitting, and the time per month for the bar chart. Sessions of the same thing less than
/// <see cref="MergeGap"/> apart are one sitting; a sitting that crosses midnight (or a week's,
/// month's or year's end) counts in each period for the share of its time inside it.
/// </summary>
public sealed record PlayStats(PeriodSummary Week, PeriodSummary Year, IReadOnlyList<MonthBar> Months)
{
    /// <summary>Sessions of the same thing closer than this are one sitting.</summary>
    public static readonly TimeSpan MergeGap = TimeSpan.FromMinutes(10);

    /// <summary>How many games "most played" lists.</summary>
    public const int TopCount = 5;

    public static PlayStats Build(IEnumerable<PlayRecord> records, DateTime nowUtc, TimeZoneInfo zone, DayOfWeek firstDay = DayOfWeek.Monday)
    {
        var sittings = Merge(records);
        var local = TimeZoneInfo.ConvertTimeFromUtc(Utc(nowUtc), zone);
        var weekStart = local.Date.AddDays(-(((int)local.DayOfWeek - (int)firstDay + 7) % 7));
        var yearStart = new DateTime(local.Year, 1, 1);
        var week = Summarise("This week", sittings, ToUtc(weekStart, zone), Utc(nowUtc));
        var year = Summarise("This year", sittings, ToUtc(yearStart, zone), Utc(nowUtc));
        var months = Enumerable.Range(1, 12).Select(m =>
        {
            var from = ToUtc(new DateTime(local.Year, m, 1), zone);
            var to = m == 12 ? ToUtc(new DateTime(local.Year + 1, 1, 1), zone) : ToUtc(new DateTime(local.Year, m + 1, 1), zone);
            var played = sittings.Aggregate(TimeSpan.Zero, (sum, s) => sum + Inside(s, from, to));
            return new MonthBar(m, CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m), played, m == local.Month);
        }).ToList();
        return new PlayStats(week, year, months);
    }

    /// <summary>
    /// Sessions of the same thing (kind and id) that overlap or are at most <paramref name="gap"/>
    /// apart become one sitting: the time played is added up (an overlap counted once), the span
    /// runs from the first start to the last end, and it is finished if any part was.
    /// </summary>
    public static IReadOnlyList<PlaySitting> Merge(IEnumerable<PlayRecord> records, TimeSpan? gap = null)
    {
        var maxGap = gap ?? MergeGap;
        var result = new List<PlaySitting>();
        foreach (var group in records.Where(r => r.Duration > TimeSpan.Zero).GroupBy(r => (r.Kind, Id: r.ItemId.ToLowerInvariant())))
        {
            PlaySitting? current = null;
            foreach (var r in group.OrderBy(r => r.StartUtc))
            {
                var start = Utc(r.StartUtc);
                var end = start + r.Duration;
                if (current is not null && start - current.EndUtc <= maxGap)
                {
                    // Only the part past what is already counted (an overlap is counted once).
                    var added = end - (start > current.EndUtc ? start : current.EndUtc);
                    current = current with
                    {
                        EndUtc = end > current.EndUtc ? end : current.EndUtc,
                        Played = current.Played + (added > TimeSpan.Zero ? added : TimeSpan.Zero),
                        Parts = current.Parts + 1,
                        Finished = current.Finished || r.Finished,
                        Art = current.Art ?? r.Art,
                        Title = r.Title,
                    };
                    continue;
                }
                if (current is not null) result.Add(current);
                current = new PlaySitting(r.Kind, r.ItemId, r.Title, start, end, r.Duration, 1) { Finished = r.Finished, Art = r.Art };
            }
            if (current is not null) result.Add(current);
        }
        return result.OrderBy(s => s.StartUtc).ToList();
    }

    /// <summary>
    /// The time of a sitting that falls in [from, to): its share of the span inside the window,
    /// so a session from 23:00 to 01:00 counts an hour on each day (and a merged sitting's gaps
    /// are spread evenly, never counted).
    /// </summary>
    public static TimeSpan Inside(PlaySitting s, DateTime fromUtc, DateTime toUtc)
    {
        var span = s.EndUtc - s.StartUtc;
        var start = s.StartUtc > fromUtc ? s.StartUtc : fromUtc;
        var end = s.EndUtc < toUtc ? s.EndUtc : toUtc;
        if (end <= start) return span <= TimeSpan.Zero && s.StartUtc >= fromUtc && s.StartUtc < toUtc ? s.Played : TimeSpan.Zero;
        if (span <= TimeSpan.Zero) return s.Played;
        return TimeSpan.FromTicks((long)(s.Played.Ticks * ((double)(end - start).Ticks / span.Ticks)));
    }

    public static PeriodSummary Summarise(string name, IReadOnlyList<PlaySitting> sittings, DateTime fromUtc, DateTime toUtc)
    {
        var inside = sittings.Select(s => (Sitting: s, Time: Inside(s, fromUtc, toUtc))).Where(x => x.Time > TimeSpan.Zero).ToList();
        TimeSpan Sum(Func<PlaySitting, bool> which) => inside.Where(x => which(x.Sitting)).Aggregate(TimeSpan.Zero, (a, x) => a + x.Time);
        var top = inside.Where(x => x.Sitting.Kind == PlayKind.Game)
            .GroupBy(x => x.Sitting.ItemId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TopItem(g.Key, g.OrderBy(x => x.Sitting.StartUtc).Last().Sitting.Title, g.Aggregate(TimeSpan.Zero, (a, x) => a + x.Time),
                g.Select(x => x.Sitting.Art).FirstOrDefault(a => a is not null)))
            .OrderByDescending(t => t.Played).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(TopCount).ToList();
        // Watched to the end inside the period: each film or episode once, however often.
        int Finished(PlayKind kind) => sittings.Where(s => s.Kind == kind && s.Finished && s.EndUtc >= fromUtc && s.EndUtc < toUtc)
            .Select(s => s.ItemId.ToLowerInvariant()).Distinct().Count();
        return new PeriodSummary(name, fromUtc, toUtc)
        {
            Games = Sum(s => s.Kind == PlayKind.Game),
            Watching = Sum(s => s.Kind != PlayKind.Game),
            TopGames = top,
            FilmsWatched = Finished(PlayKind.Film),
            EpisodesWatched = Finished(PlayKind.Episode),
            Longest = inside.OrderByDescending(x => x.Sitting.Played).Select(x => x.Sitting).FirstOrDefault(),
        };
    }

    private static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Utc ? t : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    internal static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Where summer time starts at midnight (Chile, Cuba, Lebanon) that day has no 00:00: it starts at 01:00.
        while (zone.IsInvalidTime(t)) t = t.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(t, zone);
    }
}

/// <summary>How the stats say a length of time: "212 h", "3.5 h", "45 min", "0 h".</summary>
public static class PlayTimeText
{
    public static string Hours(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "0 h";
        if (t < TimeSpan.FromHours(1)) return $"{Math.Max(1, (int)t.TotalMinutes)} min";
        if (t < TimeSpan.FromHours(10)) return (Math.Floor(t.TotalHours * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture) + " h";
        return ((int)t.TotalHours).ToString("N0", CultureInfo.InvariantCulture) + " h";
    }

    /// <summary>The number alone, for a big figure with its unit as the label ("212", "3.5", "45").</summary>
    public static (string Number, string Unit) Split(TimeSpan t)
    {
        string text = Hours(t);
        int space = text.LastIndexOf(' ');
        return (text[..space], text[(space + 1)..]);
    }
}
