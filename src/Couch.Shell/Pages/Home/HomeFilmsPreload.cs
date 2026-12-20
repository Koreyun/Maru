using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Shell.Pages.Media;
using Serilog;

namespace Couch.Shell.Pages.Home;

/// <summary>The films, shows and watchlist as one read of media.db saw them.</summary>
public sealed record FilmSnapshot(IReadOnlyList<FilmItem> Films, IReadOnlyList<ShowItem> Shows, IReadOnlyList<WatchlistEntry> Watchlist, double ReadMs);

/// <summary>
/// The films read ahead: the
/// media library opens just after Home's first frame, and Home used to be built again then. Now a
/// worker started with the shell opens media.db read only (a second connection; it is in WAL mode,
/// so the reader sees everything committed, the last second of the previous run included, and
/// blocks nothing), reads the films, shows and watchlist in one read transaction and closes it.
/// When it is done before Home builds, Home's first build has the film rows (through
/// <see cref="PreloadedHomeFilms"/>) and the library opening later changes nothing on screen.
/// When it is not ready, or anything fails, Home goes the old way: built again when the library opens.
/// </summary>
public static class HomeFilmsPreload
{
    private static Task<FilmSnapshot?>? _read;
    private static PreloadedHomeFilms? _home;

    /// <summary>Starts the read on a worker (once per process).</summary>
    public static void Start(string mediaDbPath, ILogger log)
    {
        if (_read is not null) return;
        _read = Task.Run(() =>
        {
            try
            {
                using var db = MediaDatabase.OpenReadOnly(mediaDbPath, log);
                var snapshot = Read(db);
                log.Line($"home: films read ahead ({snapshot.Films.Count} films, {snapshot.Shows.Count} shows, {snapshot.Watchlist.Count} on the watchlist) in {snapshot.ReadMs:0} ms, read only");
                return snapshot;
            }
            catch (Exception ex)
            {
                log.Line($"home: films not read ahead ({ex.GetType().Name}: {ex.Message}); Home takes them when the library opens");
                return (FilmSnapshot?)null;
            }
        });
    }

    /// <summary>One consistent read of what Home's film rows need (public for tests).</summary>
    public static FilmSnapshot Read(MediaDatabase db)
    {
        var watch = Stopwatch.StartNew();
        var library = new DatabaseMediaLibrary(db);
        return db.InOneRead(() =>
        {
            var films = library.Films();
            var shows = library.Shows();
            IReadOnlyList<WatchlistEntry> listed;
            try { listed = library.Watchlist(); }
            catch (Microsoft.Data.Sqlite.SqliteException) { listed = []; } // no watchlist table yet (a reader cannot make it)
            return new FilmSnapshot(films, shows, listed, watch.Elapsed.TotalMilliseconds);
        });
    }

    /// <summary>
    /// Home's films from the read ahead when it is ready, else null (Home builds without films and
    /// takes them when the library opens). One instance, so the art it waits to load is kept in one place.
    /// </summary>
    public static PreloadedHomeFilms? Home(Func<ProfileScope> scope, Func<IHomeFilms> real)
    {
        if (_home is not null) return _home;
        if (_read is not { IsCompletedSuccessfully: true } done || done.Result is not { } snapshot) return null;
        return _home = new PreloadedHomeFilms(snapshot, scope, real);
    }

    /// <summary>Tests: forget the read ahead.</summary>
    public static void Reset(Task<FilmSnapshot?>? read = null) { _read = read; _home = null; }
}

/// <summary>
/// Home's film rows from the read ahead, before the media library has opened. Rows come from the
/// snapshot, with the profile's limits applied on the interface thread as they are asked for (as
/// ProfileMediaLibrary does); every press finds the media side at press time (opening it then if it
/// has not yet: MediaRoute.For), never a provider captured earlier; art asked for before the
/// library opened is loaded once it has.
/// </summary>
public sealed class PreloadedHomeFilms(FilmSnapshot snapshot, Func<ProfileScope> scope, Func<IHomeFilms> real) : IHomeFilms
{
    private readonly List<Action<IHomeFilms>> _waitingArt = [];
    private IHomeFilms? _attached;

    private IReadOnlyList<FilmItem> Films()
    {
        var s = scope();
        return s.Kids ? [.. snapshot.Films.Where(f => s.AllowsWatch(f.Extras.Certification))] : snapshot.Films;
    }

    private IReadOnlyList<ShowItem> Shows()
    {
        var s = scope();
        return s.Kids ? [.. snapshot.Shows.Where(x => s.AllowsWatch(x.Extras.Certification))] : snapshot.Shows;
    }

    public IReadOnlyList<HomeFilm> ContinueWatching() =>
        [.. WatchRows.Continuing(Films(), Shows(), PlaybackRules.Default)
            .Select(c => MediaHomeFilms.ToHome(c.Tile) with { About = c.About, DetailsTarget = c.Details, WatchTarget = c.MarkWatched })];

    public IReadOnlyList<HomeFilm> RecentlyAdded() => [.. WatchRows.RecentlyAdded(Films(), Shows()).Select(MediaHomeFilms.ToHome)];

    public IReadOnlyList<HomeFilm> Watchlist() => [.. WatchRows.Watchlist(snapshot.Watchlist, Films(), Shows()).Select(MediaHomeFilms.ToHome)];

    // Presses: the media side as it is now (opened on the spot if need be).
    public void Open(HomeFilm item) => Real().Open(item);
    public void OpenSpace() => Real().OpenSpace();
    public void OpenDetails(HomeFilm item) => Real().OpenDetails(item);
    public void MarkWatched(HomeFilm item) => Real().MarkWatched(item);

    public void LoadArt(HomeFilm film, Control tile, Action<IImage?> set)
    {
        if (_attached is { } now) now.LoadArt(film, tile, set);
        else _waitingArt.Add(r => r.LoadArt(film, tile, set));
    }

    public void LoadShelfLogo(HomeFilm film, Action<IImage?> set)
    {
        if (_attached is { } now) now.LoadShelfLogo(film, set);
        else _waitingArt.Add(r => r.LoadShelfLogo(film, set));
    }

    public void LoadShelfArt(HomeFilm film, Action<IImage?> set)
    {
        if (_attached is { } now) now.LoadShelfArt(film, set);
        else _waitingArt.Add(r => r.LoadShelfArt(film, set));
    }

    /// <summary>The media library has opened: the art that waited loads now.</summary>
    public void Attach() => Real();

    /// <summary>Art waiting for the library (tests).</summary>
    public int WaitingArt => _waitingArt.Count;

    private IHomeFilms Real()
    {
        var r = real();
        if (_attached is null)
        {
            _attached = r;
            foreach (var load in _waitingArt) load(r);
            _waitingArt.Clear();
        }
        return r;
    }
}
