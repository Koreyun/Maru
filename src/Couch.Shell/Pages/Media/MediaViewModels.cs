using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Couch.Media.Data;
using Couch.Media.Playback;

namespace Couch.Shell.Pages.Media;

public enum MediaTileKind { Film, Show, Episode, Plex }

/// <summary>Where activating something on a media page leads.</summary>
public abstract record MediaTarget;
public sealed record OpenFilm(long FilmId) : MediaTarget;
public sealed record OpenShow(long ShowId) : MediaTarget;
public sealed record Play(PlayRequest Request) : MediaTarget;
/// <summary>A Plex server's films and shows (its machine id), or Plex's sign-in when null (Pages/Plex).</summary>
public sealed record OpenPlex(string? MachineId) : MediaTarget;
/// <summary>Marks files watched or unwatched by hand, then the page is built again.</summary>
public sealed record SetWatched(IReadOnlyList<long> FileIds, bool Watched) : MediaTarget
{
    public override string ToString() => $"mark {FileIds.Count} file(s) {(Watched ? "watched" : "unwatched")}";
}

/// <summary>Puts a film or show on the watchlist, or takes it off (MediaDatabase.Watchlist), then the page is built again.</summary>
public sealed record SetOnWatchlist(string Kind, long Id, bool On) : MediaTarget
{
    public override string ToString() => $"{(On ? "add" : "take")} {Kind} {Id} {(On ? "to" : "off")} the watchlist";

    /// <summary>The toggle for a film or show that is (or is not) on the watchlist now.</summary>
    public static MediaAction For(string kind, long id, bool onNow) => onNow
        ? new("Remove from watchlist", "IconCheck", false, new SetOnWatchlist(kind, id, false))
        : new("Add to watchlist", "IconPlus", false, new SetOnWatchlist(kind, id, true));
}

/// <summary>One tile, plus what the hero area shows while it is focused.</summary>
public sealed record MediaTileItem(MediaTileKind Kind, long Id, string Title, string? Subtitle, string? Art, double? Progress, bool IsWatched)
{
    public string? Backdrop { get; init; }
    /// <summary>The 2:3 poster when <see cref="Art"/> is a wide picture (Continue watching); Home's floor stands it there.</summary>
    public string? Poster { get; init; }
    public string? HeroDetails { get; init; }
    public string? HeroOverview { get; init; }
    /// <summary>The certification's badge on the shelf ("12A", "PG-13"), or null.</summary>
    public string? HeroRating { get; init; }
    /// <summary>The title's logo (TMDB, visual upgrade 3), shown on the shelf in place of the typed name; null when there is none.</summary>
    public string? HeroLogo { get; init; }
    public required MediaTarget Target { get; init; }
    /// <summary>On Continue watching only: what X offers there beside playing on (MediaPage.OptionsFor); null on every other shelf.</summary>
    public ContinueTile? Carries { get; init; }
}

public enum SectionLook { Poster, Wide, Feature }

/// <summary>A film or episode that carries on (<see cref="WatchRows.Continuing"/>): its tile, and what Home's Continue row and its X options need.</summary>
/// <param name="FromStart">Plays it from the beginning; null when A already does (the next episode, not started).</param>
public sealed record ContinueTile(MediaTileItem Tile, Couch.Core.Browse.ContinueCandidate About, MediaTarget Details, SetWatched MarkWatched, Play? FromStart)
{
    /// <summary>X's words for <see cref="Details"/>: an episode leads to its show's seasons and episodes, a film to its own page.</summary>
    public static string DetailsLabel(Couch.Core.Browse.ContinueKind kind) => kind == Couch.Core.Browse.ContinueKind.Episode ? "Go to show" : "Details";
}

public sealed record MediaSection(string Title, SectionLook Look, IReadOnlyList<MediaTileItem> Tiles);

public enum MediaHomeState
{
    /// <summary>No media folders in settings: "No media folders yet — add them in Settings".</summary>
    NoFolders,
    /// <summary>The first folders were saved after this start: they are read at the next one.</summary>
    FoldersWaiting,
    /// <summary>Folders are set, the first scan is still running and nothing is in the library yet.</summary>
    Scanning,
    /// <summary>Scanned, and no films or shows were found.</summary>
    Empty,
    /// <summary>The scan itself failed (a full disk, the library held): the folders may well hold films.</summary>
    Failed,
    Ready,
}

/// <summary>Builds tiles for films, shows and episodes the same way on every page.</summary>
public static class MediaTiles
{
    /// <summary>A film's poster tile: the furthest any of its versions got (its progress, or the watched mark).</summary>
    public static MediaTileItem Film(FilmItem f) => new(MediaTileKind.Film, f.Id, f.Title, FilmSubtitle(f), f.Poster,
        f.IsWatched ? null : f.FurthestProgress, f.IsWatched)
    {
        Backdrop = f.Fanart ?? f.Poster,
        HeroDetails = FilmDetails(f),
        HeroOverview = f.Overview,
        HeroRating = f.Extras.Certification?.Badge,
        HeroLogo = f.Extras.Logo,
        Target = new OpenFilm(f.Id),
    };

    public static MediaTileItem Show(ShowItem s)
    {
        var episodes = s.Episodes.Where(e => e.FileId is not null && e.Season > 0).ToList();
        bool allWatched = episodes.Count > 0 && episodes.All(e => e.State.Watched);
        return new(MediaTileKind.Show, s.Id, s.Title, ShowSubtitle(s), s.Poster, null, allWatched)
        {
            Backdrop = s.Fanart ?? s.Poster,
            HeroDetails = ShowDetails(s),
            HeroOverview = s.Overview,
            HeroRating = s.Extras.Certification?.Badge,
            HeroLogo = s.Extras.Logo,
            Target = new OpenShow(s.Id),
        };
    }

    /// <summary>A "continue watching" tile for a show: the episode to carry on with; activating it plays.</summary>
    public static MediaTileItem UpNext(ShowItem s, EpisodeItem e, PlaybackRules rules) =>
        new(MediaTileKind.Episode, e.Id, s.Title, MediaText.Left(e.State) is { } left ? $"S{e.Season} · E{e.Number} · {left}" : $"S{e.Season} · E{e.Number}",
            e.Thumb ?? s.Fanart ?? s.Poster, MediaText.Progress(e.State), false)
        {
            Backdrop = s.Fanart ?? e.Thumb ?? s.Poster,
            Poster = s.Poster,
            HeroDetails = MediaText.EpisodeLine(e),
            HeroOverview = e.Overview ?? s.Overview,
            HeroRating = s.Extras.Certification?.Badge,
            HeroLogo = s.Extras.Logo,
            Target = new Play(PlayRequest.ForEpisode(s, e, rules.ResumeAt(e.State))),
        };

    /// <summary>
    /// A "continue watching" tile for a film stopped part-way; activating it resumes. Its bar is the
    /// version A resumes, like its "left" text: the furthest version's bar beside the other's time
    /// (90% shown, "1 h 50 m left", resumed at 10%) told two stories. The poster tile shows the furthest.
    /// </summary>
    public static MediaTileItem Resume(FilmItem f, PlaybackRules rules) =>
        new(MediaTileKind.Film, f.Id, f.Title, MediaText.Left(f.State) ?? (f.AtLaterPart ? $"Part {f.Part + 1} of {f.Files.Count}" : FilmSubtitle(f)), f.Fanart ?? f.Poster, MediaText.Progress(f.State), false)
        {
            Backdrop = f.Fanart ?? f.Poster,
            Poster = f.Poster,
            HeroDetails = FilmDetails(f),
            HeroOverview = f.Overview,
            HeroRating = f.Extras.Certification?.Badge,
            HeroLogo = f.Extras.Logo,
            Target = new Play(PlayRequest.ForFilm(f, f.CurrentFile!, rules.ResumeAt(f.State))),
        };

    public static string? FilmSubtitle(FilmItem f) => f.Year?.ToString(CultureInfo.InvariantCulture);

    public static string ShowSubtitle(ShowItem s)
    {
        int seasons = s.Seasons.Count(x => !x.IsSpecials);
        if (seasons == 0 && s.Seasons.Count > 0) return MediaText.SeasonName(0);
        return seasons == 1 ? "1 season" : $"{seasons} seasons";
    }

    /// <summary>
    /// "Film · 2019 · Drama · 1 h 52 min · IMDb 7.9" in sentence case: the length once played (else
    /// TMDB's runtime), IMDb's score when it has one. The certification is the badge beside it.
    /// </summary>
    public static string FilmDetails(FilmItem f)
    {
        var parts = new List<string> { "Film" };
        if (f.Year is { } y) parts.Add(y.ToString(CultureInfo.InvariantCulture));
        parts.AddRange(f.Genres.Take(MaxGenres));
        if (f.Length is { } length) parts.Add(MediaText.Length(length));
        if (f.Extras.Rating is { } r) parts.Add(MediaText.Rated(r));
        if (f.IsWatched) parts.Add("Watched");
        return string.Join(" · ", parts);
    }

    /// <summary>The facts sorting and filtering read (Media Browse).</summary>
    public static Couch.Media.Browse.MediaFacts Facts(FilmItem f) =>
        new(f.Title, f.LastAddedUtc, f.Year, f.Extras.Rating, f.IsWatched, f.Genres)
        {
            Started = f.FurthestProgress is not null || f.Versions.Any(v => v.AtLaterPart),
            Minutes = f.Length?.TotalMinutes,
            SeriesId = f.Extras.CollectionId,
            SeriesName = f.Extras.CollectionName,
            LastWatchedUtc = f.LastPlayedUtc,
        };

    public static Couch.Media.Browse.MediaFacts Facts(ShowItem s) =>
        new(s.Title, s.LastAddedUtc, s.Year, s.Extras.Rating, s.AllWatched, s.Genres)
        {
            LastWatchedUtc = s.Episodes.Select(e => e.State.LastPlayedUtc).Max(),
        };

    /// <summary>Genres in a details line; more would crowd it.</summary>
    public const int MaxGenres = 2;

    /// <param name="kind">Starts with "Show", where films stand beside it.</param>
    public static string ShowDetails(ShowItem s, bool kind = true)
    {
        var parts = new List<string>();
        if (kind) parts.Add("Show");
        if (s.Year is { } y) parts.Add(y.ToString(CultureInfo.InvariantCulture));
        parts.AddRange(s.Genres.Take(MaxGenres));
        parts.Add(ShowSubtitle(s));
        int episodes = s.Episodes.Count(e => e.FileId is not null);
        parts.Add(episodes == 1 ? "1 episode" : $"{episodes} episodes");
        if (s.Extras.Rating is { } r) parts.Add(MediaText.Rated(r));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// The Watch space's rows (Pages/Media WatchRows): what Home's Watch rows and the Watch page
/// both read, so a film is "continue watching" in the same way in both places. Pure.
/// </summary>
public static class WatchRows
{
    /// <summary>Most tiles in a Watch row (Films and Shows have them all).</summary>
    public const int RowLimit = 20;

    /// <summary>A show's episode file this new, not yet watched, puts the show in "New episodes".</summary>
    public static readonly TimeSpan NewEpisodeWindow = TimeSpan.FromDays(30);

    /// <summary>
    /// Your watchlist, newest first: the films and shows on it that this
    /// profile can see, a film once it is watched to the end left out (it stays on the list, so
    /// Mark as unwatched brings it back), anything gone from the library skipped.
    /// </summary>
    public static IReadOnlyList<MediaTileItem> Watchlist(IReadOnlyList<Couch.Media.Data.WatchlistEntry> list, IReadOnlyList<FilmItem> films, IReadOnlyList<ShowItem> shows)
    {
        if (list.Count == 0) return [];
        var filmById = new Dictionary<long, FilmItem>();
        // A film with several versions is one tile with several rows: any of its rows' ids finds it.
        foreach (var f in films) { filmById.TryAdd(f.Id, f); foreach (long id in f.RowIds) filmById.TryAdd(id, f); }
        var showById = shows.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var tiles = new List<MediaTileItem>();
        var seen = new HashSet<(string, long)>();
        foreach (var e in list)
        {
            if (e.Kind == Couch.Media.Data.MediaDatabase.WatchlistFilm && filmById.TryGetValue(e.Id, out var film) && !film.IsWatched && seen.Add(("film", film.Id)))
                tiles.Add(MediaTiles.Film(film));
            else if (e.Kind == Couch.Media.Data.MediaDatabase.WatchlistShow && showById.TryGetValue(e.Id, out var show) && seen.Add(("show", show.Id)))
                tiles.Add(MediaTiles.Show(show));
            if (tiles.Count >= RowLimit) break;
        }
        return tiles;
    }

    /// <summary>Films stopped part-way, and shows started and not finished, most recent first.</summary>
    /// <param name="removed">Put aside with "Remove from Continue" and not played since (MediaShell.IsRemoved); null: nothing is.</param>
    public static IReadOnlyList<MediaTileItem> ContinueWatching(IReadOnlyList<FilmItem> films, IReadOnlyList<ShowItem> shows, PlaybackRules rules,
        Func<Couch.Core.Browse.ContinueCandidate, bool>? removed = null) =>
        [.. Continuing(films, shows, rules).Where(c => removed?.Invoke(c.About) != true).Take(RowLimit).Select(c => c.Tile with { Carries = c })];

    /// <summary>
    /// What carries on, with what Home's one Continue row needs beside the tile: when it was last
    /// played and what "Remove from Continue" puts aside (Core ContinueRule), its page, and what
    /// "Mark as watched" marks. A film stopped part-way (the version A plays; a film watched to
    /// the end has no resume point and is left out), and the next episode of a show you started:
    /// the one stopped part-way, else the next unwatched after the last one watched
    /// (NextEpisode.UpNext); a show with nothing left is left out. Most recent first.
    /// </summary>
    public static IReadOnlyList<ContinueTile> Continuing(IReadOnlyList<FilmItem> films, IReadOnlyList<ShowItem> shows, PlaybackRules rules)
    {
        var continuing = new List<ContinueTile>();
        foreach (var f in films)
        {
            if (f.CurrentFile is not null && (rules.ResumeAt(f.State) is not null || f.AtLaterPart))
                continuing.Add(new(MediaTiles.Resume(f, rules),
                    new Couch.Core.Browse.ContinueCandidate(Couch.Core.Browse.ContinueCandidate.FilmKey(StableId(f)), Couch.Core.Browse.ContinueKind.Film, f.State.LastPlayedUtc ?? DateTime.MinValue),
                    new OpenFilm(f.Id), new SetWatched([.. f.Files.Select(x => x.Id)], true),
                    new Play(PlayRequest.ForFilm(f, f.Files[0], null))));
        }
        foreach (var s in shows)
        {
            // Played, not only opened for a moment or marked unwatched since (as NextEpisode.UpNext).
            var last = s.Episodes.Where(e => e.State.LastPlayedUtc is not null && (e.State.Watched || e.State.ResumeSeconds is not null)).MaxBy(e => e.State.LastPlayedUtc);
            if (last is null || s.UpNext() is not { FileId: { } file } next) continue;
            if (next.State.Watched && next.State.ResumeSeconds is null) continue;
            // Forward only: the next unwatched after the last one played. An earlier episode left
            // unwatched (UpNext's fallback) does not keep a show you finished in Continue.
            if ((next.Season, next.Number).CompareTo((last.Season, last.Number)) < 0) continue;
            continuing.Add(new(MediaTiles.UpNext(s, next, rules),
                new Couch.Core.Browse.ContinueCandidate(Couch.Core.Browse.ContinueCandidate.ShowKey(s.Id), Couch.Core.Browse.ContinueKind.Episode, last.State.LastPlayedUtc!.Value),
                new OpenShow(s.Id), new SetWatched([file], true),
                rules.ResumeAt(next.State) is null ? null : new Play(PlayRequest.ForEpisode(s, next, null))));
        }
        return [.. continuing.OrderByDescending(c => c.About.ActivityUtc)];
    }

    /// <summary>
    /// The id "Remove from Continue" is kept under: the lowest of the film's rows. The row that speaks
    /// for a film with versions changes when another row is matched online, which brought a removed
    /// film back by itself. A film of one row keeps its own id, so earlier removals still hold.
    /// </summary>
    public static long StableId(FilmItem f) => f.RowIds.Count > 0 ? f.RowIds.Min() : f.Id;

    /// <summary>The film's Picture and sound key: by its stable id, as the play request's (PlayRequest.ProfileFilmId).</summary>
    public static string ProfileKey(FilmItem f) => Couch.Core.Profiles.TitleKeys.Film(StableId(f));

    /// <summary>Films and shows, newest file first (a new episode brings its show forward).</summary>
    public static IReadOnlyList<MediaTileItem> RecentlyAdded(IReadOnlyList<FilmItem> films, IReadOnlyList<ShowItem> shows) =>
        [.. films.Select(f => (When: f.LastAddedUtc, Tile: MediaTiles.Film(f)))
            .Concat(shows.Select(s => (When: s.LastAddedUtc, Tile: MediaTiles.Show(s))))
            .OrderByDescending(x => x.When)
            .Take(RowLimit)
            .Select(x => x.Tile)];

    /// <summary>Shows you have started that have an unwatched episode file added in the last <see cref="NewEpisodeWindow"/>, newest first.</summary>
    public static IReadOnlyList<ShowItem> WithNewEpisodes(IReadOnlyList<ShowItem> shows, DateTime nowUtc) =>
        [.. shows.Where(s => s.Episodes.Any(e => e.State.Watched)
                && s.Episodes.Any(e => e.FileId is not null && !e.State.Watched && e.FileAddedUtc is { } added && nowUtc - added <= NewEpisodeWindow))
            .OrderByDescending(s => s.LastAddedUtc)];

}

/// <summary>
/// Watch's Up next, four shelves at most: Continue watching, Your watchlist, Recently added and New
/// episodes. Everything else is in Films and Shows, by sort and filter (MediaGridViewModel). Built once
/// per <see cref="Load"/>; the page calls it again when a scan changes the library.
/// </summary>
/// <param name="removed">What "Remove from Continue" put aside (MediaShell.IsRemoved): left out of Continue watching here as on Home.</param>
public sealed class MediaHomeViewModel(IMediaLibrary library, PlaybackRules rules, Func<DateTime>? utcNow = null,
    Func<Couch.Core.Browse.ContinueCandidate, bool>? removed = null)
{
    /// <summary>Most tiles on a shelf.</summary>
    public const int RowLimit = WatchRows.RowLimit;

    public IReadOnlyList<MediaSection> Sections { get; private set; } = [];

    public MediaHomeState State { get; private set; } = MediaHomeState.NoFolders;

    public void Load(bool hasFolders, bool scanning, bool failed = false, bool foldersWaiting = false)
    {
        var films = library.Films();
        var shows = library.Shows();
        Sections = BuildSections(films, shows);
        State = Sections.Count > 0 ? MediaHomeState.Ready
            : !hasFolders ? foldersWaiting ? MediaHomeState.FoldersWaiting : MediaHomeState.NoFolders
            : scanning ? MediaHomeState.Scanning
            : failed ? MediaHomeState.Failed
            : MediaHomeState.Empty;
    }

    /// <summary>What the page says instead of rows: null when there are rows to show.</summary>
    public Host.EmptyState? Empty => State switch
    {
        MediaHomeState.NoFolders => new("No media folders yet", "Add the folders with your films and shows in Settings, and they appear here.",
            Design.Controls.NoticeKind.Info, Host.EmptyAction.OpenSettings),
        MediaHomeState.FoldersWaiting => new("Your folders are saved", $"{Couch.Core.Brand.AppName} reads them the next time it opens. Choose Exit to desktop, then start it again.",
            Design.Controls.NoticeKind.Info),
        MediaHomeState.Scanning => new("Looking for films and shows", "Reading your media folders.",
            Design.Controls.NoticeKind.Busy),
        MediaHomeState.Failed => new("Your films could not be read", "Check that the folders are connected and the PC has free space. Your files are as they were.",
            Design.Controls.NoticeKind.Error, Host.EmptyAction.TryAgain),
        MediaHomeState.Empty => new("No films or shows found", "Nothing playable was found in your media folders. New files appear here after the next look.",
            Design.Controls.NoticeKind.Info, Host.EmptyAction.OpenSettings),
        _ => null,
    };

    private List<MediaSection> BuildSections(IReadOnlyList<FilmItem> films, IReadOnlyList<ShowItem> shows)
    {
        var sections = new List<MediaSection>();
        void Add(string title, SectionLook look, IReadOnlyList<MediaTileItem> tiles)
        {
            if (tiles.Count > 0) sections.Add(new(title, look, tiles));
        }
        DateTime now = (utcNow ?? (() => DateTime.UtcNow))();

        Add("Continue watching", SectionLook.Feature, WatchRows.ContinueWatching(films, shows, rules, removed));
        Add("Your watchlist", SectionLook.Poster, WatchRows.Watchlist(library.Watchlist(), films, shows));
        Add("Recently added", SectionLook.Poster, WatchRows.RecentlyAdded(films, shows));
        Add("New episodes", SectionLook.Poster, [.. WatchRows.WithNewEpisodes(shows, now).Take(RowLimit).Select(MediaTiles.Show)]);
        return sections;
    }
}

public enum MediaGridKind { Films, Shows }

/// <summary>
/// Every film, or every show, as a grid of posters through a sort (A to Z, Recently added, Year,
/// Rating) and a filter (Unwatched, a genre): Media Browse. The page saves the choice per grid.
/// </summary>
public sealed class MediaGridViewModel(IMediaLibrary library, MediaGridKind kind, Couch.Media.Browse.MediaView? view = null)
{
    public MediaGridKind Kind { get; } = kind;

    public Couch.Media.Browse.MediaView View { get; set; } = view ?? Couch.Media.Browse.MediaView.Default;

    /// <summary>The name views.json keeps this grid's choice under.</summary>
    public string MemoryKey => Kind == MediaGridKind.Films ? Couch.Media.Browse.MediaView.FilmsKey : Couch.Media.Browse.MediaView.ShowsKey;

    public string Title => Kind == MediaGridKind.Films ? WatchPage.FilmsName : WatchPage.ShowsName;

    public IReadOnlyList<MediaTileItem> Tiles { get; private set; } = [];

    private IReadOnlyList<string?> _marks = [];

    /// <summary>What a row of the grid holds: "A to C" by name, "2024 to 2019" by year, "8.7 to 7.9" by rating; any other order says nothing over its rows.</summary>
    public string? RangeOf(int first, int last) => last < _marks.Count ? Couch.Core.Browse.RowRange.Of(_marks[first], _marks[last]) : null;

    private string? Mark(Couch.Media.Browse.MediaFacts facts) => View.Sort switch
    {
        Couch.Media.Browse.MediaSortOrder.Name => Couch.Core.Browse.RowRange.Initial(facts.Title),
        Couch.Media.Browse.MediaSortOrder.Year => facts.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Couch.Media.Browse.MediaSortOrder.Rating => facts.Rating?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>The genres the Genre sheet offers (from what is in the library).</summary>
    public IReadOnlyList<string> Genres { get; private set; } = [];

    /// <summary>Anything at all in the library (so the chips stay while a filter finds nothing).</summary>
    public bool HasAny { get; private set; }

    /// <summary>The decades among the films, newest first (the decade chip's choices).</summary>
    public IReadOnlyList<int> Decades { get; private set; } = [];

    /// <summary>The decade chip with none chosen.</summary>
    public const string AnyDecade = "Any decade";

    /// <summary>There is a film not watched yet that runs under 2 hours, and one in a series: a chip that could only find nothing is not offered.</summary>
    public bool HasShort { get; private set; }

    public bool HasSeries { get; private set; }

    public static readonly IReadOnlyList<Couch.Media.Browse.MediaSortOrder> SortOrders =
        [Couch.Media.Browse.MediaSortOrder.Name, Couch.Media.Browse.MediaSortOrder.RecentlyAdded, Couch.Media.Browse.MediaSortOrder.Year, Couch.Media.Browse.MediaSortOrder.Rating];

    /// <summary>
    /// The Sort sheet's orders: the four above, and with the MoreMediaSortOrders setting
    /// Recently watched (both grids) and Length.
    /// </summary>
    public static IReadOnlyList<Couch.Media.Browse.MediaSortOrder> SortsFor(MediaGridKind kind, bool more) =>
        !more ? SortOrders
        : kind == MediaGridKind.Films ? [.. SortOrders, Couch.Media.Browse.MediaSortOrder.RecentlyWatched, Couch.Media.Browse.MediaSortOrder.Length]
        : [.. SortOrders, Couch.Media.Browse.MediaSortOrder.RecentlyWatched];

    /// <summary>The view as remembered, unless its sort is no longer offered (MoreMediaSortOrders switched off): then the default sort, the filter kept.</summary>
    public static Couch.Media.Browse.MediaView Offered(Couch.Media.Browse.MediaView view, MediaGridKind kind, bool more) =>
        SortsFor(kind, more).Contains(view.Sort) ? view : view with { Sort = Couch.Media.Browse.MediaView.Default.Sort };

    public static string SortName(Couch.Media.Browse.MediaSortOrder sort) => sort switch
    {
        Couch.Media.Browse.MediaSortOrder.RecentlyAdded => "Recently added",
        Couch.Media.Browse.MediaSortOrder.RecentlyWatched => "Recently watched",
        Couch.Media.Browse.MediaSortOrder.Length => "Shortest first",
        Couch.Media.Browse.MediaSortOrder.Year => "Year",
        Couch.Media.Browse.MediaSortOrder.Rating => "Highest rated",
        _ => "A to Z",
    };

    /// <summary>What a filter leaves: "1 film", "12 shows".</summary>
    public string CountText => Tiles.Count == 1 ? "1 " + Title.ToLowerInvariant().TrimEnd('s')
        : $"{Tiles.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} {Title.ToLowerInvariant()}";

    /// <summary>What the page says with nothing to show.</summary>
    public Host.EmptyState Empty => HasAny
        ? new($"No {Title.ToLowerInvariant()} match", "Change the chips above to see more.")
        : new($"No {Title.ToLowerInvariant()} yet", "They appear here after the next look through your media folders.",
            Design.Controls.NoticeKind.Info, Host.EmptyAction.Back);

    public void Load()
    {
        if (Kind == MediaGridKind.Films)
        {
            var films = library.Films();
            HasAny = films.Count > 0;
            Genres = Couch.Media.Browse.MediaBrowse.Genres(films, MediaTiles.Facts);
            HasShort = films.Any(f => Couch.Media.Browse.WatchCollections.IsUnderTwoHours(MediaTiles.Facts(f)));
            HasSeries = films.Any(f => MediaTiles.Facts(f).SeriesId is not null);
            Decades = [.. Couch.Media.Browse.WatchCollections.Decades(films, MediaTiles.Facts)];
            var shown = Couch.Media.Browse.MediaBrowse.Apply(films, View, MediaTiles.Facts).ToList();
            _marks = [.. shown.Select(f => Mark(MediaTiles.Facts(f)))];
            Tiles = [.. shown.Select(MediaTiles.Film)];
        }
        else
        {
            var shows = library.Shows();
            HasAny = shows.Count > 0;
            Genres = Couch.Media.Browse.MediaBrowse.Genres(shows, MediaTiles.Facts);
            var shown = Couch.Media.Browse.MediaBrowse.Apply(shows, View, MediaTiles.Facts).ToList();
            _marks = [.. shown.Select(s => Mark(MediaTiles.Facts(s)))];
            Tiles = [.. shown.Select(MediaTiles.Show)];
        }
    }
}

/// <summary>A button on a details page.</summary>
public sealed record MediaAction(string Label, string Icon, bool IsPrimary, MediaTarget Target);

/// <summary>One line of "Choose version": what it is, how far it got and its size, whether A plays it, and what choosing it plays.</summary>
public sealed record VersionChoice(string Title, string Value, bool Current, MediaTarget Target);

/// <summary>A film's page: artwork, year, overview when matched, and Play / Resume from mm:ss / Play from start.</summary>
/// <param name="trailerFolder">Lists a folder for the film's trailer (<see cref="Trailers.Find"/>); null = the disk.</param>
public sealed class FilmDetailsViewModel(IMediaLibrary library, long filmId, PlaybackRules rules, Func<string, IEnumerable<string>>? trailerFolder = null)
{
    public FilmItem? Film { get; private set; }

    public string Title => Film?.Title ?? "";
    public string? Poster => Film?.Poster;
    public string? Backdrop => Film?.Fanart ?? Film?.Poster;
    /// <summary>"2017 · Science Fiction, Drama": the rest is on the floor (<see cref="Facts"/>).</summary>
    public string Details => Film is not { } f ? "" : string.Join(" · ", new[]
    {
        f.Year?.ToString(CultureInfo.InvariantCulture), string.Join(", ", f.Genres.Take(MediaTiles.MaxGenres)), f.IsWatched ? "Watched" : null,
    }.Where(p => !string.IsNullOrEmpty(p)));
    /// <summary>The certification's badge ("12A"), or null until matched online.</summary>
    public string? Rating => Film?.Extras.Certification?.Badge;
    /// <summary>"4K", "Dolby Vision", "Dolby Atmos": the best its files' names say (visual upgrade 6).</summary>
    public IReadOnlyList<string> Quality => Film is null ? [] : Couch.Media.Versions.QualityBadges.For(Film.Files.Select(f => (f.Path, f.Size)));
    /// <summary>The title's logo (TMDB), or null.</summary>
    public string? Logo => Film?.Extras.Logo;
    /// <summary>"With Sigourney Weaver, Tom Skerritt and Veronica Cartwright", or null.</summary>
    public string? Cast => Film is null ? null : MediaText.Cast(Film.Extras.CastNames);
    /// <summary>"Part of the Alien Collection", or null.</summary>
    public string? Collection => Film?.Extras.CollectionName is { } c ? "Part of " + (c.StartsWith("The ", StringComparison.Ordinal) ? c : "the " + c) : null;
    /// <summary>Null until the film has been matched online (the page then shows no overview).</summary>
    public string? Overview => Film?.Overview;
    public double? Progress => Film is null ? null : MediaText.Progress(Film.State);
    public bool IsWatched => Film is { State.Watched: true, State.ResumeSeconds: null };

    /// <summary>What stands on the floor: how much is left (or how long it is), its score, and what its files' names say of the picture and sound.</summary>
    public IReadOnlyList<(string Label, string Value)> Facts
    {
        get
        {
            if (Film is not { } f) return [];
            var facts = new List<(string, string)>();
            if (f.State is { ResumeSeconds: { } r, DurationSeconds: { } d } && d > r) facts.Add(("Left to watch", MediaText.Length(TimeSpan.FromSeconds(d - r))));
            else if (f.Length is { } length) facts.Add(("Length", MediaText.Length(length)));
            if (f.Extras.Rating is { } score) facts.Add(("IMDb", score.ToString("0.0", CultureInfo.InvariantCulture)));
            var picture = Quality.Where(q => !Couch.Media.Versions.QualityBadges.IsSound(q)).ToList();
            if (picture.Count > 0) facts.Add(("Picture", string.Join(", ", picture)));
            if (Quality.FirstOrDefault(Couch.Media.Versions.QualityBadges.IsSound) is { } sound) facts.Add(("Sound", sound));
            return facts;
        }
    }

    /// <summary>
    /// The time for "Ends at" (setting ShowEndTime), "10:42 PM": when the film would end if A were pressed now,
    /// from where Resume starts (a started film) or from the start, by its length once played,
    /// else TMDB's runtime; null when its length is not known. The end credits do not count when
    /// where they start is known (<see cref="CreditsStart"/>).
    /// </summary>
    public string? EndsAt(DateTime localNow)
    {
        // In a later part, how much of the whole film is left is not known.
        if (Film is null || Film.Length is not { } l || Film.Part > 0) return null;
        var from = rules.ResumeAt(Film.State) ?? TimeSpan.Zero;
        return Couch.Core.Support.ClockWords.EndsAtTime(localNow, Couch.Core.Support.ClockWords.LeftToWatch(l, from, CreditsStart));
    }

    /// <summary>Where the end credits start, once the film's server has said (Plex); null: not known.</summary>
    public TimeSpan? CreditsStart { get; set; }

    /// <summary>Every action, in order: the play choices, then Mark as watched or unwatched (X options, here and on the tile).</summary>
    public IReadOnlyList<MediaAction> Actions { get; private set; } = [];

    /// <summary>
    /// The buttons on the page: a started film's two play choices, "Resume" (the page already
    /// shows how far it got and what is left, so the button needs no time, as tvOS's) and "Play
    /// from start"; else Play and the watched mark. With three in a row the last ran past the
    /// safe area on a started film; tvOS keeps the rest on the options button, as X does here
    /// (and X on a tile, where nothing shows the time, keeps "Resume from 42:10").
    /// </summary>
    public IReadOnlyList<MediaAction> PageActions =>
        Actions.Count(a => a.Target is Play { Request.IsExtra: false }) >= 2
            ? Actions.Where(a => a.Target is Play { Request.IsExtra: false }).Select((a, i) => i == 0 ? a with { Label = "Resume" } : a).ToList()
            // Three buttons at most: a film not yet watched shows Add to watchlist where Mark as
            // watched was (that stays on X); a watched one keeps Mark as unwatched instead.
            : IsWatched
                ? Actions.Where(a => a.Target is not SetOnWatchlist).ToList()
                : Actions.Where(a => a.Target is not SetWatched).ToList();



    /// <summary>What the page says when the film has gone from the library.</summary>
    public static readonly Host.EmptyState Missing = new("This film is no longer here",
        "It was removed from your media folders, or the folder is not connected.", Design.Controls.NoticeKind.Error, Host.EmptyAction.Back);

    public void Load()
    {
        Film = library.Film(filmId);
        if (Film?.CurrentFile is not { } current) { Actions = []; return; }
        var first = Film.Files[0];
        Actions = rules.ResumeAt(Film.State) is { } at
            ?
            [
                new($"Resume from {MediaText.Clock(at)}", "IconPlay", true, new Play(PlayRequest.ForFilm(Film, current, at))),
                new("Play from start", "IconRestart", false, new Play(PlayRequest.ForFilm(Film, first, null))),
            ]
            : Film.AtLaterPart
            ?
            [
                new($"Resume from part {Film.Part + 1}", "IconPlay", true, new Play(PlayRequest.ForFilm(Film, current, null))),
                new("Play from start", "IconRestart", false, new Play(PlayRequest.ForFilm(Film, first, null))),
            ]
            : [new("Play", "IconPlay", true, new Play(PlayRequest.ForFilm(Film, first, null)))];
        // A "-trailer" file beside the film plays in the same player (after the play choices, before the watched mark).
        if (TrailerFor(Film, trailerFolder) is { } trailer) Actions = [.. Actions, new("Trailer", "IconFilm", false, new Play(PlayRequest.ForTrailer(Film, trailer)))];
        // The watchlist toggle, then the watched mark last (X lists them in this order).
        // Any of the film's rows: the row that speaks for a film with versions changes when another
        // one is matched online (as "Remove from Continue" found, WatchRows.StableId), and the
        // watchlist row already lists it by any of them. Added under the stable id; taken off by
        // the id it was put on under.
        IReadOnlyList<long> rows = Film.RowIds.Count > 0 ? Film.RowIds : new[] { Film.Id };
        var entry = library.Watchlist().FirstOrDefault(e => e.Kind == Couch.Media.Data.MediaDatabase.WatchlistFilm && rows.Contains(e.Id));
        OnWatchlist = entry is not null;
        long listId = entry?.Id ?? WatchRows.StableId(Film);
        Actions = [.. Actions, SetOnWatchlist.For(Couch.Media.Data.MediaDatabase.WatchlistFilm, listId, OnWatchlist), WatchedAction(Film)];
    }

    /// <summary>The film is on your watchlist.</summary>
    public bool OnWatchlist { get; private set; }

    public const string ChooseVersionLabel = "Choose version";

    /// <summary>
    /// "Choose version": one line per version, the one A plays first
    /// and checked. Each line names what the file's name says ("4K · Dolby Vision · Extended
    /// edition", else "Version 2"; never a file name) and, beside it, how far that version got and
    /// its size ("42 min left · 58.2 GB"). Choosing one plays it, from where that version stopped.
    /// </summary>
    public static IReadOnlyList<VersionChoice> VersionChoices(FilmItem film, PlaybackRules rules)
    {
        var list = new List<(VersionChoice Choice, Couch.Media.Versions.VersionInfo Info)>();
        for (int i = 0; i < film.Versions.Count; i++)
        {
            var v = film.Versions[i];
            if (v.Files.Count == 0) continue;
            var at = rules.ResumeAt(v.State);
            var file = (at is not null || v.AtLaterPart) && v.CurrentFile is { } current ? current : v.Files[0];
            string how = MediaText.Left(v.State) is { } left && at is not null ? left + " · " : v.IsWatched ? "Watched · " : "";
            string size = Couch.Media.Versions.FilmVersions.Size(v.Files.Sum(f => f.Size));
            list.Add((new VersionChoice(v.Info.Label ?? $"Version {i + 1}", how + size, i == film.Preferred,
                new Play(PlayRequest.ForFilm(film with { Files = v.Files }, file, at is not null && v.CurrentFile is not null ? at : null))), v.Info));
        }
        // The one A plays first, then the best picture (resolution, HDR, size), as FilmVersions.Preferred ranks them.
        return [.. list.OrderByDescending(x => x.Choice.Current).ThenByDescending(x => x.Info.Height ?? 0)
            .ThenByDescending(x => x.Info.Hdr is null ? 0 : 1).ThenByDescending(x => x.Info.Size).Select(x => x.Choice)];
    }

    /// <summary>The film's own trailer beside its files ("Alien (1979)-trailer.mp4"), or null.</summary>
    public static string? TrailerFor(FilmItem film, Func<string, IEnumerable<string>>? folder = null) =>
        Trailers.Find(film.Files.Select(f => f.Path).ToList(), folder ?? Trailers.OnDisk);

    /// <summary>
    /// "Mark as watched" / "Mark as unwatched": every part at once. Watched marks the version A
    /// plays (each version keeps its own state); unwatched clears every version, so the tile's
    /// check, which shows the furthest version, goes too.
    /// </summary>
    public static MediaAction WatchedAction(FilmItem film) => film.IsWatched
        ? new("Mark as unwatched", "IconClose", false, new SetWatched(film.AllFiles.Select(f => f.Id).ToList(), false))
        : new("Mark as watched", "IconCheck", false, new SetWatched(film.Files.Select(f => f.Id).ToList(), true));
}

/// <summary>One episode row on the show page.</summary>
public sealed record EpisodeRowItem(EpisodeItem Episode, string Title, string Details, string? Overview, string? Thumb, double? Progress, bool IsWatched, MediaTarget? Target)
{
    /// <summary>Hide spoilers (HideSpoilers): not watched yet, so its still is blurred and its synopsis (<see cref="Overview"/>, then null) unsaid.</summary>
    public bool SpoilerHidden { get; init; }
}

/// <summary>A show's page: seasons to pick from, the chosen season's episodes with watched marks and progress, and Up next.</summary>
public sealed class ShowViewModel(IMediaLibrary library, long showId, PlaybackRules rules)
{
    public ShowItem? Show { get; private set; }

    /// <summary>What the page says when the show has gone from the library.</summary>
    public static readonly Host.EmptyState Missing = new("This show is no longer here",
        "It was removed from your media folders, or the folder is not connected.", Design.Controls.NoticeKind.Error, Host.EmptyAction.Back);

    public string Title => Show?.Title ?? "";
    public string? Poster => SelectedSeason?.Poster ?? Show?.Poster;
    public string? Backdrop => Show?.Fanart ?? Show?.Poster;
    /// <summary>The certification's badge, or null until matched online.</summary>
    public string? Rating => Show?.Extras.Certification?.Badge;
    /// <summary>"2022 · Drama · 2 seasons · 12 episodes · IMDb 8.1".</summary>
    public string Details => Show is null ? "" : MediaTiles.ShowDetails(Show, kind: false);
    public string? Overview => Show?.Overview;

    public IReadOnlyList<SeasonItem> Seasons => Show?.Seasons ?? [];
    public SeasonItem? SelectedSeason { get; private set; }
    public IReadOnlyList<EpisodeRowItem> Episodes { get; private set; } = [];

    /// <summary>"Resume S1 · E3 from 12:00" / "Play S1 · E4", or null when everything is watched and there is nothing to carry on with.</summary>
    public MediaAction? UpNext { get; private set; }

    /// <summary>The HideSpoilers setting: episodes not watched or started yet keep their still blurred and synopsis unsaid (Couch.Media.Browse.Spoilers).</summary>
    public bool HideSpoilers { get; init; }

    /// <summary>The ShuffleShows setting: <see cref="Shuffle"/> is offered.</summary>
    public bool ShuffleShows { get; init; }

    /// <summary>
    /// "Shuffle" (ShuffleShows): a random episode from its start, then Up next keeps picking ones
    /// not yet played in this run (PlayQueue.Shuffle). Null with the setting off, or with fewer
    /// than two regular episodes with a file (nothing to shuffle).
    /// </summary>
    public MediaAction? Shuffle(Random? random = null)
    {
        if (!ShuffleShows || Show is not { } show) return null;
        int files = show.Episodes.Where(e => e.FileId is not null && e.Season != 0).Select(e => e.FileId).Distinct().Count();
        if (files < 2) return null;
        return PlayQueue.Shuffle(show, [], random ?? Random.Shared) is { } first
            ? new("Shuffle", "IconDice", false, new Play(first))
            : null;
    }

    public void Load()
    {
        Show = library.Show(showId);
        if (Show is null) { SelectedSeason = null; Episodes = []; UpNext = null; return; }

        var next = Show.UpNext();
        UpNext = next is { FileId: not null, Path: not null }
            ? rules.ResumeAt(next.State) is { } at
                ? new($"Resume S{next.Season} · E{next.Number} from {MediaText.Clock(at)}", "IconPlay", true, new Play(PlayRequest.ForEpisode(Show, next, at)))
                : new($"Play S{next.Season} · E{next.Number}", "IconPlay", true, new Play(PlayRequest.ForEpisode(Show, next, null)))
            : null;

        // Keep the season the user is in across reloads; otherwise open on the season of Up next.
        int? keep = SelectedSeason?.Number;
        var season = Show.Seasons.FirstOrDefault(s => s.Number == keep)
                     ?? (next is not null ? Show.Seasons.FirstOrDefault(s => s.Number == next.Season) : null)
                     ?? Show.Seasons.FirstOrDefault();
        SelectSeason(season?.Number ?? -1);
    }

    /// <summary>The episode <see cref="UpNext"/> plays.</summary>
    public EpisodeItem? Next => UpNext?.Target is Play { Request.FileId: var file } ? Show?.Episodes.FirstOrDefault(e => e.FileId == file) : null;

    /// <summary>The page's main button: "Resume episode 2" while its season is on show, else "Resume season 1, episode 2"; null with nothing to play.</summary>
    public string? NextLabel
    {
        get
        {
            if (Next is not { } e || UpNext?.Target is not Play { Request: var request }) return null;
            string verb = request.StartAt is null ? "Play" : "Resume";
            return e.Season == SelectedSeason?.Number ? $"{verb} episode {e.Number}"
                : e.Season == 0 ? $"{verb} special {e.Number}" : $"{verb} season {e.Season}, episode {e.Number}";
        }
    }

    public void SelectSeason(int number)
    {
        SelectedSeason = Show?.Seasons.FirstOrDefault(s => s.Number == number);
        Episodes = SelectedSeason?.Episodes.Select(Row).ToList() ?? [];
    }

    /// <summary>"Mark season watched" / "Mark season unwatched" for the season on show; null without one.</summary>
    public MediaAction? SeasonWatchedAction
    {
        get
        {
            if (SelectedSeason is not { } season) return null;
            var files = season.Episodes.Where(e => e.FileId is not null).Select(e => e.FileId!.Value).ToList();
            if (files.Count == 0) return null;
            bool all = season.Episodes.Where(e => e.FileId is not null).All(e => e.State.Watched && e.State.ResumeSeconds is null);
            string name = MediaText.SeasonName(season.Number);
            return all
                ? new($"Mark {name} unwatched", "IconClose", false, new SetWatched(files, false))
                : new($"Mark {name} watched", "IconCheck", false, new SetWatched(files, true));
        }
    }

    /// <summary>Y on an episode: flips its watched mark (an episode with no file has nothing to mark).</summary>
    public static SetWatched? ToggleWatched(EpisodeRowItem row) =>
        row.Episode.FileId is { } id ? new SetWatched([id], !row.IsWatched) : null;

    /// <summary>
    /// X on a started episode: "Play from start", as a started film's page has it (Netflix's and
    /// the Apple TV app's Start over); null when A already plays it from the start.
    /// </summary>
    public MediaAction? FromStart(EpisodeRowItem row) =>
        row.Target is Play { Request.StartAt: not null } && Show is { } show
            ? new("Play from start", "IconRestart", false, new Play(PlayRequest.ForEpisode(show, row.Episode, null)))
            : null;

    private EpisodeRowItem Row(EpisodeItem e)
    {
        var details = new List<string> { $"S{e.Season} · E{e.Number}" };
        if (e.Aired is { } a) details.Add(a.ToString("d MMMM yyyy", CultureInfo.InvariantCulture));
        if (e.FileId is null) details.Add("Not in your folders");
        else if (MediaText.Left(e.State) is { } left) details.Add(left);
        else if (e.State.Watched) details.Add("Watched");
        else if (e.State.DurationSeconds is { } d) details.Add(MediaText.Length(TimeSpan.FromSeconds(d)));

        MediaTarget? target = e is { FileId: not null, Path: not null } && Show is not null
            ? new Play(PlayRequest.ForEpisode(Show, e, rules.ResumeAt(e.State)))
            : null;
        bool hidden = Couch.Media.Browse.Spoilers.Hidden(HideSpoilers, e.State);
        return new EpisodeRowItem(e, MediaText.EpisodeHeading(e), string.Join(" · ", details), hidden ? null : e.Overview, e.Thumb,
            MediaText.Progress(e.State), e.State.Watched && e.State.ResumeSeconds is null, target) { SpoilerHidden = hidden };
    }
}
