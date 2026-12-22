using System;
using System.Collections.Generic;
using System.Linq;

namespace Couch.Shell.Pages.Search;

public enum SearchKind
{
    Game,
    Film,
    Show,
}

/// <summary>
/// One thing search can find: a game, a film or a show. Store, installed and favourite are
/// about games (films and shows count as installed, never as favourites). Genres are empty
/// until the library has them; the genre filter only appears when some item has one.
/// Art is the 16:9 image for the result tile (a file path), or null.
/// </summary>
public sealed record SearchItem(
    SearchKind Kind,
    string Id,
    string Title,
    string? Subtitle = null,
    string? Store = null,
    bool Installed = true,
    bool Favourite = false,
    IReadOnlyList<string>? Genres = null,
    string? Art = null,
    int? Year = null)
{
    /// <summary>The 2:3 cover or poster that stands on Search's floor; null: <see cref="Art"/> does, filling the cover.</summary>
    public string? Cover { get; init; }

    /// <summary>The picture Search shows.</summary>
    public string? Picture => string.IsNullOrEmpty(Cover) ? Art : Cover;
}

/// <summary>Which results to show. Null or false means "any".</summary>
public sealed record SearchFilter(
    SearchKind? Kind = null,
    string? Store = null,
    bool InstalledOnly = false,
    bool FavouritesOnly = false,
    string? Genre = null)
{
    public static readonly SearchFilter None = new();

    public bool Allows(SearchItem item) =>
        (Kind is not { } k || item.Kind == k)
        && (Store is null || string.Equals(item.Store, Store, StringComparison.OrdinalIgnoreCase))
        && (!InstalledOnly || item.Installed)
        && (!FavouritesOnly || item.Favourite)
        && (Genre is null || (item.Genres?.Contains(Genre, StringComparer.OrdinalIgnoreCase) ?? false));
}

public sealed record SearchResult(SearchItem Item, SearchMatch? Match);

/// <summary>
/// Everything searchable, folded once. Search ranks by how well the title matched
/// (SearchMatcher), then by title; with nothing typed it lists everything the filters allow,
/// favourites first, then by title. The filter choices offered are only the ones that would
/// find something (no Epic chip without Epic games, no genre chip without genres).
/// </summary>
public sealed class SearchIndex
{
    /// <summary>Most results shown at once; more would not help on a TV.</summary>
    public const int DefaultMax = 60;

    private readonly List<(SearchItem Item, FoldedTitle Title)> _items;

    public SearchIndex(IEnumerable<SearchItem> items)
    {
        _items = [.. items.Select(i => (i, new FoldedTitle(i.Title)))];
    }

    public int Count => _items.Count;

    public IReadOnlyList<SearchKind> Kinds => [.. _items.Select(i => i.Item.Kind).Distinct().Order()];

    public IReadOnlyList<string> Stores => [.. _items.Select(i => i.Item.Store).OfType<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Every genre, the one most items have first (then by name), so the few chips shown are the useful ones.</summary>
    public IReadOnlyList<string> Genres => [.. _items.SelectMany(i => (i.Item.Genres ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.Key)];

    public bool HasFavourites => _items.Any(i => i.Item.Favourite);

    public bool HasNotInstalled => _items.Any(i => !i.Item.Installed);

    public IReadOnlyList<SearchResult> Search(string query, SearchFilter? filter = null, int max = DefaultMax)
    {
        filter ??= SearchFilter.None;
        string q = SearchText.Fold(query);
        var allowed = _items.Where(i => filter.Allows(i.Item));
        if (q.Length == 0)
        {
            return [.. allowed
                .OrderByDescending(i => i.Item.Favourite)
                .ThenBy(i => i.Title.Folded, StringComparer.Ordinal)
                .Take(max)
                .Select(i => new SearchResult(i.Item, null))];
        }
        return [.. allowed
            .Select(i => (i.Item, i.Title, Match: SearchMatcher.Match(q, i.Title)))
            .Where(r => r.Match is not null)
            .OrderBy(r => r.Match!.Value)
            .ThenBy(r => r.Title.Folded, StringComparer.Ordinal)
            .Take(max)
            .Select(r => new SearchResult(r.Item, r.Match))];
    }
}
