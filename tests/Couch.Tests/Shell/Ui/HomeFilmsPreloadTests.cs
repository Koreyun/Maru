using Avalonia.VisualTree;
using Couch.Core.Profiles;
using Couch.Media.Data;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>The films read ahead (HomeFilmsPreload): read only, fresh, the same Continue, presses at once, no second build.</summary>
public sealed class HomeFilmsPreloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-preload-" + Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "media.db");

    private const string SinnersFile = @"Films\Sinners (2025)\Sinners (2025).mkv";
    private const string HeatFile = @"Films\Heat (1995)\Heat (1995).mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";

    public HomeFilmsPreloadTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        HomeFilmsPreload.Reset();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The library as the last shell left it: Sinners watched part-way last, its connection still open.</summary>
    private MediaWorld LastRun()
    {
        var w = new MediaWorld(DbPath);
        w.Add(SinnersFile, HeatFile, Ep1);
        w.Played(Ep1, resume: 600, duration: 3000, count: 0, Now.AddDays(-3));
        w.Played(SinnersFile, resume: 2400, duration: 8200, count: 0, Now.AddHours(-1)); // its very last second
        return w;
    }

    private FilmSnapshot ReadAhead()
    {
        using var reader = MediaDatabase.OpenReadOnly(DbPath, Serilog.Core.Logger.None);
        return HomeFilmsPreload.Read(reader);
    }

    private static PreloadedHomeFilms Preloaded(FilmSnapshot s, Func<IHomeFilms> real) => new(s, () => ProfileScope.Everyone, real);

    [Fact]
    public void A_library_from_before_a_late_extras_column_is_read_ahead_without_it()
    {
        // The first start after an update that added media_extras.logo_url: the file has not been
        // migrated yet (the shell's own connection does that when the library opens), and the
        // reader never migrates. It used to throw "no such column: x.logo_url" and Home built again.
        using (LastRun()) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            raw.Open();
            using var drop = raw.CreateCommand();
            drop.CommandText = "ALTER TABLE media_extras DROP COLUMN logo_url";
            drop.ExecuteNonQuery();
        }

        var snap = ReadAhead();
        Assert.Equal(2400, snap.Films.Single(f => f.Title == "Sinners").State.ResumeSeconds);

        // The shell's own connection adds the column back as before, and the reader then reads it.
        using (MediaDatabase.Open(DbPath, Serilog.Core.Logger.None)) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.NotEmpty(ReadAhead().Films);
    }

    [Fact]
    public void A_read_only_reader_sees_the_last_save_even_with_the_writer_still_open()
    {
        using var w = LastRun(); // not closed: its last commit may still be in the WAL
        var snap = ReadAhead();
        Assert.Equal(2400, snap.Films.Single(f => f.Title == "Sinners").State.ResumeSeconds);
        Assert.Empty(snap.Watchlist); // no watchlist table yet, and a reader makes none
        Assert.Throws<FileNotFoundException>(() => MediaDatabase.OpenReadOnly(Path.Combine(_dir, "none.db"), Serilog.Core.Logger.None));
    }

    [Fact]
    public void The_read_ahead_gives_the_same_continue_order_as_the_library_film_first_after_a_game()
    {
        using var w = LastRun();
        var ahead = Preloaded(ReadAhead(), () => throw new InvalidOperationException("no press here"));
        Assert.Equal(new FakeLiveFilms(w).ContinueWatching().Select(f => f.Key), ahead.ContinueWatching().Select(f => f.Key));

        // A game played two hours ago, Sinners an hour ago: Sinners leads Continue on the first build.
        var vm = new HomeViewModel(State(Steam("1", "Hades", Now.AddHours(-2))), TimeZoneInfo.Utc, () => ahead);
        Assert.Equal("Sinners", vm.Rows.Single(r => r.Title == HomeViewModel.Continue).Continue[0].Title);
    }

    [Fact]
    public void Presses_before_the_library_opens_find_it_then_and_art_waits_for_it() => Headless.Run(() =>
    {
        using var w = LastRun();
        var opened = new FakeLiveFilms(w);
        int asked = 0;
        var ahead = Preloaded(ReadAhead(), () => { asked++; return opened; });
        var film = ahead.ContinueWatching().First();

        ahead.LoadArt(film, new Avalonia.Controls.Border(), _ => { });
        Assert.Equal(1, ahead.WaitingArt);           // no library yet: the art waits
        ahead.Open(film);                             // A within the first moment
        ahead.OpenDetails(film);                      // X, Details
        ahead.MarkWatched(film);                      // X, Mark as watched
        Assert.Equal(3, asked);                       // each press found the media side at press time
        Assert.Equal([film.Key, "details:" + film.Key, "watched:" + film.Key], opened.Pressed);
        Assert.Equal(0, ahead.WaitingArt);            // the first press opened it: the waiting art loaded
        Assert.Equal(1, opened.ArtLoads);
    });

    [Fact]
    public void Home_built_with_the_read_ahead_starts_on_the_shelf_and_is_not_built_again_when_the_library_opens() => Headless.Run(() =>
    {
        using var w = LastRun();
        var opened = new FakeLiveFilms(w);
        var ahead = Preloaded(ReadAhead(), () => opened);
        var changes = new MediaChanges();
        bool libraryOpen = false;
        var ctx = new GamesContext
        {
            Library = State(Steam("1", "Hades", Now.AddHours(-2))),
            Films = () => libraryOpen ? opened : ahead,
            FilmChanges = changes,
        };
        using var ui = new ShellUi();
        var home = (HomePage)ui.Show(new HomePage(ctx));
        CouchMediaTile SinnersTile() => home.GetVisualDescendants().OfType<CouchMediaTile>().First(t => t.Title == "Sinners");
        var first = SinnersTile();
        Assert.False(Couch.Shell.Host.FocusController.AwayFromStart(home)); // Play on the shelf
        // Remove from Continue on a read-ahead tile is there before the library opens.
        var item = new HomeViewModel(ctx.Library, TimeZoneInfo.Utc, () => ahead).ContinueItems().First(i => i.Title == "Sinners");
        Assert.Contains(home.ContinueChoices(item), c => c.Title == HomePage.RemoveFromContinue);

        libraryOpen = true;
        changes.Changed(MediaChanges.LibraryOpened);
        Headless.Settle();
        Assert.Same(first, SinnersTile());            // not built again
        Assert.True(opened.ArtLoads > 0);             // the art that waited went to the library

        changes.Changed("play state saved");          // a real change afterwards: built again
        Headless.Settle();
        Assert.NotSame(first, SinnersTile());
    });

    /// <summary>The library side, as MediaHomeFilms would answer, recording presses and art loads.</summary>
    private sealed class FakeLiveFilms(MediaWorld w) : IHomeFilms
    {
        public List<string> Pressed { get; } = [];
        public int ArtLoads { get; private set; }
        public IReadOnlyList<HomeFilm> ContinueWatching() =>
            [.. WatchRows.Continuing(w.Library.Films(), w.Library.Shows(), Couch.Media.Playback.PlaybackRules.Default)
                .Select(c => new HomeFilm(c.Tile.Id, c.Tile.Title, c.Tile.Subtitle, "", null) { Key = c.Tile.Kind.ToString().ToLowerInvariant() + ":" + c.Tile.Id, About = c.About })];
        public IReadOnlyList<HomeFilm> RecentlyAdded() => [];
        public void Open(HomeFilm item) => Pressed.Add(item.Key);
        public void OpenSpace() { }
        public void OpenDetails(HomeFilm item) => Pressed.Add("details:" + item.Key);
        public void MarkWatched(HomeFilm item) => Pressed.Add("watched:" + item.Key);
        public void LoadArt(HomeFilm film, Avalonia.Controls.Control tile, Action<Avalonia.Media.IImage?> set) => ArtLoads++;
        public void LoadShelfArt(HomeFilm film, Action<Avalonia.Media.IImage?> set) => ArtLoads++;
    }
}
