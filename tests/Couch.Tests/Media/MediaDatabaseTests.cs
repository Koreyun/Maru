using Couch.Core.IO;
using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Media.Scanning;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

public sealed class MediaDatabaseTests : IDisposable
{
    private readonly List<string> _log = [];
    private DateTime _now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
    private readonly MediaDatabase _db;
    private readonly FakeMediaFileSystem _fs = new();

    public MediaDatabaseTests() => _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);

    public void Dispose() => _db.Dispose();

    private IndexResult Index(params string[] folders) =>
        new MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(maxYear: 2027)).Update(folders);

    [Fact]
    public void A_show_read_before_its_bracketed_year_counted_gets_the_year_and_stays_one_show()
    {
        // As an earlier version stored "Foo [2019]": no year.
        const string first = @"D:\Shows\Foo [2019]\Season 1\Foo S01E01.mkv";
        _fs.Add(first, 100);
        Index(@"D:\Shows");
        _db.SetShowYear(_db.Shows().Single().Id, null);
        _fs.Add(@"D:\Shows\Foo [2019]\Season 1\Foo S01E02.mkv", 100);
        Index(@"D:\Shows");
        Assert.Equal(("Foo", (int?)2019), (_db.Shows().Single().Title, _db.Shows().Single().Year));

        // Another show of that name in a folder of its own is another show.
        _db.SetShowYear(_db.Shows().Single().Id, null);
        _fs.Add(@"D:\Shows\Foo (1978)\Season 1\Foo S01E01.mkv", 100);
        Index(@"D:\Shows");
        Assert.Equal(2, _db.Shows().Count);
    }

    [Fact]
    public void Default_path_is_in_the_couch_data_folder() =>
        Assert.Equal(@"C:\Users\test\AppData\Local\Maru\media.db", MediaDatabase.DefaultPath(new AppPaths(@"C:\Users\test\AppData\Local")));

    [Fact]
    public void A_new_library_is_at_the_current_schema_version()
    {
        Assert.Equal(MediaDatabase.SchemaVersion, _db.Version);
        Assert.Contains(_log, l => l.Contains("library schema 0 -> 1"));
    }

    [Fact]
    public void Opening_a_library_from_a_newer_couch_is_refused_and_leaves_it_alone()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "media.db");
        try
        {
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log)))
            {
                Assert.Equal(MediaDatabase.SchemaVersion, db.Version);
            }
            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "PRAGMA user_version = 99";
                cmd.ExecuteNonQuery();
            }

            var ex = Assert.Throws<InvalidOperationException>(() => MediaDatabase.Open(path, ListSink.Logger(_log)));
            Assert.Contains("newer", ex.Message);

            // Reopening at the current version runs no migration again.
            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = $"PRAGMA user_version = {MediaDatabase.SchemaVersion}";
                cmd.ExecuteNonQuery();
            }
            _log.Clear();
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log))) Assert.Equal(MediaDatabase.SchemaVersion, db.Version);
            Assert.DoesNotContain(_log, l => l.Contains("schema"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Films_shows_seasons_and_episodes_are_filed_from_a_scan()
    {
        _fs.Add(@"D:\Films\Alien (1979)\Alien (1979).mkv")
           .Add(@"D:\Films\Alien (1979)\Alien-trailer.mkv")
           .Add(@"D:\Films\The Irishman (2019) part1.mkv")
           .Add(@"D:\Films\The Irishman (2019) part2.mkv")
           .Add(@"D:\Shows\Severance\Season 1\Severance S01E01 Good News About Hell.mkv")
           .Add(@"D:\Shows\Severance\Season 1\Severance S01E02E03.mkv")
           .Add(@"D:\Shows\Severance\Season 2\Severance S02E01.mkv")
           .Add(@"D:\Shows\Severance\Specials\Severance S00E01.mkv");

        var r = Index(@"D:\Films", @"D:\Shows");

        Assert.Equal(3, r.FilmFiles);
        Assert.Equal(4, r.EpisodeFiles);
        Assert.Equal(1, r.Ignored);

        var films = _db.Films();
        Assert.Equal(["Alien", "The Irishman"], films.Select(f => f.Title));
        Assert.Equal(_now, films[0].AddedUtc);
        var irishman = _db.FilesOfFilm(films[1].Id);
        Assert.Equal([1, 2], irishman.Select(f => f.Part));

        var show = Assert.Single(_db.Shows());
        Assert.Equal("Severance", show.Title);
        Assert.Equal([0, 1, 2], _db.Seasons(show.Id).Select(s => s.Number));

        var eps = _db.Episodes(show.Id);
        Assert.Equal(["0x1", "1x1", "1x2", "1x3", "2x1"], eps.Select(e => $"{e.Season}x{e.Number}"));
        Assert.Equal("Good News About Hell", eps[1].Title);
        Assert.Equal(eps[2].FileId, eps[3].FileId); // one file, two episodes
    }

    [Fact]
    public void Rescan_with_no_changes_changes_nothing()
    {
        _fs.Add(@"D:\Films\Alien (1979).mkv").Add(@"D:\Films\Alien-sample.mkv");
        Index(@"D:\Films");

        var r = Index(@"D:\Films");

        Assert.False(r.Scan.HasChanges);
        Assert.Equal(0, r.Ignored); // the sample is known, so not re-reported
        Assert.Single(_db.Films());
    }

    [Fact]
    public void A_removed_file_takes_its_film_and_play_state_with_it()
    {
        _fs.Add(@"D:\Films\Alien (1979).mkv").Add(@"D:\Films\Heat (1995).mkv");
        Index(@"D:\Films");
        var alienFile = _db.FileByPath(@"D:\Films\Alien (1979).mkv")!;
        _db.SavePlayState(alienFile.Id, new PlayState(600, 7000, 0, _now));

        _fs.Files.Remove(@"D:\Films\Alien (1979).mkv");
        var r = Index(@"D:\Films");

        Assert.Equal(["Heat"], _db.Films().Select(f => f.Title));
        Assert.Null(_db.FileByPath(@"D:\Films\Alien (1979).mkv"));
        Assert.Equal(PlayState.None, _db.GetPlayState(alienFile.Id));
        Assert.True(r.Pruned >= 1);
    }

    [Fact]
    public void Removing_the_last_episode_drops_its_season_and_show()
    {
        _fs.Add(@"D:\Shows\Severance\Season 1\S01E01.mkv").Add(@"D:\Shows\Dark\Season 1\S01E01.mkv");
        Index(@"D:\Shows");

        _fs.Files.Remove(@"D:\Shows\Severance\Season 1\S01E01.mkv");
        Index(@"D:\Shows");

        Assert.Equal(["Dark"], _db.Shows().Select(s => s.Title));
    }

    [Fact]
    public void Deleting_the_newer_of_two_copies_of_an_episode_keeps_the_episode_with_the_other()
    {
        _fs.Add(@"D:\Shows\Severance\Season 1\Severance S01E01 720p.mkv");
        Index(@"D:\Shows");
        _now = _now.AddDays(1);
        // G: keeps another show, so it is reachable when the copy is deleted (a missing drive drops nothing).
        _fs.Add(@"G:\Shows\Severance\Season 1\Severance S01E01 1080p.mkv").Add(@"G:\Shows\Dark\Season 1\Dark S01E01.mkv");
        Index(@"D:\Shows", @"G:\Shows");

        _fs.Files.Remove(@"G:\Shows\Severance\Season 1\Severance S01E01 1080p.mkv");
        Index(@"D:\Shows", @"G:\Shows");

        var show = _db.Shows().Single(s => s.Title == "Severance");
        var ep = Assert.Single(_db.Episodes(show.Id));
        Assert.Equal(@"D:\Shows\Severance\Season 1\Severance S01E01 720p.mkv", _db.FileById(ep.FileId!.Value)!.Path);
    }

    [Fact]
    public void A_changed_file_keeps_its_play_state()
    {
        _fs.Add(@"D:\Films\Alien (1979).mkv");
        Index(@"D:\Films");
        var file = _db.FileByPath(@"D:\Films\Alien (1979).mkv")!;
        _db.SavePlayState(file.Id, new PlayState(600, 7000, 1, _now));

        _fs.Add(@"D:\Films\Alien (1979).mkv", size: 5);
        var r = Index(@"D:\Films");

        Assert.Single(r.Scan.Changed);
        Assert.Equal(5, _db.FileByPath(file.Path)!.Size);
        Assert.Equal(600, _db.GetPlayState(file.Id).ResumeSeconds);
    }

    [Fact]
    public void An_unreachable_folder_keeps_its_library()
    {
        _fs.Add(@"\\nas\films\Alien (1979).mkv");
        Index(@"\\nas\films");
        _fs.Offline.Add(@"\\nas\films");

        Index(@"\\nas\films");

        Assert.Single(_db.Films());
    }

    [Fact]
    public void An_episode_with_no_show_name_goes_under_unknown_show()
    {
        _fs.Add(@"D:\Shows\S01E01.mkv");
        Index(@"D:\Shows");
        Assert.Equal(MediaIndexer.UnknownShow, Assert.Single(_db.Shows()).Title);
    }

    [Fact]
    public void Same_title_in_different_years_is_two_films_and_two_shows()
    {
        _fs.Add(@"D:\Films\Dune (1984).mkv").Add(@"D:\Films\Dune (2021).mkv")
           .Add(@"D:\Shows\Doctor Who (1963)\Season 1\S01E01.mkv").Add(@"D:\Shows\Doctor Who (2005)\Season 1\S01E01.mkv");
        Index(@"D:\Films", @"D:\Shows");

        Assert.Equal([1984, 2021], _db.Films().Select(f => f.Year!.Value));
        Assert.Equal([1963, 2005], _db.Shows().Select(s => s.Year!.Value));
    }

    [Fact]
    public void Titles_match_regardless_of_case()
    {
        Assert.Equal(_db.EnsureFilm("Alien", 1979), _db.EnsureFilm("ALIEN", 1979));
        Assert.NotEqual(_db.EnsureFilm("Alien", 1979), _db.EnsureFilm("Alien", null));
    }

    [Fact]
    public void A_file_added_after_the_newest_was_removed_gets_a_number_of_its_own()
    {
        long a = _db.AddFile(new MediaFileInfo(@"D:\a.mkv", 1, _now));
        long b = _db.AddFile(new MediaFileInfo(@"D:\b.mkv", 1, _now));
        Assert.True(_db.RemoveFile(@"D:\b.mkv"));

        long c = _db.AddFile(new MediaFileInfo(@"D:\c.mkv", 1, _now));

        Assert.NotEqual(b, c); // b's subtitles and scrub thumbnails are filed under b's number
        Assert.True(c > b && b > a);
    }

    [Fact]
    public void Play_state_round_trips_and_defaults_to_none()
    {
        long id = _db.AddFile(new MediaFileInfo(@"D:\a.mkv", 1, _now));
        Assert.Equal(PlayState.None, _db.GetPlayState(id));
        Assert.False(_db.GetPlayState(id).Watched);

        var s = new PlayState(123.5, 3600, 2, _now);
        _db.SavePlayState(id, s);
        Assert.Equal(s, _db.GetPlayState(id));
        Assert.True(_db.GetPlayState(id).Watched);

        _db.SavePlayState(id, s with { ResumeSeconds = null });
        Assert.Null(_db.GetPlayState(id).ResumeSeconds);
    }

    [Fact]
    public void Details_fill_in_and_null_keeps_what_was_there()
    {
        long film = _db.EnsureFilm("Alien", 1979);
        _db.SetFilmDetails(film, new MediaDetails(TmdbId: 348, Overview: "In space...", Poster: "https://image.tmdb.org/t/p/w500/a.jpg"));
        _db.SetFilmDetails(film, new MediaDetails(Fanart: @"D:\Films\fanart.jpg"));
        _db.MarkFilmChecked(film);

        var f = Assert.Single(_db.Films());
        Assert.Equal(348, f.TmdbId);
        Assert.Equal("In space...", f.Overview);
        Assert.Equal("https://image.tmdb.org/t/p/w500/a.jpg", f.Poster);
        Assert.Equal(@"D:\Films\fanart.jpg", f.Fanart);
        Assert.Equal(_now, f.MatchCheckedUtc);
    }

    [Fact]
    public void Episode_details_and_a_file_title_that_never_overwrites()
    {
        long show = _db.EnsureShow("Severance", null);
        long ep = _db.EnsureEpisode(show, 1, 1, "from file");
        _db.EnsureEpisode(show, 1, 1, "another file name");
        Assert.Equal("from file", _db.Episodes(show)[0].Title);

        _db.SetEpisodeDetails(ep, new EpisodeDetails("Good News About Hell", "Mark...", null, new DateOnly(2022, 2, 18)));
        var e = _db.Episodes(show)[0];
        Assert.Equal("Good News About Hell", e.Title);
        Assert.Equal(new DateOnly(2022, 2, 18), e.Aired);
    }

    [Fact]
    public void An_uncommitted_batch_is_rolled_back()
    {
        using (_db.BeginBatch())
        {
            _db.EnsureFilm("Alien", 1979);
        }
        Assert.Empty(_db.Films());
    }

    [Fact]
    public void Preview_lists_what_each_file_would_become_and_writes_nothing()
    {
        _fs.Add(@"D:\Films\Alien (1979).mkv").Add(@"D:\Films\Alien-sample.mkv").Add(@"D:\Films\poster.jpg");

        var lines = MediaScan.Preview(@"D:\Films", _fs, new FilenameParser(2027));

        Assert.Equal(["film \"Alien\" (1979)  <-  Alien (1979).mkv", "ignored (sample)  <-  Alien-sample.mkv"], lines);
        Assert.Equal(["D:\\Nope: folder not found"], MediaScan.Preview(@"D:\Nope", _fs));
    }
}
