using Couch.Core.Design;
using Couch.Media.Playback;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// Round two of 2026-12-09's features, both off by
/// default: the Episodes tab in the player's panel (EpisodesInPlayerPanel), and picking up a
/// few seconds earlier after time away (ResumeAFewSecondsEarlier).
/// </summary>
public sealed class PlayerEpisodesPanelTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly List<UiSound> _sounds = [];
    private int _closed;

    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 1\Severance S01E03.mkv";
    private const string Ep4 = @"Shows\Severance\Season 1\Severance S01E04.mkv";
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";

    private static readonly PlayerPreferences Episodes = PlayerPreferences.Default with { EpisodesInPanel = true };
    private static readonly PlayerPreferences Earlier = PlayerPreferences.Default with { PickUpEarlier = true };

    public PlayerEpisodesPanelTests() => _w.Add(Ep1, Ep2, Ep3, Ep4, Film);

    public void Dispose() => _w.Dispose();

    private (PlayerViewModel Vm, FakePlayer P) Started(PlayRequest request, PlayerPreferences prefs)
    {
        var factory = new FakePlayerFactory();
        var vm = new PlayerViewModel(request, _w.Library, factory, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger)
        {
            FileMemory = _w.Db,
            Preferences = prefs,
        };
        vm.Closed += () => _closed++;
        vm.Sound += _sounds.Add;
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        return (vm, factory.Player);
    }

    private PlayRequest Episode(string path, TimeSpan? at = null)
    {
        var show = _w.Library.Shows().Single();
        return PlayRequest.ForEpisode(show, show.Episodes.Single(x => x.FileId == _w.FileId(path)), at);
    }

    private PlayRequest FilmRequest()
    {
        var f = _w.Library.Films().Single();
        return PlayRequest.ForFilm(f, f.Files[0], null);
    }

    /// <summary>Down into the panel, Right to Episodes, Down into its lines (on the one playing).</summary>
    private static void IntoEpisodes(PlayerViewModel vm)
    {
        vm.Handle(NavAction.Down);
        while (vm.Tab != PanelTab.Episodes) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Down);
    }

    // ---- Episodes in the player ----

    [Fact]
    public void The_setting_is_off_by_default_and_then_there_is_no_Episodes_tab()
    {
        Assert.False(new Couch.Core.Settings.CouchSettings().EpisodesInPlayerPanel);
        var (vm, p) = Started(Episode(Ep1), PlayerPreferences.Default);
        p.Playing(100, 3000);
        Assert.Equal([PanelTab.Info, PanelTab.Audio, PanelTab.Subtitles, PanelTab.Speed], vm.Tabs);
    }

    [Fact]
    public void On_an_episode_gets_an_Episodes_tab_after_Info_with_its_season()
    {
        _w.Played(Ep2, null, 3000, 1, _w.Now.AddDays(-1));
        _w.Played(Ep3, 600, 3000, 0, _w.Now.AddHours(-1));
        var (vm, p) = Started(Episode(Ep1), Episodes);
        p.Playing(100, 3000);
        Assert.Equal([PanelTab.Info, PanelTab.Episodes, PanelTab.Audio, PanelTab.Subtitles, PanelTab.Speed], vm.Tabs);
        Assert.Equal("Episodes", PlayerViewModel.TabName(PanelTab.Episodes));

        IntoEpisodes(vm);
        Assert.Equal("Season 1", vm.Items[0].Label);
        Assert.True(vm.Items[0].IsHeading);
        Assert.Equal(["Episode 1", "Episode 2", "Episode 3", "Episode 4"], vm.Items.Skip(1).Select(x => x.Label));
        // Focus starts on the one playing, which is ticked; the others say how far they got.
        Assert.Equal(1, vm.FocusedItem);
        Assert.True(vm.Items[1].IsSelected);
        Assert.Null(vm.Items[1].Detail);
        Assert.Equal("Watched", vm.Items[2].Detail);
        Assert.Equal("40 min left", vm.Items[3].Detail);
        Assert.Null(vm.Items[4].Detail);
    }

    [Fact]
    public void A_film_never_gets_the_tab()
    {
        var (vm, p) = Started(FilmRequest(), Episodes);
        p.Playing(100, 7000);
        Assert.DoesNotContain(PanelTab.Episodes, vm.Tabs);
    }

    [Fact]
    public void A_jumps_to_the_episode_from_where_it_stopped_saving_this_one_and_Up_next_follows()
    {
        _w.Played(Ep3, 600, 3000, 0, _w.Now.AddHours(-1));
        var (vm, p) = Started(Episode(Ep1), Episodes);
        p.Playing(1200, 3000);
        IntoEpisodes(vm);
        Assert.True(vm.IsPaused); // the options paused it (PlayerPauseForOptions)
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);

        Assert.Equal("open Severance S01E03.mkv at 600", p.Calls[^1]);
        Assert.Equal(1200, _w.State(Ep1).ResumeSeconds);
        Assert.Equal(3, vm.Current.Episode);
        Assert.Equal(4, vm.Next?.Episode);          // Up next is the one after the jump
        Assert.NotEqual(OverlayMode.Panel, vm.Overlay);
        Assert.False(vm.IsPaused);
        Assert.Equal(UiSound.Select, _sounds[^1]);
        Assert.Contains(_w.Log, l => l.Contains("EpisodesInPlayerPanel"));
    }

    [Fact]
    public void After_a_jump_to_the_last_episode_nothing_is_up_next_and_still_watching_counts_again()
    {
        var (vm, p) = Started(Episode(Ep1), Episodes with { StillWatching = StillWatchingRule.ForSetting(2) });
        p.Playing(2990, 3000);
        p.EndOfFile(3000);                         // one ended without a press
        Assert.Equal("open Severance S01E02.mkv", p.Calls[^1]);
        p.Playing(100, 3000);
        IntoEpisodes(vm);
        while (vm.Items[vm.FocusedItem].Label != "Episode 4") vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("open Severance S01E04.mkv", p.Calls[^1]);
        Assert.Null(vm.Next);
        p.Playing(100, 3000);
        Assert.False(vm.AskingStillWatching);       // the jump was a press
    }

    [Fact]
    public void A_on_the_episode_playing_just_closes_the_panel()
    {
        var (vm, p) = Started(Episode(Ep2), Episodes);
        p.Playing(300, 3000);
        IntoEpisodes(vm);
        Assert.Equal("Episode 2", vm.Items[vm.FocusedItem].Label);
        int opens = p.Calls.Count(c => c.StartsWith("open"));
        vm.Handle(NavAction.Activate);
        Assert.NotEqual(OverlayMode.Panel, vm.Overlay);
        Assert.Equal(opens, p.Calls.Count(c => c.StartsWith("open")));
        Assert.Equal(2, vm.Current.Episode);
    }

    [Fact]
    public void A_season_with_one_episode_file_has_no_tab()
    {
        using var w = new MediaWorld();
        w.Add(@"Shows\Pluribus\Season 1\Pluribus S01E01.mkv");
        var show = w.Library.Shows().Single();
        var factory = new FakePlayerFactory();
        var vm = new PlayerViewModel(PlayRequest.ForEpisode(show, show.Episodes.Single(), null), w.Library, factory, PlaybackRules.Default,
            PlayerOptions.Default, () => w.Now, a => a(), w.Logger) { Preferences = Episodes };
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        Assert.DoesNotContain(PanelTab.Episodes, vm.Tabs);
    }

    // A multi-episode file (S01E01E02) is two lines of the season but one file: A on its other
    // episode opened the same file again, mpv ended the one playing with the same path, and that
    // end closed the player (whole-night review, 2026-12-09).
    [Fact]
    public void A_on_the_other_episode_of_the_file_playing_just_closes_the_panel()
    {
        using var w = new MediaWorld();
        w.Add(@"Shows\Pluribus\Season 1\Pluribus S01E01E02.mkv", @"Shows\Pluribus\Season 1\Pluribus S01E03.mkv");
        var show = w.Library.Shows().Single();
        var factory = new FakePlayerFactory();
        var vm = new PlayerViewModel(PlayRequest.ForEpisode(show, show.Episode(1, 1)!, null), w.Library, factory, PlaybackRules.Default,
            PlayerOptions.Default, () => w.Now, a => a(), w.Logger) { Preferences = Episodes };
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        factory.Player.Playing(300, 3000);
        IntoEpisodes(vm);
        Assert.Equal([1, 2, 3], vm.Items.Skip(1).Select(x => x.EpisodeNumber ?? 0));
        Assert.True(vm.Items[2].IsSelected); // E2 is in the file playing
        vm.Handle(NavAction.Down);
        int opens = factory.Player.Calls.Count(c => c.StartsWith("open"));
        vm.Handle(NavAction.Activate);
        Assert.Equal(opens, factory.Player.Calls.Count(c => c.StartsWith("open")));
        Assert.NotEqual(OverlayMode.Panel, vm.Overlay);
        Assert.Equal(PlayerPhase.Playing, vm.Phase);
    }

    [Fact]
    public void A_season_of_one_multi_episode_file_has_no_tab()
    {
        using var w = new MediaWorld();
        w.Add(@"Shows\Pluribus\Season 1\Pluribus S01E01E02.mkv");
        var show = w.Library.Shows().Single();
        var vm = new PlayerViewModel(PlayRequest.ForEpisode(show, show.Episode(1, 1)!, null), w.Library, new FakePlayerFactory(), PlaybackRules.Default,
            PlayerOptions.Default, () => w.Now, a => a(), w.Logger) { Preferences = Episodes };
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        Assert.DoesNotContain(PanelTab.Episodes, vm.Tabs);
    }

    // ---- Pick up a few seconds earlier ----

    [Fact]
    public void Off_a_resume_starts_where_it_stopped()
    {
        var (_, p) = Started(Episode(Ep1, TimeSpan.FromSeconds(1200)), PlayerPreferences.Default);
        Assert.Equal("open Severance S01E01.mkv at 1200", p.Calls.Single(c => c.StartsWith("open")));
    }

    [Fact]
    public void On_a_resume_starts_five_seconds_earlier()
    {
        var (vm, p) = Started(Episode(Ep1, TimeSpan.FromSeconds(1200)), Earlier);
        Assert.Equal("open Severance S01E01.mkv at 1195", p.Calls.Single(c => c.StartsWith("open")));
        Assert.Equal(TimeSpan.FromSeconds(1195), vm.Position);
        Assert.Contains(_w.Log, l => l.Contains("ResumeAFewSecondsEarlier"));
    }

    [Fact]
    public void On_from_the_start_stays_the_start()
    {
        var (_, p) = Started(Episode(Ep1), Earlier);
        Assert.Equal("open Severance S01E01.mkv", p.Calls.Single(c => c.StartsWith("open")));
    }

    [Fact]
    public void On_play_after_a_long_pause_steps_back_five_seconds_first()
    {
        var (vm, p) = Started(Episode(Ep1), Earlier);
        p.Playing(600, 3000);
        vm.Handle(NavAction.Activate);              // pause
        Assert.True(vm.IsPaused);
        _w.Now += TimeSpan.FromMinutes(6);
        vm.Handle(NavAction.Activate);              // play
        Assert.Equal(["seek to 595", "toggle pause"], p.Calls.TakeLast(2));
        Assert.Equal(TimeSpan.FromSeconds(595), vm.Position);
    }

    [Fact]
    public void On_play_after_a_short_pause_goes_on_from_where_it_was()
    {
        var (vm, p) = Started(Episode(Ep1), Earlier);
        p.Playing(600, 3000);
        vm.Handle(NavAction.Activate);
        _w.Now += TimeSpan.FromMinutes(2);
        vm.Handle(NavAction.Activate);
        Assert.DoesNotContain(p.Calls, c => c.StartsWith("seek"));
    }

    [Fact]
    public void Off_a_long_pause_goes_on_from_where_it_was()
    {
        var (vm, p) = Started(Episode(Ep1), PlayerPreferences.Default);
        p.Playing(600, 3000);
        vm.Handle(NavAction.Activate);
        _w.Now += TimeSpan.FromHours(1);
        vm.Handle(NavAction.Activate);
        Assert.DoesNotContain(p.Calls, c => c.StartsWith("seek"));
    }
}
