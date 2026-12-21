using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>Marking films, episodes and seasons watched by hand, over a real (in-memory) library.</summary>
public sealed class ManualWatchedTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private static readonly PlaybackRules Rules = PlaybackRules.Default;

    public void Dispose() => _w.Dispose();

    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private const string KillBill1 = @"Films\Kill Bill (2003)\Kill Bill (2003) part1.mkv";
    private const string KillBill2 = @"Films\Kill Bill (2003)\Kill Bill (2003) part2.mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 2\Severance S02E01.mkv";

    private FilmDetailsViewModel Film(string title)
    {
        var vm = new FilmDetailsViewModel(_w.Library, _w.Library.Films().Single(f => f.Title == title).Id, Rules);
        vm.Load();
        return vm;
    }

    private static SetWatched Mark(MediaAction a) => Assert.IsType<SetWatched>(a.Target);

    [Fact]
    public void A_film_is_marked_watched_and_unwatched_from_its_page()
    {
        _w.Add(Alien);
        _w.Played(Alien, resume: 1200, duration: 7000, count: 0, when: MediaWorld.Start.AddDays(-1));
        var vm = Film("Alien");
        var action = vm.Actions[^1];
        Assert.Equal("Mark as watched", action.Label);
        Assert.False(action.IsPrimary);

        var mark = Mark(action);
        _w.Library.SetWatched(mark.FileIds, mark.Watched);
        vm.Load();
        Assert.True(vm.IsWatched);
        Assert.Equal("Mark as unwatched", vm.Actions[^1].Label);
        Assert.Equal(["Play", "Add to watchlist", "Mark as unwatched"], vm.Actions.Select(a => a.Label)); // no resume point left
        Assert.EndsWith("Watched", vm.Details);
        var state = _w.State(Alien);
        Assert.Equal((1, (double?)null), (state.PlayCount, state.ResumeSeconds));
        Assert.Equal(MediaWorld.Start.AddDays(-1), state.LastPlayedUtc); // when it was really played stays

        var unmark = Mark(vm.Actions[^1]);
        _w.Library.SetWatched(unmark.FileIds, unmark.Watched);
        vm.Load();
        Assert.False(vm.IsWatched);
        Assert.Equal(0, _w.State(Alien).PlayCount);
    }

    [Fact]
    public void Every_part_of_a_stacked_film_is_marked_together()
    {
        _w.Add(KillBill1, KillBill2);
        var mark = Mark(Film("Kill Bill").Actions[^1]);
        Assert.Equal(2, mark.FileIds.Count);
        _w.Library.SetWatched(mark.FileIds, true);
        Assert.True(_w.State(KillBill1).Watched);
        Assert.True(_w.State(KillBill2).Watched);
        Assert.True(Film("Kill Bill").IsWatched);
    }

    [Fact]
    public void A_season_is_marked_at_once_and_the_button_flips()
    {
        _w.Add(Ep1, Ep2, Ep3);
        var vm = new ShowViewModel(_w.Library, _w.Library.Shows().Single().Id, Rules);
        vm.Load();
        vm.SelectSeason(1);
        var action = vm.SeasonWatchedAction!;
        Assert.Equal("Mark Season 1 watched", action.Label);
        var mark = Mark(action);
        Assert.Equal(2, mark.FileIds.Count);
        _w.Library.SetWatched(mark.FileIds, mark.Watched);

        vm.Load();
        vm.SelectSeason(1);
        Assert.All(vm.Episodes, e => Assert.True(e.IsWatched));
        Assert.Equal("Mark Season 1 unwatched", vm.SeasonWatchedAction!.Label);
        Assert.False(_w.State(Ep3).Watched); // the other season is untouched
        // Up next moves on to the next season.
        Assert.Equal("Play S2 · E1", vm.UpNext!.Label);
    }

    [Fact]
    public void Y_on_an_episode_flips_just_that_episode()
    {
        _w.Add(Ep1, Ep2);
        var vm = new ShowViewModel(_w.Library, _w.Library.Shows().Single().Id, Rules);
        vm.Load();
        var first = vm.Episodes[0];
        var toggle = ShowViewModel.ToggleWatched(first)!;
        Assert.True(toggle.Watched);
        _w.Library.SetWatched(toggle.FileIds, toggle.Watched);
        vm.Load();
        Assert.True(vm.Episodes[0].IsWatched);
        Assert.False(vm.Episodes[1].IsWatched);
        Assert.Contains("Watched", vm.Episodes[0].Details);
        Assert.False(ShowViewModel.ToggleWatched(vm.Episodes[0])!.Watched);
    }

    [Fact]
    public void A_started_episode_can_be_played_from_the_start_as_a_film_can()
    {
        _w.Add(Ep1, Ep2);
        _w.Played(Ep1, resume: 600, duration: 3000, count: 0, when: MediaWorld.Start);
        var vm = new ShowViewModel(_w.Library, _w.Library.Shows().Single().Id, Rules);
        vm.Load();
        var started = vm.Episodes[0];
        Assert.Equal(TimeSpan.FromSeconds(600), Assert.IsType<Play>(started.Target).Request.StartAt); // A resumes
        var restart = vm.FromStart(started)!;
        Assert.Equal("Play from start", restart.Label);
        Assert.Null(Assert.IsType<Play>(restart.Target).Request.StartAt);
        Assert.Null(vm.FromStart(vm.Episodes[1])); // not started: A already plays from the start
    }

    [Fact]
    public void Marking_files_that_are_gone_changes_nothing_and_is_logged()
    {
        _w.Add(Alien);
        Assert.Equal(0, _w.Db.SetWatched([4242], true, MediaWorld.Start));
        Assert.Equal(0, _w.Db.SetWatched([], true, MediaWorld.Start));
        Assert.Equal(1, _w.Db.SetWatched([_w.FileId(Alien), _w.FileId(Alien)], true, MediaWorld.Start));
        Assert.Contains(_w.Log, l => l.Contains("marked 1 file(s) watched by hand"));
    }

    [Fact]
    public void Genres_from_TMDB_show_in_the_details_line_and_reach_search()
    {
        _w.Add(Alien);
        var film = _w.Db.Films().Single();
        _w.Db.SetFilmDetails(film.Id, new MediaDetails(Genres: ["Horror", "Science Fiction", "Thriller"]));
        var item = _w.Library.Films().Single();
        Assert.Equal("Film · 1979 · Horror · Science Fiction", MediaTiles.FilmDetails(item));
        Assert.Equal(["Horror", "Science Fiction", "Thriller"], Couch.Shell.Pages.Search.SearchSources.Film(_w.Db.Films().Single()).Genres);
    }
}
