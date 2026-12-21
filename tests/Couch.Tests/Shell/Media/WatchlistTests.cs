using Couch.Media.Data;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>The watchlist: media.db's side table, the Watch row, the film page's toggle.</summary>
public sealed class WatchlistTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private const string Heat = @"Films\Heat (1995)\Heat (1995).mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";

    public WatchlistTests() => _w.Add(Alien, Heat, Ep1);
    public void Dispose() => _w.Dispose();

    private FilmItem Film(string title) => _w.Library.Films().Single(f => f.Title == title);

    [Fact]
    public void Added_twice_is_one_entry_newest_first_and_it_comes_off_again()
    {
        var alien = Film("Alien"); var heat = Film("Heat");
        _w.Db.SetOnWatchlist(MediaDatabase.WatchlistFilm, alien.Id, true);
        _w.Now = _w.Now.AddMinutes(5);
        _w.Db.SetOnWatchlist(MediaDatabase.WatchlistFilm, heat.Id, true);
        _w.Db.SetOnWatchlist(MediaDatabase.WatchlistFilm, alien.Id, true); // again: keeps its first date
        Assert.Equal([heat.Id, alien.Id], _w.Db.Watchlist().Select(e => e.Id));
        _w.Db.SetOnWatchlist(MediaDatabase.WatchlistFilm, heat.Id, false);
        Assert.Equal([alien.Id], _w.Db.Watchlist().Select(e => e.Id));
    }

    [Fact]
    public void The_watch_row_has_what_is_on_the_list_and_drops_a_film_once_watched()
    {
        var lib = new DatabaseMediaLibrary(_w.Db, () => _w.Now);
        var alien = Film("Alien"); var show = lib.Shows().Single();
        lib.SetOnWatchlist(MediaDatabase.WatchlistFilm, alien.Id, true);
        _w.Now = _w.Now.AddMinutes(1);
        lib.SetOnWatchlist(MediaDatabase.WatchlistShow, show.Id, true);
        lib.SetOnWatchlist(MediaDatabase.WatchlistFilm, 9999, true); // gone from the library: skipped

        var row = WatchRows.Watchlist(lib.Watchlist(), lib.Films(), lib.Shows());
        Assert.Equal(["Severance", "Alien"], row.Select(t => t.Title)); // newest first

        lib.SetWatched([.. alien.AllFiles.Select(f => f.Id)], true);
        Assert.Equal(["Severance"], WatchRows.Watchlist(lib.Watchlist(), lib.Films(), lib.Shows()).Select(t => t.Title));
    }

    [Fact]
    public void The_film_page_offers_add_then_remove_and_the_watch_space_shows_the_row()
    {
        var lib = new DatabaseMediaLibrary(_w.Db, () => _w.Now);
        var alien = Film("Alien");
        var vm = new FilmDetailsViewModel(lib, alien.Id, Couch.Media.Playback.PlaybackRules.Default);
        vm.Load();
        var add = Assert.Single(vm.PageActions, a => a.Target is SetOnWatchlist);
        Assert.Equal("Add to watchlist", add.Label);
        var t = (SetOnWatchlist)add.Target;
        lib.SetOnWatchlist(t.Kind, t.Id, t.On);
        vm.Load();
        Assert.True(vm.OnWatchlist);
        Assert.Equal("Remove from watchlist", vm.Actions.Single(a => a.Target is SetOnWatchlist).Label);

        var home = new MediaHomeViewModel(lib, Couch.Media.Playback.PlaybackRules.Default, () => _w.Now);
        home.Load(hasFolders: true, scanning: false);
        Assert.Contains(home.Sections, s => s.Title == "Your watchlist" && s.Tiles.Any(x => x.Title == "Alien"));
    }
}
