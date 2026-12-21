using Couch.Library.Games;
using Couch.Library.Launching;

namespace Couch.Tests.Library;

public class GameExitTrackerTests
{
    private const string Folder = @"D:\SteamLibrary\steamapps\common\Some Game";

    private readonly FakeProcesses _ps = new();
    private readonly LogLines _log = new();
    private double _now;

    private static Game SomeGame(string? folder = Folder, string? exe = null) => new()
    {
        Id = "steam:1", Store = GameStore.Steam, StoreId = "1", Name = "Some Game",
        InstallDirectory = folder, Executable = exe, Launch = new LaunchTarget(Uri: "steam://rungameid/1"),
    };

    private GameExitTracker Tracker(GameExitOptions? o = null, Game? game = null) =>
        new(game ?? SomeGame(), _ps, o ?? new GameExitOptions(), _log.Logger);

    /// <summary>Steps every 2 s (the poll interval) until the given time.</summary>
    private GameRunState RunUntil(GameExitTracker t, double until)
    {
        var state = t.State;
        for (; _now <= until; _now += 2) state = t.Step(_now);
        return state;
    }

    /// <summary>Steps as the runner does: every NextPollSeconds (faster once the end is near).</summary>
    private GameRunState PollUntil(GameExitTracker t, double until)
    {
        var state = t.State;
        while (_now <= until && state != GameRunState.Ended) { state = t.Step(_now); if (state != GameRunState.Ended) _now += t.NextPollSeconds; }
        return state;
    }

    [Fact]
    public void A_game_that_starts_through_the_store_and_quits_normally()
    {
        _ps.Start("steam", @"C:\Program Files (x86)\Steam\steam.exe", window: true); // the store: never the game
        var t = Tracker();
        Assert.Equal(GameRunState.Starting, RunUntil(t, 6));

        int game = _ps.Start("SomeGame", Folder + @"\bin\SomeGame.exe", window: true);
        Assert.Equal(GameRunState.Running, RunUntil(t, 600));
        Assert.Equal(8, t.FirstSeen);

        _ps.Stop(game);
        Assert.Equal(GameRunState.Running, RunUntil(t, 602)); // the settle after a real quit
        Assert.Equal(GameRunState.Ended, RunUntil(t, 606));
        Assert.Equal(GameEndReason.Exited, t.Reason);
        Assert.Equal(TimeSpan.FromSeconds(600 - 8), t.PlayTime);
        Assert.True(_log.Any("game: Some Game started 8 s after launch: SomeGame"));
    }

    [Fact]
    public void A_store_launcher_outside_the_folder_that_takes_long_to_hand_over_is_waited_for()
    {
        // GTA V on Steam: PlayGTAV.exe starts the Rockstar Launcher (elsewhere), which starts the game 30 s later.
        int resident = _ps.Start("upc", @"C:\Program Files (x86)\Ubisoft\upc.exe", window: false); // running before: no sign
        var t = Tracker();
        Assert.Equal(GameRunState.Starting, RunUntil(t, 2));
        int play = _ps.Start("PlayGTAV", Folder + @"\PlayGTAV.exe", window: false);
        Assert.Equal(GameRunState.Running, RunUntil(t, 6));
        int rockstar = _ps.Start("Launcher", @"C:\Program Files\Rockstar Games\Launcher\Launcher.exe", window: true);
        _ps.Stop(play);
        Assert.Equal(GameRunState.Running, RunUntil(t, 40)); // well past the 10 s hand-off
        int game = _ps.Start("GTA5", Folder + @"\GTA5.exe", window: true);
        Assert.Equal(GameRunState.Running, RunUntil(t, 100));
        _ps.Stop(game);
        _ps.Stop(rockstar);
        Assert.Equal(GameRunState.Ended, RunUntil(t, 120));
        _ = resident;
    }

    [Fact]
    public void A_launcher_in_the_game_folder_handing_over_to_the_game_is_one_run()
    {
        var t = Tracker();
        int launcher = _ps.Start("LariLauncher", Folder + @"\Launcher\LariLauncher.exe", window: true);
        RunUntil(t, 20);
        _ps.Stop(launcher);
        RunUntil(t, 26); // 6 s with nothing running
        _ps.Start("bg3_dx11", Folder + @"\bin\bg3_dx11.exe", window: true);
        Assert.Equal(GameRunState.Running, RunUntil(t, 100));
        Assert.True(_log.Any("is back after"));
    }

    [Fact]
    public void Quitting_a_game_played_for_a_while_comes_back_within_a_few_seconds_not_the_10_s_hand_off()
    {
        // Morning report: 11 to 13 s on the loading screen after quitting (a 2 s poll, then the 10 s hand-off).
        var t = Tracker();
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        Assert.Equal(GameRunState.Running, PollUntil(t, 1800));
        _ps.Window(game, false); // the person quits: the window closes, the process follows
        double quit = _now;
        Assert.Equal(GameRunState.Lingering, PollUntil(t, quit + 0.1));
        Assert.True(t.Ending);
        Assert.Equal(0.5, t.NextPollSeconds); // the end is near: look more often
        _ps.Stop(game);
        Assert.Equal(GameRunState.Ended, PollUntil(t, quit + 30));
        Assert.InRange(_now - quit, 2, 4); // the 2 s settle, plus at most two polls
        Assert.True(_log.Any("waiting 2 s in case it starts again (GameEndSettleSeconds)"));
    }

    [Fact]
    public void A_short_run_a_launcher_or_the_setting_off_keep_the_10_s_hand_off()
    {
        // A game that restarts itself right after starting (anti-cheat, a settings change).
        var t = Tracker();
        int first = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 20);
        _ps.Stop(first);
        Assert.Equal(GameRunState.Running, RunUntil(t, 28));
        Assert.True(_log.Any("its window was up only"));

        // A launcher left open for minutes before Play.
        _now = 0;
        var fresh = new FakeProcesses();
        var t2 = new GameExitTracker(SomeGame(), fresh, new GameExitOptions(), _log.Logger);
        int launcher = fresh.Start("REDprelauncher", Folder + @"\REDprelauncher.exe", window: true);
        RunUntil(t2, 300);
        fresh.Stop(launcher);
        Assert.Equal(GameRunState.Running, RunUntil(t2, 308));
        Assert.True(_log.Any("REDprelauncher looks like a launcher"));

        // GameEndSettleSeconds 0: the old wait every time.
        _now = 0;
        var off = new FakeProcesses();
        var t3 = new GameExitTracker(SomeGame(), off, GameExitOptions.From(new Couch.Core.Settings.CouchSettings { GameEndSettleSeconds = 0 }), _log.Logger);
        int game = off.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t3, 600);
        off.Stop(game);
        Assert.Equal(GameRunState.Running, RunUntil(t3, 608));
        Assert.Equal(GameRunState.Ended, RunUntil(t3, 614));
        Assert.True(_log.Any("(GameEndSettleSeconds is off)"));
    }

    [Fact]
    public void The_settle_is_a_named_setting_that_reaches_the_tracker()
    {
        Assert.Equal(2, new Couch.Core.Settings.CouchSettings().GameEndSettleSeconds);
        Assert.Equal(2, GameExitOptions.From(new Couch.Core.Settings.CouchSettings()).SettleSeconds);
        Assert.Equal(5, GameExitOptions.From(new Couch.Core.Settings.CouchSettings { GameEndSettleSeconds = 5 }).SettleSeconds);
    }

    [Fact]
    public void Gives_up_when_the_game_never_appears()
    {
        var t = Tracker(new GameExitOptions { StartTimeoutSeconds = 60 });
        Assert.Equal(GameRunState.Starting, RunUntil(t, 58));
        Assert.Equal(GameRunState.Ended, RunUntil(t, 60));
        Assert.Equal(GameEndReason.NeverStarted, t.Reason);
        Assert.Equal(TimeSpan.Zero, t.PlayTime);
    }

    [Fact]
    public void A_game_that_lingers_after_its_window_closes_is_still_running_and_left_alone()
    {
        var t = Tracker();
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 100);
        _ps.Window(game, false);
        Assert.Equal(GameRunState.Lingering, RunUntil(t, 200));
        Assert.Empty(_ps.Killed); // not listed in EndLingeringGames
        Assert.True(_log.Any("window closed; process still running: SomeGame"));
        Assert.True(_log.Any("still running 10 s after its window closed"));

        _ps.Stop(game);
        Assert.Equal(GameRunState.Ended, RunUntil(t, 220));
        Assert.Equal(GameEndReason.Exited, t.Reason);
        Assert.True(_log.Any("finished 98 s after its window closed")); // window gone at 102, last seen at 200
    }

    [Fact]
    public void A_lingering_game_counts_as_ended_after_the_give_up_time()
    {
        var t = Tracker(new GameExitOptions { LingerGiveUpSeconds = 300 });
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 50);
        _ps.Window(game, false);
        Assert.Equal(GameRunState.Lingering, RunUntil(t, 348));
        Assert.Equal(GameRunState.Ended, RunUntil(t, 352));
        Assert.Equal(GameEndReason.LingeredTooLong, t.Reason);
    }

    [Fact]
    public void The_give_up_workaround_can_be_switched_off()
    {
        var t = Tracker(new GameExitOptions { LingerGiveUpSeconds = 0 });
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 10);
        _ps.Window(game, false);
        Assert.Equal(GameRunState.Lingering, RunUntil(t, 3000));
    }

    [Fact]
    public void A_listed_lingering_game_is_ended_after_EndLingeringAfterSeconds()
    {
        var t = Tracker(new GameExitOptions { EndLingeringGames = ["somegame"], EndLingeringAfterSeconds = 10 });
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 20);
        _ps.Window(game, false); // gone from 22
        RunUntil(t, 30);
        Assert.Empty(_ps.Killed);
        RunUntil(t, 32);
        Assert.Equal([game], _ps.Killed);
        Assert.True(_log.Any("EndLingeringGames: ending SomeGame"));
        Assert.Equal(GameRunState.Ended, RunUntil(t, 50));
        Assert.Equal(GameEndReason.Exited, t.Reason);
    }

    [Fact]
    public void A_listed_game_still_starting_without_a_window_is_never_touched()
    {
        var t = Tracker(new GameExitOptions { EndLingeringGames = ["SomeGame"], EndLingeringAfterSeconds = 1 });
        _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: false);
        Assert.Equal(GameRunState.Running, RunUntil(t, 400));
        Assert.Empty(_ps.Killed);
    }

    [Fact]
    public void A_failed_end_is_logged_once_and_tracking_goes_on()
    {
        _ps.RefuseKill = true;
        var t = Tracker(new GameExitOptions { EndLingeringGames = ["SomeGame"], EndLingeringAfterSeconds = 4 });
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 4);
        _ps.Window(game, false);
        Assert.Equal(GameRunState.Lingering, RunUntil(t, 40));
        Assert.Single(_log.Lines, l => l.Contains("could not end SomeGame"));
    }

    [Fact]
    public void Opening_another_window_means_it_is_running_again()
    {
        var t = Tracker();
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        RunUntil(t, 10);
        _ps.Window(game, false);
        Assert.Equal(GameRunState.Lingering, RunUntil(t, 20));
        _ps.Window(game, true);
        Assert.Equal(GameRunState.Running, RunUntil(t, 22));
    }

    [Fact]
    public void A_crash_reporter_left_in_the_game_folder_is_not_the_game()
    {
        var t = Tracker();
        int game = _ps.Start("SomeGame", Folder + @"\SomeGame.exe", window: true);
        _ps.Start("UnityCrashHandler64", Folder + @"\UnityCrashHandler64.exe");
        RunUntil(t, 10);
        _ps.Stop(game);
        Assert.Equal(GameRunState.Ended, RunUntil(t, 30));
    }

    [Fact]
    public void Matching_is_by_folder_not_by_a_similar_name_next_to_it()
    {
        var t = Tracker();
        _ps.Start("Other", @"D:\SteamLibrary\steamapps\common\Some Game 2\Other.exe", window: true);
        Assert.Equal(GameRunState.Starting, RunUntil(t, 10));
    }

    [Fact]
    public void Without_a_path_it_falls_back_to_the_executable_name()
    {
        var t = Tracker(game: SomeGame(exe: Folder + @"\Protected.exe"));
        _ps.Start("Protected", null, window: true); // Windows refused to give the path
        Assert.Equal(GameRunState.Running, RunUntil(t, 4));
    }

    [Fact]
    public void A_drive_root_is_never_used_as_the_game_folder()
    {
        var t = Tracker(game: SomeGame(folder: @"D:\", exe: @"D:\Game.exe"));
        _ps.Start("explorer", @"D:\Tools\explorer.exe", window: true);
        Assert.Equal(GameRunState.Starting, RunUntil(t, 4));
        _ps.Start("Game", @"D:\Game.exe", window: true);
        Assert.Equal(GameRunState.Running, RunUntil(t, 8));
    }
}
