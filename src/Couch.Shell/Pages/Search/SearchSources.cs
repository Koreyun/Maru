using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Library.Games;
using Couch.Media.Data;

namespace Couch.Shell.Pages.Search;

/// <summary>Turns the game library and the media library into search items.</summary>
public static class SearchSources
{
    /// <summary>Every game that is not hidden. The tile art is the 16:9 hero or header, else the cover.</summary>
    public static IEnumerable<SearchItem> Games(IEnumerable<Game> games) => games.Where(g => !g.IsHidden).Select(Game);

    public static SearchItem Game(Game g) => new(
        SearchKind.Game, g.Id, g.Name,
        Subtitle: StoreName(g.Store) + (g.Installed ? "" : " · not installed"),
        Store: StoreName(g.Store),
        Installed: g.Installed,
        Favourite: g.Favourite,
        Genres: g.Genres,
        Art: Couch.Shell.Pages.Games.GameArt.Shelf(g)) { Cover = Couch.Shell.Pages.Games.GameArt.Cover(g) };

    public static string StoreName(GameStore store) => store switch
    {
        GameStore.Gog => "GOG",
        GameStore.Manual => "Added by hand",
        _ => store.ToString(),
    };

    /// <summary>Films and shows, when the media library exists. Art is the fan art (16:9), else the poster.</summary>
    /// <param name="allows">The profile in use's rule for a certification; null: everything.</param>
    public static IEnumerable<SearchItem> Media(MediaDatabase media, Func<Couch.Core.Browse.AgeRating?, bool>? allows = null)
    {
        allows ??= _ => true;
        return OneFilmPerGroup(media.Films()).Where(f => allows(f.Extras.Certification)).Select(Film)
            .Concat(media.Shows().Where(s => allows(s.Extras.Certification)).Select(Show));
    }

    /// <summary>
    /// One result per film: versions filed under different names (the same TMDB id, or the same
    /// title and year) are one film, as on the Watch pages (Couch.Media FilmVersions.Group).
    /// </summary>
    public static IEnumerable<Film> OneFilmPerGroup(IReadOnlyList<Film> films) =>
        Couch.Media.Versions.FilmVersions.Group(films, f => f.TmdbId, f => f.Title, f => f.Year)
            .Select(g => g.FirstOrDefault(f => f.TmdbId is not null) ?? g[0]);

    public static SearchItem Film(Film f) => new(
        SearchKind.Film, "film:" + f.Id, f.Title,
        Subtitle: f.Year is { } y ? $"Film · {y}" : "Film",
        Genres: f.Genres,
        Art: f.Fanart ?? f.Poster, Year: f.Year) { Cover = f.Poster };

    /// <summary>
    /// Where a film or show result leads: its details page (the ids are "film:12" and "show:3";
    /// a Plex title's are negative, "film:-4821").
    /// Null for a game or an id that is not one of those.
    /// </summary>
    public static Couch.Shell.Pages.Media.MediaTarget? MediaTargetFor(SearchItem item)
    {
        static long? After(string id, string prefix) =>
            id.StartsWith(prefix, System.StringComparison.Ordinal)
            && long.TryParse(id.AsSpan(prefix.Length), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long n) ? n : null;
        return item.Kind switch
        {
            SearchKind.Film when After(item.Id, "film:") is { } id => new Couch.Shell.Pages.Media.OpenFilm(id),
            SearchKind.Show when After(item.Id, "show:") is { } id => new Couch.Shell.Pages.Media.OpenShow(id),
            _ => null,
        };
    }

    /// <summary>
    /// The films and shows of the Plex servers Watch holds (CombinedMediaLibrary), each once: a
    /// title already among <paramref name="local"/> (the media folders: the same name and year for
    /// a film, the same name for a show) or on an earlier server is left out, as on Watch.
    /// </summary>
    public static IEnumerable<SearchItem> Plex(IEnumerable<Couch.Shell.Pages.Media.IMediaLibrary> servers, IEnumerable<SearchItem> local, Func<Couch.Core.Browse.AgeRating?, bool>? allows = null)
    {
        allows ??= _ => true;
        static string Key(string title, int? year) => title.Trim().ToLowerInvariant() + "|" + (year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
        var films = new HashSet<string>(StringComparer.Ordinal);
        var shows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in local)
        {
            if (item.Kind == SearchKind.Film) films.Add(Key(item.Title, item.Year));
            else if (item.Kind == SearchKind.Show) shows.Add(Key(item.Title, null));
        }
        foreach (var server in servers)
        {
            foreach (var f in server.Films())
                if (allows(f.Extras.Certification) && films.Add(Key(f.Title, f.Year))) yield return PlexFilm(f);
            foreach (var s in server.Shows())
                if (allows(s.Extras.Certification) && shows.Add(Key(s.Title, null))) yield return PlexShow(s);
        }
    }

    public static SearchItem PlexFilm(Couch.Shell.Pages.Media.FilmItem f) => new(
        SearchKind.Film, "film:" + f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), f.Title,
        Subtitle: f.Year is { } y ? $"Film · {y} · Plex" : "Film · Plex",
        Genres: f.Genres,
        Art: f.Fanart ?? f.Poster, Year: f.Year) { Cover = f.Poster };

    public static SearchItem PlexShow(Couch.Shell.Pages.Media.ShowItem s) => new(
        SearchKind.Show, "show:" + s.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Title,
        Subtitle: s.Year is { } y ? $"Show · {y} · Plex" : "Show · Plex",
        Genres: s.Genres,
        Art: s.Fanart ?? s.Poster, Year: s.Year) { Cover = s.Poster };

    /// <summary>A Plex server's picture (plex-art://), loaded by the media side, not from a file.</summary>
    public static bool IsPlexArt(string? art) => art?.StartsWith(Couch.Media.Plex.PlexPlayback.ArtScheme + "://", StringComparison.Ordinal) ?? false;

    public static SearchItem Show(Show s) => new(
        SearchKind.Show, "show:" + s.Id, s.Title,
        Subtitle: s.Year is { } y ? $"Show · {y}" : "Show",
        Genres: s.Genres,
        Art: s.Fanart ?? s.Poster, Year: s.Year) { Cover = s.Poster };
}
