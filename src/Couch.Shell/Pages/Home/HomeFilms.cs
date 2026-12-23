using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Couch.Shell.Pages.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// A film, show or episode on the home screen: its wide art (the fanart, else the poster,
/// cropped to fill), what the shelf says while it is focused, and where it leads.
/// </summary>
public sealed record HomeFilm(long Id, string Title, string? Subtitle, string Details, string? Art)
{
    /// <summary>The poster (a cover on Home's floor), or null: its wide art cropped.</summary>
    public string? Poster { get; init; }

    /// <summary>The tile's tag ("film:12", "show:3", "episode:40"): unique on the page, so focus finds it again.</summary>
    public string Key { get; init; } = "film:" + Id;

    public string? Description { get; init; }

    /// <summary>The certification's badge ("12A", "PG-13"), or null.</summary>
    public string? Rating { get; init; }

    /// <summary>The title's logo (TMDB, visual upgrade 3), or null.</summary>
    public string? Logo { get; init; }

    /// <summary>How far it was watched (Continue watching), or null.</summary>
    public double? Progress { get; init; }

    /// <summary>What A does (a Media page's target: open the film or show, or play on).</summary>
    public object? Target { get; init; }

    /// <summary>Plays on rather than opening a page (the A hint says Play).</summary>
    public bool Plays { get; init; }

    /// <summary>In the Continue row: when it was last played and what "Remove from Continue" puts aside; null elsewhere.</summary>
    public Couch.Core.Browse.ContinueCandidate? About { get; init; }

    /// <summary>X, Details: the film's or show's page (a Media page's target), or null.</summary>
    public object? DetailsTarget { get; init; }

    /// <summary>X, Play from start (a Media page's target), or null when A already plays it from there.</summary>
    public object? FromStartTarget { get; init; }

    /// <summary>X, Mark as watched: what it marks (a Media page's target), or null when there is nothing to mark.</summary>
    public object? WatchTarget { get; init; }
}

/// <summary>
/// The Watch rows Home shows, from the media library: Continue watching and Recently added to
/// Watch. Null (or nothing in them) and the rows are left out, as every empty row is.
/// </summary>
public interface IHomeFilms
{
    /// <summary>Films stopped part-way and the next episode of shows you started, most recent first, each with its <see cref="HomeFilm.About"/>.</summary>
    IReadOnlyList<HomeFilm> ContinueWatching();

    /// <summary>Films and shows newest in the library first.</summary>
    IReadOnlyList<HomeFilm> RecentlyAdded();

    /// <summary>Your watchlist, newest first (watched films left out); empty where there is none.</summary>
    IReadOnlyList<HomeFilm> Watchlist() => [];

    /// <summary>
    /// The same rows from one read of the library: Home asks for Continue, Recently added and the
    /// watchlist in one build, and each read of the shows reads every season and episode.
    /// </summary>
    IHomeFilms Snapshot() => this;

    /// <summary>A pressed: the film's or show's page, or play on.</summary>
    void Open(HomeFilm item);

    /// <summary>See all: the Watch space.</summary>
    void OpenSpace();

    /// <summary>X, Details: the film's or the show's page.</summary>
    void OpenDetails(HomeFilm item);

    /// <summary>X, Mark as watched: the film (the version A plays) or the episode.</summary>
    void MarkWatched(HomeFilm item);

    /// <summary>Loads the art once the tile comes near the screen.</summary>
    void LoadArt(HomeFilm film, Control tile, Action<IImage?> set);

    /// <summary>Loads the art at the shelf's size, now.</summary>
    void LoadShelfArt(HomeFilm film, Action<IImage?> set);

    /// <summary>The film's logo for the shelf (visual upgrade 3); nothing when it has none.</summary>
    void LoadShelfLogo(HomeFilm film, Action<IImage?> set) { }

    /// <summary>One of its pictures could not be loaded when it was last asked for.</summary>
    bool ArtFailed(HomeFilm film) => false;
}

/// <summary>The media library's rows for the home screen (MediaShell: the Watch space's own data and rules).</summary>
public sealed class MediaHomeFilms(MediaShell shell, Action openSpace) : IHomeFilms
{
    // Set on a snapshot: the films and shows as read once for one Home build.
    private IReadOnlyList<FilmItem>? _films;
    private IReadOnlyList<ShowItem>? _shows;
    private IReadOnlyList<FilmItem> Films => _films ?? shell.Library.Films();
    private IReadOnlyList<ShowItem> Shows => _shows ?? shell.Library.Shows();

    public IHomeFilms Snapshot() => new MediaHomeFilms(shell, openSpace) { _films = shell.Library.Films(), _shows = shell.Library.Shows() };

    public IReadOnlyList<HomeFilm> ContinueWatching() =>
        [.. WatchRows.Continuing(Films, Shows, shell.Rules)
            .Select(ToHome)];

    public IReadOnlyList<HomeFilm> RecentlyAdded() =>
        [.. WatchRows.RecentlyAdded(Films, Shows).Select(ToHome)];

    public IReadOnlyList<HomeFilm> Watchlist() =>
        [.. WatchRows.Watchlist(shell.Library.Watchlist(), Films, Shows).Select(ToHome)];

    public void Open(HomeFilm item)
    {
        if (item.Target is MediaTarget target) MediaNavigation.Go(shell, target);
    }

    public void OpenSpace() => openSpace();

    public void OpenDetails(HomeFilm item)
    {
        if (item.DetailsTarget is MediaTarget target) MediaNavigation.Go(shell, target);
    }

    public void MarkWatched(HomeFilm item)
    {
        if (item.WatchTarget is not SetWatched w) return;
        shell.Log.Information("{Line:l}", $"home: {item.Key} {w}");
        MediaNavigation.Go(shell, w);
    }

    public void LoadArt(HomeFilm film, Control tile, Action<IImage?> set) => shell.Artwork.Lazy(tile, film.Poster ?? film.Art, T.Floor.Home.FocusWidth, set);

    public void LoadShelfArt(HomeFilm film, Action<IImage?> set) => shell.Artwork.Now(film.Art, T.ReferenceWidth, set);

    public void LoadShelfLogo(HomeFilm film, Action<IImage?> set)
    {
        if (film.Logo is { } logo) shell.Artwork.Now(logo, T.Floor.HomeLogoWidth, set);
    }

    public bool ArtFailed(HomeFilm film) =>
        shell.Artwork.Failed(film.Poster) || shell.Artwork.Failed(film.Art) || shell.Artwork.Failed(film.Logo);

    /// <summary>A tile of Home's Continue row, with what its X options need.</summary>
    internal static HomeFilm ToHome(ContinueTile c) => ToHome(c.Tile) with
    {
        About = c.About, DetailsTarget = c.Details, WatchTarget = c.MarkWatched, FromStartTarget = c.FromStart,
    };

    internal static HomeFilm ToHome(MediaTileItem t) => new(t.Id, t.Title, t.Subtitle, t.HeroDetails ?? "", t.Backdrop ?? t.Art)
    {
        Key = t.Kind.ToString().ToLowerInvariant() + ":" + t.Id,
        Poster = t.Poster ?? t.Art,
        Description = t.HeroOverview,
        Rating = t.HeroRating,
        Logo = t.HeroLogo,
        Progress = t.Progress,
        Target = t.Target,
        Plays = t.Target is Play,
    };
}
