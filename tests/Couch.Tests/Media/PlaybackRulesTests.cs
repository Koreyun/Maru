using Couch.Media.Data;
using Couch.Media.Playback;

namespace Couch.Tests.Media;

public class PlaybackRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 21, 0, 0, DateTimeKind.Utc);
    private static readonly PlaybackRules Rules = PlaybackRules.Default;

    // position (s), duration (s), reached end -> resume point, watched
    [Theory]
    [InlineData(30, 6000, false, null, false)]      // under a minute: no resume point
    [InlineData(59.9, 6000, false, null, false)]
    [InlineData(60, 6000, false, 60.0, false)]      // exactly a minute in
    [InlineData(3000, 6000, false, 3000.0, false)]  // half way
    [InlineData(5339, 6000, false, 5339.0, false)]  // 88.98 %: not yet watched
    [InlineData(5400, 6000, false, 5400.0, true)]   // 90 %: watched and still resumable
    [InlineData(5650, 6000, false, 5650.0, true)]   // 94.2 %
    [InlineData(5700, 6000, false, null, true)]     // 95 %: only credits left
    [InlineData(5990, 6000, false, null, true)]
    [InlineData(6000, 6000, true, null, true)]      // ran to the end
    [InlineData(10, 6000, true, null, true)]        // end-of-file always counts (file shorter than its header said)
    public void Stopping(double position, double duration, bool reachedEnd, double? resume, bool watched)
    {
        var s = Rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(duration), reachedEnd, Now);

        Assert.Equal(resume, s.ResumeSeconds);
        Assert.Equal(watched, s.Watched);
        Assert.Equal(duration, s.DurationSeconds);
        Assert.Equal(Now, s.LastPlayedUtc);
    }

    [Fact]
    public void Unknown_duration_keeps_a_resume_point_and_is_not_watched()
    {
        var s = Rules.OnStopped(PlayState.None, TimeSpan.FromMinutes(20), null, reachedEnd: false, Now);

        Assert.Equal(1200, s.ResumeSeconds);
        Assert.False(s.Watched);
        Assert.Null(s.DurationSeconds);
    }

    [Fact]
    public void Watching_again_counts_again_and_stopping_early_keeps_the_count()
    {
        var once = new PlayState(null, 6000, 1, Now.AddDays(-3));

        Assert.Equal(2, Rules.OnStopped(once, TimeSpan.FromSeconds(5800), TimeSpan.FromSeconds(6000), false, Now).PlayCount);
        var early = Rules.OnStopped(once, TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(6000), false, Now);
        Assert.Equal(1, early.PlayCount);
        Assert.Equal(600, early.ResumeSeconds);
    }

    // position (s), credits start (s) -> watched; a 26:58 episode (1618 s), Fool Night S1 E7's credits at 23:44 (1424 s)
    [Theory]
    [InlineData(1436, 1424.0, true)]   // 23:56, 88.7 %: in the credits (2026-12-08)
    [InlineData(1424, 1424.0, true)]   // the credits' first frame
    [InlineData(1420, 1424.0, false)]  // just before them
    [InlineData(1436, null, false)]    // no credits chapter: 90 % as before
    [InlineData(700, 600.0, false)]    // a "credits" chapter in the first half marks nothing
    public void Stopping_in_the_end_credits_counts_as_watched(double position, double? credits, bool watched)
    {
        var s = Rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(1618), false, Now,
            credits is { } c ? TimeSpan.FromSeconds(c) : null);
        Assert.Equal(watched, s.Watched);
        Assert.Equal(position, s.ResumeSeconds); // under 95 %: still resumable, as between 90 and 95 %
        Assert.False(new PlaybackRules { WatchedInCredits = false }
            .OnStopped(PlayState.None, TimeSpan.FromSeconds(1436), TimeSpan.FromSeconds(1618), false, Now, TimeSpan.FromSeconds(1424)).Watched);
    }

    [Fact]
    public void Credits_count_as_watched_is_a_setting_on_by_default()
    {
        Assert.True(new Couch.Core.Settings.CouchSettings().CountCreditsAsWatched);
        Assert.True(Couch.Shell.Pages.Media.MediaShell.RulesFor(new Couch.Core.Settings.CouchSettings()).WatchedInCredits);
        var off = Couch.Core.Settings.SettingsCatalog.With(new Couch.Core.Settings.CouchSettings(), "CountCreditsAsWatched", false);
        var rules = Couch.Shell.Pages.Media.MediaShell.RulesFor(off);
        Assert.False(rules.WatchedInCredits);
        Assert.False(rules.OnStopped(PlayState.None, TimeSpan.FromSeconds(1436), TimeSpan.FromSeconds(1618), false, Now, TimeSpan.FromSeconds(1424)).Watched);
    }

    [Fact]
    public void Thresholds_are_settings()
    {
        var strict = new PlaybackRules { MinimumResume = TimeSpan.FromMinutes(3), WatchedAfter = 0.8, ResumeBefore = 0.9 };

        var s = strict.OnStopped(PlayState.None, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(6000), false, Now);
        Assert.Null(s.ResumeSeconds);
        Assert.True(strict.OnStopped(PlayState.None, TimeSpan.FromSeconds(4800), TimeSpan.FromSeconds(6000), false, Now).Watched);
    }

    [Fact]
    public void Resume_at()
    {
        Assert.Equal(TimeSpan.FromSeconds(600), Rules.ResumeAt(new PlayState(600, 6000, 0, Now)));
        Assert.Null(Rules.ResumeAt(new PlayState(30, 6000, 0, Now)));
        Assert.Null(Rules.ResumeAt(PlayState.None));
    }

    [Fact]
    public void Marking_by_hand()
    {
        var w = PlaybackRules.MarkWatched(new PlayState(600, 6000, 0, null), Now);
        Assert.True(w.Watched);
        Assert.Null(w.ResumeSeconds);
        Assert.Equal(Now, w.LastPlayedUtc);

        var u = PlaybackRules.MarkUnwatched(new PlayState(600, 6000, 3, Now));
        Assert.False(u.Watched);
        Assert.Null(u.ResumeSeconds);
    }
}

public class NextEpisodeTests
{
    private static readonly DateTime T = new(2026, 11, 1, 20, 0, 0, DateTimeKind.Utc);

    private static EpisodeState Ep(int season, int number, long? file = -1, PlayState? state = null) =>
        new(season, number, file == -1 ? season * 100 + number : file, state ?? PlayState.None);

    private static PlayState Watched(int dayOffset) => new(null, 3000, 1, T.AddDays(dayOffset));
    private static PlayState Stopped(int dayOffset) => new(1200, 3000, 0, T.AddDays(dayOffset));

    private static readonly EpisodeState[] Show =
    [
        Ep(0, 1), Ep(0, 2),
        Ep(1, 1), Ep(1, 2), Ep(1, 3),
        Ep(2, 1), Ep(2, 2),
    ];

    [Theory]
    [InlineData(1, 1, 1, 2)]
    [InlineData(1, 3, 2, 1)]   // across seasons
    [InlineData(2, 2, null, null)] // end of the show
    [InlineData(0, 1, 0, 2)]   // special to special
    [InlineData(0, 2, null, null)] // last special does not step into season 1
    public void After(int season, int number, int? nextSeason, int? nextNumber)
    {
        var next = NextEpisode.After(Show, season, number);
        Assert.Equal(nextSeason, next?.Season);
        Assert.Equal(nextNumber, next?.Number);
    }

    [Fact]
    public void After_skips_a_missing_season_and_episodes_without_files()
    {
        EpisodeState[] eps = [Ep(1, 1), Ep(1, 2, file: null), Ep(3, 1)];
        Assert.Equal((3, 1), (NextEpisode.After(eps, 1, 1)!.Season, NextEpisode.After(eps, 1, 1)!.Number));
    }

    [Fact]
    public void After_a_multi_episode_file_comes_the_episode_after_its_last()
    {
        EpisodeState[] eps = [Ep(1, 1), Ep(1, 2, file: 7), Ep(1, 3, file: 7), Ep(1, 4)];

        Assert.Equal(4, NextEpisode.After(eps, 1, 2)!.Number);
        Assert.Equal(4, NextEpisode.After(eps, 1, 3)!.Number);
    }

    [Fact]
    public void After_works_in_any_input_order()
    {
        var shuffled = Show.Reverse().ToArray();
        Assert.Equal((2, 1), (NextEpisode.After(shuffled, 1, 3)!.Season, NextEpisode.After(shuffled, 1, 3)!.Number));
    }

    [Fact]
    public void Up_next_for_a_new_show_is_the_first_regular_episode()
    {
        var up = NextEpisode.UpNext(Show)!;
        Assert.Equal((1, 1), (up.Season, up.Number));
    }

    [Fact]
    public void Up_next_is_the_episode_stopped_part_way()
    {
        EpisodeState[] eps = [Ep(1, 1, state: Watched(0)), Ep(1, 2, state: Stopped(1)), Ep(1, 3)];
        Assert.Equal(2, NextEpisode.UpNext(eps)!.Number);
    }

    [Fact]
    public void Up_next_follows_the_last_watched_episode_across_seasons()
    {
        EpisodeState[] eps = [Ep(1, 1, state: Watched(0)), Ep(1, 2, state: Watched(1)), Ep(2, 1), Ep(2, 2)];
        var up = NextEpisode.UpNext(eps)!;
        Assert.Equal((2, 1), (up.Season, up.Number));
    }

    [Fact]
    public void Up_next_skips_episodes_already_watched_out_of_order()
    {
        EpisodeState[] eps = [Ep(1, 1, state: Watched(5)), Ep(1, 2, state: Watched(1)), Ep(1, 3)];
        Assert.Equal(3, NextEpisode.UpNext(eps)!.Number);
    }

    [Fact]
    public void A_newer_watch_after_an_old_stopped_episode_wins()
    {
        // Stopped S01E02 last week, then watched S01E03 yesterday: carry on from E04.
        EpisodeState[] eps = [Ep(1, 2, state: Stopped(0)), Ep(1, 3, state: Watched(6)), Ep(1, 4)];
        Assert.Equal(4, NextEpisode.UpNext(eps)!.Number);
    }

    [Fact]
    public void Re_watching_from_the_start_goes_back_to_an_unwatched_gap()
    {
        // Last watched is the finale, nothing after it: the first unwatched regular episode.
        EpisodeState[] eps = [Ep(1, 1, state: Watched(0)), Ep(1, 2), Ep(1, 3, state: Watched(2))];
        Assert.Equal(2, NextEpisode.UpNext(eps)!.Number);
    }

    [Fact]
    public void Up_next_is_null_when_everything_is_watched()
    {
        EpisodeState[] eps = [Ep(1, 1, state: Watched(0)), Ep(1, 2, state: Watched(1))];
        Assert.Null(NextEpisode.UpNext(eps));
        Assert.Null(NextEpisode.UpNext([]));
    }

    [Fact]
    public void An_episode_opened_for_a_moment_or_marked_unwatched_is_still_up_next()
    {
        // Bug hunt 2026-12-17: opened under a minute (no resume point), E2 was skipped and E3 offered.
        var brief = new PlayState(null, 2400, 0, Watched(2).LastPlayedUtc);
        EpisodeState[] eps = [Ep(1, 1, state: Watched(0)), Ep(1, 2, state: brief), Ep(1, 3)];
        Assert.Equal(2, NextEpisode.UpNext(eps)!.Number);

        // A whole show marked unwatched starts again from its first episode.
        EpisodeState[] fresh = [Ep(1, 1, state: brief with { LastPlayedUtc = Watched(0).LastPlayedUtc }), Ep(1, 2, state: brief), Ep(1, 3)];
        Assert.Equal(1, NextEpisode.UpNext(fresh)!.Number);

        // A look at another episode does not hide the one stopped part-way.
        EpisodeState[] looked = [Ep(1, 1, state: Stopped(0)), Ep(1, 2), Ep(1, 3, state: brief)];
        Assert.Equal(1, NextEpisode.UpNext(looked)!.Number);
    }

    [Fact]
    public void Up_next_in_a_specials_only_show_is_the_first_special()
    {
        Assert.Equal((0, 1), (NextEpisode.UpNext([Ep(0, 1), Ep(0, 2)])!.Season, NextEpisode.UpNext([Ep(0, 1), Ep(0, 2)])!.Number));
    }
}
