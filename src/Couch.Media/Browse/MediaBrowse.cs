using System.Globalization;

namespace Couch.Media.Browse;

/// <summary>How the films and shows grids are ordered (the sort sheet). Saved by name, so never rename.</summary>
public enum MediaSortOrder
{
    /// <summary>A to Z.</summary>
    Name,
    /// <summary>Newest in the library first (a show: its newest episode file).</summary>
    RecentlyAdded,
    /// <summary>Newest release first; no year last.</summary>
    Year,
    /// <summary>IMDb's score, highest first; titles without one last.</summary>
    Rating,
    /// <summary>Watched most recently first (a show: its latest episode); never watched last, A to Z (setting MoreMediaSortOrders).</summary>
    RecentlyWatched,
    /// <summary>Shortest first; length unknown last (films; setting MoreMediaSortOrders).</summary>
    Length,
}

/// <summary>
/// Which films or shows a grid shows: everything, only what is not watched yet, one genre, and
/// (films) one of the Watch space's own collections (<see cref="WatchCollections"/>).
/// </summary>
public sealed record MediaFilter
{
    public bool UnwatchedOnly { get; init; }

    public string? Genre { get; init; }

    /// <summary>Only films not watched yet that run under 2 hours.</summary>
    public bool UnderTwoHours { get; init; }

    /// <summary>Only films in one of TMDB's collections (Film series).</summary>
    public bool SeriesOnly { get; init; }

    /// <summary>Only films from one decade (1980 for the 1980s).</summary>
    public int? Decade { get; init; }

    public int Narrowing => (UnwatchedOnly ? 1 : 0) + (Genre is null ? 0 : 1) + (UnderTwoHours ? 1 : 0) + (SeriesOnly ? 1 : 0) + (Decade is null ? 0 : 1);
}

/// <summary>A sort and a filter for a films or shows grid. <see cref="Encode"/> is what views.json keeps.</summary>
public sealed record MediaView(MediaSortOrder Sort, MediaFilter Filter)
{
    public static readonly MediaView Default = new(MediaSortOrder.Name, new MediaFilter());

    /// <summary>The names ViewMemory keeps the two grids' choices under.</summary>
    public const string FilmsKey = "films", ShowsKey = "shows";

    public string Encode()
    {
        var parts = new List<string> { "sort=" + Sort, "unwatched=" + (Filter.UnwatchedOnly ? "1" : "0") };
        if (Filter.Genre is { } genre) parts.Add("genre=" + Uri.EscapeDataString(genre));
        if (Filter.UnderTwoHours) parts.Add("short=1");
        if (Filter.SeriesOnly) parts.Add("series=1");
        if (Filter.Decade is { } decade) parts.Add("decade=" + decade.ToString(CultureInfo.InvariantCulture));
        return string.Join(';', parts);
    }

    public static MediaView Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Default;
        var sort = Default.Sort;
        var filter = new MediaFilter();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq], value = part[(eq + 1)..];
            switch (key)
            {
                case "sort" when Enum.TryParse<MediaSortOrder>(value, out var s) && Enum.IsDefined(s): sort = s; break;
                case "unwatched": filter = filter with { UnwatchedOnly = value == "1" }; break;
                case "genre" when value.Length > 0: filter = filter with { Genre = Uri.UnescapeDataString(value) }; break;
                case "short": filter = filter with { UnderTwoHours = value == "1" }; break;
                case "series": filter = filter with { SeriesOnly = value == "1" }; break;
                case "decade" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int d) && d % 10 == 0: filter = filter with { Decade = d }; break;
            }
        }
        return new MediaView(sort, filter);
    }
}

/// <summary>What sorting and filtering need to know about one film or show.</summary>
public sealed record MediaFacts(string Title, DateTime AddedUtc, int? Year, double? Rating, bool Watched, IReadOnlyList<string> Genres)
{
    /// <summary>Stopped part-way (not "unwatched" for Under 2 hours).</summary>
    public bool Started { get; init; }

    /// <summary>How long it runs: the length once played, else TMDB's runtime; null when unknown.</summary>
    public double? Minutes { get; init; }

    /// <summary>TMDB's collection (Film series): its id and name, or null.</summary>
    public int? SeriesId { get; init; }

    public string? SeriesName { get; init; }

    /// <summary>When it was last played (a show: its latest episode); null when never.</summary>
    public DateTime? LastWatchedUtc { get; init; }
}

/// <summary>The films and shows grids' sort and filter. Pure, over any item the caller can describe with <see cref="MediaFacts"/>.</summary>
public static class MediaBrowse
{
    public static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true);

    public static IReadOnlyList<T> Apply<T>(IEnumerable<T> items, MediaView view, Func<T, MediaFacts> facts)
    {
        var withFacts = items.Select(i => (Item: i, Facts: facts(i)));
        if (view.Filter.UnwatchedOnly) withFacts = withFacts.Where(x => !x.Facts.Watched);
        if (view.Filter.Genre is { } genre) withFacts = withFacts.Where(x => x.Facts.Genres.Contains(genre, StringComparer.OrdinalIgnoreCase));
        if (view.Filter.UnderTwoHours) withFacts = withFacts.Where(x => WatchCollections.IsUnderTwoHours(x.Facts));
        if (view.Filter.SeriesOnly) withFacts = withFacts.Where(x => x.Facts.SeriesId is not null);
        if (view.Filter.Decade is { } decade) withFacts = withFacts.Where(x => WatchCollections.Decade(x.Facts.Year) == decade);
        var ordered = view.Sort switch
        {
            MediaSortOrder.RecentlyAdded => withFacts.OrderByDescending(x => x.Facts.AddedUtc).ThenBy(x => x.Facts.Title, NameOrder),
            MediaSortOrder.Year => withFacts.OrderBy(x => x.Facts.Year is null ? 1 : 0).ThenByDescending(x => x.Facts.Year).ThenBy(x => x.Facts.Title, NameOrder),
            MediaSortOrder.Rating => withFacts.OrderBy(x => x.Facts.Rating is null ? 1 : 0).ThenByDescending(x => x.Facts.Rating).ThenBy(x => x.Facts.Title, NameOrder),
            MediaSortOrder.RecentlyWatched => withFacts.OrderBy(x => x.Facts.LastWatchedUtc is null ? 1 : 0).ThenByDescending(x => x.Facts.LastWatchedUtc).ThenBy(x => x.Facts.Title, NameOrder),
            MediaSortOrder.Length => withFacts.OrderBy(x => x.Facts.Minutes is null ? 1 : 0).ThenBy(x => x.Facts.Minutes).ThenBy(x => x.Facts.Title, NameOrder),
            _ => withFacts.OrderBy(x => x.Facts.Title, NameOrder).ThenBy(x => x.Facts.Year ?? 0),
        };
        return [.. ordered.Select(x => x.Item)];
    }

    /// <summary>The genres among the items (the Genre filter's choices, the Watch space's genre rows): most items first, then A to Z.</summary>
    public static IReadOnlyList<string> Genres<T>(IEnumerable<T> items, Func<T, MediaFacts> facts) =>
        [.. items.SelectMany(i => facts(i).Genres.Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, NameOrder)
            .Select(g => g.Key)];
}
