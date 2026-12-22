using Couch.Media.Data;
using Couch.Core.Design;
using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Media;

/// <summary>The player page's behaviour with a fake player: no libmpv, no window, no sound.</summary>
public sealed class PlayerViewModelTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private readonly List<UiSound> _sounds = [];
    private int _closed;

    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 1\Severance S01E03.mkv";
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";

    public PlayerViewModelTests() => _w.Add(Ep1, Ep2, Ep3, Film);

    public void Dispose() => _w.Dispose();

    private FakePlayer P => _factory.Player;

    private PlayerViewModel Vm(PlayRequest request, PlayerOptions? options = null)
    {
        var vm = new PlayerViewModel(request, _w.Library, _factory, PlaybackRules.Default, options ?? PlayerOptions.Default,
            () => _w.Now, a => a(), _w.Logger);
        vm.Closed += () => _closed++;
        vm.Sound += _sounds.Add;
        return vm;
    }

    private PlayRequest EpisodeRequest(string path, TimeSpan? at = null)
    {
        var show = _w.Library.Shows().Single();
        var e = show.Episodes.Single(x => x.FileId == _w.FileId(path));
        return PlayRequest.ForEpisode(show, e, at);
    }

    private PlayRequest FilmRequest(TimeSpan? at = null)
    {
        var f = _w.Library.Films().Single();
        return PlayRequest.ForFilm(f, f.Files[0], at);
    }

    private PlayerViewModel Started(PlayRequest request, PlayerOptions? options = null)
    {
        var vm = Vm(request, options);
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        return vm;
    }

    private void Wait(TimeSpan t, PlayerViewModel vm)
    {
        _w.Now += t;
        vm.Tick();
    }

    // ---- cast on a pause that lasts ----

    [Fact]
    public void A_pause_that_lasts_shows_the_cast_and_playing_again_takes_it_away()
    {
        var request = FilmRequest();
        long film = request.FilmId!.Value;
        _w.Db.SetFilmExtras(film, new Couch.Media.Data.MediaExtras(117, null, Cast: ["Sigourney Weaver", "Tom Skerritt"], CheckedUtc: _w.Now));
        long avatar = _w.Db.EnsureFilm("Avatar", 2009);
        _w.Db.SetFilmExtras(avatar, new Couch.Media.Data.MediaExtras(162, null, Cast: ["Sigourney Weaver"], CheckedUtc: _w.Now));
        var vm = Started(request);
        P.Playing(10, 7000);
        P.Paused();
        Wait(TimeSpan.FromSeconds(1), vm);
        Assert.Empty(vm.PausedCast);                    // a quick pause stays the plain pause screen
        // The cast is read from media.db on a worker: wait for that read (up to 10 s of real time,
        // for a loaded full run), ticking the fake clock past CastAfter meanwhile.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (vm.PausedCast.Count == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10)) { Wait(TimeSpan.FromSeconds(1), vm); Thread.Sleep(10); }
        Assert.Equal(["Sigourney Weaver", "Tom Skerritt"], vm.PausedCast.Select(c => c.Name));
        Assert.Equal("Starring Sigourney Weaver and Tom Skerritt", PauseCast.Starring(vm.PausedCast));
        Assert.Equal("Also in your library: Sigourney Weaver in Avatar", PauseCast.AlsoIn(vm.PausedCast));

        P.Playing(11, 7000);                            // playing again: gone at once
        Wait(TimeSpan.FromMilliseconds(100), vm);
        Assert.Empty(vm.PausedCast);
    }

    [Fact]
    public void A_film_with_no_cast_known_keeps_the_plain_pause_screen()
    {
        var vm = Started(FilmRequest());
        P.Playing(10, 7000);
        P.Paused();
        for (int i = 0; i < 10; i++) { Wait(TimeSpan.FromSeconds(1), vm); Thread.Sleep(10); }
        Assert.Empty(vm.PausedCast);
        Assert.Null(PauseCast.AlsoIn([new Couch.Media.Data.CastLink("Al Pacino", [])]));
    }

    // ---- LB and RB: the TV's volume ----

    [Fact]
    public void LB_and_RB_are_the_TVs_volume_down_and_up_when_it_applies()
    {
        var vm = Started(FilmRequest());
        P.Playing(10, 7000);
        var asked = new List<int>();
        vm.Volume = d => { asked.Add(d); return true; };
        _sounds.Clear();
        Assert.True(vm.Handle(Couch.Shell.Input.NavAction.NextTab));
        Assert.True(vm.Handle(Couch.Shell.Input.NavAction.PreviousTab));
        Assert.Equal([1, -1], asked);
        Assert.Empty(_sounds); // the toast says it; no bump
        Assert.Equal(PlayerPhase.Playing, vm.Phase);
    }

    [Fact]
    public void Without_the_TVs_volume_LB_and_RB_bump_and_change_nothing()
    {
        var vm = Started(FilmRequest());
        P.Playing(10, 7000);
        int calls = P.Calls.Count;
        _sounds.Clear();
        vm.Handle(Couch.Shell.Input.NavAction.NextTab);
        vm.Volume = _ => false; // the setting is off, or the sound goes elsewhere
        vm.Handle(Couch.Shell.Input.NavAction.PreviousTab);
        Assert.Equal([UiSound.Bump, UiSound.Bump], _sounds);
        Assert.Equal(calls, P.Calls.Count);
    }

    // ---- libmpv missing ----

    [Fact]
    public void Without_libmpv_the_page_shows_the_install_message_instead_of_crashing()
    {
        _factory.Problem = PlayerAvailability.CheckLibMpv(null, @"C:\Users\x\AppData\Local", @"C:\Program Files\Couch", _ => false);
        var vm = Vm(FilmRequest());

        Assert.False(vm.Start());
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        // The shared error screen's words (CouchErrors.LibMpvMissing), marked as that screen.
        Assert.Equal("Films and shows cannot play yet", vm.Problem!.Title);
        Assert.Equal(PlayerAvailability.MissingText, vm.Problem.Text);
        Assert.Equal(Couch.Core.Support.CouchErrorKind.LibMpvMissing, vm.Problem.Kind);
        Assert.Contains(vm.Problem.Steps!, s => s.Contains("Install video player"));
        Assert.DoesNotContain(vm.Problem.Steps!, s => s.Contains(".dll") || s.Contains('%') || s.Contains("dev"));
        Assert.Null(_factory.Handle); // no player was made

        // The D-pad does nothing; B (or A on the Back button) leaves.
        Assert.True(vm.Handle(NavAction.Left));
        Assert.Equal(0, _closed);
        Assert.True(vm.Handle(NavAction.Back));
        Assert.Equal(1, _closed);
        Assert.Equal(PlayState.None, _w.State(Film));
    }

    [Fact]
    public void Libmpv_is_found_in_the_couch_folder_or_next_to_the_program()
    {
        string local = @"C:\Users\x\AppData\Local", program = @"C:\Program Files\Couch";
        Assert.Null(PlayerAvailability.CheckLibMpv(null, local, program, p => p == @"C:\Users\x\AppData\Local\Maru\mpv\libmpv-2.dll"));
        Assert.Null(PlayerAvailability.CheckLibMpv(null, local, program, p => p == @"C:\Program Files\Couch\libmpv-2.dll"));
        Assert.Null(PlayerAvailability.CheckLibMpv(@"E:\mpv", local, program, p => p == @"E:\mpv\libmpv-2.dll"));
        Assert.NotNull(PlayerAvailability.CheckLibMpv(null, local, program, _ => false));
    }

    [Fact]
    public void A_libmpv_that_disappears_before_loading_still_gives_the_install_message()
    {
        _factory.Throws = new MpvException("libmpv-2.dll was not found. Looked in: ...");
        var vm = Vm(FilmRequest());
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        Assert.Equal(PlayerAvailability.MissingTitle, vm.Problem!.Title);
    }

    [Fact]
    public void A_file_that_cannot_be_played_says_so_and_keeps_its_play_state()
    {
        var vm = Started(FilmRequest());
        P.Error("unrecognized file format");
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        Assert.Equal("This file could not be played", vm.Problem!.Title);
        Assert.Equal("unrecognized file format", vm.Problem.Text);
        Assert.Equal(PlayState.None, _w.State(Film));
    }

    [Fact]
    public void A_broken_file_says_what_happened_calmly_and_names_the_file_only_in_small_print()
    {
        var vm = Started(FilmRequest());
        P.Error(Couch.Media.Playback.Mpv.MpvPlayer.Describe(-17));
        Assert.Equal("This file could not be played", vm.Problem!.Title);
        Assert.Equal("The file is in a format the video player cannot read.", vm.Problem.Text); // the code is for the log

        Assert.Equal("Alien (1979).mkv", vm.Problem.Detail);
        Assert.All(vm.Problem.Steps!, s => Assert.DoesNotContain("mpv", s));
        Assert.True(vm.Handle(NavAction.Activate)); // the notice's one button: Back
        Assert.Equal(1, _closed);
    }

    // ---- playing ----

    [Fact]
    public void A_stream_that_stalls_shows_the_spinner_with_how_full_it_is_until_it_catches_up()
    {
        var vm = Vm(FilmRequest(TimeSpan.FromSeconds(2530)));
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        P.Waiting(-1);
        Assert.Equal("Loading", vm.WaitingText);
        P.Waiting(null);
        P.Playing(2530, 7020);
        Assert.False(vm.IsLoading);
        P.Waiting(42);
        Assert.True(vm.IsLoading);
        Assert.Equal("Buffering 42%", vm.WaitingText);
        P.Waiting(null);
        Assert.False(vm.IsLoading);
        Assert.Null(vm.WaitingText);
    }

    [Fact]
    public void Opens_in_the_video_window_at_the_resume_point_with_the_loading_state_in_the_same_layout()
    {
        var vm = Vm(FilmRequest(TimeSpan.FromSeconds(2530)));
        Assert.True(vm.Start());
        Assert.True(vm.IsLoading);
        Assert.Equal(OverlayMode.Transport, vm.Overlay); // the title and the bar, in place, while it opens
        vm.AttachSurface(0x1234);
        Assert.Equal(0x1234, _factory.Handle);
        Assert.Equal(["open Alien (1979).mkv at 2530"], P.Calls);
        Assert.Equal("Alien", vm.Title);
        Assert.Equal("1979", vm.Subtitle);
        // Loading never hides by itself, however long the file takes.
        Wait(TimeSpan.FromSeconds(30), vm);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);

        P.Playing(2530, 7020);
        Assert.False(vm.IsLoading);
        Assert.Equal(PlayerPhase.Playing, vm.Phase);
        Assert.Equal("42:10", vm.PositionText);
        Assert.Equal("−1:14:50", vm.RemainingText);
        Wait(T.Motion.PlayerOverlayHold + TimeSpan.FromMilliseconds(10), vm);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay); // nothing on screen once it plays
    }

    [Fact]
    public void A_plays_and_pauses_and_left_and_right_skip_ten_seconds()
    {
        var vm = Started(FilmRequest());
        P.Playing(600, 7020);
        Assert.True(vm.Handle(NavAction.Right));
        _w.Now += TimeSpan.FromSeconds(1);
        Assert.True(vm.Handle(NavAction.Left));
        Assert.Equal(["seek by +10", "seek by -10"], P.Calls.Skip(1));

        Assert.True(vm.Handle(NavAction.Activate));
        Assert.True(vm.IsPaused);
        Assert.Equal("toggle pause", P.Calls[^1]);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Assert.True(vm.ShowsPlayhead);
        Assert.True(vm.Handle(NavAction.Activate));
        Assert.False(vm.IsPaused);
        Assert.False(vm.Handle(NavAction.Guide));
    }

    [Fact]
    public void The_transport_bar_hides_after_about_four_seconds_but_stays_while_paused()
    {
        Assert.Equal(TimeSpan.FromSeconds(4), T.Motion.PlayerOverlayHold);
        var vm = Started(FilmRequest());
        P.Playing(600, 7020);
        vm.Handle(NavAction.Up); // any press shows it
        Wait(T.Motion.PlayerOverlayHold - TimeSpan.FromMilliseconds(100), vm);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Wait(TimeSpan.FromMilliseconds(200), vm);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);

        // A skip only flashes the bar.
        vm.Handle(NavAction.Right);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Wait(T.Motion.PlayerSeekHold + TimeSpan.FromMilliseconds(10), vm);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);

        vm.Handle(NavAction.Activate); // pause
        P.Paused();
        Wait(TimeSpan.FromMinutes(5), vm);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Assert.Equal("Paused", vm.IsPaused ? "Paused" : "");
    }

    [Fact]
    public void The_films_options_pause_it_while_open_and_it_plays_on_when_they_close()
    {
        var vm = Started(FilmRequest());
        P.SetTracks();
        P.Playing(2530, 7020);
        vm.Handle(NavAction.Down); // the options (Info, Audio, Subtitles, Speed)
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.True(vm.IsPaused);
        Assert.Equal("pause", P.Calls[^1]);
        vm.Handle(NavAction.Back);
        Assert.False(vm.IsPaused);
        Assert.Equal("play", P.Calls[^1]);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);

        // Paused by them, they stay open however long it takes (no hold).
        vm.Handle(NavAction.Down);
        Wait(T.Motion.PlayerPanelHold + TimeSpan.FromSeconds(5), vm);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        vm.Handle(NavAction.Back);
        Assert.False(vm.IsPaused);

        // Already paused: it stays paused when they close.
        vm.Handle(NavAction.Activate);
        P.Paused();
        int calls = P.Calls.Count;
        vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Back);
        Assert.True(vm.IsPaused);
        Assert.DoesNotContain("play", P.Calls.Skip(calls));
    }

    [Fact]
    public void The_TV_going_to_another_app_pauses_a_playing_film_once()
    {
        var vm = Started(FilmRequest());
        P.SetTracks();
        P.Playing(2530, 7020);
        vm.PauseFor("the TV went to com.maru.home");
        Assert.True(vm.IsPaused);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Assert.Equal("pause", P.Calls[^1]);
        int calls = P.Calls.Count;
        vm.PauseFor("the TV went to com.maru.home"); // again: already paused, nothing sent
        Assert.Equal(calls, P.Calls.Count);
    }

    [Fact]
    public void With_the_setting_off_the_film_plays_on_under_its_options()
    {
        var vm = Started(FilmRequest());
        vm.Preferences = vm.Preferences with { PauseForOptions = false };
        P.SetTracks();
        P.Playing(2530, 7020);
        vm.Handle(NavAction.Down);
        Assert.False(vm.IsPaused);
        Assert.DoesNotContain("pause", P.Calls);
    }

    [Fact]
    public void B_closes_what_is_open_first_then_leaves_with_the_resume_point_saved()
    {
        var vm = Started(FilmRequest());
        P.SetTracks();
        P.Playing(2530, 7020);
        vm.Handle(NavAction.Down); // the panel
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.True(vm.Handle(NavAction.Back));
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);
        vm.Handle(NavAction.Up); // the bar
        Assert.True(vm.Handle(NavAction.Back));
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);
        Assert.Equal(0, _closed);
        Assert.True(vm.Handle(NavAction.Back));

        Assert.Equal("stop", P.Calls[^1]);
        Assert.Equal(1, _closed);
        Assert.Equal(PlayerPhase.Closed, vm.Phase);
        var s = _w.State(Film);
        Assert.Equal(2530, s.ResumeSeconds);
        Assert.Equal(7020, s.DurationSeconds);
        Assert.False(s.Watched);
        Assert.Contains(UiSound.Back, _sounds);

        vm.Dispose();
        Assert.True(P.Disposed);
        Assert.Equal(2530, _w.State(Film).ResumeSeconds); // not saved twice
    }

    [Fact]
    public void Paused_B_hides_the_bar_and_the_next_B_leaves()
    {
        var vm = Started(FilmRequest());
        P.Playing(2530, 7020);
        vm.Handle(NavAction.Activate);
        P.Paused();
        vm.Handle(NavAction.Back);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);
        Assert.Equal(0, _closed);
        vm.Handle(NavAction.Back);
        Assert.Equal(1, _closed);
        Assert.Equal(2530, _w.State(Film).ResumeSeconds);
    }

    [Fact]
    public void While_playing_the_resume_point_is_saved_about_every_ten_seconds()
    {
        var vm = Started(FilmRequest());
        P.Playing(30, 7020);
        Wait(TimeSpan.FromSeconds(11), vm);
        Assert.Equal(PlayState.None, _w.State(Film)); // under a minute: nothing worth keeping yet

        P.At(75, 7020);
        Wait(TimeSpan.FromSeconds(1), vm);
        Assert.Equal(75, _w.State(Film).ResumeSeconds);

        P.At(80, 7020);
        Wait(TimeSpan.FromSeconds(5), vm);
        Assert.Equal(75, _w.State(Film).ResumeSeconds); // not yet: 5 s since the last save
        Wait(TimeSpan.FromSeconds(5), vm);
        Assert.Equal(80, _w.State(Film).ResumeSeconds);
    }

    [Theory]
    [InlineData(6250, false, true)]   // 89 %: not watched, resumable
    [InlineData(6330, true, true)]    // 90 %: watched, and the closing scene can still be finished
    [InlineData(6700, true, false)]   // 95 %: watched, only the credits left
    public void Leaving_at_about_ninety_percent_counts_as_watched(double at, bool watched, bool resumable)
    {
        var vm = Started(FilmRequest());
        P.Playing(at, 7020);
        vm.Leave();
        var s = _w.State(Film);
        Assert.Equal(watched, s.Watched);
        Assert.Equal(resumable, s.ResumeSeconds is not null);
    }

    [Fact]
    public void Checkpoints_never_count_a_viewing_twice()
    {
        var vm = Started(FilmRequest());
        P.Playing(6400, 7020); // 91 %: watched and still resumable
        Wait(TimeSpan.FromSeconds(11), vm);
        Wait(TimeSpan.FromSeconds(11), vm);
        Assert.Equal(1, _w.State(Film).PlayCount);
        P.EndOfFile(7020);
        Assert.Equal(1, _w.State(Film).PlayCount);
        Assert.Null(_w.State(Film).ResumeSeconds);
        Assert.Equal(1, _closed); // a film with one part: back to its page
    }

    // ---- scrubbing ----

    [Fact]
    public void Holding_right_scrubs_faster_and_faster_then_seeks_the_exact_frame_when_let_go()
    {
        var vm = Started(FilmRequest());
        P.Playing(3000, 7020);
        var o = PlayerOptions.Default;
        vm.Handle(NavAction.Right); // the press: a skip at once
        Assert.Equal("seek by +10", P.Calls[^1]);
        for (int i = 1; i <= 2 * o.SeekSpeedUpAfter; i++)
        {
            _w.Now += TimeSpan.FromMilliseconds(110); // the controller's repeat
            vm.Handle(NavAction.Right);
        }
        Assert.True(vm.IsScrubbing);
        // 3 repeats of 10 s, 4 of 30 s, then 60 s.
        Assert.Equal(TimeSpan.FromSeconds(3010 + 3 * 10 + 4 * 30 + 60), vm.ScrubTarget);
        Assert.Equal(MediaText.Clock(vm.ScrubTarget), vm.PositionText); // the clock follows the scrub
        Assert.True(vm.ShowsPlayhead);
        // The picture followed along to keyframes, a few times, not on every repeat.
        int previews = P.Calls.Count(c => c.EndsWith("(keyframe)"));
        Assert.InRange(previews, 2, 2 * o.SeekSpeedUpAfter - 1);

        Wait(TimeSpan.FromMilliseconds(500), vm); // let go
        Assert.False(vm.IsScrubbing);
        Assert.Equal("seek to 3220", P.Calls[^1]);
        Assert.Equal(TimeSpan.FromSeconds(3220), vm.Position);

        // A new press starts slow again, and the other way too.
        _w.Now += TimeSpan.FromSeconds(1);
        vm.Handle(NavAction.Right);
        _w.Now += TimeSpan.FromSeconds(1);
        vm.Handle(NavAction.Left);
        Assert.Equal(["seek by +10", "seek by -10"], P.Calls.TakeLast(2));
    }

    [Fact]
    public void B_during_a_scrub_puts_the_playhead_back()
    {
        var vm = Started(FilmRequest(), PlayerOptions.Default with { ScrubPreviewEvery = TimeSpan.Zero });
        P.Playing(1000, 7020);
        vm.Handle(NavAction.Left);
        for (int i = 0; i < 3; i++) { _w.Now += TimeSpan.FromMilliseconds(110); vm.Handle(NavAction.Left); }
        Assert.True(vm.IsScrubbing);
        Assert.DoesNotContain(P.Calls, c => c.EndsWith("(keyframe)")); // the live preview is a setting
        vm.Handle(NavAction.Back);
        Assert.False(vm.IsScrubbing);
        Assert.Equal("seek to 990", P.Calls[^1]);
        Assert.Equal(0, _closed);
    }

    [Fact]
    public void A_scrub_never_runs_past_the_end()
    {
        var vm = Started(FilmRequest());
        P.Playing(6990, 7020);
        vm.Handle(NavAction.Right);
        for (int i = 0; i < 10; i++) { _w.Now += TimeSpan.FromMilliseconds(110); vm.Handle(NavAction.Right); }
        Assert.Equal(TimeSpan.FromSeconds(7019), vm.ScrubTarget);
    }

    // ---- LT and RT ----

    [Fact]
    public void Triggers_jump_by_chapter_and_show_the_chapter_marks()
    {
        var vm = Started(FilmRequest());
        P.SetChapters(0, 600, 1200, 1800);
        P.Playing(700, 7020);
        Assert.Equal([600 / 7020.0, 1200 / 7020.0, 1800 / 7020.0], vm.ChapterMarks);

        vm.Handle(NavAction.PageDown);
        Assert.Equal("seek to 1200", P.Calls[^1]);
        vm.Handle(NavAction.PageUp); // at a chapter's start: the one before
        Assert.Equal("seek to 600", P.Calls[^1]);
        P.At(650, 7020);
        vm.Handle(NavAction.PageUp); // well into it: its own start
        Assert.Equal("seek to 600", P.Calls[^1]);
        P.At(1900, 7020);
        vm.Handle(NavAction.PageDown); // after the last chapter: nowhere to go
        Assert.Equal(UiSound.Bump, _sounds[^1]);
        Assert.Equal("seek to 600", P.Calls[^1]);
    }

    [Fact]
    public void Without_chapters_the_triggers_jump_a_tenth_of_the_film()
    {
        var vm = Started(FilmRequest());
        P.Playing(3000, 7020);
        Assert.Empty(vm.ChapterMarks);
        vm.Handle(NavAction.PageDown);
        Assert.Equal("seek to 3702", P.Calls[^1]);
        vm.Handle(NavAction.PageUp);
        Assert.Equal("seek to 3000", P.Calls[^1]);
        P.At(6900, 7020);
        vm.Handle(NavAction.PageDown); // never into the end
        Assert.Equal(UiSound.Bump, _sounds[^1]);
    }

    // ---- next episode ----

    [Fact]
    public void Near_the_end_the_next_episode_is_offered_and_a_plays_it_now()
    {
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(2900, 3000);
        Assert.False(vm.UpNextVisible); // 100 s left
        P.At(2970, 3000);
        Assert.True(vm.UpNextVisible);
        Assert.Equal("S1 · E2", vm.UpNextTitle);

        Assert.True(vm.Handle(NavAction.Activate));
        Assert.Equal("open Severance S01E02.mkv", P.Calls[^1]);
        Assert.Equal(_w.FileId(Ep2), vm.Current.FileId);
        Assert.True(_w.State(Ep1).Watched); // 99 % counts as watched
        Assert.Equal(0, _closed);
        Assert.True(vm.IsLoading); // the next one opens in the loading state
    }

    [Fact]
    public void At_the_end_the_next_episode_starts_by_itself_unless_it_was_turned_down()
    {
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(2990, 3000);
        P.EndOfFile(3000);
        Assert.Equal("open Severance S01E02.mkv", P.Calls[^1]);
        Assert.True(_w.State(Ep1).Watched);

        // Episode 2: B turns the offer down, and the end of the file closes the player.
        P.Playing(2980, 3000);
        Assert.True(vm.UpNextVisible);
        Assert.True(vm.Handle(NavAction.Back));
        Assert.False(vm.UpNextVisible);
        Assert.Equal(0, _closed); // B dismissed the card, it did not leave
        P.EndOfFile(3000);
        Assert.Equal(1, _closed);
        Assert.True(_w.State(Ep2).Watched);
    }

    [Fact]
    public void Auto_play_of_the_next_episode_is_a_setting()
    {
        var vm = Started(EpisodeRequest(Ep1), PlayerOptions.Default with { AutoPlayNext = false });
        P.Playing(2990, 3000);
        P.EndOfFile(3000);
        Assert.Equal(1, _closed);
        Assert.Single(P.Calls, c => c.StartsWith("open"));
    }

    // ---- "Ends at" (setting ShowEndTime) ----

    private static readonly DateTime Evening = new(2026, 12, 8, 21, 30, 0, DateTimeKind.Local);

    private static string EndsAt(int hour, int minute) => "Ends at " + Couch.Core.Support.ClockWords.Time(new DateTime(2026, 12, 8, hour, minute, 0, DateTimeKind.Local));

    [Fact]
    public void Off_by_default_the_bar_shows_only_the_remaining_time()
    {
        var vm = Started(FilmRequest());
        vm.LocalClock = () => Evening;
        P.Playing(2530, 7020);
        Assert.Null(vm.EndsAtText);
        Assert.Equal("−1:14:50", vm.RemainingLine);
    }

    [Fact]
    public void With_the_setting_the_bar_says_when_the_film_ends_at_the_playing_speed()
    {
        var vm = Started(FilmRequest());
        vm.Preferences = vm.Preferences with { ShowEndTime = true };
        vm.LocalClock = () => Evening;
        P.Playing(2530, 7020); // 1:14:50 left at 21:30 ends 22:44:50, shown as 22:45
        Assert.Equal(EndsAt(22, 45), vm.EndsAtText);
        Assert.Equal(EndsAt(22, 45) + " · −1:14:50", vm.RemainingLine);
        P.SetSpeed(1.5);       // 4,490 s at 1.5x is 49:53: 22:19:53, shown as 22:20
        Assert.Equal(EndsAt(22, 20), vm.EndsAtText);
    }

    [Fact]
    public void Near_a_minute_boundary_the_end_time_does_not_flicker()
    {
        var vm = Started(FilmRequest());
        vm.Preferences = vm.Preferences with { ShowEndTime = true };
        var clock = Evening;
        vm.LocalClock = () => clock;
        P.Playing(2530.5, 7020); // ends 22:44:59.5: shown 22:45
        Assert.Equal(EndsAt(22, 45), vm.EndsAtText);
        clock = Evening.AddSeconds(1);  // the position arrives a second late: the exact end is 22:45:00.5
        P.Playing(2530.5, 7020);
        Assert.Equal(EndsAt(22, 45), vm.EndsAtText); // held, not 22:46
        P.Playing(2600, 7020);   // a skip of a minute and more moves it at once
        Assert.NotEqual(EndsAt(22, 45), vm.EndsAtText);
    }

    [Fact]
    public void Paused_the_end_time_moves_on_with_the_clock()
    {
        var vm = Started(FilmRequest());
        vm.Preferences = vm.Preferences with { ShowEndTime = true };
        var clock = Evening;
        vm.LocalClock = () => clock;
        P.Playing(2530, 7020);
        P.Paused();
        Wait(TimeSpan.FromMilliseconds(10), vm);
        Assert.NotEqual(OverlayMode.Hidden, vm.Overlay); // paused, the bar stays up
        int changes = 0;
        vm.Changed += () => changes++;
        clock = Evening.AddMinutes(5);
        Wait(TimeSpan.FromMilliseconds(10), vm);
        Assert.Equal(EndsAt(22, 50), vm.EndsAtText);
        Assert.True(changes > 0);
    }

    [Fact]
    public void After_three_episodes_with_no_press_it_asks_and_unanswered_it_stops()
    {
        _w.Add(@"Shows\Severance\Season 1\Severance S01E04.mkv");
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(2990, 3000);
        P.EndOfFile(3000);                   // 1 ended quietly: episode 2 starts
        Assert.Equal("open Severance S01E02.mkv", P.Calls[^1]);
        P.Playing(2990, 3000);
        Assert.False(vm.AskingStillWatching);
        P.EndOfFile(3000);                   // 2: episode 3 starts
        Assert.Equal("open Severance S01E03.mkv", P.Calls[^1]);
        P.Playing(2970, 3000);               // 3 would end quietly: the card asks
        Assert.True(vm.UpNextVisible);
        Assert.True(vm.AskingStillWatching);
        P.EndOfFile(3000);
        Assert.Equal(1, _closed);            // nobody answered: it stops after episode 3
        Assert.DoesNotContain(P.Calls, c => c.Contains("S01E04"));
        Assert.True(_w.State(Ep3).Watched);
        Assert.Contains(_w.Log, l => l.Contains("still watching?"));
    }

    [Fact]
    public void Any_press_answers_still_watching_and_starts_the_count_again()
    {
        _w.Add(@"Shows\Severance\Season 1\Severance S01E04.mkv");
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(2990, 3000); P.EndOfFile(3000);
        P.Playing(2990, 3000); P.EndOfFile(3000);
        P.Playing(2970, 3000);
        Assert.True(vm.AskingStillWatching);
        Assert.True(vm.Handle(NavAction.Activate)); // A on the card: play now
        Assert.Equal("open Severance S01E04.mkv", P.Calls[^1]);
        P.Playing(10, 3000);
        Assert.False(vm.AskingStillWatching);
    }

    [Fact]
    public void Long_quiet_stretches_ask_sooner_and_zero_never_asks()
    {
        var vm = Started(EpisodeRequest(Ep1));
        Wait(TimeSpan.FromMinutes(91), vm);   // one long episode, no press
        P.Playing(2970, 3000);
        Assert.True(vm.AskingStillWatching);

        vm.Preferences = vm.Preferences with { StillWatching = Couch.Media.Playback.StillWatchingRule.ForSetting(0) };
        Assert.False(vm.AskingStillWatching);
        P.EndOfFile(3000);
        Assert.Equal("open Severance S01E02.mkv", P.Calls[^1]);
    }

    [Fact]
    public void Resuming_the_next_episode_starts_where_it_was_stopped()
    {
        _w.Played(Ep2, resume: 1200, duration: 3000, count: 0, MediaWorld.Start.AddDays(-1));
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(2990, 3000);
        P.EndOfFile(3000);
        Assert.Equal("open Severance S01E02.mkv at 1200", P.Calls[^1]);
    }

    // ---- the panel (Down) ----

    [Fact]
    public void Down_opens_the_panel_on_info_with_the_title_year_length_rating_and_synopsis()
    {
        var film = _w.Library.Films().Single();
        _w.Db.SetFilmDetails(film.Id, new MediaDetails(Overview: "In space no one can hear you scream."));
        _w.Db.SetFilmExtras(film.Id, new MediaExtras(117, new Couch.Core.Browse.AgeRating("CA", "18A"), CheckedUtc: MediaWorld.Start));
        var vm = Started(FilmRequest());
        P.Playing(100, 7020);

        Assert.True(vm.Handle(NavAction.Down));
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.Equal([PanelTab.Info, PanelTab.Audio, PanelTab.Subtitles, PanelTab.Speed], vm.Tabs);
        Assert.Equal(["Info", "Audio", "Subtitles", "Speed"], vm.Tabs.Select(PlayerViewModel.TabName));
        Assert.Equal(PanelTab.Info, vm.Tab);
        Assert.True(vm.FocusOnTabs);
        Assert.Equal("1979 · 1 h 57 min", vm.InfoLine);
        Assert.Equal("18A", vm.Certification);
        Assert.Equal("In space no one can hear you scream.", vm.Overview);
        // Info has nothing to choose: Down bumps; Up puts the panel away (tvOS: swipe up).
        vm.Handle(NavAction.Down);
        Assert.Equal(UiSound.Bump, _sounds[^1]);
        vm.Handle(NavAction.Up);
        Assert.NotEqual(OverlayMode.Panel, vm.Overlay);
    }

    [Fact]
    public void Audio_tracks_have_natural_names_and_are_chosen_on_the_audio_tab()
    {
        var vm = Started(FilmRequest());
        P.SetTracks();
        P.Playing(100, 7020);
        vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Right);
        Assert.Equal(PanelTab.Audio, vm.Tab);
        Assert.Equal(["English · Dolby TrueHD 7.1", "English · Dolby Digital stereo · Commentary", "Sync", "Voice boost", "Night mode"], vm.Items.Select(i => i.Label));
        Assert.True(vm.Items[0].IsSelected);
        vm.Handle(NavAction.Down); // into the list, on the track playing
        Assert.False(vm.FocusOnTabs);
        Assert.Equal(0, vm.FocusedItem);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("audio 2", P.Calls[^1]);
        Assert.True(vm.Items[1].IsSelected); // checked at once
        Assert.False(vm.Items[0].IsSelected);
        Assert.Equal(OverlayMode.Panel, vm.Overlay); // the panel stays open, as on tvOS
        vm.Handle(NavAction.Up); // from any card: back to the tab names
        Assert.True(vm.FocusOnTabs);
        // RB from a card goes onto the next tab's choice in use; past the last tab, the bump.
        vm.Handle(NavAction.Down);
        vm.Handle(NavAction.NextTab);
        Assert.Equal(PanelTab.Subtitles, vm.Tab);
        Assert.False(vm.FocusOnTabs);
        Assert.True(vm.Items[vm.FocusedItem].IsSelected);
        vm.Handle(NavAction.NextTab);
        vm.Handle(NavAction.NextTab);
        Assert.Equal(PanelTab.Speed, vm.Tab);
        Assert.Equal(UiSound.Bump, _sounds[^1]);
    }

    [Fact]
    public void Subtitles_are_off_and_the_tracks_then_the_size_which_is_saved()
    {
        var saved = new List<string>();
        var vm = Started(EpisodeRequest(Ep1));
        vm.SaveSubtitleSize = saved.Add;
        P.SetTracks();
        P.Playing(100, 3000);
        vm.Handle(NavAction.X); // X goes straight to Subtitles
        Assert.Equal(PanelTab.Subtitles, vm.Tab);
        // Off and the tracks, then what helps with them, then the size.
        Assert.Equal(["Off", "English", "German", "What did they say?", "Timing", "Size", "Small", "Medium", "Large"], vm.Items.Select(i => i.Label));
        Assert.True(vm.Items[5].IsHeading);
        Assert.True(vm.Items[0].IsSelected);  // Off
        Assert.True(vm.Items[7].IsSelected);  // Medium

        vm.Handle(NavAction.Down); // on Off
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("subtitle 2", P.Calls[^1]);
        vm.Handle(NavAction.Right); // What did they say?
        vm.Handle(NavAction.Right); // Timing
        vm.Handle(NavAction.Right); // over the heading, to Small
        Assert.Equal(6, vm.FocusedItem);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("subtitle size large", P.Calls[^1]);
        Assert.Equal(["large"], saved);
        Assert.Equal("large", vm.SubtitleSize);
        vm.Handle(NavAction.Down); // the last line: the bump
        Assert.Equal(UiSound.Bump, _sounds[^1]);

        vm.Handle(NavAction.Back);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);
        Assert.Equal(0, _closed);
    }

    private class Qualities : IStreamChoices
    {
        public string Now = "auto";
        public int Stops;
        public IReadOnlyList<StreamChoice> Choices(PlayRequest request) => [new("auto", "Automatic (Original)"), new("720-4", "720p · 4 Mbps")];
        public string Chosen(PlayRequest request) => Now;
        public void Choose(string id) => Now = id;
        public string Address(PlayRequest request, TimeSpan? at) => Now is "auto" or "failed" ? request.Path : $"http://server/transcode-{Now}.m3u8";
        public void Stopped() => Stops++;
        public List<string> Failures { get; } = [];
        public void Failed(PlayRequest request, TimeSpan at) { Failures.Add($"{request.FileId} at {at.TotalSeconds:0}"); Now = "failed"; }
    }

    [Fact]
    public void A_streamed_film_has_a_Quality_tab_and_a_new_quality_plays_on_from_the_same_place()
    {
        var streams = new Qualities();
        var vm = Vm(FilmRequest() with { Path = "http://server/library/parts/1/file.mkv" });
        vm.Streams = streams;
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        Assert.Equal("open file.mkv", P.Calls[^1]);
        P.Playing(1500, 7020);
        vm.Handle(NavAction.Down);
        Assert.Equal(PanelTab.Quality, vm.Tabs[^1]);
        for (int i = 0; i < 4; i++) vm.Handle(NavAction.Right);
        Assert.Equal(PanelTab.Quality, vm.Tab);
        Assert.Equal(["Automatic (Original)", "720p · 4 Mbps"], vm.Items.Select(i => i.Label));
        Assert.True(vm.Items[0].IsSelected);
        vm.Handle(NavAction.Activate); // into the list
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("720-4", streams.Now);
        Assert.StartsWith("open transcode-720-4.m3u8 at 15", P.Calls[^1]);
        Assert.Equal(1, streams.Stops); // the original stream let go
        vm.Leave();
        Assert.Equal(2, streams.Stops);
    }

    private sealed class WithServerSubtitles : Qualities, IStreamChoices
    {
        public System.Threading.Tasks.TaskCompletionSource<IReadOnlyList<StreamSubtitle>> Answer { get; } = new();
        System.Threading.Tasks.Task<IReadOnlyList<StreamSubtitle>> IStreamChoices.SubtitlesAsync(PlayRequest request) => Answer.Task;
    }

    [Fact]
    public void A_streamed_films_subtitle_files_on_its_server_are_added_before_the_tracks_are_chosen()
    {
        var streams = new WithServerSubtitles();
        var vm = Vm(FilmRequest() with { Path = "http://server/library/parts/1/file.mkv" });
        vm.Streams = streams;
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        P.SetTracks();
        P.Playing(10, 7020);
        Assert.DoesNotContain(P.Calls, c => c.StartsWith("add subtitle")); // waiting for the server's answer
        streams.Answer.SetResult([new StreamSubtitle("http://server/library/streams/77", "eng")]);
        Assert.Contains("add subtitle 77 eng", P.Calls);
    }

    [Fact]
    public void The_end_of_the_file_left_for_another_quality_does_not_close_the_player()
    {
        var streams = new Qualities();
        var vm = Vm(FilmRequest() with { Path = "http://server/library/parts/1/file.mkv" });
        vm.Streams = streams;
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        P.Playing(735, 1274);
        vm.Handle(NavAction.Down);
        for (int i = 0; i < 4; i++) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.StartsWith("open transcode-720-4.m3u8", P.Calls[^1]);
        // mpv then says the film's own file stopped: the one it was taken off, with the same path as the request.
        P.StoppedOld("http://server/library/parts/1/file.mkv");
        Assert.Equal(0, _closed);
        Assert.NotEqual(PlayerPhase.Closed, vm.Phase);
    }

    [Fact]
    public void A_converted_copy_that_will_not_open_plays_the_original_from_there_and_says_so()
    {
        var streams = new Qualities { Now = "720-4" };
        var vm = Vm(FilmRequest(TimeSpan.FromSeconds(735)) with { Path = "http://server/library/parts/1/file.mkv" });
        vm.Streams = streams;
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        Assert.StartsWith("open transcode-720-4.m3u8 at 735", P.Calls[^1]);
        P.Error("The file could not be opened. (mpv error -13)");
        Assert.Single(streams.Failures);
        Assert.Equal("open file.mkv at 735", P.Calls[^1]);
        Assert.Equal(("That quality didn't start. Playing the original.", Couch.Shell.Design.Controls.ToastKind.Error), vm.Toast);
        Assert.NotEqual(PlayerPhase.Failed, vm.Phase);
        // The original failing too is the usual notice.
        P.Error("The file could not be opened. (mpv error -13)");
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
    }

    [Fact]
    public void A_file_on_this_PC_has_no_Quality_tab()
    {
        var vm = Started(FilmRequest());
        vm.Streams = new Qualities();
        P.Playing(100, 7020);
        vm.Handle(NavAction.Down);
        Assert.DoesNotContain(PanelTab.Quality, vm.Tabs);
    }

    [Fact]
    public void Speed_offers_tvOS_speeds_with_normal_chosen()
    {
        var vm = Started(FilmRequest());
        P.Playing(100, 7020);
        vm.Handle(NavAction.Down);
        for (int i = 0; i < 3; i++) vm.Handle(NavAction.Right);
        Assert.Equal(PanelTab.Speed, vm.Tab);
        Assert.Equal(["0.5×", "Normal", "1.25×", "1.5×", "2×"], vm.Items.Select(i => i.Label));
        Assert.True(vm.Items[1].IsSelected);
        vm.Handle(NavAction.Right); // the last tab: no wrap
        Assert.Equal(UiSound.Bump, _sounds[^1]);
        vm.Handle(NavAction.Activate); // into the list
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("speed 1.5", P.Calls[^1]);
        Assert.True(vm.Items[3].IsSelected);
    }

    [Fact]
    public void The_panel_closes_by_itself_after_its_hold_and_the_press_that_keeps_it_open_resets_it()
    {
        var vm = Started(FilmRequest());
        vm.Preferences = vm.Preferences with { PauseForOptions = false }; // the film plays on under it
        P.Playing(100, 7020);
        vm.Handle(NavAction.Down);
        Wait(T.Motion.PlayerPanelHold - TimeSpan.FromSeconds(1), vm);
        vm.Handle(NavAction.Right);
        Wait(T.Motion.PlayerPanelHold - TimeSpan.FromSeconds(1), vm);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Wait(TimeSpan.FromSeconds(2), vm);
        Assert.Equal(OverlayMode.Hidden, vm.Overlay);
    }

    [Fact]
    public void An_episodes_info_is_its_own_synopsis_and_line()
    {
        var show = _w.Library.Shows().Single();
        var e = show.Episodes.Single(x => x.FileId == _w.FileId(Ep1));
        _w.Db.SetEpisodeDetails(e.Id, new EpisodeDetails("Good News About Hell", "Mark leads a team of office workers.", null, new DateOnly(2022, 2, 18)));
        var vm = Started(EpisodeRequest(Ep1));
        P.Playing(10, 3300);
        Assert.Equal("S1 · E1 · Good News About Hell", vm.Subtitle);
        Assert.Equal("2022 · 55 min", vm.InfoLine);
        Assert.Equal("Mark leads a team of office workers.", vm.Overview);
    }
}
