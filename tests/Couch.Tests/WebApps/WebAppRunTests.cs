using System.Collections.Concurrent;
using Couch.Core.Ipc;
using Couch.Core.WebApps;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Shell.Pages.Apps;
using Couch.Shell.Pages.Games;
using Couch.Tests.Fakes;

namespace Couch.Tests.WebApps;

/// <summary>
/// A web app's launch and return with fakes only (FEATURE-RESEARCH item 13): WebAppRun carrying
/// out Core WebAppSession on a fake Edge, alone and through the games' own Play controller. Nothing
/// real is started.
/// </summary>
public sealed class WebAppRunTests
{
    private const string Data = @"C:\data\Maru";
    private static readonly WebApp Netflix = WebAppCatalog.BuiltIn("netflix")!;
    private static readonly string Profile = WebAppRules.ProfileFolder(Data, "netflix");

    /// <summary>Edge as the run sees it: the app's processes by profile folder, on a clock moved by the run's sleeps.</summary>
    private sealed class FakeEdge : IWebAppHost
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public string? Edge { get; set; } = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        public double Now { get; set; }

        /// <summary>When the app's window appears after Start (seconds), or never.</summary>
        public double? WindowAfter { get; set; } = 2;

        /// <summary>The app is already running with a (minimised) window: a Restore, not a Start.</summary>
        public bool Running { get; set; }

        /// <summary>Edge processes of the profile left in the background with no window.</summary>
        public bool Windowless { get; set; }

        /// <summary>A close is ignored (a "Leave site?" question): only End stops it.</summary>
        public bool IgnoresClose { get; set; }

        /// <summary>The person closes the app from inside at this time.</summary>
        public double? QuitsAt { get; set; }

        public Action<double>? OnTick { get; set; }

        private double _startedAt = -1;

        public string? FindEdge(string? setting) => Edge;
        public void EnsureFolder(string folder) => Calls.Enqueue("folder " + folder);

        public IReadOnlyList<AppProcess> Processes(string profileFolder)
        {
            Assert.Equal(ProfileFolder, profileFolder);
            if (_startedAt >= 0 && WindowAfter is { } w && Now - _startedAt >= w)
            {
                Running = true;
                _startedAt = -1;
            }
            if (QuitsAt is { } q && Now >= q) Running = false;
            return Running ? [new AppProcess(100, true), new AppProcess(101, false)] : Windowless ? [new AppProcess(102, false)] : [];
        }

        public int Start(string edge, string arguments)
        {
            Calls.Enqueue("start " + arguments);
            _startedAt = Now;
            return 100;
        }

        /// <summary>The page the last StartTv opened, and the app whose profile is asked for.</summary>
        public TvPage? Tv { get; private set; }
        public string ProfileFolder { get; init; } = Profile;
        public string? TvFails { get; init; }

        public int StartTv(string edge, string arguments, TvPage page, Action<string> note)
        {
            Tv = page;
            if (TvFails is { } why) throw new InvalidOperationException(why);
            return Start(edge, arguments);
        }

        public int Restore(string profileFolder) { Calls.Enqueue("restore"); return 1; }

        public int Close(string profileFolder)
        {
            Calls.Enqueue("close");
            if (!IgnoresClose) { Running = false; _startedAt = -1; }
            return 1;
        }

        public int Minimise(string profileFolder) { Calls.Enqueue("minimise"); return 1; }

        public int End(string profileFolder)
        {
            Calls.Enqueue("end");
            Running = Windowless = false;
            _startedAt = -1;
            return 2;
        }

        public void Sleep(TimeSpan t)
        {
            Now += t.TotalSeconds;
            OnTick?.Invoke(Now);
        }
    }

    private static (WebAppRun Run, FakeEdge Edge, List<string> Log) Make(WebAppRunSettings? settings = null, FakeEdge? edge = null)
    {
        edge ??= new FakeEdge();
        var lines = new List<string>();
        var e = edge;
        var run = new WebAppRun(e, id => WebAppCatalog.BuiltIn(id), () => settings ?? new WebAppRunSettings(), Data, ListSink.Logger(lines),
            clock: () => e.Now, sleep: e.Sleep, delay: _ => Task.CompletedTask);
        return (run, edge, lines);
    }

    private static readonly WebApp YouTube = WebAppCatalog.BuiltIn("youtube")!;
    private static readonly string YouTubeProfile = WebAppRules.ProfileFolder(Data, "youtube");

    [Fact]
    public void YouTube_starts_on_an_empty_page_and_is_then_opened_as_on_a_TV()
    {
        var (run, edge, lines) = Make(edge: new FakeEdge { ProfileFolder = YouTubeProfile, QuitsAt = 10 });
        run.Run(WebAppGames.From(YouTube), _ => { }, CancellationToken.None);
        Assert.Equal("https://www.youtube.com/tv", edge.Tv?.Url);
        Assert.Equal(EdgeLaunch.TvUserAgent, edge.Tv?.UserAgent);
        Assert.Equal(TvPage.PictureScript + "\n" + TvPage.DeviceNoticeScript, edge.Tv?.Script);
        Assert.Contains(edge.Calls, c => c.Contains("--app=" + TvPage.StartPage, StringComparison.Ordinal));
        Assert.DoesNotContain(edge.Calls, c => c.Contains("youtube.com", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("as on a TV (WebAppTvUserAgent)", StringComparison.Ordinal));
    }

    [Fact]
    public void With_the_workarounds_off_YouTube_opens_like_any_other_site()
    {
        var (run, edge, _) = Make(new WebAppRunSettings { TvUserAgent = false }, new FakeEdge { ProfileFolder = YouTubeProfile, QuitsAt = 10 });
        run.Run(WebAppGames.From(YouTube), _ => { }, CancellationToken.None);
        Assert.Null(edge.Tv);
        Assert.Contains(edge.Calls, c => c.Contains("--app=https://www.youtube.com/tv", StringComparison.Ordinal));
        Assert.Null(TvPage.For(YouTube, tvUserAgent: true, fullPicture: false)?.Script);
        Assert.Null(TvPage.For(Netflix, tvUserAgent: true, fullPicture: true));
    }

    [Fact]
    public void YouTubes_device_message_is_left_out_unless_the_setting_is_off()
    {
        Assert.Contains("window, '" + TvPage.DeviceNoticeName + "'", TvPage.DeviceNoticeScript);
        Assert.Equal(TvPage.DeviceNoticeScript, TvPage.For(YouTube, tvUserAgent: true, fullPicture: false, hideDeviceNotice: true)!.Script);
        Assert.True(WebAppRunSettings.From(new Couch.Core.Settings.CouchSettings()).HideDeviceNotice);

        var (run, edge, lines) = Make(new WebAppRunSettings { HideDeviceNotice = false }, new FakeEdge { ProfileFolder = YouTubeProfile, QuitsAt = 10 });
        run.Run(WebAppGames.From(YouTube), _ => { }, CancellationToken.None);
        Assert.Equal(TvPage.PictureScript, edge.Tv?.Script);
        Assert.DoesNotContain(lines, l => l.Contains("WebAppHideDeviceNotice", StringComparison.Ordinal));
    }

    [Fact]
    public void YouTube_gets_the_picture_hold_only_when_its_sound_may_go_through_the_speakers()
    {
        Assert.DoesNotContain(TvPage.HoldName, TvPage.For(YouTube, tvUserAgent: true, fullPicture: true)!.Script);
        var both = TvPage.For(YouTube, tvUserAgent: true, fullPicture: true, holdPicture: true)!.Script!;
        Assert.Contains(TvPage.PictureScript, both);
        Assert.Contains(TvPage.HoldName, both);
        Assert.Equal(TvPage.PictureHoldScript, TvPage.For(YouTube, tvUserAgent: true, fullPicture: false, holdPicture: true)!.Script);
        Assert.Contains("= 1000,", TvPage.HoldExpression(5000));
        Assert.Contains("= 0,", TvPage.HoldExpression(-3));

        var off = new Couch.Core.Settings.CouchSettings { SurroundAuto = true, SurroundFront = "TV", SurroundUpmix = "off" };
        Assert.False(WebAppRunSettings.From(off).TvHoldPicture);
        Assert.True(WebAppRunSettings.From(new Couch.Core.Settings.CouchSettings { SurroundAuto = true, SurroundFront = "TV" }).TvHoldPicture);
        Assert.False(WebAppRunSettings.From(new Couch.Core.Settings.CouchSettings()).TvHoldPicture); // no surround set up
    }

    [Fact]
    public void A_YouTube_left_in_the_background_is_ended_first_so_the_new_one_can_be_told()
    {
        var (run, edge, _) = Make(edge: new FakeEdge { ProfileFolder = YouTubeProfile, Windowless = true, QuitsAt = 10 });
        run.Run(WebAppGames.From(YouTube), _ => { }, CancellationToken.None);
        var calls = edge.Calls.Select(c => c.Split(' ')[0]).ToList();
        Assert.True(calls.IndexOf("end") >= 0 && calls.IndexOf("end") < calls.IndexOf("start"));
    }

    [Fact]
    public void A_TV_page_that_cannot_be_opened_says_so()
    {
        var (run, edge, lines) = Make(edge: new FakeEdge { ProfileFolder = YouTubeProfile, TvFails = "no answer" });
        WebAppProblem? problem = null;
        run.Problem += (_, p) => problem = p;
        run.Run(WebAppGames.From(YouTube), _ => { }, CancellationToken.None);
        Assert.Equal(WebAppProblem.DidNotOpen, problem);
        Assert.Contains("end", edge.Calls);
        Assert.Contains(lines, l => l.Contains("no answer", StringComparison.Ordinal));
    }

    [Fact]
    public void Edge_left_in_the_background_without_a_window_is_started_again_not_restored()
    {
        var (run, edge, _) = Make();
        edge.Windowless = true;
        edge.QuitsAt = 30;
        edge.OnTick = now => { if (now >= 2) edge.Windowless = false; };
        var result = run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        Assert.DoesNotContain("restore", edge.Calls);
        Assert.Contains(edge.Calls, c => c.StartsWith("start ", StringComparison.Ordinal));
        Assert.True(result.Launched);
    }

    [Fact]
    public void When_the_shell_closes_a_minimised_app_is_closed_and_ended_if_it_stays()
    {
        // Bug hunt round 2: couch mode ending (sleep timer, Desk mode) closed the shell and left the
        // app's full-screen Edge playing on the desk.
        var (run, edge, log) = Make();
        edge.Running = true;
        edge.IgnoresClose = true;
        Assert.Equal(1, run.CloseAll([Netflix], "the shell is closing", TimeSpan.FromSeconds(1.5)));
        Assert.Equal(["close", "end"], edge.Calls);
        Assert.Empty(edge.Processes(Profile));
        Assert.Contains(log, l => l.Contains("after: 0 Edge process(es) of Netflix left", StringComparison.Ordinal));
    }

    [Fact]
    public void When_the_shell_closes_with_no_app_running_nothing_is_touched()
    {
        var (run, edge, _) = Make();
        Assert.Equal(0, run.CloseAll([Netflix], "the shell is closing", TimeSpan.FromSeconds(1.5)));
        Assert.Empty(edge.Calls);
    }

    [Fact]
    public void Launch_starts_edge_with_the_apps_own_profile_and_follows_it_until_it_closes()
    {
        var (run, edge, log) = Make();
        edge.QuitsAt = 30;
        var states = new List<GameRunState>();
        var result = run.Run(WebAppGames.From(Netflix), states.Add, CancellationToken.None);

        Assert.Equal("folder " + Profile, edge.Calls.First());
        string start = Assert.Single(edge.Calls, c => c.StartsWith("start ", StringComparison.Ordinal));
        Assert.Contains("--user-data-dir=" + Profile, start);
        Assert.Contains("--app=https://www.netflix.com/browse", start);
        Assert.Contains("--kiosk --app=", start);
        Assert.DoesNotContain("--mute-audio", start);
        Assert.Equal([GameRunState.Starting, GameRunState.Running], states);
        Assert.Equal(GameEndReason.Exited, result.Reason);
        Assert.True(result.Launched);
        Assert.InRange(result.PlayTime.TotalSeconds, 27, 28.5);
        Assert.False(run.IsRunning);
        Assert.Contains(log, l => l.Contains("before: not running", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("it closed by itself", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guide_closes_the_app_and_the_run_returns_at_once()
    {
        var (run, edge, log) = Make();
        edge.OnTick = t => { if (t >= 10 && t < 10.3) Assert.True(run.RequestReturn("test Guide")); };
        var result = run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);

        Assert.Equal(GameEndReason.Cancelled, result.Reason);
        Assert.Contains("close", edge.Calls);
        Assert.DoesNotContain("minimise", edge.Calls);
        Assert.InRange(edge.Now, 10, 11);
        await run.AfterClose;
        Assert.DoesNotContain("end", edge.Calls); // it went when asked
        Assert.Contains(log, l => l.Contains("WebAppReturn = Close; before: 2 Edge process(es), 1 with a window", StringComparison.Ordinal));
        Assert.False(run.RequestReturn("too late")); // nothing running: Guide goes back to the quick menu
    }

    [Fact]
    public void Guide_minimises_the_app_when_the_setting_says_so_and_the_next_press_restores_it()
    {
        var settings = new WebAppRunSettings { Return = WebAppReturnMode.Minimise };
        var (run, edge, _) = Make(settings);
        edge.OnTick = t => { if (t >= 5 && t < 5.3) run.RequestReturn("test Guide"); };
        Assert.Equal(GameEndReason.Cancelled, run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None).Reason);
        Assert.Contains("minimise", edge.Calls);
        Assert.DoesNotContain("close", edge.Calls);
        Assert.True(edge.Running); // it keeps running in the background

        edge.Calls.Clear();
        edge.OnTick = t => { if (t >= 8 && t < 8.3) run.RequestReturn("test Guide again"); };
        run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        Assert.Contains("restore", edge.Calls);
        Assert.DoesNotContain(edge.Calls, c => c.StartsWith("start", StringComparison.Ordinal)); // never a second window
    }

    [Fact]
    public async Task An_app_that_ignores_the_close_is_ended_after_the_grace()
    {
        var (run, edge, log) = Make(edge: new FakeEdge { IgnoresClose = true });
        edge.OnTick = t => { if (t >= 4 && t < 4.3) run.RequestReturn("test Guide"); };
        run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        await run.AfterClose;
        Assert.Equal(["close", "end"], edge.Calls.Where(c => c is "close" or "end"));
        Assert.Contains(log, l => l.Contains("still running 5 s after it was asked to close", StringComparison.Ordinal));
    }

    [Fact]
    public void No_edge_means_nothing_is_started_and_the_problem_is_said()
    {
        var (run, edge, _) = Make(edge: new FakeEdge { Edge = null });
        WebAppProblem? said = null;
        run.Problem += (_, p) => said = p;
        var result = run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        Assert.False(result.Launched);
        Assert.Equal(GameEndReason.NeverStarted, result.Reason);
        Assert.Equal(WebAppProblem.EdgeMissing, said);
        Assert.Empty(edge.Calls);
    }

    [Fact]
    public void An_app_whose_window_never_comes_says_it_did_not_open()
    {
        var (run, edge, _) = Make(edge: new FakeEdge { WindowAfter = null });
        WebAppProblem? said = null;
        run.Problem += (_, p) => said = p;
        var result = run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        Assert.Equal(GameEndReason.NeverStarted, result.Reason);
        Assert.Equal(WebAppProblem.DidNotOpen, said);
        Assert.InRange(edge.Now, 60, 61);
    }

    [Fact]
    public void A_test_instance_mutes_edge_and_kiosk_is_the_kiosk_command()
    {
        var (run, edge, _) = Make(new WebAppRunSettings { Muted = true, Window = WebAppWindow.Kiosk });
        edge.QuitsAt = 5;
        run.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        string start = Assert.Single(edge.Calls, c => c.StartsWith("start ", StringComparison.Ordinal));
        Assert.Contains("--mute-audio", start);
        Assert.Contains("--kiosk https://www.netflix.com/browse --edge-kiosk-type=fullscreen", start);
    }

    [Fact]
    public void A_web_app_game_has_nothing_a_launcher_or_quit_could_touch()
    {
        var game = WebAppGames.From(Netflix);
        Assert.Equal("webapp:netflix", game.Id);
        Assert.True(game.Launch.IsEmpty);
        Assert.Null(game.Executable);
        Assert.Null(game.InstallDirectory);
        // The quick menu's Quit matches processes by folder or program: a web app matches none, so the desk's Edge is safe.
        var tracker = new GameExitTracker(game, new Couch.Tests.Library.FakeProcesses(), new GameExitOptions(), Serilog.Core.Logger.None);
        Assert.False(tracker.IsGameProcess(new RunningProcess(1, "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")));
    }

    [Fact]
    public void The_one_play_controller_sends_web_apps_to_their_run_and_games_to_theirs()
    {
        var games = new Recorder();
        var apps = new Recorder();
        var both = new GameOrWebAppRun(games, apps);
        both.Run(WebAppGames.From(Netflix), _ => { }, CancellationToken.None);
        both.Run(new Game { Id = "steam:10", Store = GameStore.Steam, StoreId = "10", Name = "A" }, _ => { }, CancellationToken.None);
        Assert.Equal(["webapp:netflix"], apps.Ran);
        Assert.Equal(["steam:10"], games.Ran);
    }

    private sealed class Recorder : IGameRun
    {
        public List<string> Ran { get; } = [];
        public GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel)
        {
            Ran.Add(game.Id);
            return new GameRunResult(GameEndReason.Exited, TimeSpan.Zero, DateTime.UtcNow, true);
        }
    }

    // ---- through the Play controller: the same hand-off as a game ----

    private sealed class Presence : IShellPresence
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public void ShowStarting(Game game) => Calls.Enqueue("starting " + game.Name);
        public void StepAside(Game game) => Calls.Enqueue("aside");
        public void Return(Game game, GameRunResult result, bool toFront) => Calls.Enqueue($"return {result.Reason} front={toFront}");
        public bool InFront { get; set; } = true;
        public event Action<bool>? FrontChanged;

        public void EdgeTakesTheFront()
        {
            if (!InFront) return;
            InFront = false;
            Calls.Enqueue("lost front");
            FrontChanged?.Invoke(false);
        }
    }

    [Fact]
    public async Task Through_the_play_controller_it_gets_the_loading_screen_steps_aside_and_returns_on_guide()
    {
        var presence = new Presence();
        var sent = new ConcurrentQueue<IpcMessage>();
        var (run, edge, _) = Make();
        edge.OnTick = t =>
        {
            if (t >= 2.5) presence.EdgeTakesTheFront();
            if (t >= 20 && t < 20.3) run.RequestReturn("test Guide");
        };
        var play = new GamePlayController(new GameOrWebAppRun(new Recorder(), run), presence, m => { sent.Enqueue(m); return Task.FromResult(true); },
            a => a(), new ShellGameOptions { GameInFrontSettleSeconds = 0 }, Serilog.Core.Logger.None,
            delay: (_, ct) => Task.Delay(Timeout.Infinite, ct), askCover: _ => Task.FromResult(true));

        var result = await play.PlayAsync(WebAppGames.From(Netflix));

        Assert.Equal(GameEndReason.Cancelled, result!.Reason);
        Assert.Equal(["starting Netflix", "lost front", "aside", "return Cancelled front=True"], presence.Calls);
        Assert.Equal([new GameStarted("webapp:netflix"), new GameEnded("webapp:netflix")], sent.ToArray());
        Assert.Contains("close", edge.Calls);
        Assert.False(play.IsPlaying);
    }
}
