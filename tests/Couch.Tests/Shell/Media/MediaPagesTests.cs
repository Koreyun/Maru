using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>The films and shows pages' view models over a real (in-memory) library. No window.</summary>
public sealed class MediaPagesTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private static readonly PlaybackRules Rules = PlaybackRules.Default;

    public void Dispose() => _w.Dispose();

    private const string Alien = @"Films\Alien (1979)\Alien (1979).mkv";
    private const string Heat = @"Films\Heat (1995)\Heat (1995).mkv";
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 2\Severance S02E01.mkv";
    private const string Special = @"Shows\Severance\Specials\Severance S00E01.mkv";

    private MediaWorld Sample() => _w.Add(Alien, Heat, Ep1, Ep2, Ep3, Special);

    private long FilmId(string title) => _w.Library.Films().Single(f => f.Title == title).Id;
    private long ShowId() => _w.Library.Shows().Single().Id;

    // ---- home ----

    [Fact]
    public void Home_without_media_folders_says_how_to_add_them()
    {
        var home = new MediaHomeViewModel(_w.Library, Rules);
        home.Load(hasFolders: false, scanning: false);
        Assert.Equal(MediaHomeState.NoFolders, home.State);
        Assert.Empty(home.Sections);

        home.Load(hasFolders: true, scanning: true);
        Assert.Equal(MediaHomeState.Scanning, home.State);
        home.Load(hasFolders: true, scanning: false);
        Assert.Equal(MediaHomeState.Empty, home.State);
    }

    [Fact]
    public void Up_next_has_recently_added_and_leaves_the_full_lists_to_Films_and_Shows()
    {
        Sample();
        var home = new MediaHomeViewModel(_w.Library, Rules);
        home.Load(hasFolders: true, scanning: false);

        Assert.Equal(MediaHomeState.Ready, home.State);
        var added = Assert.Single(home.Sections);
        Assert.Equal("Recently added", added.Title);
        var alien = added.Tiles.Single(t => t.Title == "Alien");
        Assert.Equal(new OpenFilm(FilmId("Alien")), alien.Target);
        Assert.Equal("Film · 1979", alien.HeroDetails);
        Assert.Equal("2 seasons", added.Tiles.Single(t => t.Kind == MediaTileKind.Show).Subtitle);
    }

    [Fact]
    public void Continue_watching_has_films_stopped_part_way_and_the_next_episode_most_recent_first()
    {
        Sample();
        _w.Played(Alien, resume: 2530, duration: 7020, count: 0, MediaWorld.Start.AddHours(-1));
        _w.Played(Ep1, resume: null, duration: 3000, count: 1, MediaWorld.Start.AddMinutes(-10));
        _w.Played(Heat, resume: 20, duration: 9000, count: 0, MediaWorld.Start); // under a minute: not resumable
        var home = new MediaHomeViewModel(_w.Library, Rules);
        home.Load(true, false);

        var row = home.Sections[0];
        Assert.Equal("Continue watching", row.Title);
        Assert.Equal(SectionLook.Feature, row.Look); // visual upgrade 5: Up next leads in feature cards
        Assert.Equal(["Severance", "Alien"], row.Tiles.Select(t => t.Title));

        // The show tile plays the next episode from the start.
        var next = Assert.IsType<Play>(row.Tiles[0].Target).Request;
        Assert.Equal(_w.FileId(Ep2), next.FileId);
        Assert.Null(next.StartAt);
        Assert.Equal("S1 · E2", row.Tiles[0].Subtitle); // "S2 · E5" (and the progress once started)

        // The film tile resumes, and shows how far it got.
        var alien = Assert.IsType<Play>(row.Tiles[1].Target).Request;
        Assert.Equal(TimeSpan.FromSeconds(2530), alien.StartAt);
        Assert.Equal(2530 / 7020.0, row.Tiles[1].Progress!.Value, 3);
        Assert.Equal("1 h 15 min left", row.Tiles[1].Subtitle);
    }

    [Fact]
    public void A_show_watched_to_the_end_leaves_continue_watching()
    {
        Sample();
        foreach (var e in new[] { Ep1, Ep2, Ep3, Special }) _w.Played(e, null, 3000, 1, MediaWorld.Start);
        var home = new MediaHomeViewModel(_w.Library, Rules);
        home.Load(true, false);
        Assert.DoesNotContain(home.Sections, s => s.Title == "Continue watching");
        Assert.True(home.Sections.Single(s => s.Title == "Recently added").Tiles.Single(t => t.Kind == MediaTileKind.Show).IsWatched);
    }

    [Fact]
    public void The_grid_lists_every_film_in_title_order()
    {
        Sample();
        var grid = new MediaGridViewModel(_w.Library, MediaGridKind.Films);
        grid.Load();
        Assert.Equal(["Alien", "Heat"], grid.Tiles.Select(t => t.Title));
        Assert.Equal("Films", grid.Title);
    }

    // ---- film details ----

    [Fact]
    public void A_film_never_played_offers_play_and_has_no_overview_until_matched()
    {
        Sample();
        var vm = new FilmDetailsViewModel(_w.Library, FilmId("Alien"), Rules);
        vm.Load();
        Assert.Equal(["Play", "Add to watchlist", "Mark as watched"], vm.Actions.Select(a => a.Label));
        var play = vm.Actions[0];
        Assert.Equal("Play", play.Label);
        Assert.True(play.IsPrimary);
        Assert.Null(Assert.IsType<Play>(play.Target).Request.StartAt);
        Assert.Null(vm.Overview);
        Assert.Equal("1979", vm.Details);

        _w.Db.SetFilmDetails(FilmId("Alien"), new MediaDetails(Overview: "In space no one can hear you scream.", Poster: @"D:\Media\Films\Alien (1979)\poster.jpg"));
        vm.Load();
        Assert.Equal("In space no one can hear you scream.", vm.Overview);
        Assert.Equal(@"D:\Media\Films\Alien (1979)\poster.jpg", vm.Poster);
    }

    [Fact]
    public void A_film_stopped_part_way_offers_resume_from_the_time_and_play_from_start()
    {
        Sample();
        _w.Played(Alien, resume: 2530, duration: 7020, count: 0, MediaWorld.Start);
        var vm = new FilmDetailsViewModel(_w.Library, FilmId("Alien"), Rules);
        vm.Load();

        Assert.Equal(["Resume from 42:10", "Play from start", "Add to watchlist", "Mark as watched"], vm.Actions.Select(a => a.Label));
        Assert.Equal(TimeSpan.FromSeconds(2530), Assert.IsType<Play>(vm.Actions[0].Target).Request.StartAt);
        Assert.Null(Assert.IsType<Play>(vm.Actions[1].Target).Request.StartAt);
        Assert.Equal("1979", vm.Details);
        Assert.Equal([("Left to watch", MediaText.Length(TimeSpan.FromSeconds(7020 - 2530)))], vm.Facts);
        Assert.NotNull(vm.Progress);
    }

    [Fact]
    public void Resume_points_over_an_hour_are_written_with_hours()
    {
        Assert.Equal("1:02:03", MediaText.Clock(new TimeSpan(1, 2, 3)));
        Assert.Equal("4:05", MediaText.Clock(new TimeSpan(0, 4, 5)));
        Assert.Equal("0:00", MediaText.Clock(TimeSpan.FromSeconds(-3)));
    }

    // ---- show page ----

    [Fact]
    public void The_show_page_lists_seasons_with_specials_last_and_opens_on_the_season_of_up_next()
    {
        Sample();
        _w.Played(Ep1, null, 3000, 1, MediaWorld.Start.AddDays(-1));
        _w.Played(Ep2, null, 3000, 1, MediaWorld.Start);
        var vm = new ShowViewModel(_w.Library, ShowId(), Rules);
        vm.Load();

        Assert.Equal(["Season 1", "Season 2", "Specials"], vm.Seasons.Select(s => MediaText.SeasonName(s.Number)));
        Assert.Equal(2, vm.SelectedSeason!.Number);
        Assert.Equal("Play S2 · E1", vm.UpNext!.Label);

        vm.SelectSeason(1);
        Assert.Equal(["Episode 1", "Episode 2"], vm.Episodes.Select(e => e.Title));
        Assert.All(vm.Episodes, e => Assert.True(e.IsWatched));
        Assert.All(vm.Episodes, e => Assert.EndsWith("Watched", e.Details));
    }

    [Fact]
    public void An_episode_stopped_part_way_shows_progress_and_resumes()
    {
        Sample();
        _w.Played(Ep1, resume: 1200, duration: 3000, count: 0, MediaWorld.Start);
        var vm = new ShowViewModel(_w.Library, ShowId(), Rules);
        vm.Load();

        Assert.Equal("Resume S1 · E1 from 20:00", vm.UpNext!.Label);
        var row = vm.Episodes[0];
        Assert.Equal(0.4, row.Progress!.Value, 3);
        Assert.False(row.IsWatched);
        Assert.Equal("S1 · E1 · 30 min left", row.Details);
        Assert.Equal(TimeSpan.FromSeconds(1200), Assert.IsType<Play>(row.Target).Request.StartAt);
    }

    [Fact]
    public void Episode_titles_from_tmdb_are_shown()
    {
        Sample();
        var ep = _w.Db.Episodes(ShowId()).First(e => e.Season == 1 && e.Number == 1);
        _w.Db.SetEpisodeDetails(ep.Id, new EpisodeDetails(Title: "Good News About Hell", Aired: new DateOnly(2022, 2, 18)));
        var vm = new ShowViewModel(_w.Library, ShowId(), Rules);
        vm.Load();
        vm.SelectSeason(1);
        Assert.Equal("1 · Good News About Hell", vm.Episodes[0].Title);
        Assert.StartsWith("S1 · E1 · 18 February 2022", vm.Episodes[0].Details);
        Assert.Equal("S1 · E1 · Good News About Hell", Assert.IsType<Play>(vm.Episodes[0].Target).Request.Subtitle);
    }

    // ---- what comes next ----

    [Fact]
    public void After_an_episode_comes_the_next_one_across_seasons_and_specials_are_not_stepped_into()
    {
        Sample();
        var show = _w.Library.Show(ShowId())!;
        var ep2 = PlayRequest.ForEpisode(show, show.Episode(1, 2)!, null);
        Assert.Equal(_w.FileId(Ep3), PlayQueue.After(_w.Library, ep2, Rules)!.FileId);
        var last = PlayRequest.ForEpisode(show, show.Episode(2, 1)!, null);
        Assert.Null(PlayQueue.After(_w.Library, last, Rules));
    }

    [Fact]
    public void After_part_one_of_a_stacked_film_comes_part_two()
    {
        _w.Add(@"Films\Lawrence of Arabia (1962)\Lawrence of Arabia (1962) cd1.mkv", @"Films\Lawrence of Arabia (1962)\Lawrence of Arabia (1962) cd2.mkv");
        var film = _w.Library.Films().Single();
        Assert.Equal(2, film.Files.Count);
        var part1 = PlayRequest.ForFilm(film, film.Files[0], null);
        Assert.Equal("Part 1 of 2", part1.Subtitle);
        var next = PlayQueue.After(_w.Library, part1, Rules)!;
        Assert.Equal(film.Files[1].Id, next.FileId);
        Assert.Null(PlayQueue.After(_w.Library, next, Rules));
    }
}
