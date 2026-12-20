using System.Collections.Generic;
using System.Linq;

namespace Couch.Shell.Pages.Search;

public enum FilterGroup
{
    /// <summary>All, Games, Films, Shows: exactly one is chosen.</summary>
    Kind,
    Installed,
    Favourites,
    /// <summary>One store at a time; choosing it again clears it.</summary>
    Store,
    /// <summary>One genre at a time; choosing it again clears it.</summary>
    Genre,
}

/// <summary>One filter chip: what it says and what it sets.</summary>
public sealed record FilterChip(FilterGroup Group, string Label, string? Value = null)
{
    public bool IsOn(SearchFilter f) => Group switch
    {
        FilterGroup.Kind => Value is null ? f.Kind is null : f.Kind?.ToString() == Value,
        FilterGroup.Installed => f.InstalledOnly,
        FilterGroup.Favourites => f.FavouritesOnly,
        FilterGroup.Store => string.Equals(f.Store, Value, System.StringComparison.OrdinalIgnoreCase),
        FilterGroup.Genre => string.Equals(f.Genre, Value, System.StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// What A does on this chip now, for the hint bar: "Only games", "Only favourites", "Show
    /// all", as the games grid's Favourites chip says it. The search chips said "Select".
    /// </summary>
    public string Hint(SearchFilter f) => Group switch
    {
        FilterGroup.Kind => Value is null ? "Show all" : "Only " + Label.ToLowerInvariant(),
        FilterGroup.Installed or FilterGroup.Favourites => IsOn(f) ? "Show all" : "Only " + Label.ToLowerInvariant(),
        _ => IsOn(f) ? "Show all" : "Only " + Label, // a store or a genre keeps its own capitals
    };

    /// <summary>The filter after pressing this chip.</summary>
    public SearchFilter Press(SearchFilter f) => Group switch
    {
        FilterGroup.Kind => f with { Kind = Value is null ? null : System.Enum.Parse<SearchKind>(Value) },
        FilterGroup.Installed => f with { InstalledOnly = !f.InstalledOnly },
        FilterGroup.Favourites => f with { FavouritesOnly = !f.FavouritesOnly },
        FilterGroup.Store => f with { Store = IsOn(f) ? null : Value },
        FilterGroup.Genre => f with { Genre = IsOn(f) ? null : Value },
        _ => f,
    };
}

/// <summary>
/// The chips the search page offers for this library: kinds only when there is more than one
/// (games and films), Installed only when something is not installed, Favourites only when
/// there are favourites, stores only when there is more than one, genres only when the library
/// has any (Steam's app cache, GOG Galaxy and TMDB supply them; Epic and folder games have none),
/// the most common first.
/// </summary>
public static class SearchFilters
{
    public const int MaxGenres = 4;

    public static IReadOnlyList<FilterChip> For(SearchIndex index)
    {
        var chips = new List<FilterChip>();
        var kinds = index.Kinds;
        if (kinds.Count > 1)
        {
            chips.Add(new(FilterGroup.Kind, "All"));
            foreach (var k in kinds) chips.Add(new(FilterGroup.Kind, KindLabel(k), k.ToString()));
        }
        if (index.HasNotInstalled) chips.Add(new(FilterGroup.Installed, "Installed"));
        if (index.HasFavourites) chips.Add(new(FilterGroup.Favourites, "Favourites"));
        if (index.Stores.Count > 1) chips.AddRange(index.Stores.Select(s => new FilterChip(FilterGroup.Store, s, s)));
        chips.AddRange(index.Genres.Take(MaxGenres).Select(g => new FilterChip(FilterGroup.Genre, g, g)));
        return chips;
    }

    public static string KindLabel(SearchKind k) => k switch
    {
        SearchKind.Game => "Games",
        SearchKind.Film => "Films",
        _ => "Shows",
    };
}
