using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// The watch history behind the play stats: what each of the player's saves covered, kept in a
/// side table of media.db without raising its schema version, one row per evening's watching.
/// </summary>
public sealed class WatchHistoryTests : IDisposable
{
    private readonly List<string> _log = [];
    private DateTime _now = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);
    private readonly MediaDatabase _db;
    private readonly FakeMediaFileSystem _fs = new();

    public WatchHistoryTests()
    {
        _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        _fs.Add(@"D:\Films\Dune (2021).mkv").Add(@"D:\Shows\Severance\Season 1\S01E02.mkv");
        new Couch.Media.MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(maxYear: 2027)).Update([@"D:\Films", @"D:\Shows"]);
    }

    public void Dispose() => _db.Dispose();

    private long Dune => _db.FileByPath(@"D:\Films\Dune (2021).mkv")!.Id;
    private long Episode => _db.FileByPath(@"D:\Shows\Severance\Season 1\S01E02.mkv")!.Id;

    private static PlayState At(double? resume, int count = 0, DateTime? at = null) => new(resume, 9300, count, at);

    [Theory]
    [InlineData(null, 0, 600.0, 0, 600, false)]     // first ten minutes
    [InlineData(600.0, 0, 1800.0, 0, 1200, false)]  // on from the resume point
    [InlineData(1800.0, 0, null, 1, 7500, true)]    // to the end: the play count went up
    [InlineData(null, 1, null, 2, 9300, true)]      // watched again from the start, to the end
    [InlineData(1800.0, 0, 900.0, 0, 0, false)]     // a seek back counts nothing
    [InlineData(null, 0, null, 0, 0, false)]        // stopped too soon for a resume point
    public void A_save_covers_from_the_resume_point_before_to_the_one_after(double? before, int countBefore, double? after, int countAfter, double seconds, bool finished)
    {
        var (s, f) = WatchSegments.Between(At(before, countBefore, _now.AddDays(-1)), At(after, countAfter, _now));
        Assert.Equal(seconds, s, 3);
        Assert.Equal(finished, f);
    }

    [Fact]
    public void A_save_that_is_not_the_players_covers_nothing()
    {
        var same = At(600, 0, _now);
        Assert.Equal((0, false), WatchSegments.Between(same, same));
        Assert.Equal((0, false), WatchSegments.Between(At(null), At(600, 0, null)));
    }

    [Fact]
    public void Checkpoints_along_one_evening_are_one_row_with_the_films_name_and_a_new_evening_another()
    {
        var start = PlayState.None;
        var one = At(600, 0, _now);
        Assert.Equal(600, _db.RecordWatch(Dune, start, one), 3);
        _now = _now.AddMinutes(10);
        var two = At(1200, 0, _now);
        Assert.Equal(600, _db.RecordWatch(Dune, one, two), 3);
        _now = _now.AddMinutes(130);
        Assert.Equal(8100, _db.RecordWatch(Dune, two, At(null, 1, _now)), 3);

        var row = Assert.Single(_db.WatchHistory());
        Assert.Equal("film", row.Kind);
        Assert.Equal("Dune", row.Title);
        Assert.Equal("film:dune|2021", row.ItemKey);
        Assert.Equal(9300, row.Seconds, 3);
        Assert.True(row.Finished);

        // The next day: a row of its own.
        _now = _now.AddDays(1);
        _db.RecordWatch(Dune, At(null, 1, _now.AddDays(-1)), At(300, 1, _now));
        Assert.Equal(2, _db.WatchHistory().Count);
    }

    [Fact]
    public void A_scene_watched_again_after_the_end_was_counted_still_counts()
    {
        // Review of 7e2c773 (2026-12-09): past 90 % the end is counted; a seek back to 50 % and
        // ten minutes watched from there were counted as nothing, as if inside the counted stretch.
        var rules = Couch.Media.Playback.PlaybackRules.Default;
        var d = TimeSpan.FromSeconds(9300);
        _now = _now.AddSeconds(10);
        var at90 = rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(8400), d, reachedEnd: false, _now);
        Assert.Equal(1000, _db.RecordWatch(Dune, At(8300, 0, _now.AddSeconds(-10)), at90), 0); // to the end
        var state = at90;
        double total = 0;
        for (double at = 4650; at <= 5250; at += 10) // the seek back, then ten minutes from there
        {
            _now = _now.AddSeconds(10);
            var next = rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(at), d, reachedEnd: false, _now);
            total += _db.RecordWatch(Dune, state, next);
            state = next;
        }
        Assert.Equal(600, total, 0);
    }

    [Fact]
    public void Checkpoints_between_90_and_95_percent_do_not_count_the_end_again()
    {
        // Round two's left item (2026-12-09): the save past 90 % counts to the end; the 10 s
        // checkpoints after it, still with a resume point, counted the same stretch again.
        var rules = Couch.Media.Playback.PlaybackRules.Default;
        var d = TimeSpan.FromSeconds(9300);
        var state = PlayState.None;
        double total = 0;
        for (double at = 600; at <= 9300; at += 10)
        {
            _now = _now.AddSeconds(10);
            var next = rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(at), d, reachedEnd: at >= 9300, _now);
            total += _db.RecordWatch(Dune, state, next);
            state = next;
        }

        var row = Assert.Single(_db.WatchHistory());
        Assert.True(row.Finished);
        Assert.Equal(9300, row.Seconds, 0);
        Assert.Equal(9300, total, 0);
    }

    [Fact]
    public void An_episode_is_kept_with_its_show_season_and_number()
    {
        _db.RecordWatch(Episode, PlayState.None, At(1500, 0, _now));
        var row = Assert.Single(_db.WatchHistory());
        Assert.Equal("episode", row.Kind);
        Assert.Equal("episode:severance|1|2", row.ItemKey);
        Assert.StartsWith("Severance: S1E2", row.Title);
    }

    [Fact]
    public void A_file_that_is_neither_a_film_nor_an_episode_is_not_recorded()
    {
        Assert.Equal(0, _db.RecordWatch(9999, PlayState.None, At(600, 0, _now)));
        Assert.Empty(_db.WatchHistory());
    }

    [Fact]
    public void The_side_table_does_not_raise_the_schema_version()
    {
        _db.RecordWatch(Dune, PlayState.None, At(600, 0, _now));
        Assert.Equal(MediaDatabase.SchemaVersion, _db.Version);
        Assert.Equal(2, MediaDatabase.SchemaVersion);
    }

    [Fact]
    public void The_shells_library_records_what_the_player_saves_and_marking_watched_by_hand_does_not()
    {
        var library = new Couch.Shell.Pages.Media.DatabaseMediaLibrary(_db, () => _now);
        library.SavePlayState(Dune, At(1200, 0, _now));
        Assert.Equal(1200, Assert.Single(_db.WatchHistory()).Seconds, 3);
        library.SetWatched([Episode], watched: true);
        Assert.Single(_db.WatchHistory());
    }
}
