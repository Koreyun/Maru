using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Media.Data;
using Couch.Media.Playback;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// One version of a film: its parts in order, where its own playback
/// stands, and what its name says (resolution, HDR, edition, size). Resume and watched are per
/// version, as Kodi keeps them per file.
/// </summary>
public sealed record FilmVersionItem(IReadOnlyList<MediaFile> Files, PlayState State, MediaFile? CurrentFile, Couch.Media.Versions.VersionInfo Info)
{
    /// <summary>Watched with nothing left to resume.</summary>
    public bool IsWatched => State.Watched && State.ResumeSeconds is null;

    /// <summary>In several parts, and the next to play is a later one from its start (the one before is watched).</summary>
    public bool AtLaterPart => !State.Watched && State.ResumeSeconds is null && Part > 0;

    /// <summary>Which of its parts <see cref="CurrentFile"/> is, from 0.</summary>
    public int Part => CurrentFile is { } c ? Math.Max(0, Files.ToList().FindIndex(f => f.Id == c.Id)) : 0;

    /// <summary>How far it got, 0 to 1: watched is the whole way; stopped part-way its share; else 0.</summary>
    public double Reach => IsWatched ? 1 : MediaText.Progress(State) ?? 0;
}

/// <summary>
/// A film with its files (parts, in order) and the play state of the part that counts. With
/// several versions (a 1080p and a 4K, a theatrical cut and an extended edition) it is still one
/// film: <see cref="Files"/>, <see cref="State"/> and <see cref="CurrentFile"/> are the preferred
/// version's (the one played last, else the best picture), <see cref="Versions"/> lists them all,
/// and the tile shows the furthest any of them got (<see cref="Furthest"/>).
/// </summary>
public sealed record FilmItem(
    long Id, string Title, int? Year, string? Overview, string? Poster, string? Fanart,
    IReadOnlyList<MediaFile> Files, PlayState State, DateTime AddedUtc)
{
    private readonly IReadOnlyList<FilmVersionItem>? _versions;

    /// <summary>The file "Play" opens: the part stopped part-way, else the one after the last part watched, else the first.</summary>
    public MediaFile? CurrentFile { get; init; }

    private FilmVersionItem Playing => new(Files, State, CurrentFile, Couch.Media.Versions.VersionInfo.Unknown);

    /// <summary>In several parts, and the next to play is a later one from its start.</summary>
    public bool AtLaterPart => Playing.AtLaterPart;

    /// <summary>Which of its parts <see cref="CurrentFile"/> is, from 0.</summary>
    public int Part => Playing.Part;

    /// <summary>
    /// How long the film is: its file's own length once played, else TMDB's runtime. In several
    /// parts a part's length is not the film's, so only the runtime says; null when not known.
    /// </summary>
    public TimeSpan? Length => Files.Count <= 1 && State.DurationSeconds is { } d ? TimeSpan.FromSeconds(d)
        : Extras.RuntimeMinutes is { } m && m > 0 ? TimeSpan.FromMinutes(m) : null;

    /// <summary>TMDB's genres once matched.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Every version, the preferred one at <see cref="Preferred"/>; one (this film's own files) when none were given.</summary>
    public IReadOnlyList<FilmVersionItem> Versions
    {
        get => _versions is { Count: > 0 } v ? v
            : [new FilmVersionItem(Files, State, CurrentFile, Files.Count > 0 ? Couch.Media.Versions.FilmVersions.Parse(Files[0].Path, Files.Sum(f => f.Size)) : Couch.Media.Versions.VersionInfo.Unknown)];
        init => _versions = value;
    }

    /// <summary>Where the preferred version is in <see cref="Versions"/>.</summary>
    public int Preferred { get; init; }

    /// <summary>More than one version: X offers "Choose version".</summary>
    public bool HasVersions => Versions.Count > 1;

    /// <summary>The film rows this one stands for (more than its own id when versions were filed under different names).</summary>
    public IReadOnlyList<long> RowIds { get; init; } = [];

    /// <summary>Every file of every version.</summary>
    public IEnumerable<MediaFile> AllFiles => Versions.SelectMany(v => v.Files);

    /// <summary>The play state of the version that got furthest (watched counts as the whole way): what the tile shows.</summary>
    public PlayState Furthest => Versions.MaxBy(v => v.Reach)?.State ?? State;

    /// <summary>The furthest any version stopped part-way, 0 to 1, or null when none is part-way.</summary>
    public double? FurthestProgress => Versions.Select(v => MediaText.Progress(v.State)).Max();

    /// <summary>Watched with nothing left to resume, in any version (what the tile's check means).</summary>
    public bool IsWatched => Versions.Any(v => v.IsWatched);

    /// <summary>TMDB's certification, runtime, rating, cast and collection (none until matched online).</summary>
    public MediaExtras Extras { get; init; } = MediaExtras.None;

    /// <summary>Identified by hand (P4): pinned to the TMDB entry the person chose; "Undo identify" is offered.</summary>
    public bool Identified { get; init; }

    /// <summary>When its newest file came into the library.</summary>
    public DateTime LastAddedUtc => AllFiles.Select(x => x.AddedUtc).DefaultIfEmpty(AddedUtc).Max();

    /// <summary>When any version was last played, or null.</summary>
    public DateTime? LastPlayedUtc => Versions.Select(v => v.State.LastPlayedUtc).Max();
}

public sealed record EpisodeItem(
    long Id, long ShowId, int Season, int Number, string? Title, string? Overview, string? Thumb, DateOnly? Aired,
    long? FileId, string? Path, PlayState State, DateTime? FileAddedUtc)
{
    public EpisodeState ToState() => new(Season, Number, FileId, State);
}

public sealed record SeasonItem(long Id, int Number, string? Poster, IReadOnlyList<EpisodeItem> Episodes)
{
    public bool IsSpecials => Number == 0;
}

public sealed record ShowItem(
    long Id, string Title, int? Year, string? Overview, string? Poster, string? Fanart,
    IReadOnlyList<SeasonItem> Seasons, DateTime AddedUtc)
{
    public IEnumerable<EpisodeItem> Episodes => Seasons.SelectMany(s => s.Episodes);

    /// <summary>When a file of this show last appeared (a new episode counts as "recently added").</summary>
    public DateTime LastAddedUtc => Episodes.Select(e => e.FileAddedUtc ?? AddedUtc).DefaultIfEmpty(AddedUtc).Max();

    /// <summary>What "continue" opens: <see cref="NextEpisode.UpNext"/> over this show's episodes.</summary>
    public EpisodeItem? UpNext()
    {
        var next = NextEpisode.UpNext(Episodes.Select(e => e.ToState()));
        return next is null ? null : Episodes.First(e => e.Season == next.Season && e.Number == next.Number);
    }

    public EpisodeItem? Episode(int season, int number) => Episodes.FirstOrDefault(e => e.Season == season && e.Number == number);

    /// <summary>TMDB's genres once matched.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>Identified by hand (P4).</summary>
    public bool Identified { get; init; }

    /// <summary>TMDB's certification, episode length, rating and cast (none until matched online).</summary>
    public MediaExtras Extras { get; init; } = MediaExtras.None;

    /// <summary>Every episode with a file has been watched.</summary>
    public bool AllWatched
    {
        get
        {
            var episodes = Episodes.Where(e => e.FileId is not null && e.Season > 0).ToList();
            return episodes.Count > 0 && episodes.All(e => e.State.Watched);
        }
    }
}

/// <summary>
/// What the films and shows pages read and write. The real one is over the media database
/// (<see cref="DatabaseMediaLibrary"/>); tests use the same class over an in-memory database.
/// Called on the UI thread only.
/// </summary>
public interface IMediaLibrary
{
    IReadOnlyList<FilmItem> Films();

    IReadOnlyList<ShowItem> Shows();

    FilmItem? Film(long id);

    ShowItem? Show(long id);

    PlayState GetPlayState(long fileId);

    void SavePlayState(long fileId, PlayState state);

    /// <summary>Marks files watched or unwatched by hand (a film's parts, an episode, a season's episodes).</summary>
    void SetWatched(IReadOnlyList<long> fileIds, bool watched);

    /// <summary>The watchlist, newest first (kind "film" or "show", and the id); empty where there is none.</summary>
    IReadOnlyList<WatchlistEntry> Watchlist() => [];

    /// <summary>Who is in a film or show ("film" or "show") and where else in this library (the pause screen); empty where unknown.</summary>
    IReadOnlyList<CastLink> Cast(string kind, long id) => [];

    /// <summary>Puts a film or show on the watchlist, or takes it off.</summary>
    void SetOnWatchlist(string kind, long id, bool on) { }
}

/// <summary><see cref="IMediaLibrary"/> over a <see cref="MediaDatabase"/> (one connection, one thread).</summary>
public sealed class DatabaseMediaLibrary(MediaDatabase db, Func<DateTime>? utcNow = null) : IMediaLibrary
{
    public void SetWatched(IReadOnlyList<long> fileIds, bool watched) => db.SetWatched(fileIds, watched, (utcNow ?? (() => DateTime.UtcNow))());

    public IReadOnlyList<WatchlistEntry> Watchlist() => db.Watchlist();

    public IReadOnlyList<CastLink> Cast(string kind, long id) => db.CastWithAlsoIn(kind, id);

    public void SetOnWatchlist(string kind, long id, bool on) => db.SetOnWatchlist(kind, id, on);

    public IReadOnlyList<FilmItem> Films()
    {
        var pins = db.Pins(IdentifyPin.FilmKind);
        // Every film's files and every play state in one read each: this list is built on the
        // interface thread (Watch, Home's rows), and a query per film and per file held it 90 to
        // 140 ms on 500 films.
        var files = db.FilesOfFilms();
        var states = db.PlayStates();
        return [.. FilmGroups().Groups.Select(g => ToItem(g, pins,
            id => files.TryGetValue(id, out var list) ? list : [],
            id => states.TryGetValue(id, out var state) ? state : PlayState.None))];
    }

    public IReadOnlyList<ShowItem> Shows() { var pins = db.Pins(IdentifyPin.ShowKind); return db.Shows().Select(s => ToItem(s, pins)).ToList(); }

    /// <summary>The film, with every version, for any of the film rows it stands for.</summary>
    public FilmItem? Film(long id) =>
        FilmGroups().ById.TryGetValue(id, out var group) ? ToItem(group, db.Pins(IdentifyPin.FilmKind), db.FilesOfFilm, db.GetPlayState) : null;

    // The film rows, grouped, kept while media.db is unchanged (MediaDatabase.ChangeStamp moves
    // with every write, another process's included). Watch's top shelf asks for one film each
    // time focus rests on one; reading and grouping every film for it took 4 ms on 500 films.
    private sealed record GroupedFilms(MediaChangeStamp Stamp, IReadOnlyList<IReadOnlyList<Film>> Groups, IReadOnlyDictionary<long, IReadOnlyList<Film>> ById);

    private GroupedFilms? _groups;

    private GroupedFilms FilmGroups()
    {
        var stamp = db.ChangeStamp();
        if (_groups is { } kept && kept.Stamp == stamp) return kept;
        var groups = Groups(db.Films());
        var byId = new Dictionary<long, IReadOnlyList<Film>>();
        foreach (var group in groups)
            foreach (var film in group) byId[film.Id] = group;
        return _groups = new GroupedFilms(stamp, groups, byId);
    }

    public ShowItem? Show(long id) => db.Shows().FirstOrDefault(s => s.Id == id) is { } s ? ToItem(s, db.Pins(IdentifyPin.ShowKind)) : null;

    public PlayState GetPlayState(long fileId) => db.GetPlayState(fileId);

    public void SavePlayState(long fileId, PlayState state)
    {
        // The player is the only one that saves through here: what this save covered also goes
        // into the watch history for the play stats (marking watched by hand never does).
        var before = db.GetPlayState(fileId);
        db.SavePlayState(fileId, state);
        db.RecordWatch(fileId, before, state);
    }

    /// <summary>Film rows that are one film (FilmVersions.Group): the same TMDB id, or the same title and year.</summary>
    private static IReadOnlyList<IReadOnlyList<Film>> Groups(IReadOnlyList<Film> rows) =>
        Couch.Media.Versions.FilmVersions.Group(rows, f => f.TmdbId, f => f.Title, f => f.Year);

    private static FilmItem ToItem(IReadOnlyList<Film> rows, IReadOnlyDictionary<(string Title, int Year), IdentifyPin> pins,
        Func<long, IReadOnlyList<MediaFile>> filesOf, Func<long, PlayState> stateOf)
    {
        // The row that speaks for the film: one matched online, else the first.
        var f = rows.FirstOrDefault(r => r.TmdbId is not null) ?? rows[0];
        var versions = rows.SelectMany(r => Couch.Media.Versions.FilmVersions.Split(filesOf(r.Id)))
            .Select(v => Version(v, stateOf)).ToList();
        int preferred = Math.Max(0, Couch.Media.Versions.FilmVersions.Preferred(versions, v => v.Info, v => v.State.LastPlayedUtc));
        var chosen = versions.Count > 0 ? versions[preferred] : new FilmVersionItem([], PlayState.None, null, Couch.Media.Versions.VersionInfo.Unknown);
        // Identified by hand (P4): the chosen entry's name and year, not the file's. The pin may be on
        // any row of the group, not only the one that speaks for it.
        var pin = pins.GetValueOrDefault((f.Title, f.Year ?? 0))
            ?? rows.Select(r => pins.GetValueOrDefault((r.Title, r.Year ?? 0))).FirstOrDefault(p => p is not null);
        return new FilmItem(f.Id, pin?.Title ?? f.Title, pin is null ? f.Year : pin.Year, f.Overview ?? rows.Select(r => r.Overview).FirstOrDefault(o => o is not null),
            f.Poster ?? rows.Select(r => r.Poster).FirstOrDefault(p => p is not null), f.Fanart ?? rows.Select(r => r.Fanart).FirstOrDefault(p => p is not null),
            chosen.Files, chosen.State, rows.Min(r => r.AddedUtc))
            {
                CurrentFile = chosen.CurrentFile, Genres = f.Genres, Extras = f.Extras, Identified = pin is not null,
                Versions = versions, Preferred = preferred, RowIds = [.. rows.Select(r => r.Id)],
            };
    }

    /// <summary>
    /// One version's parts, and where its playback stands: the part stopped part-way most recently,
    /// else the one after the last part watched, else the first.
    /// </summary>
    private static FilmVersionItem Version(IReadOnlyList<MediaFile> files, Func<long, PlayState> stateOf)
    {
        var states = files.Select(x => (File: x, State: stateOf(x.Id))).ToList();
        var resumable = states.Where(s => s.State.ResumeSeconds is not null).ToList();
        var current = resumable.Count > 0 ? resumable.MaxBy(s => s.State.LastPlayedUtc) : states.FirstOrDefault();
        // A film is watched when its last part is (stacked films play part after part).
        var state = current.File is null ? PlayState.None : current.State;
        if (states.Count > 1 && resumable.Count == 0)
        {
            int watched = states.FindLastIndex(s => s.State.Watched);
            if (watched == states.Count - 1) state = states[^1].State;
            else if (watched >= 0)
            {
                // Part 1 watched and part 2 not: the film is not watched, and carries on with part 2.
                current = states[watched + 1];
                state = current.State with { LastPlayedUtc = states.Max(s => s.State.LastPlayedUtc) };
            }
        }
        return new FilmVersionItem(files, state, current.File, Couch.Media.Versions.FilmVersions.Parse(files[0].Path, files.Sum(x => x.Size)));
    }

    private ShowItem ToItem(Show s, IReadOnlyDictionary<(string Title, int Year), IdentifyPin> pins)
    {
        var seasons = db.Seasons(s.Id);
        var episodes = db.Episodes(s.Id);
        var files = new Dictionary<long, MediaFile?>();
        MediaFile? FileOf(long id) => files.TryGetValue(id, out var f) ? f : files[id] = db.FileById(id);

        var items = episodes.Select(e =>
        {
            var file = e.FileId is { } id ? FileOf(id) : null;
            var state = file is null ? PlayState.None : db.GetPlayState(file.Id);
            return new EpisodeItem(e.Id, e.ShowId, e.Season, e.Number, e.Title, e.Overview, e.Thumb, e.Aired,
                file?.Id, file?.Path, state, file?.AddedUtc);
        }).ToList();

        var seasonItems = seasons
            .Select(se => new SeasonItem(se.Id, se.Number, se.Poster, items.Where(e => e.Season == se.Number).ToList()))
            .Where(se => se.Episodes.Count > 0)
            // Specials last, as Kodi lists them.
            .OrderBy(se => se.IsSpecials ? int.MaxValue : se.Number)
            .ToList();
        var pin = pins.GetValueOrDefault((s.Title, s.Year ?? 0));
        return new ShowItem(s.Id, pin?.Title ?? s.Title, pin is null ? s.Year : pin.Year, s.Overview, s.Poster, s.Fanart, seasonItems, s.AddedUtc)
            { Genres = s.Genres, Extras = s.Extras, Identified = pin is not null };
    }
}
