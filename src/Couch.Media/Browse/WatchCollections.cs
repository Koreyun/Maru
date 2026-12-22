using System.Globalization;

namespace Couch.Media.Browse;

/// <summary>
/// The filters Watch's Films has of its own: Under 2 hours (not watched yet, and runs under
/// <see cref="ShortMinutes"/>), Film series (in one of TMDB's collections) and the decades. Pure, over
/// anything the caller describes with <see cref="MediaFacts"/>, so the rules are tested without a window.
/// </summary>
public static class WatchCollections
{
    /// <summary>Under 2 hours: shorter than this many minutes.</summary>
    public const int ShortMinutes = 120;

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

    /// <summary>The decades among the films, newest first.</summary>
    public static IReadOnlyList<int> Decades<T>(IEnumerable<T> films, Func<T, MediaFacts> facts) =>
        [.. films.Select(f => Decade(facts(f).Year)).OfType<int>().Distinct().OrderDescending()];
}
