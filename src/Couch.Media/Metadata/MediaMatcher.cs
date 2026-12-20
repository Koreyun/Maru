using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Scanning;
using Serilog;

namespace Couch.Media.Metadata;

public sealed record MatchResult(int FilmsMatched, int ShowsMatched, int LocalArtworkFound, bool WentOffline);

/// <summary>
/// Fills in details and artwork after a scan. Local artwork next to the files is always
/// looked for and always wins. Which TMDB entry a film or show is comes from, in order:
/// <list type="number">
/// <item>the person's own choice (Identify, <see cref="IdentifyPin"/>): never replaced by a scan;</item>
/// <item>a .nfo beside it with a TMDB or IMDb id (<see cref="NfoReader"/>), as Kodi honours one before any search;</item>
/// <item>a search by the name and year the files give, asked only for films and shows not yet
/// matched; a title TMDB does not know is asked again after <see cref="RecheckAfter"/>.</item>
/// </list>
/// With no key, or when TMDB cannot be reached, the library keeps the titles from the file
/// names and the local artwork, and nothing is marked as checked, so matching happens once a
/// key or the network is there.
/// </summary>
public sealed class MediaMatcher(MediaDatabase db, IMetadataClient client, IMediaFileSystem files, ILogger log, Func<DateTime>? utcNow = null)
{
    public TimeSpan RecheckAfter { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// The country whose certifications are wanted (the RatingCountry setting), or null. A record
    /// whose certification is another country's (fetched before the country changed, or TMDB had
    /// none for it then) is asked for again after <see cref="RecheckAfter"/>.
    /// </summary>
    public string? CertificationCountry { get; init; }

    /// <summary>Whether a matched film's or show's full record should be asked for (again).</summary>
    internal bool ExtrasDue(MediaExtras extras) =>
        extras.CheckedUtc is null
        || !extras.LogoAsked // checked before logos were asked for (visual upgrade 3): once more
        || !extras.ImdbAsked // checked before the IMDb id was kept: once more
        || (CertificationCountry is { Length: > 0 } want && extras.Certification is { } c
            && !string.Equals(c.Board, want, StringComparison.OrdinalIgnoreCase) && Due(extras.CheckedUtc));

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);

    /// <summary>One pass's state: still online, and what was found.</summary>
    private sealed class Pass(bool online)
    {
        public bool Online = online;
        public bool WentOffline;
        public int Films, Shows, Local, Extras;
    }

    private void Offline(Pass pass, MetadataUnavailableException ex)
    {
        log.Warn($"media: {ex.Message}; using names from the files and local artwork for now");
        pass.Online = false;
        pass.WentOffline = true;
    }

    public async Task<MatchResult> MatchAsync(CancellationToken ct = default)
    {
        var pass = Start();
        var filmFiles = db.Films().ToDictionary(f => f, f => db.FilesOfFilm(f.Id));
        var filmsPerFolder = FilmsPerFolder(filmFiles);
        foreach (var (film, fileList) in filmFiles)
        {
            ct.ThrowIfCancellationRequested();
            await MatchFilm(pass, film, fileList, filmsPerFolder, ct);
        }
        foreach (var show in db.Shows())
        {
            ct.ThrowIfCancellationRequested();
            await MatchShow(pass, show, ct);
        }
        log.Line($"media: details: {pass.Films} film(s) and {pass.Shows} show(s) matched online, {pass.Extras} full record(s), {pass.Local} with local artwork" +
                 (pass.WentOffline ? "; TMDB unavailable, will try again next scan" : ""));
        return Result(pass);
    }

    /// <summary>Matches one film again (after Identify or its undo), the same way a scan does.</summary>
    public async Task<MatchResult> MatchFilmAsync(long filmId, CancellationToken ct = default)
    {
        var pass = Start();
        var filmFiles = db.Films().ToDictionary(f => f, f => db.FilesOfFilm(f.Id));
        if (filmFiles.Keys.FirstOrDefault(f => f.Id == filmId) is { } film)
            await MatchFilm(pass, film, filmFiles[film], FilmsPerFolder(filmFiles), ct);
        return Result(pass);
    }

    /// <summary>Matches one show again (after Identify or its undo).</summary>
    public async Task<MatchResult> MatchShowAsync(long showId, CancellationToken ct = default)
    {
        var pass = Start();
        if (db.Shows().FirstOrDefault(s => s.Id == showId) is { } show) await MatchShow(pass, show, ct);
        return Result(pass);
    }

    private static MatchResult Result(Pass pass) => new(pass.Films, pass.Shows, pass.Local, pass.WentOffline);

    private Pass Start()
    {
        bool online = client.IsAvailable;
        if (!online) log.Line("media: no TMDB key; using names from the files and local artwork");
        return new Pass(online);
    }

    private static Dictionary<string, int> FilmsPerFolder(Dictionary<Film, IReadOnlyList<MediaFile>> filmFiles) => filmFiles
        .SelectMany(kv => kv.Value.Select(file => (dir: Path.GetDirectoryName(file.Path) ?? "", film: kv.Key.Id)))
        .GroupBy(x => x.dir, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Select(x => x.film).Distinct().Count(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The stored picture was a file beside the film, and it is gone while the film's folder is
    /// there: the address the details service gave was never kept, so it is asked for again. Not
    /// while the drive is away.
    /// </summary>
    private bool PictureGone(string? stored, string? found, string film) =>
        found is null && stored is { Length: > 0 } && Path.IsPathRooted(stored) && !stored.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        && files.DirectoryExists(Path.GetDirectoryName(film) ?? "") && !files.FileExists(stored);

    // ---- films ----

    private async Task MatchFilm(Pass pass, Film film, IReadOnlyList<MediaFile> fileList, Dictionary<string, int> filmsPerFolder, CancellationToken ct)
    {
        var first = fileList.FirstOrDefault();
        if (first is null) return;
        bool ownFolder = filmsPerFolder.GetValueOrDefault(Path.GetDirectoryName(first.Path) ?? "") == 1;

        RemoteFilm? remote = null;
        bool replaced = false;
        if (pass.Online)
        {
            try
            {
                (remote, bool decided) = await FilmByChoice(film, first.Path, ownFolder, ct);
                if (decided)
                {
                    if (remote is not null) db.MarkFilmChecked(film.Id);
                }
                else if (film.TmdbId is null && Due(film.MatchCheckedUtc))
                {
                    remote = await client.FindFilmAsync(film.Title, film.Year, ct);
                    db.MarkFilmChecked(film.Id);
                }
                if (remote is not null)
                {
                    pass.Films++;
                    // A different entry than before (a .nfo added later, an Identify): nothing of the old one stays.
                    if (film.TmdbId is { } was && was != remote.TmdbId)
                    {
                        db.ClearFilmMatch(film.Id);
                        db.MarkFilmChecked(film.Id);
                        replaced = true;
                    }
                }
            }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }

        var art = LocalArtwork.ForFilm(files, first.Path, ownFolder);
        if (pass.Online && remote is null && film.TmdbId is { } again
            && (PictureGone(film.Poster, art.Poster, first.Path) || PictureGone(film.Fanart, art.Fanart, first.Path)))
        {
            try { remote = await client.GetFilmAsync(again, ct); }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }
        if (art.Poster is not null || art.Fanart is not null) pass.Local++;
        var details = new MediaDetails(remote?.TmdbId, remote?.Overview, art.Poster ?? remote?.PosterUrl, art.Fanart ?? remote?.FanartUrl, remote?.Genres);
        if (!details.IsEmpty) db.SetFilmDetails(film.Id, details);

        // TMDB's full record (certification, runtime, cast, collection, IMDb id): once per matched film.
        if (pass.Online && (remote?.TmdbId ?? film.TmdbId) is { } tmdbFilm && (replaced || ExtrasDue(film.Extras)))
        {
            try
            {
                var extras = await client.GetFilmExtrasAsync(tmdbFilm, ct);
                db.SetFilmExtras(film.Id, ToExtras(extras));
                if (extras is not null) pass.Extras++;
            }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }
    }

    /// <summary>
    /// The film's entry when the person or a .nfo has said which it is: (the entry, true) when
    /// that settles it (null when it is already the one matched, or the id names nothing), and
    /// (null, false) when the name search decides.
    /// </summary>
    private async Task<(RemoteFilm? Remote, bool Decided)> FilmByChoice(Film film, string videoPath, bool ownFolder, CancellationToken ct)
    {
        if (db.FilmPin(film) is { } pin)
        {
            if (film.TmdbId == pin.TmdbId) return (null, true);
            log.Line($"media: film \"{film.Title}\": identified by hand as TMDB {pin.TmdbId}");
            return (await client.GetFilmAsync(pin.TmdbId, ct), true);
        }
        if (NfoReader.ForFilm(files, videoPath, ownFolder) is not { } nfo) return (null, false);
        if (nfo.Ids.FilmTmdbId is { } id)
        {
            if (film.TmdbId == id) return (null, true);
            log.Line($"media: film \"{film.Title}\": {Path.GetFileName(nfo.Path)} says {nfo.Ids}");
            if (await client.GetFilmAsync(id, ct) is { } byId) return (byId, true);
        }
        // An IMDb id alone costs a lookup, so it is asked only while the film is not matched.
        else if (nfo.Ids.ImdbId is { } imdb)
        {
            if (film.TmdbId is not null || !Due(film.MatchCheckedUtc)) return (null, true);
            log.Line($"media: film \"{film.Title}\": {Path.GetFileName(nfo.Path)} says {nfo.Ids}");
            if (await client.FindFilmByImdbAsync(imdb, ct) is { } byImdb) return (byImdb, true);
        }
        log.Line($"media: film \"{film.Title}\": {Path.GetFileName(nfo.Path)} names nothing TMDB knows; matching by name");
        return (null, false);
    }

    // ---- shows ----

    private async Task MatchShow(Pass pass, Show show, CancellationToken ct)
    {
        var episodes = db.Episodes(show.Id);
        var paths = episodes.Where(e => e.FileId is not null)
            .ToDictionary(e => e.Id, e => db.FileById(e.FileId!.Value)?.Path);
        string? anyPath = paths.Values.FirstOrDefault(p => p is not null);
        if (anyPath is null) return;
        string showFolder = LocalArtwork.ShowFolder(anyPath);

        RemoteShow? remote = null;
        bool replaced = false;
        if (pass.Online)
        {
            try
            {
                (remote, bool decided) = await ShowByChoice(show, showFolder, ct);
                if (decided)
                {
                    if (remote is not null) db.MarkShowChecked(show.Id);
                }
                else if (show.TmdbId is null && Due(show.MatchCheckedUtc))
                {
                    remote = await client.FindShowAsync(show.Title, show.Year, ct);
                    db.MarkShowChecked(show.Id);
                }
                if (remote is not null)
                {
                    pass.Shows++;
                    if (show.TmdbId is { } was && was != remote.TmdbId)
                    {
                        db.ClearShowMatch(show.Id);
                        db.MarkShowChecked(show.Id);
                        replaced = true;
                    }
                }
            }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }

        var art = LocalArtwork.ForShow(files, showFolder);
        if (pass.Online && remote is null && show.TmdbId is { } again
            && (PictureGone(show.Poster, art.Poster, anyPath) || PictureGone(show.Fanart, art.Fanart, anyPath)))
        {
            try { remote = await client.GetShowAsync(again, ct); }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }
        if (art.Poster is not null || art.Fanart is not null) pass.Local++;
        var details = new MediaDetails(remote?.TmdbId, remote?.Overview, art.Poster ?? remote?.PosterUrl, art.Fanart ?? remote?.FanartUrl, remote?.Genres);
        if (!details.IsEmpty) db.SetShowDetails(show.Id, details);

        int? tmdbShow = remote?.TmdbId;

        if (pass.Online && (remote?.TmdbId ?? show.TmdbId) is { } tmdbShowId && (replaced || ExtrasDue(show.Extras)))
        {
            try
            {
                var extras = await client.GetShowExtrasAsync(tmdbShowId, ct);
                db.SetShowExtras(show.Id, ToExtras(extras));
                if (extras is not null) pass.Extras++;
            }
            catch (MetadataUnavailableException ex) { Offline(pass, ex); }
        }
        foreach (var season in episodes.GroupBy(e => (e.SeasonId, e.Season)))
        {
            string? seasonPath = season.Select(e => paths.GetValueOrDefault(e.Id)).FirstOrDefault(p => p is not null);
            if (seasonPath is not null && LocalArtwork.SeasonPoster(files, seasonPath, season.Key.Season) is { } sp)
                db.SetSeasonPoster(season.Key.SeasonId, sp);

            IReadOnlyList<RemoteEpisode> remoteEpisodes = [];
            // A show matched on an earlier scan has no remote record now, so its seasons were
            // never asked for again and a new episode kept its file name for ever. Its season is asked
            // for while it has an episode added lately with no
            // details yet (TMDB fills new episodes in over days); not on every scan for good.
            int? seasonShow = tmdbShow ?? (show.TmdbId is { } known && season.Any(e => NewWithoutDetails(e)) ? known : null);
            if (pass.Online && seasonShow is { } id)
            {
                try { remoteEpisodes = await client.GetSeasonAsync(id, season.Key.Season, ct); }
                catch (MetadataUnavailableException ex) { Offline(pass, ex); }
            }

            foreach (var ep in season)
            {
                var r = remoteEpisodes.FirstOrDefault(x => x.Number == ep.Number);
                string? thumb = paths.GetValueOrDefault(ep.Id) is { } p ? LocalArtwork.EpisodeThumb(files, p) : null;
                if (r is not null || thumb is not null)
                    db.SetEpisodeDetails(ep.Id, new EpisodeDetails(r?.Title, r?.Overview, thumb ?? r?.StillUrl, r?.Aired));
            }
        }
    }

    /// <summary>How long a new episode with no details is looked up again on each scan.</summary>
    public TimeSpan NewEpisodeLookup { get; init; } = TimeSpan.FromDays(30);

    private bool NewWithoutDetails(Episode e) =>
        e.Overview is null && e.FileId is { } f && db.FileById(f) is { } file && _now() - file.AddedUtc < NewEpisodeLookup;

    private async Task<(RemoteShow? Remote, bool Decided)> ShowByChoice(Show show, string showFolder, CancellationToken ct)
    {
        if (db.ShowPin(show) is { } pin)
        {
            if (show.TmdbId == pin.TmdbId) return (null, true);
            log.Line($"media: show \"{show.Title}\": identified by hand as TMDB {pin.TmdbId}");
            return (await client.GetShowAsync(pin.TmdbId, ct), true);
        }
        if (NfoReader.ForShow(files, showFolder) is not { } nfo) return (null, false);
        if (nfo.Ids.ShowTmdbId is { } id)
        {
            if (show.TmdbId == id) return (null, true);
            log.Line($"media: show \"{show.Title}\": {Path.GetFileName(nfo.Path)} says {nfo.Ids}");
            if (await client.GetShowAsync(id, ct) is { } byId) return (byId, true);
        }
        else if (nfo.Ids.ImdbId is { } imdb)
        {
            if (show.TmdbId is not null || !Due(show.MatchCheckedUtc)) return (null, true);
            log.Line($"media: show \"{show.Title}\": {Path.GetFileName(nfo.Path)} says {nfo.Ids}");
            if (await client.FindShowByImdbAsync(imdb, ct) is { } byImdb) return (byImdb, true);
        }
        log.Line($"media: show \"{show.Title}\": {Path.GetFileName(nfo.Path)} names nothing TMDB knows; matching by name");
        return (null, false);
    }

    /// <summary>What is saved for an answer; an empty answer is saved too, so it is not asked again
    /// on every scan.</summary>
    private MediaExtras ToExtras(RemoteExtras? r) =>
        r is null ? new MediaExtras(CheckedUtc: _now(), LogoUrl: "", ImdbId: "")
            : new MediaExtras(r.RuntimeMinutes, r.Certification, Cast: r.Cast, CollectionId: r.CollectionId, CollectionName: r.CollectionName,
                CheckedUtc: _now(), LogoUrl: r.LogoUrl ?? "", ImdbId: r.ImdbId ?? "");

    private bool Due(DateTime? checkedUtc) => checkedUtc is null || _now() - checkedUtc.Value >= RecheckAfter;
}
