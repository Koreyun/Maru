using System.Globalization;

namespace Couch.Media.Browse;

/// <summary>
/// The collections the Watch space makes by itself: Under 2 hours
/// (films not watched yet that run under <see cref="ShortMinutes"/>), Film series (TMDB's
/// collections) and By decade. Each row needs at least <see cref="MinimumTitles"/> films, else
/// it is left out (the Films grid's Collection chip still offers it). Pure, over anything the
/// caller describes with <see cref="MediaFacts"/>, so the rules are tested without a window.
/// </summary>
public static class WatchCollections
{
    /// <summary>The fewest films a row needs.</summary>
    public const int MinimumTitles = 3;

    /// <summary>Under 2 hours: shorter than this many minutes.</summary>
    public const int ShortMinutes = 120;

    /// <summary>At most this many decade rows, newest first (the chip has every decade).</summary>
    public const int MaxDecadeRows = 4;

    /// <summary>"Under 2 hours".</summary>
    public const string UnderTwoHoursName = "Under 2 hours";

    /// <summary>"Film series": the chip's name for every film in a TMDB collection.</summary>
    public const string SeriesName = "Film series";

    /// <summary>Not watched yet (nor started) and known to run under <see cref="ShortMinutes"/>.</summary>
    public static bool IsUnderTwoHours(MediaFacts f) => !f.Watched && !f.Started && f.Minutes is { } m && m > 0 && m < ShortMinutes;

    /// <summary>The decade a year is in (1987 is 1980), or null without a year.</summary>
    public static int? Decade(int? year) => year is { } y ? y - (((y % 10) + 10) % 10) : null;

    /// <summary>"1980s".</summary>
    public static string DecadeName(int decade) => decade.ToString(CultureInfo.InvariantCulture) + "s";

    /// <summary>A decade row's title: "From the 1980s".</summary>
    public static string DecadeRow(int decade) => "From the " + DecadeName(decade);

    /// <summary>Under 2 hours: shortest first, then A to Z.</summary>
    public static IReadOnlyList<T> UnderTwoHours<T>(IEnumerable<T> films, Func<T, MediaFacts> facts) =>
        [.. films.Select(f => (Item: f, Facts: facts(f))).Where(x => IsUnderTwoHours(x.Facts))
            .OrderBy(x => x.Facts.Minutes).ThenBy(x => x.Facts.Title, MediaBrowse.NameOrder).Select(x => x.Item)];

    /// <summary>TMDB's collections with at least <see cref="MinimumTitles"/> films here, A to Z; each in release order.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<T> Films)> Series<T>(IEnumerable<T> films, Func<T, MediaFacts> facts) =>
        [.. films.Select(f => (Item: f, Facts: facts(f))).Where(x => x.Facts.SeriesId is not null && x.Facts.SeriesName is not null)
            .GroupBy(x => x.Facts.SeriesId!.Value)
            .Where(g => g.Count() >= MinimumTitles)
            .Select(g => (Name: g.First().Facts.SeriesName!, Films: (IReadOnlyList<T>)[.. g.OrderBy(x => x.Facts.Year ?? int.MaxValue).ThenBy(x => x.Facts.Title, MediaBrowse.NameOrder).Select(x => x.Item)]))
            .OrderBy(s => s.Name, MediaBrowse.NameOrder)];

    /// <summary>The decades with at least <see cref="MinimumTitles"/> films, newest first; each A to Z.</summary>
    public static IReadOnlyList<(int Decade, IReadOnlyList<T> Films)> Decades<T>(IEnumerable<T> films, Func<T, MediaFacts> facts, int minimum = MinimumTitles) =>
        [.. films.Select(f => (Item: f, Facts: facts(f))).Where(x => Decade(x.Facts.Year) is not null)
            .GroupBy(x => Decade(x.Facts.Year)!.Value)
            .Where(g => g.Count() >= minimum)
            .OrderByDescending(g => g.Key)
            .Select(g => (g.Key, (IReadOnlyList<T>)[.. g.OrderBy(x => x.Facts.Title, MediaBrowse.NameOrder).Select(x => x.Item)]))];
}
