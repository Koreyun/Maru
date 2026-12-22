using Couch.Core.Design;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// Player comfort in the player page with a fake player:
/// Sync and Timing in 50 ms steps, night mode, the per-file memory, the language defaults,
/// Skip intro and the film's trailer.
/// </summary>
public sealed class PlayerComfortViewModelTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly List<UiSound> _sounds = [];
    private int _closed;

    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";

    public PlayerComfortViewModelTests() => _w.Add(Ep1, Ep2, Film);

    public void Dispose() => _w.Dispose();

    private PlayerViewModel Started(PlayRequest request, FakePlayerFactory factory, PlayerPreferences? prefs = null)
    {
        var vm = new PlayerViewModel(request, _w.Library, factory, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger)
        {
            FileMemory = _w.Db,
            Preferences = prefs ?? PlayerPreferences.Default,
        };
        vm.Closed += () => _closed++;
        vm.Sound += _sounds.Add;
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        return vm;
    }

    private PlayRequest FilmRequest()
    {
        var f = _w.Library.Films().Single();
        return PlayRequest.ForFilm(f, f.Files[0], null);
    }

    private PlayRequest EpisodeRequest(string path)
    {
        var show = _w.Library.Shows().Single();
        return PlayRequest.ForEpisode(show, show.Episodes.Single(x => x.FileId == _w.FileId(path)), null);
    }

    /// <summary>Down into the panel, Right to <paramref name="tab"/>, Down into its lines, Down to the line named <paramref name="label"/>.</summary>
    private static void FocusLine(PlayerViewModel vm, PanelTab tab, string label)
    {
        vm.Handle(NavAction.Down);
        while (vm.Tab != tab) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Down);
        while (vm.Items[vm.FocusedItem].Label != label) vm.Handle(NavAction.Right);
    }

    // ---- sync and timing ----

    [Fact]
    public void Sync_and_timing_move_in_50_ms_steps_live_and_read_plus_or_minus()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);

        FocusLine(vm, PanelTab.Audio, "Sync");
        Assert.Equal("0 ms", vm.Items[vm.FocusedItem].Value);
        vm.Handle(NavAction.Activate); // takes hold: Left and Right change it, not the card
        Assert.True(vm.Adjusting);
        for (int i = 0; i < 4; i++) vm.Handle(NavAction.Right);
        Assert.Equal(TimeSpan.FromMilliseconds(200), f.Player.AudioDelay); // applied at once
        Assert.Equal("+200 ms", vm.Items[vm.FocusedItem].Value);
        Assert.Equal(200, vm.Items[vm.FocusedItem].Milliseconds);
        Assert.Equal(UiSound.Move, _sounds[^1]);
        Assert.Equal(["sync 50", "sync 100", "sync 150", "sync 200"], f.Player.Settings);

        vm.Handle(NavAction.Back); // lets go; the menu stays
        Assert.False(vm.Adjusting);
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        vm.Handle(NavAction.Up); // the tab names
        Assert.True(vm.FocusOnTabs);
        vm.Handle(NavAction.Right);
        Assert.Equal(PanelTab.Subtitles, vm.Tab);
        vm.Handle(NavAction.Down);
        while (vm.Items[vm.FocusedItem].Label != "Timing") vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Left);
        vm.Handle(NavAction.Left);
        Assert.Equal(TimeSpan.FromMilliseconds(-100), f.Player.SubtitleDelay);
        Assert.Equal("−100 ms", vm.Items[vm.FocusedItem].Value);
        vm.Handle(NavAction.Activate); // done
        Assert.False(vm.Adjusting);
        Assert.Equal(new FileSettings { AudioDelayMs = 200, SubtitleDelayMs = -100 }, vm.Memory);
    }

    [Theory]
    [InlineData(0, "0 ms")]
    [InlineData(50, "+50 ms")]
    [InlineData(200, "+200 ms")]
    [InlineData(-100, "−100 ms")]
    [InlineData(1500, "+1500 ms")]
    public void Offsets_read_in_milliseconds_with_their_sign(int ms, string label) => Assert.Equal(label, PlayerViewModel.OffsetName(ms));

    [Fact]
    public void Sync_stops_at_its_limit_with_the_bump()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        f.Player.SetAudioDelay(PlayerOptions.Default.AudioOffsetLimit - TimeSpan.FromMilliseconds(50));
        FocusLine(vm, PanelTab.Audio, "Sync");
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Right);
        Assert.Equal(PlayerOptions.Default.AudioOffsetLimit, f.Player.AudioDelay);
        vm.Handle(NavAction.Right);
        Assert.Equal(UiSound.Bump, _sounds[^1]);
        Assert.Equal(PlayerOptions.Default.AudioOffsetLimit, f.Player.AudioDelay);
    }

    // ---- per-file memory ----

    [Fact]
    public void Offsets_tracks_and_speed_are_kept_for_the_file_and_come_back_when_it_is_played_again()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Sync");
        vm.Handle(NavAction.Activate);
        for (int i = 0; i < 4; i++) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Left); // the commentary track
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Back); // the panel closes: kept now
        long id = _w.FileId(Film);
        Assert.Equal(new FileSettings { AudioTrack = 2, AudioLanguage = "eng", AudioDelayMs = 200 }, _w.Db.GetFileSettings(id));

        vm.Handle(NavAction.X); // Subtitles: German, timing -100 ms
        vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Right); vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Right); vm.Handle(NavAction.Right); // past "What did they say?"
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Left); vm.Handle(NavAction.Left);
        vm.Leave();
        var kept = _w.Db.GetFileSettings(id)!;
        Assert.Equal(new FileSettings { AudioTrack = 2, AudioLanguage = "eng", SubtitleChosen = true, SubtitleTrack = 2, SubtitleLanguage = "deu", AudioDelayMs = 200, SubtitleDelayMs = -100 }, kept);

        // Played again (a new player, as after leaving the page): set before it loads, tracks once it plays.
        var again = new FakePlayerFactory();
        var vm2 = Started(FilmRequest(), again);
        Assert.Equal(TimeSpan.FromMilliseconds(200), again.Player.AudioDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(-100), again.Player.SubtitleDelay);
        again.Player.SetTracks();
        again.Player.Playing(100, 7020);
        Assert.Contains("audio 2", again.Player.Calls);
        Assert.Contains("subtitle 2", again.Player.Calls);
        FocusLine(vm2, PanelTab.Audio, "Sync");
        Assert.Equal("+200 ms", vm2.Items[vm2.FocusedItem].Value);
        Assert.Contains(_w.Log, l => l.Contains("player page: kept for this file: sound 2, subtitles 2, sync +200 ms, timing −100 ms"));
    }

    [Fact]
    public void The_next_episode_without_memory_starts_at_zero_and_with_the_language_defaults()
    {
        var f = new FakePlayerFactory();
        _w.Db.SaveFileSettings(_w.FileId(Ep1), new FileSettings { AudioDelayMs = 300, SubtitleDelayMs = 500 });
        var vm = Started(EpisodeRequest(Ep1), f, new PlayerPreferences { SubtitleLanguage = "deu" });
        Assert.Equal(TimeSpan.FromMilliseconds(300), f.Player.AudioDelay);
        f.Player.SetTracks();
        f.Player.Playing(100, 3000);
        Assert.Equal("subtitle 2", f.Player.Calls[^1]); // German, from the setting

        vm.PlayNext();
        Assert.Equal(TimeSpan.Zero, f.Player.AudioDelay); // mpv would have kept 300 ms
        Assert.Equal(TimeSpan.Zero, f.Player.SubtitleDelay);
        f.Player.Playing(10, 3000);
        Assert.Equal("subtitle 2", f.Player.Calls[^1]); // the defaults again for the new file
        Assert.Contains(_w.Log, l => l.Contains("subtitles German, from the language settings"));
    }

    [Fact]
    public void A_file_never_set_up_opens_in_the_preferred_languages_and_nothing_is_kept_for_it()
    {
        var f = new FakePlayerFactory();
        f.Player.Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "jpn", "aac", true, false, false, true, 2));
        f.Player.Audio.Add(new MediaTrack(2, TrackKind.Audio, null, "eng", "aac", false, false, false, false, 2));
        f.Player.Subtitles.Add(new MediaTrack(1, TrackKind.Subtitle, "Signs", "eng", "ass", false, true, false, false, null));
        f.Player.Subtitles.Add(new MediaTrack(2, TrackKind.Subtitle, null, "eng", "ass", true, false, false, true, null));
        var vm = Started(FilmRequest(), f, new PlayerPreferences { AudioLanguage = "eng", SubtitleLanguage = "none" });
        f.Player.Playing(5, 7020);
        Assert.Equal(["open Alien (1979).mkv", "audio 2", "subtitle 1"], f.Player.Calls); // English sound; off but the forced signs
        vm.Leave();
        Assert.Null(_w.Db.GetFileSettings(_w.FileId(Film))); // a default is not a choice
    }

    [Fact]
    public void With_memory_off_nothing_is_kept_or_read()
    {
        var f = new FakePlayerFactory();
        _w.Db.SaveFileSettings(_w.FileId(Film), new FileSettings { AudioDelayMs = 300 });
        var vm = Started(FilmRequest(), f, new PlayerPreferences { RememberPerFile = false });
        Assert.Equal(TimeSpan.Zero, f.Player.AudioDelay);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Sync");
        vm.Handle(NavAction.Right);
        vm.Leave();
        Assert.Equal(300, _w.Db.GetFileSettings(_w.FileId(Film))!.AudioDelayMs);
    }

    // ---- night mode ----

    [Fact]
    public void Night_mode_switches_at_once_on_the_audio_tab_and_is_saved_as_the_setting()
    {
        var saved = new List<bool>();
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        vm.SaveNightMode = saved.Add;
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Night mode");
        Assert.False(vm.Items[vm.FocusedItem].IsSelected);
        vm.Handle(NavAction.Activate);
        Assert.True(f.Player.NightMode);
        Assert.True(vm.Items[vm.FocusedItem].IsSelected);
        Assert.Equal([true], saved);
        vm.Handle(NavAction.Activate);
        Assert.False(f.Player.NightMode);
        Assert.Equal([true, false], saved);

        f.Player.NightModeFails = true;
        vm.Handle(NavAction.Activate);
        Assert.Equal(UiSound.Error, _sounds[^1]);
        Assert.Equal([true, false], saved); // not saved when the player could not switch
    }

    [Fact]
    public void The_night_mode_setting_is_on_from_the_start()
    {
        var f = new FakePlayerFactory();
        Started(FilmRequest(), f, new PlayerPreferences { NightMode = true });
        Assert.True(f.Player.NightMode);
    }

    // ---- stereo on all speakers ----

    [Fact]
    public void Stereo_on_all_speakers_is_on_the_audio_tab_only_with_surround_speakers_and_is_saved()
    {
        var saved = new List<bool>();
        var f = new FakePlayerFactory();
        f.Player.CanUpmixStereo = true;
        var vm = Started(FilmRequest(), f, new PlayerPreferences { UpmixStereo = true });
        Assert.True(f.Player.UpmixStereo); // the setting, from the start
        vm.SaveUpmixStereo = saved.Add;
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, PlayerViewModel.UpmixLabel);
        Assert.Equal("Night mode", vm.Items[vm.FocusedItem - 1].Label);
        Assert.True(vm.Items[vm.FocusedItem].IsSwitch);
        Assert.True(vm.Items[vm.FocusedItem].IsSelected);
        vm.Handle(NavAction.Activate);
        Assert.False(f.Player.UpmixStereo);
        Assert.Equal([false], saved);

        f.Player.TrackIsSurround = true;
        vm.Handle(NavAction.Activate);
        Assert.Equal(PlayerViewModel.SurroundTrackNote, vm.Items[vm.FocusedItem].Value);
    }

    [Fact]
    public void Without_surround_speakers_the_audio_tab_has_no_upmix_switch()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Night mode");
        Assert.DoesNotContain(vm.Items, i => i.Label == PlayerViewModel.UpmixLabel);
    }

    // ---- voice boost ----

    [Fact]
    public void Voice_boost_switches_at_once_above_night_mode_and_is_saved_as_the_setting()
    {
        var saved = new List<bool>();
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        vm.SaveVoiceBoost = saved.Add;
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Voice boost");
        Assert.Equal("Night mode", vm.Items[vm.FocusedItem + 1].Label);
        Assert.True(vm.Items[vm.FocusedItem].IsSwitch);
        vm.Handle(NavAction.Activate);
        Assert.True(f.Player.VoiceBoost);
        Assert.False(f.Player.NightMode);
        Assert.True(vm.Items[vm.FocusedItem].IsSelected);
        Assert.Equal([true], saved);
        vm.Handle(NavAction.Activate);
        Assert.False(f.Player.VoiceBoost);
        Assert.Equal([true, false], saved);

        f.Player.VoiceBoostFails = true;
        vm.Handle(NavAction.Activate);
        Assert.Equal(UiSound.Error, _sounds[^1]);
        Assert.Equal([true, false], saved);
    }

    [Fact]
    public void The_voice_boost_setting_is_on_from_the_start()
    {
        var f = new FakePlayerFactory();
        Started(FilmRequest(), f, new PlayerPreferences { VoiceBoost = true });
        Assert.True(f.Player.VoiceBoost);
        Assert.False(f.Player.NightMode);
    }

    [Fact]
    public void Sound_sent_to_a_receiver_as_it_is_is_named_on_both_switches()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        f.Player.SetTracks();
        f.Player.Playing(100, 7020);
        FocusLine(vm, PanelTab.Audio, "Voice boost");
        Assert.Null(vm.Items[vm.FocusedItem].Value);

        f.Player.SoundPassedThrough = true;
        var items = vm.BuildItems(PanelTab.Audio);
        Assert.Equal(PlayerViewModel.PassedThroughNote, items.Single(i => i.Kind == PanelItemKind.VoiceBoost).Value);
        Assert.Equal(PlayerViewModel.PassedThroughNote, items.Single(i => i.Kind == PanelItemKind.NightMode).Value);
    }

    // ---- skip intro ----

    private void Chapters(FakePlayer p) =>
        p.SetNamedChapters((0, "Previously on"), (40, "Opening"), (130, "Chapter 1"), (2900, "End Credits"));

    [Fact]
    public void Inside_an_intro_A_skips_to_its_end()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        Chapters(f.Player);
        f.Player.Playing(20, 3000);
        Assert.Equal("Skip recap", vm.SkipLabel);
        f.Player.At(60, 3000);
        Assert.True(vm.SkipVisible);
        Assert.Equal("Skip intro", vm.SkipLabel);
        vm.Handle(NavAction.Activate);
        Assert.Equal("seek to 130", f.Player.Calls[^1]);
        Assert.Equal(UiSound.Select, _sounds[^1]);
        Assert.False(vm.SkipVisible);
        Assert.Contains(_w.Log, l => l.Contains("player page: skip intro (\"Opening\" 0:40 to 2:10) at 1:00"));
    }

    [Fact]
    public void B_turns_the_skip_down_for_that_chapter_and_B_again_leaves()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        Chapters(f.Player);
        f.Player.Playing(60, 3000);
        vm.Handle(NavAction.Back);
        Assert.False(vm.SkipVisible);
        Assert.Equal(0, _closed);
        f.Player.At(70, 3000);
        Assert.False(vm.SkipVisible); // still turned down
        vm.Handle(NavAction.Activate); // A plays and pauses again
        Assert.Equal("toggle pause", f.Player.Calls[^1]);
    }

    [Fact]
    public void Credits_offer_the_next_episode_but_a_films_credits_are_left_alone()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f);
        Chapters(f.Player);
        f.Player.Playing(2905, 3300); // the credits, before Up next's 40 s
        Assert.Equal("Skip credits", vm.SkipLabel);
        vm.Handle(NavAction.Activate);
        Assert.Equal("open Severance S01E02.mkv", f.Player.Calls[^1]);

        var film = new FakePlayerFactory();
        var fvm = Started(FilmRequest(), film);
        Chapters(film.Player);
        film.Player.Playing(2905, 3300);
        Assert.False(fvm.SkipVisible);
    }

    [Fact]
    public void Skipping_the_credits_marks_the_episode_watched_like_fool_night_2026_12_08()
    {
        // E7 resumed at 23:56 of 26:58 (88.7 %), inside its credits from 23:44: Skip credits
        // moved on and left it "not watched" with its resume point, so it never left Continue.
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f);
        Chapters(f.Player);           // End Credits from 2900
        f.Player.Playing(2905, 3300); // 88 %
        vm.Handle(NavAction.Activate);

        Assert.Equal("open Severance S01E02.mkv", f.Player.Calls[^1]);
        Assert.True(_w.State(Ep1).Watched);
        Assert.Contains(_w.Log, l => l.Contains("player page: moving to the next at 48:25 of 55:00") && l.Contains(", watched"));
    }

    [Fact]
    public void Stopping_inside_the_credits_counts_as_watched_but_not_before_them()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f);
        Chapters(f.Player);
        f.Player.Playing(2890, 3300); // 87.6 %, the last scene
        vm.Leave();
        Assert.False(_w.State(Ep1).Watched);
        Assert.Equal(2890, _w.State(Ep1).ResumeSeconds);

        var again = new FakePlayerFactory();
        var vm2 = Started(EpisodeRequest(Ep1), again);
        Chapters(again.Player);
        again.Player.Playing(2905, 3300); // in the credits
        vm2.Leave();
        Assert.True(_w.State(Ep1).Watched);
    }

    [Fact]
    public void A_position_from_the_episode_before_is_not_saved_into_the_next()
    {
        // 2026-12-08 22:56:00: E7's 23:56 of 26:58 reached the page after E8 had opened, and the
        // first "paused" (E8 held on its first picture) saved E8 at 23:56. On 12-01 it marked E6 watched.
        var queue = new List<Action>();
        var f = new FakePlayerFactory();
        var vm = new PlayerViewModel(EpisodeRequest(Ep1), _w.Library, f, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, queue.Add, _w.Logger)
        {
            FileMemory = _w.Db,
            Preferences = PlayerPreferences.Default,
        };
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        void Run() { while (queue.Count > 0) { var a = queue[0]; queue.RemoveAt(0); a(); } }

        Chapters(f.Player);
        f.Player.Playing(2905, 3300);
        Run();
        f.Player.At(2906, 3300);      // read by mpv, not yet run on the interface thread
        vm.Handle(NavAction.Activate); // Skip credits: the next episode opens
        Assert.Equal("open Severance S01E02.mkv", f.Player.Calls[^1]);
        f.Player.Paused();             // the next file held on its first picture
        Run();

        Assert.Null(_w.State(Ep2).ResumeSeconds);
        Assert.False(_w.State(Ep2).Watched);
        Assert.Equal(TimeSpan.Zero, vm.Position);
    }

    [Fact]
    public void A_position_read_while_the_next_episode_is_being_opened_is_not_taken_as_its_own()
    {
        // The open count went up before the page reset the file and handed it to the player: a
        // position of the old file read by mpv's thread in that gap carried the new count, and
        // MpvPlayer was not loading yet to drop it, so E7's place could still land in E8.
        var queue = new List<Action>();
        var f = new FakePlayerFactory();
        var vm = new PlayerViewModel(EpisodeRequest(Ep1), _w.Library, f, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, queue.Add, _w.Logger)
        {
            FileMemory = _w.Db,
            Preferences = PlayerPreferences.Default,
        };
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        void Run() { while (queue.Count > 0) { var a = queue[0]; queue.RemoveAt(0); a(); } }

        Chapters(f.Player);
        f.Player.Playing(2905, 3300);
        Run();
        f.Player.OnOpening = () => { f.Player.OnOpening = null; f.Player.At(2907, 3300); };
        vm.Handle(NavAction.Activate); // Skip credits: the next episode opens
        Assert.Equal("open Severance S01E02.mkv", f.Player.Calls[^1]);
        f.Player.Paused();
        Run();

        Assert.Null(_w.State(Ep2).ResumeSeconds);
        Assert.False(_w.State(Ep2).Watched);
        Assert.Equal(TimeSpan.Zero, vm.Position);
    }

    [Fact]
    public void The_skip_intro_setting_off_offers_nothing()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f, new PlayerPreferences { SkipIntro = false });
        Chapters(f.Player);
        f.Player.Playing(60, 3000);
        Assert.False(vm.SkipVisible);
        Assert.Empty(vm.SkipSpans);
    }

    [Fact]
    public void An_opening_found_by_its_sound_is_offered_when_the_chapters_mark_no_intro()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, new PlayerPreferences { FindIntros = true });
        f.Player.SetNamedChapters((0, "Scene 1"), (1400, "Credits"));
        vm.FoundIntro = new Couch.Media.Intros.IntroSpan(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(122.4));
        f.Player.Playing(60, 1600);
        Assert.Equal("Skip intro", vm.SkipLabel);
        vm.Handle(NavAction.Activate);
        Assert.Equal("seek to 122", f.Player.Calls[^1]);
        Assert.Contains(_w.Log, l => l.Contains($"player page: skip intro (\"{PlayerViewModel.FoundIntroTitle}\" 0:40 to 2:02) at 1:00"));
    }

    [Fact]
    public void The_files_own_intro_chapter_wins_over_a_found_opening_and_find_intros_off_the_default_offers_none()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, new PlayerPreferences { FindIntros = true });
        Chapters(f.Player);
        vm.FoundIntro = new Couch.Media.Intros.IntroSpan(TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(290));
        f.Player.Playing(250, 3000);
        Assert.False(vm.SkipVisible);
        Assert.DoesNotContain(vm.SkipSpans, s => s.Title == PlayerViewModel.FoundIntroTitle);

        var off = new FakePlayerFactory();
        Assert.False(new Couch.Core.Settings.CouchSettings().FindIntros);
        var ovm = Started(EpisodeRequest(Ep1), off);
        off.Player.SetNamedChapters((0, "Scene 1"));
        ovm.FoundIntro = new Couch.Media.Intros.IntroSpan(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(120));
        off.Player.Playing(60, 1600);
        Assert.False(ovm.SkipVisible);
    }

    // ---- skip intros by themselves (SkipIntroAutomatically) ----

    private static readonly PlayerPreferences ByItself = PlayerPreferences.Default with { SkipIntroAutomatically = true };

    [Fact]
    public void Off_by_default_playing_into_the_intro_only_offers_the_button()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f);
        Chapters(f.Player);
        f.Player.Playing(39.75, 3000);
        f.Player.At(40, 3000);
        Assert.True(vm.SkipVisible);
        Assert.DoesNotContain(f.Player.Calls, c => c.StartsWith("seek to"));
    }

    [Fact]
    public void On_playing_into_the_intro_skips_it_once_with_a_note()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, ByItself);
        f.Player.SetNamedChapters((0, "Cold open"), (40, "Opening"), (130, "Chapter 1"), (2900, "End Credits"));
        f.Player.Playing(39.75, 3000);
        Assert.Null(vm.Toast);
        f.Player.At(40, 3000);
        Assert.Equal("seek to 130", f.Player.Calls[^1]);
        Assert.Equal(("Skipped intro", Couch.Shell.Design.Controls.ToastKind.Info), vm.Toast);
        Assert.False(vm.SkipVisible);
        Assert.Contains(_w.Log, l => l.Contains("skipping by itself (SkipIntroAutomatically)"));

        // Left from just after it, back into the intro: it plays, and the button is offered.
        int calls = f.Player.Calls.Count;
        f.Player.At(131, 3000);
        f.Player.At(121, 3000);
        f.Player.At(121.25, 3000);
        Assert.Equal(calls, f.Player.Calls.Count);
        Assert.True(vm.SkipVisible);
    }

    [Fact]
    public void On_a_recap_then_the_opening_are_both_skipped_though_a_position_from_before_the_jump_comes_late()
    {
        // The recap's skip jumps to 0:40, where the opening starts. A position mpv read before the
        // jump (1.25 s) reached the page after it; taken as "the position before", the step from it
        // to 0:40 looked like a jump by hand, and the opening was left to play.
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, ByItself);
        Chapters(f.Player); // Previously on 0 to 40, Opening 40 to 130
        f.Player.Playing(1, 3000);
        Assert.Equal("seek to 40", f.Player.Calls[^1]);
        f.Player.At(1.25, 3000); // late, from before the jump
        f.Player.At(40, 3000);
        f.Player.At(40.25, 3000);
        Assert.Equal("seek to 130", f.Player.Calls[^1]);
        Assert.DoesNotContain(_w.Log, l => l.Contains("not done by itself"));
    }

    [Fact]
    public void On_a_jump_into_the_intro_lets_it_play()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, ByItself);
        f.Player.SetNamedChapters((0, "Cold open"), (40, "Opening"), (130, "Chapter 1"), (2900, "End Credits"));
        f.Player.Playing(10, 3000);
        f.Player.At(60, 3000); // a chapter jump, not playing
        f.Player.At(60.25, 3000);
        Assert.DoesNotContain(f.Player.Calls, c => c.StartsWith("seek to"));
        Assert.True(vm.SkipVisible);
    }

    [Fact]
    public void On_the_credits_are_still_only_offered()
    {
        var f = new FakePlayerFactory();
        var vm = Started(EpisodeRequest(Ep1), f, ByItself);
        Chapters(f.Player);
        f.Player.Playing(2899.75, 3300);
        f.Player.At(2900, 3300);
        Assert.Equal("Skip credits", vm.SkipLabel);
        Assert.DoesNotContain(f.Player.Calls, c => c.Contains("S01E02"));
    }

    [Fact]
    public void Skip_intro_hides_while_the_panel_is_open()
    {
        var f = new FakePlayerFactory();
        var vm = Started(FilmRequest(), f);
        Chapters(f.Player);
        f.Player.Playing(60, 3000);
        vm.Handle(NavAction.Down);
        Assert.False(vm.SkipVisible);
        vm.Handle(NavAction.Back);
        Assert.True(vm.SkipVisible);
    }

    // ---- the trailer ----

    [Fact]
    public void A_trailer_beside_the_film_is_a_Trailer_action_that_plays_in_the_player_without_touching_the_library()
    {
        string film = System.IO.Path.Combine(MediaWorld.Root, Film);
        string trailer = System.IO.Path.Combine(MediaWorld.Root, @"Films\Alien (1979)\Alien (1979)-trailer.mp4");
        var details = new FilmDetailsViewModel(_w.Library, _w.Library.Films().Single().Id, PlaybackRules.Default, _ => [film, trailer]);
        details.Load();
        Assert.Equal(["Play", "Trailer", "Add to watchlist"], details.PageActions.Select(a => a.Label)); // Mark as watched stays on X
        var request = Assert.IsType<Play>(details.Actions.Single(a => a.Label == "Trailer").Target).Request;
        Assert.True(request.IsExtra);
        Assert.Equal(trailer, request.Path);

        var f = new FakePlayerFactory();
        var vm = Started(request, f);
        Assert.Equal("open Alien (1979)-trailer.mp4", f.Player.Calls[0]);
        Assert.Null(vm.Next);
        f.Player.Playing(90, 120);
        f.Player.EndOfFile(120);
        Assert.Equal(1, _closed);
        Assert.Equal(PlayState.None, _w.State(Film)); // the film is not marked or resumed by its trailer

        var none = new FilmDetailsViewModel(_w.Library, _w.Library.Films().Single().Id, PlaybackRules.Default, _ => [film]);
        none.Load();
        Assert.DoesNotContain(none.Actions, a => a.Label == "Trailer");
    }
}
