using Couch.Core.Support;

namespace Couch.Core.Stats;

/// <summary>Which card of the recap.</summary>
public enum RecapCardKind { Hours, TopGame, FirstPlays, Films, Nothing }

/// <summary>
/// One full-screen card of "Your year": a small line over a big figure, what the figure is, and
/// one sentence. <see cref="Art"/> is the picture behind it (the top game's hero, a film's
/// backdrop), or null for the page's own.
/// </summary>
public sealed record RecapCard(RecapCardKind Kind, string Eyebrow, string Big, string Title, string Line, string? Art);

/// <summary>
/// "Your year": a few cards from the year's sessions, offered
/// in December and from the Stats page any time. A card with nothing to say is left out; a year
/// with nothing at all is one card that says so.
/// </summary>
public static class YearRecap
{
    /// <summary>December: the recap is offered by itself (once a year, Stats' own button any time).</summary>
    public static bool InSeason(DateTime nowLocal) => nowLocal.Month == 12;

    /// <summary>The year a recap opened now is about.</summary>
    public static int YearFor(DateTime nowLocal) => nowLocal.Year;

    /// <summary>The cards for <paramref name="year"/> (local time in <paramref name="zone"/>), up to <paramref name="nowUtc"/>.</summary>
    public static IReadOnlyList<RecapCard> Cards(IEnumerable<PlayRecord> records, int year, TimeZoneInfo zone, DateTime nowUtc)
    {
        var all = PlayStats.Merge(records);
        var from = PlayStats.ToUtc(new DateTime(year, 1, 1), zone);
        var yearEnd = PlayStats.ToUtc(new DateTime(year + 1, 1, 1), zone);
        var to = nowUtc < yearEnd ? nowUtc : yearEnd;
        var summary = PlayStats.Summarise($"{year}", all, from, to);
        if (summary.IsEmpty)
            return [new RecapCard(RecapCardKind.Nothing, $"Your {year}", "0 h", "Nothing played yet",
                "Play a game or watch a film, and your year shows here.", null)];

        var cards = new List<RecapCard>();
        var (hours, unit) = PlayTimeText.Split(summary.Total);
        string split = summary.Games > TimeSpan.Zero && summary.Watching > TimeSpan.Zero
            ? $"{PlayTimeText.Hours(summary.Games)} playing, {PlayTimeText.Hours(summary.Watching)} watching."
            : summary.Games > TimeSpan.Zero ? "All of it playing games." : "All of it watching films and shows.";
        cards.Add(new RecapCard(RecapCardKind.Hours, $"Your {year}", hours, unit == "min" ? "minutes on the couch" : "hours on the couch", split,
            summary.TopGames.FirstOrDefault()?.Art ?? Latest(all, from, to)?.Art));

        if (summary.TopGames.FirstOrDefault() is { } top)
        {
            double share = summary.Games > TimeSpan.Zero ? top.Played / summary.Games : 0;
            int sittings = all.Count(s => s.Kind == PlayKind.Game && string.Equals(s.ItemId, top.ItemId, StringComparison.OrdinalIgnoreCase)
                                          && PlayStats.Inside(s, from, to) > TimeSpan.Zero);
            bool only = all.Where(s => s.Kind == PlayKind.Game && PlayStats.Inside(s, from, to) > TimeSpan.Zero)
                .Select(s => s.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
            string line = only ? "The only game you played this year."
                : $"{Math.Min(99, Math.Round(share * 100)):0}% of your game time, over {PlainWords.Count(sittings, "sitting", "sittings")}.";
            cards.Add(new RecapCard(RecapCardKind.TopGame, "Most played", PlayTimeText.Hours(top.Played), top.Title, line, top.Art));
        }

        // Games whose first session in Maru is this year.
        var firsts = all.Where(s => s.Kind == PlayKind.Game)
            .GroupBy(s => s.ItemId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(s => s.StartUtc).First())
            .Where(s => s.StartUtc >= from && s.StartUtc < to)
            .OrderBy(s => s.StartUtc).ToList();
        if (firsts.Count > 0)
            cards.Add(new RecapCard(RecapCardKind.FirstPlays, "New this year", firsts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                firsts.Count == 1 ? "game played for the first time" : "games played for the first time",
                firsts.Count == 1 ? $"{firsts[0].Title}, first played on {Day(firsts[0].StartUtc, zone)}." : "Starting with " + Names(firsts.Select(s => s.Title).Take(3).ToList()) + ".",
                firsts.Select(s => s.Art).FirstOrDefault(a => a is not null)));

        if (summary.FilmsWatched > 0 || summary.EpisodesWatched > 0)
        {
            var finished = all.Where(s => s.Kind != PlayKind.Game && s.Finished && s.EndUtc >= from && s.EndUtc < to).OrderBy(s => s.EndUtc).ToList();
            var lastFilm = finished.LastOrDefault(s => s.Kind == PlayKind.Film);
            bool films = summary.FilmsWatched > 0;
            string big = (films ? summary.FilmsWatched : summary.EpisodesWatched).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string title = films ? (summary.FilmsWatched == 1 ? "film watched" : "films watched") : (summary.EpisodesWatched == 1 ? "episode watched" : "episodes watched");
            string line = !films ? $"The last one: {finished[^1].Title}."
                : summary.EpisodesWatched > 0 ? $"And {PlainWords.Count(summary.EpisodesWatched, "episode", "episodes")}." + (lastFilm is null ? "" : $" The last film: {lastFilm.Title}.")
                : $"The last one: {lastFilm!.Title}.";
            cards.Add(new RecapCard(RecapCardKind.Films, "Watched", big, title, line, (lastFilm ?? finished.LastOrDefault())?.Art));
        }
        return cards;
    }

    private static PlaySitting? Latest(IReadOnlyList<PlaySitting> all, DateTime from, DateTime to) =>
        all.Where(s => s.Art is not null && s.StartUtc >= from && s.StartUtc < to).OrderBy(s => s.StartUtc).LastOrDefault();

    private static string Day(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"A", "A and B", "A, B and C".</summary>
    public static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
    };
}
