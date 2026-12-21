using System.Collections.Concurrent;
using Couch.Core.Ipc;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Shell.Pages.Games;
using Couch.Tests.Fakes;
using Couch.Tests.Library;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>Play, end to end, with fakes only: a fake launcher, fake processes and a fake clock. Nothing real is started.</summary>
public class GamePlayControllerTests
{
    private sealed class FakePresence : IShellPresence
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public void ShowStarting(Game game) => Calls.Enqueue("starting " + game.Name);
        public void StepAside(Game game) => Calls.Enqueue("aside");
        public int Behind;
        public void StayBehind(Game game) => Behind++;
        public void Return(Game game, GameRunResult result, bool toFront) => Calls.Enqueue($"return {result.Reason} front={toFront}");

        /// <summary>ShowClosing calls, each noting whether Return had already happened (kept out of Calls).</summary>
        public ConcurrentQueue<string> Closing { get; } = new();
        public void ShowClosing(Game game) => Closing.Enqueue(game.Name + (Calls.Any(c => c.StartsWith("return")) ? " after return" : " before return"));

        public bool InFront { get; set; } = true;
        public event Action<bool>? FrontChanged;

        /// <summary>Whether Windows lets the shell take the front (TakeFront).</summary>
        public bool Grants { get; set; } = true;

        public bool TakeFront()
        {
            Calls.Enqueue("take front");
            if (Grants) InFront = true;
            return Grants;
        }

        /// <summary>A window of the game's takes the front (the shell's window is deactivated).</summary>
        public void GameTakesTheFront()
        {
            if (!InFront) return;
            InFront = false;
            Calls.Enqueue("lost front");
            FrontChanged?.Invoke(false);
        }

        public (string? Art, string? Logo) CoverArt(Game game) => (@"C:\cache\blur\a.png", null);
    }

    private sealed class FakeAgent
    {
        public ConcurrentQueue<IpcMessage> Sent { get; } = new();
        public bool Connected { get; set; } = true;

        /// <summary>What the agent answers to CoverForGame (null: never answers).</summary>
        public bool? Covers { get; set; } = true;

        public Task<bool> Send(IpcMessage m)
        {
            Sent.Enqueue(m);
            return Task.FromResult(Connected);
        }

        public async Task<bool> AskCover(CoverForGame m)
        {
            if (!await Send(m)) return false;
            if (Covers is { } up) return up;
            await new TaskCompletionSource().Task;
            return false;
        }
    }

    /// <summary>A delay that never finishes unless cancelled: the hand-over timers stay out of the way.</summary>
    private static Task Never(TimeSpan _, CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    /// <summary>Simulated seconds for the controller: each delay moves them on at once.</summary>
    private sealed class FakeTime
    {
        private long _ms;
        public double Now() => Interlocked.Read(ref _ms) / 1000.0;
        public Task Delay(TimeSpan span, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
            Interlocked.Add(ref _ms, (long)Math.Ceiling(span.TotalMilliseconds));
            return Task.Delay(1, ct); // let the rest of the test run in between
        }
    }

    private static (GamePlayController Play, FakePresence Presence, FakeAgent Agent, InMemoryGameLibrary Lib, FakeLauncher Launcher)
        Setup(Action<FakeClock, FakeProcesses, FakePresence> world, Func<TimeSpan, CancellationToken, Task>? delay = null, ShellGameOptions? options = null,
            Game? game = null, Func<double>? clock = null)
    {
        game ??= Steam("10", "A", dir: @"D:\Games\A");
        var lib = new InMemoryGameLibrary([game]);
        var fakeClock = new FakeClock();
        var ps = new FakeProcesses();
        var presence = new FakePresence();
        world(fakeClock, ps, presence);
        var launcher = new FakeLauncher();
        var runner = new GameRunner(launcher, ps, lib, fakeClock, new GameExitOptions(), Serilog.Core.Logger.None);
        var agent = new FakeAgent();
        var play = new GamePlayController(new LibraryGameRun(runner), presence, agent.Send, a => a(), options ?? new ShellGameOptions(),
            Serilog.Core.Logger.None, delay ?? Never, clock, agent.AskCover);
        return (play, presence, agent, lib, launcher);
    }

    /// <summary>The game's process appears after 10 s, its window takes the front at 12 s, and it quits at 70 s.</summary>
    private static Action<FakeClock, FakeProcesses, FakePresence> PlaysForAMinute => (clock, ps, presence) =>
    {
        DateTime start = clock.UtcNow;
        int pid = 0;
        clock.OnSleep = now =>
        {
            double t = (now - start).TotalSeconds;
            if (t >= 10 && pid == 0) pid = ps.Start("A", @"D:\Games\A\A.exe", window: true);
            if (t >= 12) presence.GameTakesTheFront();
            if (t >= 70 && pid > 0) { ps.Stop(pid); pid = -1; }
        };
    };

    /// <summary>Stepping aside the moment the game has the front (no settle time), so the tests need no timers.</summary>
    private static readonly ShellGameOptions AtOnce = new() { GameInFrontSettleSeconds = 0 };

    [Fact]
    public async Task Play_launches_tells_the_agent_steps_aside_once_the_game_has_the_front_and_returns_once_it_has_ended()
    {
        var (play, presence, agent, lib, launcher) = Setup(PlaysForAMinute, options: AtOnce);

        var result = await play.PlayAsync(lib.Find("steam:10")!);

        Assert.Equal("steam://rungameid/10", Assert.Single(launcher.Started).Uri);
        Assert.Equal(GameEndReason.Exited, result!.Reason);
        Assert.Equal(["starting A", "lost front", "aside", "return Exited front=True"], presence.Calls);
        Assert.Equal([new GameStarted("steam:10"), new GameEnded("steam:10")], agent.Sent.ToArray());
        Assert.Equal(TimeSpan.FromSeconds(58), lib.Find("steam:10")!.PlayTime); // recorded by GameRunner
        Assert.NotNull(lib.Find("steam:10")!.LastPlayedUtc);
        Assert.False(play.IsPlaying);
    }

    /// <summary>
    /// 2026-11-29, Resident Evil Requiem: the shell waits behind the game showing its loading
    /// screen, and when the game closed it was uncovered still saying "Starting …".
    /// </summary>
    [Fact]
    public async Task The_loading_screen_says_Closing_before_the_shell_returns_from_a_game()
    {
        var (play, presence, _, lib, _) = Setup(PlaysForAMinute, options: AtOnce);

        await play.PlayAsync(lib.Find("steam:10")!);

        Assert.Equal(["A before return"], presence.Closing);
        Assert.Equal("Closing A", GamePlayController.ClosingText(lib.Find("steam:10")!));
    }

    [Fact]
    public async Task A_game_that_never_launched_is_never_called_closing()
    {
        var game = Steam("11", "Broken") with { Launch = new LaunchTarget() };
        var (play, presence, _, _, _) = Setup((_, _, _) => { }, game: game);

        await play.PlayAsync(game);

        Assert.Empty(presence.Closing);
    }

    /// <summary>
    /// 2026-11-15, REANIMAL: "started 0 s after launch", "the shell steps aside" in the same
    /// second, and its window took the front 4 s (and once 21 s) later; the desk showed in between.
    /// </summary>
    [Fact]
    public async Task Seeing_the_games_process_is_not_enough_the_loading_screen_stays_until_its_window_has_the_front()
    {
        // The process is there at 1 s, its window takes the front only at 30 s.
        var (play, presence, _, lib, _) = Setup((clock, ps, p) =>
        {
            DateTime start = clock.UtcNow;
            int pid = 0;
            clock.OnSleep = now =>
            {
                double t = (now - start).TotalSeconds;
                if (t >= 1 && pid == 0) pid = ps.Start("A", @"D:\Games\A\A.exe", window: true);
                if (t >= 30) p.GameTakesTheFront();
                if (t >= 60 && pid > 0) { ps.Stop(pid); pid = -1; }
            };
        }, options: AtOnce);

        await play.PlayAsync(lib.Find("steam:10")!);

        // Running from 1 s, yet the shell stepped aside only once the window had the front.
        Assert.Equal(["starting A", "lost front", "aside", "return Exited front=True"], presence.Calls);
    }

    [Fact]
    public async Task The_game_must_hold_the_front_for_the_settle_time_before_the_shell_steps_aside()
    {
        var time = new FakeTime();
        var release = new ManualResetEventSlim();
        var (play, presence, _, lib, _) = Setup((clock, _, _) => clock.OnSleep = _ => release.Wait(),
            delay: time.Delay, clock: time.Now, options: new ShellGameOptions { GameInFrontSettleSeconds = 1.0, StartingCoverSeconds = 0 });

        var run = play.PlayAsync(lib.Find("steam:10")!);
        double lostAt = time.Now();
        presence.GameTakesTheFront();
        await WaitFor(() => presence.Calls.Contains("aside"));
        Assert.True(time.Now() - lostAt >= 1.0, $"stepped aside after {time.Now() - lostAt:0.00} s");
        release.Set();
        await run;
    }

    /// <summary>
    /// 2026-11-16, desk simulation: the shell read the controller while Windows had another window in
    /// front. The game it started could not take the front, opened behind the loading screen and was
    /// never seen. The shell now takes the front before it launches (TakeFrontAtPlay).
    /// </summary>
    [Fact]
    public async Task Play_while_another_window_has_the_front_takes_it_before_the_game_is_launched()
    {
        var (play, presence, _, lib, launcher) = Setup(PlaysForAMinute, options: AtOnce);
        presence.InFront = false;
        launcher.OnStart = () => presence.Calls.Enqueue("launched");

        await play.PlayAsync(lib.Find("steam:10")!);

        Assert.Equal(["starting A", "take front", "launched", "lost front", "aside", "return Exited front=True"], presence.Calls);
    }

    [Fact]
    public async Task With_TakeFrontAtPlay_off_the_shell_launches_from_where_it_is()
    {
        var (play, presence, _, lib, _) = Setup(PlaysForAMinute, options: AtOnce with { TakeFrontAtPlay = false });
        presence.InFront = false;
        await play.PlayAsync(lib.Find("steam:10")!);
        Assert.DoesNotContain("take front", presence.Calls);
    }

    [Fact]
    public async Task Play_still_works_when_the_agent_is_not_running()
    {
        var (play, presence, agent, lib, _) = Setup(PlaysForAMinute, options: AtOnce);
        agent.Connected = false;
        var result = await play.PlayAsync(lib.Find("steam:10")!);
        Assert.Equal(GameEndReason.Exited, result!.Reason);
        Assert.Equal("return Exited front=True", presence.Calls.Last());
    }

    [Fact]
    public async Task A_game_with_nothing_to_launch_comes_straight_back_and_the_agent_hears_nothing()
    {
        var game = Steam("11", "Broken") with { Launch = new LaunchTarget() };
        var (play, presence, agent, _, launcher) = Setup((_, _, _) => { }, game: game);

        var result = await play.PlayAsync(game);

        Assert.False(result!.Launched);
        Assert.Empty(launcher.Started);
        Assert.Empty(agent.Sent);
        Assert.Equal(["starting Broken", "return NeverStarted front=True"], presence.Calls);
    }

    [Fact]
    public async Task A_second_Play_while_a_game_runs_does_nothing()
    {
        var release = new ManualResetEventSlim();
        var (play, _, _, lib, launcher) = Setup((clock, _, _) =>
        {
            clock.OnSleep = _ => release.Wait(); // the game "runs" until released
        });
        var first = play.PlayAsync(lib.Find("steam:10")!);
        Assert.True(play.IsPlaying);
        var second = play.PlayAsync(lib.Find("steam:10")!);
        Assert.Null(await second);
        release.Set();
        await first;
        Assert.Single(launcher.Started);
    }

    [Fact]
    public async Task After_the_cover_time_the_agents_loading_screen_comes_up_first_then_the_shell_steps_aside_and_hands_it_back()
    {
        var time = new FakeTime();
        var release = new ManualResetEventSlim();
        var (play, presence, agent, lib, _) = Setup((clock, _, _) => clock.OnSleep = _ => release.Wait(), delay: time.Delay, clock: time.Now);

        var run = play.PlayAsync(lib.Find("steam:10")!);
        await WaitFor(() => presence.Calls.Contains("aside"));
        Assert.True(time.Now() >= 8, $"after {time.Now():0.0} s");
        await WaitFor(() => agent.Sent.Any(m => m is ReleaseGameCover));
        var sent = agent.Sent.ToList();
        var ask = Assert.Single(sent.OfType<CoverForGame>());
        Assert.Equal(new CoverForGame("steam:10", "Starting A", @"C:\cache\blur\a.png", null), ask);
        // Asked up before stepping aside, handed back after.
        Assert.True(sent.IndexOf(ask) < sent.FindIndex(m => m is ReleaseGameCover));
        Assert.Equal(1, presence.Calls.Count(c => c == "aside"));
        release.Set();
        await run;
    }

    [Fact]
    public async Task Staying_behind_the_game_still_steps_aside_for_a_game_that_never_takes_the_front()
    {
        // ShellStepsAsideForGames off: the shell stays only behind a game in front; one that waits
        // behind the shell (the cover time runs out, the shell still in front) is let through as before.
        var time = new FakeTime();
        var release = new ManualResetEventSlim();
        var (play, presence, _, lib, _) = Setup((clock, _, _) => clock.OnSleep = _ => release.Wait(), delay: time.Delay, clock: time.Now,
            options: new ShellGameOptions { StepAsideWhileGameRuns = false });

        var run = play.PlayAsync(lib.Find("steam:10")!);
        await WaitFor(() => presence.Calls.Contains("aside"));
        Assert.True(time.Now() >= 8 + GamePlayController.LetThroughAfter.TotalSeconds, $"after {time.Now():0.0} s");
        release.Set();
        await run;
    }

    [Fact]
    public async Task When_the_agent_never_answers_the_shell_steps_aside_after_the_wait()
    {
        var time = new FakeTime();
        var release = new ManualResetEventSlim();
        var (play, presence, agent, lib, _) = Setup((clock, _, _) => clock.OnSleep = _ => release.Wait(), delay: time.Delay, clock: time.Now);
        agent.Covers = null;

        var run = play.PlayAsync(lib.Find("steam:10")!);
        await WaitFor(() => presence.Calls.Contains("aside"));
        Assert.True(time.Now() >= 8 + 3, $"after {time.Now():0.0} s");
        release.Set();
        await run;
    }

    [Fact]
    public async Task Each_step_can_be_switched_off()
    {
        var (play, presence, _, lib, _) = Setup(PlaysForAMinute,
            options: AtOnce with { StepAsideWhileGameRuns = false, StartingCoverSeconds = 0 });
        await play.PlayAsync(lib.Find("steam:10")!);
        Assert.Equal(["starting A", "lost front", "return Exited front=True"], presence.Calls);
        Assert.Equal(1, presence.Behind); // its loading screen holds still behind the game

        (play, presence, _, lib, _) = Setup(PlaysForAMinute, options: AtOnce with { ReturnWhenGameEnds = false });
        await play.PlayAsync(lib.Find("steam:10")!);
        Assert.Equal(["starting A", "lost front", "aside", "return Exited front=False"], presence.Calls);

        // The old way: aside as soon as the process is seen, before the window has the front.
        (play, presence, _, lib, _) = Setup(PlaysForAMinute, options: AtOnce with { WaitForGameInFront = false });
        await play.PlayAsync(lib.Find("steam:10")!);
        Assert.Equal(["starting A", "aside", "lost front", "return Exited front=True"], presence.Calls);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    // ---- FEATURE-RESEARCH item 10: the game's own picture and sound around its run ----

    [Fact]
    public async Task A_game_profile_is_applied_behind_the_loading_screen_before_launch_and_put_back_before_the_shell_returns()
    {
        var (play, presence, _, lib, launcher) = Setup(PlaysForAMinute, options: AtOnce);
        play.BeforeLaunch = g => { presence.Calls.Enqueue($"apply {g.Name} (launched: {launcher.Started.Count})"); return Task.CompletedTask; };
        play.AfterRun = (g, r) => { presence.Calls.Enqueue($"put back after {g.Name} ({r.Reason})"); return Task.CompletedTask; };

        await play.PlayAsync(lib.Find("steam:10")!);

        Assert.Equal(["starting A", "apply A (launched: 0)", "lost front", "aside", "put back after A (Exited)", "return Exited front=True"], presence.Calls);
    }

    [Fact]
    public async Task A_failing_profile_never_stops_the_game_nor_the_way_back()
    {
        var (play, presence, _, lib, launcher) = Setup(PlaysForAMinute, options: AtOnce);
        play.BeforeLaunch = _ => throw new InvalidOperationException("the driver said no");
        play.AfterRun = (_, _) => Task.FromException(new InvalidOperationException("the TV went away"));

        var result = await play.PlayAsync(lib.Find("steam:10")!);

        Assert.Equal(GameEndReason.Exited, result!.Reason);
        Assert.Single(launcher.Started);
        Assert.Equal("return Exited front=True", presence.Calls.Last());
        Assert.False(play.IsPlaying);
    }
}