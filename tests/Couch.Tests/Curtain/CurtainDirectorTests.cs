using Couch.Core.Curtain;
using Couch.Core.Settings;

namespace Couch.Tests.Curtain;

public class CurtainDirectorTests
{
    private const int W = 3840, H = 2160;           // the Hisense at 4K
    private const nint Self = 1;
    private const int MyPid = 100, ShellPid = 200, GamePid = 300, AppPid = 400, DeskPid = 50, SteamPid = 60;
    private const nint ShellWin = 20, GameWin = 30, AppWin = 40, DeskWin = 5, SteamWin = 6, LauncherWin = 31, OverlayWin = 32;

    private readonly FakeWindows _w = new();
    private readonly List<string> _log = [];

    private CurtainDirector Director(CouchSettings? s = null)
    {
        s ??= TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds);
        return new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
    }

    public CurtainDirectorTests()
    {
        _w.Process(DeskPid, "firefox");
        _w.Process(SteamPid, "steam");
        _w.Process(ShellPid, "Maru");
        _w.Process(GamePid, "re9");
        _w.Process(AppPid, "vlc");
        _w.Window(DeskWin, DeskPid, "MozillaWindowClass", new(0, 0, 1280, 720));
        _w.Window(SteamWin, SteamPid, "SDL_app", new(100, 100, 900, 700));
        _w.Window(ShellWin, ShellPid, "HwndWrapper", new(0, 0, W, H));
        _w.Foreground = ShellWin;
    }

    [Fact]
    public void With_the_frontend_in_front_the_screen_waits_behind_it()
    {
        var d = Director();
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(ShellWin, d.UnderWindow);
        Assert.Equal(ShellWin, d.PendingTopmost); // applied only once the screen is behind it
        Assert.Empty(_w.Topmost);
    }

    [Fact]
    public void A_desk_app_coming_forward_is_covered()
    {
        var d = Director();
        d.Update(0, W, H);
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);
        Assert.Equal("LOADING", d.AutoText);
    }

    /// <summary>
    /// 2026-11-15: REANIMAL's window took the front while the screen covered, and the screen
    /// faded at once onto a window that had not drawn yet; the desk showed through.
    /// </summary>
    [Fact]
    public void A_games_window_that_has_just_come_to_the_front_stays_covered_until_it_has_drawn()
    {
        var d = Director();
        d.Update(0, W, H);
        _w.Foreground = DeskWin;      // the frontend stepped aside; Windows activated a desk app
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);

        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(4.2, W, H);
        Assert.Equal(1, d.Mode);      // still covering ...
        Assert.True(d.Settling);
        Assert.Contains(_log, l => l.Contains("GameSettleSeconds"));
        d.Update(4.9, W, H);
        Assert.Equal(1, d.Mode);
        Assert.Empty(_w.BroughtForward); // a starting game is never poked
        d.Update(4.2 + CurtainOptions.DefaultGameSettleSeconds, W, H);
        Assert.Equal(3, d.Mode);      // ... then it fades to the game and waits behind it
        Assert.Equal(GameWin, d.UnderWindow);
        Assert.False(d.Settling);
    }

    [Fact]
    public void A_game_taking_the_front_from_the_frontend_is_never_covered()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H));
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);      // waiting behind the frontend
        _w.Foreground = GameWin;      // the game takes the front from the frontend
        d.Update(1, W, H);
        Assert.Equal(3, d.Mode);      // no cover flashes up over it
    }

    [Fact]
    public void The_settle_time_can_be_switched_off()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds, GameSettleSeconds: 0);
        var d = new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
        _w.Foreground = DeskWin;
        d.Update(0, W, H);
        Assert.Equal(1, d.Mode);
        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(1, W, H);
        Assert.Equal(3, d.Mode);
    }

    [Fact]
    public void Never_cover_apps_that_were_open_before_are_not_desk_apps()
    {
        var d = Director();
        Assert.Equal(CurtainDirector.KindWindowed, d.Classify(SteamWin, W, H));
        Assert.Equal(CurtainDirector.KindOldApp, d.Classify(DeskWin, W, H));
    }

    [Fact]
    public void A_running_game_is_never_covered_even_when_an_overlay_takes_focus()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);

        _w.Window(OverlayWin, DeskPid, "Overlay", new(10, 10, 300, 200));
        _w.Foreground = OverlayWin;
        d.Update(1, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(GameWin, d.UnderWindow);
    }

    /// <summary>LESSONS.md: do not bring the frontend back early while a game is closing.</summary>
    [Fact]
    public void After_a_game_closes_the_frontend_is_not_forced_back_early()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);

        _w.Close(GameWin);
        _w.Foreground = DeskWin;  // Windows activates a desk app while the game shuts down
        for (double t = 1; t <= 60; t += 0.5) d.Update(t, W, H);

        Assert.Equal(1, d.Mode);  // the desktop stays covered ...
        Assert.Empty(_w.Restored); // ... and the frontend is left to come back by itself
    }

    [Fact]
    public void After_a_game_the_frontend_gets_the_front_as_soon_as_its_window_is_back()
    {
        // Maru hides while a game runs and shows itself again once the game has ended.
        var d = Director();
        _w.Hide(ShellWin);
        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Close(GameWin);
        _w.Foreground = DeskWin;
        for (double t = 0.1; t <= 2.0; t += 0.05) d.Update(t, W, H);
        Assert.Equal(1, d.Mode);                       // covered while the game shuts down
        Assert.DoesNotContain(ShellWin, _w.BroughtForward); // nothing to help while the frontend is hidden

        _w.Show(ShellWin);                          // the frontend is back, but not in front
        d.Update(2.05, W, H);
        d.Update(2.3, W, H);
        Assert.Contains(ShellWin, _w.BroughtForward); // within a quarter second, not at the next 2.5 s round
    }

    [Fact]
    public void After_a_game_it_gives_up_covering_after_75_seconds_otherwise_30()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Close(GameWin);
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        d.Update(70, W, H);
        Assert.Equal(1, d.Mode);
        d.Update(77, W, H);
        Assert.Equal(0, d.Mode);
        Assert.Contains("gave up waiting after 75 s; bringing the frontend back so the controller works", _log);

        var fresh = new CurtainDirectorTests();
        var d2 = fresh.Director();
        fresh._w.Foreground = DeskWin;
        d2.Update(0, W, H);
        d2.Update(31, W, H);
        Assert.Contains("gave up waiting after 30 s; bringing the frontend back so the controller works", fresh._log);
    }

    [Fact]
    public void A_small_launcher_window_stays_hidden_for_the_reveal_time_then_gets_a_hole()
    {
        var d = Director();
        _w.Process(GamePid, "Launcher");
        _w.Window(LauncherWin, GamePid, "LauncherClass", new(1000, 600, 2000, 1400));
        _w.Foreground = LauncherWin;
        d.Update(0, W, H);
        Assert.Equal(1, d.Mode);
        d.Update(7.9, W, H);
        Assert.Equal(1, d.Mode);
        d.Update(8.1, W, H);
        Assert.Equal(2, d.Mode);
        Assert.Equal(LauncherWin, d.BackdropBehind);
    }

    /// <summary>LESSONS.md: bring only known programs forward, at most twice, never a game still starting.</summary>
    [Fact]
    public void Only_listed_apps_are_helped_forward_early_and_at_most_twice()
    {
        var d = Director(TestPc.After(new CouchSettings { BringToFrontApps = ["vlc"] }));
        _w.Window(AppWin, AppPid, "VlcMainWindow", new(0, 0, W, H));
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, 800, 600)); // a game still starting, windowed
        _w.Foreground = DeskWin;                                           // neither came forward by itself

        for (double t = 0; t < 15; t += 0.5) d.Update(t, W, H);

        Assert.Equal(2, _w.BroughtForward.Count(h => h == AppWin));
        Assert.DoesNotContain(GameWin, _w.BroughtForward);
    }

    [Fact]
    public void An_unlisted_program_is_only_helped_after_twenty_seconds()
    {
        // A window smaller than a game's (WindowedGameFraction), and every window with FullScreenAssistSeconds off.
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, 1280, 720));
        _w.Foreground = DeskWin;
        for (double t = 0; t < 19; t += 0.5) d.Update(t, W, H);
        Assert.DoesNotContain(GameWin, _w.BroughtForward);
        for (double t = 19; t < 23; t += 0.5) d.Update(t, W, H);
        Assert.Contains(GameWin, _w.BroughtForward);
    }

    [Fact]
    public void With_FullScreenAssistSeconds_off_a_full_screen_game_waits_twenty_seconds_as_before()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds, FullScreenAssistSeconds: 0);
        var d = new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = DeskWin;
        for (double t = 0; t < 19; t += 0.5) d.Update(t, W, H);
        Assert.DoesNotContain(GameWin, _w.BroughtForward);
        for (double t = 19; t < 23; t += 0.5) d.Update(t, W, H);
        Assert.Contains(GameWin, _w.BroughtForward);
    }

    /// <summary>
    /// 2026-11-16, desk simulation: a game that opened its full-screen window without taking the
    /// front (as REANIMAL did) stayed behind the loading screen for 27.5 s, until the 20 s assist.
    /// </summary>
    [Fact]
    public void A_full_screen_window_waiting_behind_the_loading_screen_is_helped_after_FullScreenAssistSeconds()
    {
        var d = Director();
        _w.Foreground = DeskWin;                                     // the shell stepped aside; a desk app has the front
        d.Update(0, W, H);
        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H)); // opens without the front
        for (double t = 0.5; t < 4; t += 0.5) d.Update(t, W, H);
        Assert.DoesNotContain(GameWin, _w.BroughtForward);          // just opened: it may still be starting
        for (double t = 4; t < 9; t += 0.5) d.Update(t, W, H);
        Assert.Contains(GameWin, _w.BroughtForward);                // seen for 3 s and still behind: helped
        Assert.Contains(_log, l => l.Contains("FullScreenAssistSeconds"));
        Assert.True(_w.BroughtForward.Count(h => h == GameWin) <= 2);
    }

    [Fact]
    public void The_frontend_is_not_pulled_over_a_launched_full_screen_window_that_waits_to_be_helped()
    {
        var d = Director();
        _w.Foreground = DeskWin;
        d.Update(0, W, H);
        d.Update(1.5, W, H);
        _w.Window(GameWin, GamePid, "UnrealWindow", new(0, 0, W, H));
        d.Update(2.6, W, H); // the assist pass: before, it gave the frontend the focus over the game
        Assert.DoesNotContain(ShellWin, _w.BroughtForward);
    }

    [Fact]
    public void The_frontend_back_on_screen_without_focus_is_given_the_focus()
    {
        var d = Director();
        _w.Foreground = DeskWin;
        for (double t = 0; t < 4; t += 0.5) d.Update(t, W, H);
        Assert.Contains(ShellWin, _w.BroughtForward);
    }

    [Fact]
    public void Coming_back_from_a_game_stays_covered_while_the_frontend_animates_back()
    {
        var d = Director();
        _w.Foreground = DeskWin;
        d.Update(0, W, H);
        Assert.Equal(1, d.Mode);
        _w.Foreground = ShellWin;
        d.Update(0.1, W, H);
        Assert.Equal(1, d.Mode);  // 0.6 s grace
        d.Update(0.8, W, H);
        Assert.Equal(3, d.Mode);
    }

    [Fact]
    public void A_game_that_keeps_running_is_ended_only_if_listed_and_only_after_the_set_time()
    {
        var d = Director(TestPc.After(new CouchSettings { EndLingeringGames = ["re9"], EndLingeringAfterSeconds = 10 }));
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Close(GameWin);           // window gone, process still there
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        for (double t = 1; t <= 10.5; t += 0.5) d.CheckLinger(t);
        Assert.Empty(_w.Killed);
        d.CheckLinger(12.0);       // checked every 2 s: first check past 10 s of lingering
        Assert.Equal([GamePid], _w.Killed);
        Assert.Contains(_log, l => l.StartsWith("ended lingering game process re9 after"));
    }

    [Fact]
    public void An_unlisted_lingering_game_is_only_logged()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Close(GameWin);
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        for (double t = 1; t <= 40; t += 1) d.CheckLinger(t);
        Assert.Empty(_w.Killed);
        Assert.Contains(_log, l => l.StartsWith("game process re9 still running"));
    }

    [Fact]
    public void Owned_dialogs_are_never_pulled_forward_and_a_minimized_quick_app_waits_three_seconds()
    {
        var d = Director(TestPc.After(new CouchSettings { BringToFrontApps = ["vlc"] }));
        _w.Window(AppWin, AppPid, "VlcMainWindow", new(0, 0, 1280, 720));
        _w.Minimize(AppWin);
        _w.Window(LauncherWin, AppPid, "Dialog", new(0, 0, 400, 300));
        _w.OwnedBy(LauncherWin, AppWin);
        _w.Foreground = DeskWin;

        d.Update(0, W, H);
        d.Update(2.6, W, H);            // assist pass at 2.6 s: minimized quick app not yet
        Assert.DoesNotContain(AppWin, _w.BroughtForward); // (the frontend is given the focus meanwhile)
        d.Update(5.2, W, H);            // next pass: past 3 s
        Assert.Equal(AppWin, _w.BroughtForward[^1]);
        Assert.DoesNotContain(LauncherWin, _w.BroughtForward);
        Assert.Equal(AppWin, d.RootOwner(LauncherWin));
    }

    [Fact]
    public void Cover_desktop_off_means_never_covering()
    {
        var d = Director(TestPc.After(new CouchSettings { CoverDesktopInCouchMode = false }));
        _w.Foreground = DeskWin;
        d.Update(0, W, H);
        Assert.Equal(0, d.Mode);
    }

    [Fact]
    public void Topmost_is_applied_on_request_and_dropped_when_a_game_comes_forward()
    {
        var d = Director();
        d.Update(0, W, H);
        d.ApplyTopmost();
        Assert.Equal([(ShellWin, true)], _w.Topmost);
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(1, W, H);
        Assert.Equal((ShellWin, false), _w.Topmost[^1]);
        Assert.Equal([(ShellWin, GameWin)], _w.Placed); // shown: it waits directly behind the game
    }

    [Fact]
    public void A_hidden_frontend_is_not_moved_when_a_game_comes_forward()
    {
        var d = Director();
        d.Update(0, W, H);
        d.ApplyTopmost();
        _w.Hide(ShellWin); // Maru steps aside while the game runs (ShellStepsAsideForGames on)
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(1, W, H);
        Assert.Empty(_w.Placed);
    }

    /// <summary>
    /// 2026-12-01: a folder game started through its own launcher opened a window smaller than the
    /// TV and took the front. It counted as a "small window": the screen covered it, the frontend
    /// stayed in the on-top band above it and was pulled over it twice, and when the screen gave up
    /// it brought the frontend back over the game, so the game was never seen.
    /// </summary>
    [Fact]
    public void A_launched_window_that_is_not_full_screen_but_game_sized_is_handed_the_screen()
    {
        var d = Director();
        d.Update(0, W, H);
        d.ApplyTopmost();                                                    // the frontend in the on-top band
        _w.Window(GameWin, GamePid, "sgaWindow", new(640, 360, 3200, 1800)); // 2560x1440 on the 4K TV
        _w.Foreground = GameWin;
        d.Update(1, W, H);
        Assert.Equal(CurtainDirector.KindGame, d.Classify(GameWin, W, H));
        Assert.Equal(3, d.Mode);                                             // never covered
        Assert.Equal(GameWin, d.UnderWindow);
        Assert.Equal((ShellWin, false), _w.Topmost[^1]);                  // out of the on-top band
        Assert.Contains(_log, l => l.Contains("WindowedGameFraction"));

        _w.Foreground = DeskWin;                                             // Windows' task switcher, a desk app
        for (double t = 2; t < 60; t += 0.5) d.Update(t, W, H);
        Assert.Equal(3, d.Mode);                                             // the game is still on screen: not covered
        Assert.DoesNotContain(ShellWin, _w.BroughtForward);
        Assert.Empty(_w.Restored);
    }

    [Fact]
    public void With_WindowedGameFraction_off_only_a_full_screen_window_is_a_game()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds, WindowedGameFraction: 0);
        var d = new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
        _w.Window(GameWin, GamePid, "sgaWindow", new(640, 360, 3200, 1800));
        Assert.Equal(CurtainDirector.KindWindowed, d.Classify(GameWin, W, H));
    }

    [Fact]
    public void A_small_launched_window_in_front_takes_the_frontend_out_of_the_on_top_band()
    {
        var d = Director();
        d.Update(0, W, H);
        d.ApplyTopmost();
        _w.Process(GamePid, "Launcher");
        _w.Window(LauncherWin, GamePid, "LauncherClass", new(1000, 600, 2000, 1400));
        _w.Foreground = LauncherWin;
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);                              // still covered for the reveal time
        Assert.Equal((ShellWin, false), _w.Topmost[^1]);   // but the frontend no longer sits above it
    }

    /// <summary>
    /// Desk simulation -NoFront, 2026-12-09: a desk app took the front, the screen covered, and Maru
    /// (still in the on-top band) climbed over it when it took the front at Play, showing Home for
    /// one frame on the first launch of a session.
    /// </summary>
    [Fact]
    public void A_desk_app_in_front_takes_the_frontend_out_of_the_on_top_band_while_covered()
    {
        var d = Director();
        d.Update(0, W, H);
        d.ApplyTopmost();
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);
        Assert.Equal([(ShellWin, true), (ShellWin, false)], _w.Topmost);
        Assert.Contains(_log, l => l.Contains("FrontendOffTopWhileCovering"));

        _w.Foreground = ShellWin;                          // the frontend takes the front again: under this screen
        d.Update(1.2, W, H);
        Assert.Equal(1, d.Mode);                              // still covering a moment
        Assert.Equal(ShellWin, d.PendingTopmost);          // the band again once this screen is behind it
        d.Update(2, W, H);
        Assert.Equal(3, d.Mode);
    }

    [Fact]
    public void With_FrontendOffTopWhileCovering_off_the_frontend_stays_in_the_on_top_band()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds, FrontendOffTopWhileCovering: false);
        var d = new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
        d.Update(0, W, H);
        d.ApplyTopmost();
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);
        Assert.Equal([(ShellWin, true)], _w.Topmost);
    }

    [Fact]
    public void The_frontend_is_not_pulled_over_a_game_sized_launched_window_and_giving_up_brings_that_window()
    {
        var d = Director();
        _w.Foreground = DeskWin;                                             // something old has the front
        _w.Window(GameWin, GamePid, "sgaWindow", new(640, 360, 3200, 1800)); // the game's window, behind it
        for (double t = 0; t < 29; t += 0.5) d.Update(t, W, H);
        Assert.DoesNotContain(ShellWin, _w.BroughtForward);
        Assert.Contains(GameWin, _w.BroughtForward);                         // helped after FullScreenAssistSeconds
        _w.BroughtForward.Clear();
        d.Update(31, W, H);
        Assert.Equal(0, d.Mode);
        Assert.Equal([GameWin], _w.BroughtForward);                          // gave up: the game, not the frontend
        Assert.Empty(_w.Restored);
        Assert.Contains(_log, l => l.Contains("gets the front, not the frontend"));
    }

    /// <summary>
    /// 2026-12-01: the quick menu opened over Maru (a smaller window of the frontend's process) and
    /// the loading screen covered it, then pulled Maru's main window over it 3.5 s later.
    /// </summary>
    [Fact]
    public void The_frontends_quick_menu_over_its_own_screen_is_not_covered()
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(W - 900, 0, W, H));
        _w.Foreground = QuickMenuWin;
        for (double t = 0.5; t < 10; t += 0.5) d.Update(t, W, H);
        Assert.Equal(3, d.Mode);
        Assert.DoesNotContain(ShellWin, _w.BroughtForward);
    }

    [Fact]
    public void A_frontend_window_that_is_not_full_screen_still_covers_while_the_frontend_is_not_up()
    {
        const nint SplashWin = 21;
        var d = Director();
        _w.Hide(ShellWin);                                          // the frontend's main window is not up yet
        _w.Window(SplashWin, ShellPid, "Splash", new(1000, 600, 2000, 1400));
        _w.Foreground = SplashWin;
        d.Update(0, W, H);
        Assert.Equal(1, d.Mode);
    }

    /// <summary>
    /// 2026-12-01: Red Dead recreated its window going full screen; Maru (shown behind games) ended up
    /// above the game's new window, and the TV showed Maru's backdrop while the game played.
    /// </summary>
    [Fact]
    public void The_frontend_goes_back_under_a_game_that_has_the_front_but_not_the_top()
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));      // the quick menu over the game, as big as the screen: left alone
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Window(GameWin, GamePid, "sgaWindow", new(0, 0, W, H));                          // below the frontend in the Z order
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal([(ShellWin, GameWin)], _w.Placed);
        Assert.Contains(_log, l => l.StartsWith("frontend was above the game"));
        for (double t = 0.5; t < 3; t += 0.5) d.Update(t, W, H);
        Assert.Single(_w.Placed);                                                           // once under it, it stays
        Assert.DoesNotContain(_w.Placed, p => p.Window == QuickMenuWin);
    }

    /// <summary>
    /// 2026-12-07, Overcooked on the TV: the quick menu (a see-through window over the whole
    /// screen) over a game. Counted as "the frontend in front", the screen went directly under the
    /// menu, over the game, so the menu stood on the plain loading backdrop; and a game that
    /// minimizes when it loses the focus (exclusive full screen) counted as gone, so the screen
    /// covered everything and Maru's main window came up under the menu. The menu is in front
    /// only for a moment: the screen keeps its place under the game.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_quick_menu_over_a_game_leaves_the_screen_under_the_game(bool gameMinimizes)
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(GameWin, d.UnderWindow);
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Foreground = QuickMenuWin;
        if (gameMinimizes) _w.Minimize(GameWin);
        for (double t = 0.5; t < 6; t += 0.25)
        {
            d.Update(t, W, H);
            Assert.Equal(3, d.Mode);
            Assert.Equal(GameWin, d.UnderWindow);
        }
        Assert.Empty(_w.BroughtForward);

        // The menu closes and hands the focus back to the game: no cover in between.
        _w.Close(QuickMenuWin);
        if (gameMinimizes) _w.Restore(GameWin);
        _w.Foreground = GameWin;
        d.Update(6, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(GameWin, d.UnderWindow);
    }

    /// <summary>
    /// Bug hunt 2026-12-17: Exit to desktop from the quick menu asks for the loading screen while the
    /// menu still has the front; the menu then closes, and the screen must come to the top.
    /// </summary>
    [Fact]
    public void A_requested_screen_comes_to_the_top_once_the_quick_menu_has_closed()
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Foreground = QuickMenuWin;
        d.Update(0, W, H);
        d.Requested();
        Assert.True(d.QuickMenuInFront);
        _w.Close(QuickMenuWin);
        _w.Foreground = ShellWin;
        d.Requested();
        Assert.False(d.QuickMenuInFront);
    }

    /// <summary>
    /// 2026-12-07, Overcooked on the TV: a controller reconnected, Steam's window took the front,
    /// the game (exclusive full screen) minimized, and 0.2 s later the loading screen brought Maru
    /// up as if the game had ended. The game sat minimized behind Maru until it was quit.
    /// </summary>
    [Fact]
    public void A_game_that_minimizes_when_something_takes_the_front_is_brought_back_not_maru()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        Assert.Equal(3, d.Mode);

        _w.Minimize(GameWin);
        _w.Foreground = SteamWin;                                   // Steam's window takes the front
        for (double t = 0.25; t < CurtainOptions.DefaultMinimizedGameRestoreSeconds; t += 0.25)
        {
            d.Update(t, W, H);
            Assert.Equal(1, d.Mode);                                // covered meanwhile
        }
        Assert.Empty(_w.BroughtForward);                            // Maru is not pulled up
        d.Update(CurtainOptions.DefaultMinimizedGameRestoreSeconds + 0.25, W, H);
        Assert.Equal([GameWin], _w.BroughtForward);                 // the game is
        Assert.Contains(_log, l => l.StartsWith("game window minimized"));

        _w.Restore(GameWin);
        _w.Foreground = GameWin;
        d.Update(3, W, H);
        d.Update(3 + CurtainOptions.DefaultGameSettleSeconds, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(GameWin, d.UnderWindow);
    }

    [Fact]
    public void A_minimized_game_whose_process_ended_gives_the_front_to_maru_as_before()
    {
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Minimize(GameWin);
        _w.Foreground = SteamWin;
        d.Update(0.25, W, H);
        _w.Kill(GamePid);                                           // it was closing after all
        for (double t = 0.5; t < 4; t += 0.25) d.Update(t, W, H);
        Assert.Contains(ShellWin, _w.BroughtForward);
        Assert.DoesNotContain(GameWin, _w.BroughtForward);
    }

    [Fact]
    public void Bringing_a_minimized_game_back_can_be_switched_off()
    {
        var s = TestPc.Settings;
        var o = new CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode, s.LauncherRevealSeconds,
            s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds, MinimizedGameRestoreSeconds: 0);
        var d = new CurtainDirector(_w, o, Self, MyPid, [DeskPid, SteamPid, ShellPid], _log.Add) { FrontendPid = ShellPid };
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Minimize(GameWin);
        _w.Foreground = SteamWin;
        for (double t = 0.25; t < 4; t += 0.25) d.Update(t, W, H);
        Assert.Contains(ShellWin, _w.BroughtForward);            // the old way
        Assert.DoesNotContain(GameWin, _w.BroughtForward);
    }

    /// <summary>
    /// the owner, 2026-12-23: over Overcooked the menu opened, the game minimized, Windows handed the front
    /// to Maru's main window and the curtain lifted that over the menu: only the loading screen was seen.
    /// </summary>
    [Fact]
    public void Maru_is_not_lifted_over_the_quick_menu_when_the_game_under_it_minimizes()
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        _w.Window(GameWin, GamePid, "UnityWndClass", new(0, 0, W, H));
        _w.Foreground = GameWin;
        d.Update(0, W, H);
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Minimize(GameWin);
        _w.Foreground = ShellWin;
        d.Update(0.1, W, H);
        Assert.True(d.QuickMenuInFront);
        Assert.Equal(0, d.PendingTopmost);

        _w.Close(QuickMenuWin); // Back to Maru, or the game quit: Maru is in front for real
        d.Update(0.3, W, H);
        Assert.Equal(ShellWin, d.PendingTopmost);
    }

    [Fact]
    public void The_quick_menu_over_maru_leaves_the_screen_under_maru()
    {
        const nint QuickMenuWin = 21;
        var d = Director();
        d.Update(0, W, H);
        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Foreground = QuickMenuWin;
        for (double t = 0.5; t < 6; t += 0.5) d.Update(t, W, H);
        Assert.Equal(3, d.Mode);
        Assert.Equal(ShellWin, d.UnderWindow); // not under the see-through menu, over Maru
    }

    [Fact]
    public void A_covering_screen_does_not_climb_over_the_quick_menu()
    {
        // Covering (a game settling, a desk app in front), the screen put itself back on top of
        // the always-on-top band every half second, over the quick menu opened meanwhile.
        const nint QuickMenuWin = 21;
        var d = Director();
        d.Update(0, W, H);
        _w.Foreground = DeskWin;
        d.Update(1, W, H);
        Assert.Equal(1, d.Mode);
        Assert.False(d.QuickMenuInFront);

        _w.Window(QuickMenuWin, ShellPid, "Avalonia-quick-menu", new(0, 0, W, H));
        _w.Titled(QuickMenuWin, Couch.Core.Brand.QuickMenuTitle);
        _w.Foreground = QuickMenuWin;
        d.Update(1.5, W, H);
        Assert.Equal(1, d.Mode);
        Assert.True(d.QuickMenuInFront); // CouchCurtain does not restack while this holds

        _w.Foreground = DeskWin; // the menu closed and gave the focus back
        d.Update(2, W, H);
        Assert.False(d.QuickMenuInFront);
    }

    internal sealed class FakeWindows : ICurtainWindows
    {
        private sealed class Win
        {
            public int Pid; public string Cls = "", Title = ""; public WindowRect Rect; public bool Visible = true; public bool Iconic; public nint Owner;
        }

        private readonly Dictionary<nint, Win> _wins = [];
        private readonly Dictionary<int, string> _procs = [];
        public nint Foreground { get; set; }
        public List<nint> BroughtForward { get; } = [];
        public List<int> Restored { get; } = [];
        public List<int> Killed { get; } = [];
        public List<(nint, bool)> Topmost { get; } = [];

        public void Process(int pid, string name) => _procs[pid] = name;
        private readonly List<nint> _order = []; // the Z order, top first
        public void Window(nint h, int pid, string cls, WindowRect r) { if (!_wins.ContainsKey(h)) _order.Add(h); _wins[h] = new Win { Pid = pid, Cls = cls, Rect = r }; }
        public void Close(nint h) { _wins.Remove(h); _order.Remove(h); }
        public void Minimize(nint h) => _wins[h].Iconic = true;
        public void Restore(nint h) => _wins[h].Iconic = false;
        public void OwnedBy(nint h, nint owner) => _wins[h].Owner = owner;
        public void Hide(nint h) => _wins[h].Visible = false;
        public void Show(nint h) => _wins[h].Visible = true;
        public void Titled(nint h, string title) => _wins[h].Title = title;
        public string Title(nint h) => _wins.TryGetValue(h, out var w) ? w.Title : "";

        nint ICurtainWindows.Foreground() => Foreground;
        public int ProcessId(nint h) => _wins.TryGetValue(h, out var w) ? w.Pid : 0;
        public string ClassName(nint h) => _wins.TryGetValue(h, out var w) ? w.Cls : "";
        public bool IsWindow(nint h) => _wins.ContainsKey(h);
        public bool IsVisible(nint h) => _wins.TryGetValue(h, out var w) && w.Visible;
        public bool IsIconic(nint h) => _wins.TryGetValue(h, out var w) && w.Iconic;
        public WindowRect? Rect(nint h) => _wins.TryGetValue(h, out var w) ? w.Rect : null;
        public nint Owner(nint h) => _wins.TryGetValue(h, out var w) ? w.Owner : 0;
        public bool IsToolWindow(nint h) => false;
        public int TitleLength(nint h) => _wins.ContainsKey(h) ? 5 : 0;
        public IReadOnlyList<nint> TopLevelWindows() => [.. _order];
        public string ProcessName(int pid) => _procs.GetValueOrDefault(pid, "");
        public bool ProcessAlive(int pid) => _procs.ContainsKey(pid) && !Killed.Contains(pid);
        public bool HasVisibleWindow(int pid) => _wins.Values.Any(w => w.Pid == pid && w.Visible);
        public void Kill(int pid) => Killed.Add(pid);
        public void BringToFront(nint h) => BroughtForward.Add(h);
        public void RestoreMainWindow(int pid) => Restored.Add(pid);
        public void SetTopmost(nint h, bool topmost) => Topmost.Add((h, topmost));
        public List<(nint Window, nint Behind)> Placed { get; } = [];
        public void PlaceBehind(nint h, nint behind)
        {
            Placed.Add((h, behind));
            if (!_order.Contains(behind)) return;
            _order.Remove(h);
            _order.Insert(_order.IndexOf(behind) + 1, h);
        }
    }
}
