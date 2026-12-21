using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Parsing;
using Couch.Tests.Fakes;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Media;

/// <summary>
/// The .nfo reader: Kodi's id tags and a bare address, in
/// both films' and shows' files, and where the matcher looks for them.
/// </summary>
public class NfoReaderTests
{
    [Theory]
    [InlineData("""<movie><title>The Matrix</title><uniqueid type="imdb" default="true">tt0133093</uniqueid><uniqueid type="tmdb">603</uniqueid></movie>""", 603, "tt0133093")]
    [InlineData("""<?xml version="1.0" encoding="UTF-8" standalone="yes" ?><movie><tmdbid>603</tmdbid><imdbid>tt0133093</imdbid></movie>""", 603, "tt0133093")]
    [InlineData("""<movie><id>tt0133093</id></movie>""", null, "tt0133093")]
    [InlineData("""<tvshow><uniqueid type='tvdb'>81189</uniqueid><uniqueid type='tmdb'>1396</uniqueid></tvshow>""", 1396, null)]
    [InlineData("""<movie><imdb_id>TT0133093</imdb_id></movie>""", null, "tt0133093")]
    public void Reads_Kodi_id_tags(string text, int? tmdb, string? imdb)
    {
        var ids = NfoReader.Parse(text);
        Assert.NotNull(ids);
        Assert.Equal(tmdb, ids.TmdbId);
        Assert.Equal(imdb, ids.ImdbId);
        Assert.Equal(NfoKind.Unknown, ids.Kind);
    }

    [Theory]
    [InlineData("https://www.themoviedb.org/movie/603-the-matrix", 603, null, NfoKind.Film)]
    [InlineData("  http://themoviedb.org/movie/603\r\n", 603, null, NfoKind.Film)]
    [InlineData("https://www.themoviedb.org/tv/1396-breaking-bad?language=en-US", 1396, null, NfoKind.Show)]
    [InlineData("https://www.imdb.com/title/tt0133093/", null, "tt0133093", NfoKind.Unknown)]
    [InlineData("<movie><title>Matrix</title></movie>\nhttps://www.themoviedb.org/movie/603", 603, null, NfoKind.Film)]
    public void Reads_a_bare_address(string text, int? tmdb, string? imdb, NfoKind kind)
    {
        var ids = NfoReader.Parse(text);
        Assert.NotNull(ids);
        Assert.Equal(tmdb, ids.TmdbId);
        Assert.Equal(imdb, ids.ImdbId);
        Assert.Equal(kind, ids.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<movie><title>The Matrix</title><year>1999</year></movie>")]
    [InlineData("Ripped by me, enjoy")]
    [InlineData("<movie><uniqueid type=\"tmdb\">0</uniqueid></movie>")]
    public void A_file_naming_nothing_is_nothing(string text) => Assert.Null(NfoReader.Parse(text));

    [Fact]
    public void A_show_address_does_not_name_a_film()
    {
        var ids = NfoReader.Parse("https://www.themoviedb.org/tv/1396")!;
        Assert.Null(ids.FilmTmdbId);
        Assert.Equal(1396, ids.ShowTmdbId);
    }

    [Fact]
    public void A_film_reads_its_own_nfo_then_movie_nfo_only_in_its_own_folder()
    {
        var fs = new FakeMediaFileSystem()
            .AddText(@"D:\Films\Shared\Heat.nfo", "<movie><tmdbid>949</tmdbid></movie>")
            .AddText(@"D:\Films\Shared\movie.nfo", "<movie><tmdbid>1</tmdbid></movie>")
            .AddText(@"D:\Films\Alien (1979)\movie.nfo", "https://www.themoviedb.org/movie/348")
            .AddText(@"D:\Films\Lawrence\Lawrence of Arabia (1962).nfo", "<movie><tmdbid>947</tmdbid></movie>");

        Assert.Equal(949, NfoReader.ForFilm(fs, @"D:\Films\Shared\Heat.mkv", ownFolder: false)!.Value.Ids.TmdbId);
        Assert.Null(NfoReader.ForFilm(fs, @"D:\Films\Shared\Other.mkv", ownFolder: false)); // movie.nfo is not this film's
        Assert.Equal(348, NfoReader.ForFilm(fs, @"D:\Films\Alien (1979)\Alien (1979).mkv", ownFolder: true)!.Value.Ids.TmdbId);
        Assert.Equal(947, NfoReader.ForFilm(fs, @"D:\Films\Lawrence\Lawrence of Arabia (1962) cd1.mkv", ownFolder: true)!.Value.Ids.TmdbId);
    }

    [Fact]
    public void A_show_reads_tvshow_nfo_in_its_folder()
    {
        var fs = new FakeMediaFileSystem().AddText(@"D:\Shows\Breaking Bad\tvshow.nfo", "<tvshow><uniqueid type=\"tmdb\">1396</uniqueid></tvshow>");
        Assert.Equal(1396, NfoReader.ForShow(fs, @"D:\Shows\Breaking Bad")!.Value.Ids.TmdbId);
    }
}

/// <summary>TMDB's list search, lookups by id and by IMDb id (recorded answers, no network).</summary>
public class TmdbIdentifyClientTests
{
    private readonly RecordedTmdb _tmdb = new();
    private readonly List<string> _log = [];

    private TmdbClient Client() => new(new HttpClient(_tmdb), new TmdbOptions { ApiKey = "0123456789abcdef0123456789abcdef" }, ListSink.Logger(_log));

    [Fact]
    public async Task Search_lists_every_answer_in_TMDB_order_with_year_and_synopsis()
    {
        _tmdb.On(u => u.AbsolutePath == "/3/search/movie", "tmdb_search_movie_alien.json");
        var list = await Client().SearchFilmsAsync("Alien", null);
        Assert.Equal([945961, 348, 679], list.Select(f => f.TmdbId));
        Assert.Equal(1979, list[1].Year);
        Assert.StartsWith("A commercial towing ship", list[1].Overview);
        Assert.DoesNotContain(_log, l => l.Contains("0123456789abcdef"));
    }

    [Fact]
    public async Task A_year_that_finds_nothing_is_dropped_rather_than_showing_an_empty_list()
    {
        _tmdb.On(u => u.AbsolutePath == "/3/search/movie" && u.Query.Contains("year=1978"), "tmdb_search_empty.json")
             .On(u => u.AbsolutePath == "/3/search/movie", "tmdb_search_movie_alien.json");
        var list = await Client().SearchFilmsAsync("Alien", 1978);
        Assert.Equal(3, list.Count);
        Assert.Equal(2, _tmdb.Requests.Count);
    }

    [Fact]
    public async Task Gets_a_film_and_a_show_by_id_and_finds_by_IMDb_id()
    {
        _tmdb.On(u => u.AbsolutePath == "/3/movie/603", "tmdb_movie_603.json")
             .On(u => u.AbsolutePath == "/3/tv/1396", "tmdb_tv_1396.json")
             .On(u => u.AbsolutePath == "/3/find/tt0133093" && u.Query.Contains("external_source=imdb_id"), "tmdb_find_tt0133093.json");
        var client = Client();

        var film = await client.GetFilmAsync(603);
        Assert.Equal("The Matrix", film!.Title);
        Assert.Equal(1999, film.Year);
        Assert.Equal(["Action", "Science Fiction"], film.Genres);
        Assert.Equal("https://image.tmdb.org/t/p/w500/f89U3ADr1oiB1s9GkdPOEpXUk5H.jpg", film.PosterUrl);

        var show = await client.GetShowAsync(1396);
        Assert.Equal("Breaking Bad", show!.Title);
        Assert.Equal(2008, show.Year);

        Assert.Equal(603, (await client.FindFilmByImdbAsync("tt0133093"))!.TmdbId);
        Assert.Null(await client.FindShowByImdbAsync("tt0133093"));
        Assert.Null(await client.GetFilmAsync(1)); // 404: no such film
    }
}

/// <summary>
/// Identify (P4): a film or show pinned by hand to a TMDB entry keeps it through every rescan,
/// even leaving the library and coming back; a .nfo is honoured before any search; Undo goes
/// back to matching by name; and media.db stays readable by the installed build.
/// </summary>
public sealed class IdentifyTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly DateTime _now = new(2026, 11, 16, 20, 0, 0, DateTimeKind.Utc);
    private readonly MediaDatabase _db;
    private readonly FakeMediaFileSystem _fs = new();
    private readonly FakeTmdb _tmdb = new();

    public IdentifyTests() => _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);

    public void Dispose() => _db.Dispose();

    private void Index(params string[] folders) => new MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(2027)).Update(folders);

    private MediaMatcher Matcher() => new(_db, _tmdb, _fs, ListSink.Logger(_log), () => _now);

    private MediaIdentify Identify() => new(_db, _tmdb, _fs, ListSink.Logger(_log), () => _now);

    /// <summary>A misnamed film: the name search finds the wrong one.</summary>
    private const string Misnamed = @"D:\Films\Alien (1979)\Alien (1979).mkv";

    [Fact]
    public async Task A_pinned_film_keeps_its_choice_through_rescans()
    {
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        var film = Assert.Single(_db.Films());
        Assert.Equal(348, film.TmdbId); // the name search's answer

        var choices = await Identify().SearchAsync(IdentifyKind.Film, "Aliens", 1986);
        var aliens = Assert.Single(choices, c => c.TmdbId == 679);
        await Identify().ChooseAsync(IdentifyKind.Film, film.Id, aliens);

        film = Assert.Single(_db.Films());
        Assert.Equal(679, film.TmdbId);
        Assert.Equal("Space marines and Ripley return.", film.Overview);
        Assert.Equal("https://img/679-poster.jpg", film.Poster);
        Assert.NotNull(film.Extras.CheckedUtc); // the full record fetched for the new entry
        Assert.Equal(679, _tmdb.ExtrasAskedFor.Last());
        Assert.Equal("Aliens", _db.FilmPin(film)!.Title);

        // Rescans: nothing searches by name again, nothing replaces the choice.
        int searches = _tmdb.NameSearches;
        _fs.Add(@"D:\Films\Heat (1995)\Heat (1995).mkv");
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        await Matcher().MatchAsync();
        film = _db.Films().Single(f => f.Title == "Alien");
        Assert.Equal(679, film.TmdbId);
        Assert.Equal(searches + 1, _tmdb.NameSearches); // only Heat was searched
    }

    [Fact]
    public async Task The_choice_comes_back_with_the_files_after_they_were_away()
    {
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        long id = _db.Films().Single().Id;
        await Identify().ChooseAsync(IdentifyKind.Film, id, new IdentifyChoice(679, "Aliens", 1986, null, null));

        // The film's files are away: it leaves the library; then it comes back as a new row.
        _fs.Add(@"D:\Films\Heat (1995)\Heat (1995).mkv");
        _fs.Files.Remove(Misnamed);
        Index(@"D:\Films");
        Assert.DoesNotContain(_db.Films(), f => f.Title == "Alien");
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        await Matcher().MatchAsync();

        var film = _db.Films().Single(f => f.Title == "Alien");
        Assert.NotEqual(id, film.Id);
        Assert.Equal(679, film.TmdbId);
        Assert.Equal(1, _tmdb.NameSearches); // Heat only
    }

    [Fact]
    public async Task Undo_identify_goes_back_to_matching_by_name()
    {
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        long id = _db.Films().Single().Id;
        await Identify().ChooseAsync(IdentifyKind.Film, id, new IdentifyChoice(679, "Aliens", 1986, null, null));
        Assert.Equal(679, _db.Films().Single().TmdbId);

        await Identify().UndoAsync(IdentifyKind.Film, id);

        var film = _db.Films().Single();
        Assert.Null(_db.FilmPin(film));
        Assert.Equal(348, film.TmdbId);
        Assert.Equal("The original.", film.Overview);
        Assert.Contains(_log, l => l.Contains("identify undone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_show_is_identified_and_its_episodes_follow()
    {
        _fs.Add(@"D:\Shows\Office\Season 1\Office S01E01.mkv");
        Index(@"D:\Shows");
        var show = Assert.Single(_db.Shows());
        await Identify().ChooseAsync(IdentifyKind.Show, show.Id, new IdentifyChoice(2316, "The Office", 2005, null, null));

        show = Assert.Single(_db.Shows());
        Assert.Equal(2316, show.TmdbId);
        Assert.Equal("Pilot (US)", _db.Episodes(show.Id).Single().Title);
        await Matcher().MatchAsync();
        Assert.Equal(2316, _db.Shows().Single().TmdbId);
        Assert.Equal(0, _tmdb.NameSearches);
    }

    [Fact]
    public async Task A_nfo_id_is_honoured_before_any_search()
    {
        _fs.Add(Misnamed).AddText(@"D:\Films\Alien (1979)\Alien (1979).nfo", """<movie><uniqueid type="tmdb">679</uniqueid></movie>""");
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        Assert.Equal(679, _db.Films().Single().TmdbId);
        Assert.Equal(0, _tmdb.NameSearches);
        Assert.Contains(_log, l => l.Contains("Alien (1979).nfo says TMDB 679", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_nfo_with_only_an_IMDb_id_is_looked_up()
    {
        _fs.Add(@"D:\Films\Matrix\Matrix.mkv").AddText(@"D:\Films\Matrix\movie.nfo", "https://www.imdb.com/title/tt0090605/");
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        Assert.Equal(679, _db.Films().Single().TmdbId);
        Assert.Equal(0, _tmdb.NameSearches);
    }

    [Fact]
    public async Task A_nfo_added_later_replaces_a_name_match()
    {
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        Assert.Equal(348, _db.Films().Single().TmdbId);

        _fs.AddText(@"D:\Films\Alien (1979)\movie.nfo", "https://www.themoviedb.org/movie/679-aliens");
        await Matcher().MatchAsync();

        var film = _db.Films().Single();
        Assert.Equal(679, film.TmdbId);
        Assert.Equal("Space marines and Ripley return.", film.Overview);
    }

    [Fact]
    public async Task A_pin_wins_over_a_nfo()
    {
        _fs.Add(Misnamed).AddText(@"D:\Films\Alien (1979)\movie.nfo", "https://www.themoviedb.org/movie/348");
        Index(@"D:\Films");
        await Identify().ChooseAsync(IdentifyKind.Film, _db.Films().Single().Id, new IdentifyChoice(679, "Aliens", 1986, null, null));
        await Matcher().MatchAsync();
        Assert.Equal(679, _db.Films().Single().TmdbId);
    }

    [Fact]
    public async Task Offline_the_choice_is_kept_and_fetched_later()
    {
        _fs.Add(Misnamed);
        Index(@"D:\Films");
        long id = _db.Films().Single().Id;
        _tmdb.Down = true;
        var r = await Identify().ChooseAsync(IdentifyKind.Film, id, new IdentifyChoice(679, "Aliens", 1986, null, null));
        Assert.True(r.WentOffline);
        Assert.NotNull(_db.FilmPin(_db.Films().Single()));
        _tmdb.Down = false;
        await Matcher().MatchAsync();
        Assert.Equal(679, _db.Films().Single().TmdbId);
    }

    [Fact]
    public async Task A_poster_deleted_from_the_films_folder_gives_way_to_the_one_online()
    {
        const string film = @"D:\Films\Alien (1979)\Alien (1979).mkv", poster = @"D:\Films\Alien (1979)\poster.jpg";
        _fs.Add(film).Add(poster);
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        Assert.Equal(poster, _db.Films().Single().Poster);

        _fs.Offline.Add(@"D:\Films\Alien (1979)");
        _fs.Files.Remove(poster);
        await Matcher().MatchAsync();
        Assert.Equal(poster, _db.Films().Single().Poster); // the drive is away: nothing is known to be gone
        _fs.Offline.Clear();
        await Matcher().MatchAsync();
        Assert.Equal("https://img/348-poster.jpg", _db.Films().Single().Poster);
    }

    [Fact]
    public void Media_db_keeps_its_version_so_the_installed_build_still_opens_it()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "media.db");
        try
        {
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log)))
            {
                long film = db.EnsureFilm("Alien", 1979);
                db.PinFilm(film, 679, "Aliens", 1986);
                Assert.Equal(MediaDatabase.SchemaVersion, db.Version);
            }
            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            Assert.Equal(2L, cmd.ExecuteScalar()); // an older Maru refuses only a higher version
            cmd.CommandText = "SELECT title FROM films";
            Assert.Equal("Alien", cmd.ExecuteScalar()); // and reads the films table as before
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    /// <summary>A TMDB that knows Alien (348), Aliens (679) and The Office (2316), and counts what it is asked.</summary>
    [Fact]
    public async Task A_wrong_shows_episode_titles_go_with_it()
    {
        _fs.Add(@"D:\Shows\Office\Season 1\Office S01E01 Early Start.mkv");
        _fs.Add(@"D:\Shows\Office\Season 1\Office S01E02.mkv");
        Index(@"D:\Shows");
        await Matcher().MatchAsync();
        var show = Assert.Single(_db.Shows());
        Assert.Equal("Downsize", _db.Episodes(show.Id).First().Title); // the name search's show

        _tmdb.Down = true;
        await Identify().ChooseAsync(IdentifyKind.Show, show.Id, new IdentifyChoice(2316, "The Office", 2005, null, null));
        Assert.Equal(["Early Start", null], _db.Episodes(show.Id).Select(x => x.Title)); // what the files say, until TMDB answers
    }

    private sealed class FakeTmdb : IMetadataClient
    {
        public int NameSearches { get; private set; }
        public List<int> ExtrasAskedFor { get; } = [];
        public bool Down { get; set; }

        private static readonly RemoteFilm Alien = new(348, "Alien", 1979, "The original.", "https://img/348-poster.jpg", "https://img/348-fanart.jpg");
        private static readonly RemoteFilm Aliens = new(679, "Aliens", 1986, "Space marines and Ripley return.", "https://img/679-poster.jpg", "https://img/679-fanart.jpg");
        private static readonly RemoteShow Office = new(2316, "The Office", 2005, "A mockumentary.", null, null);
        private static readonly RemoteShow OfficeUk = new(2996, "The Office", 2001, "The original.", null, null);

        public bool IsAvailable => true;

        private void Check()
        {
            if (Down) throw new MetadataUnavailableException("TMDB cannot be reached: test");
        }

        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default)
        {
            Check();
            NameSearches++;
            return Task.FromResult<RemoteFilm?>(title.StartsWith("Alien", StringComparison.OrdinalIgnoreCase) ? Alien : null);
        }

        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default)
        {
            Check();
            NameSearches++;
            return Task.FromResult<RemoteShow?>(OfficeUk);
        }

        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteEpisode>>(showId == 2316 ? [new RemoteEpisode(1, 1, "Pilot (US)", null, null, null)] : [new RemoteEpisode(1, 1, "Downsize", null, null, null)]);

        public Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default)
        {
            ExtrasAskedFor.Add(tmdbId);
            return Task.FromResult<RemoteExtras?>(new RemoteExtras(120, null, []));
        }

        public Task<IReadOnlyList<RemoteFilm>> SearchFilmsAsync(string query, int? year, CancellationToken ct = default)
        {
            Check();
            return Task.FromResult<IReadOnlyList<RemoteFilm>>([Aliens, Alien]);
        }

        public Task<RemoteFilm?> GetFilmAsync(int tmdbId, CancellationToken ct = default)
        {
            Check();
            return Task.FromResult(tmdbId switch { 348 => Alien, 679 => Aliens, _ => null });
        }

        public Task<RemoteShow?> GetShowAsync(int tmdbId, CancellationToken ct = default)
        {
            Check();
            return Task.FromResult<RemoteShow?>(tmdbId == 2316 ? Office : null);
        }

        public Task<RemoteFilm?> FindFilmByImdbAsync(string imdbId, CancellationToken ct = default) =>
            Task.FromResult<RemoteFilm?>(imdbId == "tt0090605" ? Aliens : null);
    }
}
