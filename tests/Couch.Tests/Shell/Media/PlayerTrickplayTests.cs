using Avalonia.Media;
using Couch.Core.Design;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Media.Trickplay;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Media.Trickplay;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// The player's scrub thumbnails, "What did they say?", toasts over the film and the quick menu
/// over it, with a fake player: no libmpv, no window, no sound.
/// </summary>
public sealed class PlayerTrickplayTests : IDisposable
{
    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private readonly List<UiSound> _sounds = [];
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";

    public PlayerTrickplayTests() => _w.Add(Film);

    public void Dispose() => _w.Dispose();

    private FakePlayer P => _factory.Player;

    internal static TrickplayIndex Index(double seconds = 7020) => new()
    {
        FileId = 1, DurationSeconds = seconds, IntervalSeconds = 10, TileWidth = 320, TileHeight = 134, Columns = 10, Rows = 10,
        Count = TrickplayIndex.CountFor(TimeSpan.FromSeconds(seconds), 10),
    };

    /// <summary>A strip whose sheets "decode" to nothing drawable (the view model only needs its tiles).</summary>
    internal static TrickplayStrip Strip(Func<string, IImage?>? decode = null, double seconds = 7020) =>
        new(Index(seconds), @"C:\nowhere", a => a(), Serilog.Core.Logger.None, decode ?? (_ => null));

    private PlayerViewModel Started(PlayerOptions? options = null)
    {
        var f = _w.Library.Films().Single();
        var vm = new PlayerViewModel(PlayRequest.ForFilm(f, f.Files[0], null), _w.Library, _factory, PlaybackRules.Default, options ?? PlayerOptions.Default,
            () => _w.Now, a => a(), _w.Logger);
        vm.Sound += _sounds.Add;
        Assert.True(vm.Start());
        vm.AttachSurface(1);
        return vm;
    }

    /// <summary>A held Right: the controller repeats every 110 ms.</summary>
    private void Hold(PlayerViewModel vm, NavAction a, int presses)
    {
        for (int i = 0; i < presses; i++)
        {
            vm.Handle(a);
            _w.Now += TimeSpan.FromMilliseconds(110);
        }
    }

    // ---- scrub thumbnails ----

    [Fact]
    public void A_held_scrub_shows_the_thumbnail_under_the_scrub_target_and_the_video_stays_put()
    {
        var vm = Started();
        P.Playing(1000, 7020);
        vm.Strip = Strip();
        Assert.Null(vm.PreviewTile); // nothing while it simply plays
        int seeksBefore = P.Calls.Count(c => c.Contains("(keyframe)"));

        Hold(vm, NavAction.Right, 6);

        Assert.True(vm.IsScrubbing);
        Assert.True(vm.PreviewVisible);
        // A 10 s skip, three 10 s repeats, then 30 s a repeat after four.
        Assert.Equal(TimeSpan.FromSeconds(1000 + 10 + 3 * 10 + 2 * 30), vm.ScrubTarget);
        Assert.Equal(Index().IndexAt(vm.ScrubTarget), vm.PreviewTile!.Value.Index);
        // With thumbnails the picture no longer follows a scrub to keyframes (half the decoding).
        Assert.Equal(seeksBefore, P.Calls.Count(c => c.Contains("(keyframe)")));

        // Let go: the exact seek, and the preview goes.
        _w.Now += TimeSpan.FromSeconds(1);
        vm.Tick();
        Assert.False(vm.PreviewVisible);
        Assert.Null(vm.PreviewTile);
    }

    [Fact]
    public void Without_a_strip_the_scrub_still_follows_to_keyframes_and_shows_only_the_time()
    {
        var vm = Started();
        P.Playing(1000, 7020);
        Hold(vm, NavAction.Right, 6);
        Assert.True(vm.PreviewVisible);
        Assert.Null(vm.PreviewTile);
        Assert.Contains(P.Calls, c => c.Contains("(keyframe)"));
    }

    [Fact]
    public void A_chapter_jump_shows_the_chapters_name_and_thumbnail_for_the_seek_hold()
    {
        var vm = Started();
        P.SetNamedChapters((0, "Opening"), (600, "The Nostromo"), (1800, null));
        P.Playing(100, 7020);
        vm.Strip = Strip();

        vm.Handle(NavAction.PageDown);
        Assert.Equal(TimeSpan.FromSeconds(600), vm.Position);
        Assert.Equal("The Nostromo", vm.PreviewChapter);
        Assert.Equal(60, vm.PreviewTile!.Value.Index);

        vm.Handle(NavAction.PageDown);
        Assert.Equal("Chapter 3", vm.PreviewChapter); // a chapter without a name

        _w.Now += PlayerOptions.Default.ChapterPreviewHold + TimeSpan.FromMilliseconds(10);
        vm.Tick();
        Assert.Null(vm.PreviewChapter);
        Assert.False(vm.PreviewVisible);
    }

    [Fact]
    public void A_new_file_starts_without_the_last_ones_strip()
    {
        var vm = Started();
        PlayRequest? opened = null;
        vm.FileOpened += r => opened = r;
        P.Playing(100, 7020);
        vm.Strip = Strip();
        Assert.NotNull(vm.Strip);
        // The page finds each file's strip when it opens (PlayerPage.FindStrip).
        var f = _w.Library.Films().Single();
        typeof(PlayerViewModel).GetMethod("Open", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(vm, [PlayRequest.ForFilm(f, f.Files[0], null)]);
        Assert.Null(vm.Strip);
        Assert.NotNull(opened);
    }

    [Fact]
    public void The_player_is_busy_while_opening_scrubbing_in_the_panel_and_just_after_a_press()
    {
        var vm = Started();
        Assert.True(vm.IsBusy); // opening
        P.Playing(100, 7020);
        _w.Now += TimeSpan.FromSeconds(10);
        Assert.False(vm.IsBusy);

        vm.Handle(NavAction.Up); // a press: busy for a moment
        Assert.True(vm.IsBusy);
        _w.Now += PlayerOptions.Default.TrickplayCalmAfter + TimeSpan.FromMilliseconds(1);
        Assert.False(vm.IsBusy);

        Hold(vm, NavAction.Right, 3);
        _w.Now += PlayerOptions.Default.TrickplayCalmAfter; // still scrubbing until a tick lets it go
        Assert.True(vm.IsScrubbing);
        Assert.True(vm.IsBusy);
        vm.Tick();
        _w.Now += PlayerOptions.Default.TrickplayCalmAfter;

        vm.Handle(NavAction.Down);
        _w.Now += PlayerOptions.Default.TrickplayCalmAfter * 2;
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        Assert.True(vm.IsBusy);
    }

    // ---- "What did they say?" ----

    [Fact]
    public void Y_goes_back_ten_seconds_with_subtitles_then_puts_them_back_off_and_keeps_nothing()
    {
        var vm = Started();
        P.SetTracks();
        P.Playing(600, 7020);
        var memoryBefore = vm.Memory;
        P.Calls.Clear();

        vm.Handle(NavAction.Y);

        Assert.Equal(["subtitle 1", "seek to 590"], P.Calls);
        Assert.Equal(TimeSpan.FromSeconds(590), vm.Position);
        Assert.True(vm.ReplayActive);
        Assert.Equal(ReplayWords.Running, vm.ReplayNote);
        Assert.Equal(OverlayMode.Transport, vm.Overlay);
        Assert.Equal(UiSound.Select, _sounds[^1]);

        P.At(600, 7020); // the old position still reported once: nothing happens
        P.At(590, 7020);
        P.At(604, 7020);
        Assert.Equal(["subtitle 1", "seek to 590"], P.Calls);
        P.At(605, 7020);
        Assert.Equal("subtitles off", P.Calls[^1]);
        Assert.False(vm.ReplayActive);
        Assert.Null(vm.ReplayNote);
        // The temporary subtitles are never kept as this file's choice.
        Assert.Equal(memoryBefore, vm.Memory);
        Assert.Contains(_w.Log, l => l.Contains("what did they say? at 10:00: back to 9:50, subtitles off -> English"));
    }

    [Fact]
    public void Choosing_subtitles_in_the_panel_during_the_replay_wins()
    {
        var vm = Started();
        P.SetTracks();
        P.Playing(600, 7020);
        vm.Handle(NavAction.Y);
        P.At(592, 7020);
        // X: the Subtitles tab; down to German and choose it.
        vm.Handle(NavAction.X);
        vm.Handle(NavAction.Down);
        while (vm.Items[vm.FocusedItem].Label != "German") vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        Assert.Equal("subtitle 2", P.Calls[^1]);
        Assert.False(vm.ReplayActive);
        P.At(620, 7020);
        Assert.Equal("subtitle 2", P.Calls[^1]); // not put back to off
        Assert.Equal(2, vm.Memory.SubtitleTrack);
    }

    [Fact]
    public void What_did_they_say_follows_the_tracks_and_closes_the_panel_and_replays()
    {
        var vm = Started();
        P.SetTracks();
        P.Playing(600, 7020);
        vm.Handle(NavAction.X);
        Assert.Equal(PanelItemKind.WhatDidTheySay, vm.Items[3].Kind);
        Assert.Equal(ReplayWords.Label, vm.Items[3].Label);
        Assert.True(vm.Items[3].StartsGroup); // after Off and the two tracks
        vm.Handle(NavAction.Down); // onto Off (the subtitles chosen now)
        for (int i = 0; i < 3; i++) vm.Handle(NavAction.Right);
        Assert.Equal(3, vm.FocusedItem);
        vm.Handle(NavAction.Activate);
        Assert.NotEqual(OverlayMode.Panel, vm.Overlay);
        Assert.True(vm.ReplayActive);
        Assert.Contains("seek to 590", P.Calls);
    }

    [Fact]
    public void Y_while_loading_or_without_a_player_only_bumps()
    {
        var vm = Started();
        vm.Handle(NavAction.Y);
        Assert.Equal(UiSound.Bump, _sounds[^1]);
        Assert.False(vm.ReplayActive);
    }

    [Fact]
    public void Subtitles_stand_above_the_bar_while_it_shows_and_go_back_after()
    {
        var vm = Started();
        P.SetTracks();
        P.Playing(600, 7020);
        Assert.Equal([SubtitleLift.OverBar], P.Lifts); // the bar shows as the film starts
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        Assert.Equal([SubtitleLift.OverBar, SubtitleLift.None], P.Lifts);
        vm.Handle(NavAction.Y); // the replay shows the bar with the subtitles on: they must not cross
        Assert.Equal([SubtitleLift.OverBar, SubtitleLift.None, SubtitleLift.OverBar], P.Lifts);
        Assert.True(Couch.Core.Design.DesignTokens.Subtitles.BottomMarginOverBar > Couch.Core.Design.DesignTokens.Subtitles.BottomMargin);
    }

    // ---- toasts and the quick menu over the film ----

    [Fact]
    public void A_toast_over_the_film_stays_for_the_toast_hold()
    {
        var vm = Started();
        P.Playing(100, 7020);
        vm.ShowToast("Sleep timer: 5 minutes left", ToastKind.Info);
        Assert.Equal(("Sleep timer: 5 minutes left", ToastKind.Info), vm.Toast);
        _w.Now += T.Motion.ToastHold - TimeSpan.FromMilliseconds(10);
        vm.Tick();
        Assert.NotNull(vm.Toast);
        _w.Now += TimeSpan.FromMilliseconds(20);
        vm.Tick();
        Assert.Null(vm.Toast);
    }

    [Fact]
    public void The_quick_menu_pauses_the_film_steps_the_video_aside_and_plays_on_after()
    {
        var vm = Started();
        P.Playing(100, 7020);
        P.Calls.Clear();
        vm.WindowAbove(true, "the quick menu opened");
        Assert.True(vm.CoveredByWindow);
        Assert.True(vm.IsPaused);
        Assert.Equal(["pause"], P.Calls);
        Assert.False(PlayerPage.VideoShown(vm.Phase, vm.CoveredByWindow)); // the shell's page (with the still) shows instead

        vm.WindowAbove(false, "the quick menu closed");
        Assert.False(vm.CoveredByWindow);
        Assert.False(vm.IsPaused);
        Assert.Equal(["pause", "play"], P.Calls);
        Assert.True(PlayerPage.VideoShown(vm.Phase, vm.CoveredByWindow));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_quick_menu_opened_while_the_film_loads_holds_it_once_it_is_there(bool closedBefore)
    {
        var vm = Started();
        vm.WindowAbove(true, "the quick menu opened");
        if (closedBefore) vm.WindowAbove(false, "the quick menu closed");
        P.Playing(0, 7020);
        Assert.Equal(!closedBefore, vm.CoveredByWindow);
        Assert.Equal(!closedBefore, vm.IsPaused);
        Assert.Equal(!closedBefore, P.Calls.Contains("pause"));
        if (closedBefore) return;
        vm.WindowAbove(false, "the quick menu closed");
        Assert.Equal("play", P.Calls[^1]);
        Assert.False(vm.IsPaused);
    }

    [Fact]
    public void Options_opened_while_the_film_loads_hold_it_and_so_does_another_app_on_the_TV()
    {
        var vm = Started();
        vm.Handle(NavAction.Down);
        _w.Now += TimeSpan.FromSeconds(12); // a slow start
        P.Playing(0, 7020);
        Assert.True(vm.IsPaused);
        vm.Tick();
        Assert.Equal(OverlayMode.Panel, vm.Overlay); // the options the film waits for stay
        _w.Now += TimeSpan.FromSeconds(30);
        vm.Tick();
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
        vm.Handle(NavAction.Back);
        Assert.False(vm.IsPaused);

        var away = Started();
        away.PauseFor("the TV went to another app");
        P.Playing(0, 7020);
        Assert.True(away.IsPaused);
    }

    [Fact]
    public void View_over_a_film_is_left_for_the_quick_menu()
    {
        var vm = Started();
        P.Playing(100, 7020);
        Assert.False(vm.Handle(NavAction.View));
        vm.Handle(NavAction.Down);
        Assert.False(vm.Handle(NavAction.View));
        Assert.Equal(OverlayMode.Panel, vm.Overlay);
    }

    [Fact]
    public void Paused_before_the_quick_menu_it_stays_paused_after()
    {
        var vm = Started();
        P.Playing(100, 7020);
        vm.Handle(NavAction.Activate);
        P.Paused();
        P.Calls.Clear();
        vm.WindowAbove(true, "the quick menu opened");
        vm.WindowAbove(false, "the quick menu closed");
        Assert.Empty(P.Calls);
        Assert.True(vm.IsPaused);
    }

    [Fact]
    public void The_quick_menu_reaches_the_page_on_top_only_when_it_cares()
    {
        var told = new List<string>();
        Assert.True(Couch.Shell.Host.WindowAbove.Tell(new AwarePage(told), true, "the quick menu opened"));
        Assert.False(Couch.Shell.Host.WindowAbove.Tell(new Avalonia.Controls.Border(), true, "the quick menu opened"));
        Assert.False(Couch.Shell.Host.WindowAbove.Tell(null, false, "the quick menu closed"));
        Assert.Equal(["open: the quick menu opened"], told);
    }

    private sealed class AwarePage(List<string> told) : Avalonia.Controls.Control, Couch.Shell.Host.IWindowAboveAware
    {
        public void WindowAbove(bool open, string why) => told.Add($"{(open ? "open" : "close")}: {why}");
    }

    [Fact]
    public void The_quick_menu_setting_is_on_by_default_and_reaches_the_player()
    {
        Assert.True(new Couch.Core.Settings.CouchSettings().PlayerPauseForQuickMenu);
        Assert.True(PlayerPreferences.Default.PauseForWindowAbove);
        Assert.Contains("Workaround", Couch.Core.Settings.SettingsCatalog.Get(nameof(Couch.Core.Settings.CouchSettings.PlayerPauseForQuickMenu)).Help);
    }
}
