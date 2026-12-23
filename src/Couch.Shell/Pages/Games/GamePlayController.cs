using System;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Curtain;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Library.Games;
using Couch.Library.Launching;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>Runs one game from launch to its end, reporting each state change. Blocking: called off the interface thread.</summary>
public interface IGameRun
{
    GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel);
}

/// <summary>Couch.Library's GameRunner (launch, exit tracking, play time recorded in the library).</summary>
public sealed class LibraryGameRun(GameRunner runner) : IGameRun
{
    public GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel)
    {
        void OnState(Game g, GameRunState s)
        {
            if (string.Equals(g.Id, game.Id, StringComparison.OrdinalIgnoreCase)) stateChanged(s);
        }
        runner.StateChanged += OnState;
        try { return runner.Run(game, cancel); }
        finally { runner.StateChanged -= OnState; }
    }
}

/// <summary>What the shell's window does around a game. The Avalonia version is in HomeRoutes.</summary>
public interface IShellPresence
{
    /// <summary>Play was pressed: cover the screen with the loading screen while the game starts. The window stays in front.</summary>
    void ShowStarting(Game game);

    /// <summary>The game (or the agent's loading screen) is in front of the TV: get out of its way without taking focus.</summary>
    void StepAside(Game game);

    /// <summary>
    /// The shell stays up behind the game (ShellStepsAsideForGames off): its loading screen holds
    /// still whenever the game is in front of it.
    /// </summary>
    void StayBehind(Game game) { }

    /// <summary>
    /// The game has ended, or never started: take the loading screen away and, when
    /// <paramref name="toFront"/>, come back to the front.
    /// </summary>
    void Return(Game game, GameRunResult result, bool toFront);

    /// <summary>
    /// The game is closing: its window has gone, or it has ended and the shell has not come back
    /// yet. The loading screen, if it is still up behind the game, changes its wording from
    /// "Starting" to "Closing", so it is never uncovered saying the game is starting (seen on a TV,
    /// 2026-11-29). Called more than once; repeats change nothing.
    /// </summary>
    void ShowClosing(Game game) { }

    /// <summary>The shell's window is the one Windows has in front.</summary>
    bool InFront => true;

    /// <summary>Asks Windows to put the shell's window in front (TakeFrontAtPlay). False when it refused.</summary>
    bool TakeFront() => false;

    /// <summary>Raised when the shell's window gains (true) or loses (false) the front: a game taking the TV.</summary>
    event Action<bool>? FrontChanged { add { } remove { } }

    /// <summary>What the agent's loading screen shows for this game if it is asked up: the frosted art file and the logo file (null when none).</summary>
    (string? Art, string? Logo) CoverArt(Game game) => (null, null);
}

/// <summary>The shell's settings for running games. Each one can be switched off, and is logged.</summary>
public sealed record ShellGameOptions
{
    /// <summary>
    /// How long the loading screen covers at most after Play before the shell lets the game
    /// through (LESSONS.md: "cover everything for about 8 seconds at launch, then let the game
    /// through"), handing over to the agent's loading screen first (CurtainFirst). Normally the
    /// game takes the front sooner. 0 = no limit.
    /// </summary>
    public double StartingCoverSeconds { get; init; } = 8;

    /// <summary>Hide the shell's window while a game runs. Off: the shell stays where it is behind the game.</summary>
    public bool StepAsideWhileGameRuns { get; init; } = true;

    /// <summary>Come back to the front once the game has ended. Off: wait for the agent's ShowYourself.</summary>
    public bool ReturnWhenGameEnds { get; init; } = true;

    /// <summary>Step aside only once the game's window has taken the front (Core LaunchCoverOptions.WaitForGameInFront). Off: as soon as its process is seen.</summary>
    public bool WaitForGameInFront { get; init; } = true;

    /// <summary>How long the game has been in front before the shell steps aside, so it has drawn (LaunchCoverOptions.GameInFrontSettleSeconds).</summary>
    public double GameInFrontSettleSeconds { get; init; } = 1.0;

    /// <summary>At the end of the cover time, bring the agent's loading screen up before stepping aside (LaunchCoverOptions.CurtainFirst).</summary>
    public bool CurtainFirst { get; init; } = true;

    /// <summary>How long to wait for the agent's loading screen to say it is up (LaunchCoverOptions.CurtainWaitSeconds).</summary>
    public double CurtainWaitSeconds { get; init; } = 3;

    /// <summary>Take the front before launching when Windows has another window in front (LaunchCoverOptions.TakeFrontAtPlay).</summary>
    public bool TakeFrontAtPlay { get; init; } = true;

    /// <summary>
    /// "In front" means Windows' foreground window, not only the window's own activation (which
    /// Avalonia also reports when Windows refused the focus). Off: activation, the old way.
    /// </summary>
    public bool FrontFromWindows { get; init; } = true;

    public LaunchCoverOptions Cover => new()
    {
        WaitForGameInFront = WaitForGameInFront,
        GameInFrontSettleSeconds = GameInFrontSettleSeconds,
        CoverSeconds = StartingCoverSeconds,
        CurtainFirst = CurtainFirst,
        CurtainWaitSeconds = CurtainWaitSeconds,
        TakeFrontAtPlay = TakeFrontAtPlay,
    };

    public override string ToString() =>
        $"StartingCoverSeconds={StartingCoverSeconds}, StepAsideWhileGameRuns={StepAsideWhileGameRuns}, ReturnWhenGameEnds={ReturnWhenGameEnds}, " +
        $"WaitForGameInFront={WaitForGameInFront}, GameInFrontSettleSeconds={GameInFrontSettleSeconds}, CurtainFirst={CurtainFirst}, CurtainWaitSeconds={CurtainWaitSeconds}, " +
        $"TakeFrontAtPlay={TakeFrontAtPlay}, FrontFromWindows={FrontFromWindows}";
}

/// <summary>
/// What happens when Play is pressed: the loading screen covers the TV, the game is launched
/// and followed by Couch.Library's GameRunner off the interface thread (it records the play
/// time), the agent hears GameStarted and GameEnded over the pipe, the shell steps aside once
/// the game has the TV (Core LaunchCover: its window in front for a moment, or the agent's
/// loading screen up over the shell first), and returns only once the game has really ended
/// (never early: LESSONS.md). One game at a time; a second Play while one runs does nothing.
/// Pure, so tested with fakes.
/// </summary>
public sealed class GamePlayController
{
    /// <summary>With ShellStepsAsideForGames off: how long the shell waits in front of a game that has not taken the front after the cover time, before it hides to let it through.</summary>
    public static readonly TimeSpan LetThroughAfter = TimeSpan.FromSeconds(15);

    private readonly IGameRun _run;
    private readonly IShellPresence _presence;
    private readonly Func<IpcMessage, Task<bool>> _send;
    private readonly Func<CoverForGame, Task<bool>> _askCover;
    private readonly Action<Action> _post;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<double> _clock;
    private readonly ShellGameOptions _o;
    private readonly ILogger _log;

    /// <param name="send">To the agent (ShellHost.SendToAgent); false when it is not connected.</param>
    /// <param name="post">Runs an action on the interface thread (Dispatcher.UIThread.Post).</param>
    /// <param name="delay">Task.Delay, or a fake in tests.</param>
    /// <param name="clock">Seconds on any steady clock (a fake in tests).</param>
    /// <param name="askCover">
    /// Sends CoverForGame and gives the agent's answer (GameCovered.Shown); false when it is not
    /// connected. Without it the request is sent and never answered, so the wait runs out.
    /// </param>
    public GamePlayController(IGameRun run, IShellPresence presence, Func<IpcMessage, Task<bool>> send, Action<Action> post,
        ShellGameOptions options, ILogger log, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<double>? clock = null,
        Func<CoverForGame, Task<bool>>? askCover = null)
    {
        _run = run;
        _presence = presence;
        _send = send;
        _post = post;
        _o = options;
        _log = log;
        _delay = delay ?? Task.Delay;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _clock = clock ?? (() => watch.Elapsed.TotalSeconds);
        _askCover = askCover ?? (async m => await send(m).ConfigureAwait(false) && await new TaskCompletionSource<bool>().Task.ConfigureAwait(false));
        _log.Line("games: " + options);
    }

    /// <summary>The wording of a game's loading screen, on the shell's and on the agent's.</summary>
    public static string StartingText(Game game) => "Starting " + game.Name;

    /// <summary>The same screen's wording while the quick menu is open over a game that has minimized.</summary>
    public static string RunningText(Game game) => game.Name + " is running";

    /// <summary>The loading screen's wording once the game is closing and the shell is on its way back.</summary>
    public static string ClosingText(Game game) => "Closing " + game.Name;

    /// <summary>
    /// The shell coming back in front this long after the game took it means the game's window
    /// closed. Sooner, it is a launcher handing over or a game restarting itself at start-up, and
    /// the wording stays "Starting".
    /// </summary>
    internal const double ClosingAfterFrontSeconds = 10;

    /// <summary>The game being played, or null.</summary>
    public Game? Current { get; private set; }

    public bool IsPlaying => Current is not null;

    /// <summary>The state of the current game's run (Starting until it is seen running).</summary>
    public GameRunState State { get; private set; } = GameRunState.Ended;

    /// <summary>Raised on the interface thread after the shell has returned.</summary>
    public event Action<Game, GameRunResult>? Finished;

    /// <summary>
    /// Behind the loading screen, before the game is launched: its own picture and sound
    /// (FEATURE-RESEARCH item 10, TitleProfilesShell.ApplyAsync). Awaited; a failure is logged and
    /// the game launches as the TV is. Null: nothing.
    /// </summary>
    public Func<Game, Task>? BeforeLaunch { get; set; }

    /// <summary>
    /// Once the game has ended, before the shell comes back: what <see cref="BeforeLaunch"/>
    /// changed is put back (TitleProfilesShell.RestoreAsync). Awaited; a failure is logged. Null: nothing.
    /// </summary>
    public Func<Game, GameRunResult, Task>? AfterRun { get; set; }

    /// <summary>Plays a game to its end. Null when another game is still playing.</summary>
    public async Task<GameRunResult?> PlayAsync(Game game)
    {
        if (Current is { } busy)
        {
            _log.Line($"games: Play {game.Name} ignored: {busy.Name} is still running or closing");
            return null;
        }
        Current = game;
        State = GameRunState.Starting;
        bool steppedAside = false;
        Task<bool>? started = null;
        using var stop = new CancellationTokenSource();
        var gate = new object();
        int timer = 0;
        double gameFrontSince = -1;
        bool closing = false;
        void Closing(string why)
        {
            if (closing) return;
            closing = true;
            _log.Line($"games: {game.Name}: {why}; the loading screen now says \"{ClosingText(game)}\"");
            _presence.ShowClosing(game);
        }

        _log.Line($"games: Play {game.Name} ({game.Id})");
        _presence.ShowStarting(game);
        if (BeforeLaunch is { } before)
        {
            // The TV changes behind the loading screen, before the cover's clock starts.
            try { await before(game).ConfigureAwait(true); }
            catch (Exception ex) { _log.Warn($"games: {game.Name}'s own picture and sound could not be applied ({ex.Message}); it starts as the TV is"); }
        }
        if (LaunchCover.MustTakeFrontAtPlay(_o.Cover, _presence.InFront))
        {
            // Before: another window has the front. Done: take it, so the game started next may take it in turn.
            bool took = _presence.TakeFront();
            _log.Line($"games: the shell was not in front at Play; taking the front first (TakeFrontAtPlay): {(took ? "done" : "Windows refused")}; after: {(_presence.InFront ? "in front" : "still not in front")}");
        }
        var cover = new LaunchCover(_o.Cover, _clock(), _presence.InFront);
        if (!cover.ShellWasInFrontAtPlay) _log.Line("games: the shell was not in front at Play; the cover time decides when it steps aside");

        void StepAside(string why)
        {
            if (steppedAside || !IsPlaying) return;
            steppedAside = true;
            Couch.Shell.Host.ShellStartup.Trip(Couch.Shell.Host.ShellStartup.GameInFront); // a crossing from Ondol ends here (once)
            // Staying behind the game (ShellStepsAsideForGames off) needs the game in front: the
            // loading screen then puts the shell directly behind it. A game that never took the
            // front (it opened behind, the cover time ran out) is let through as before, by hiding.
            if (!_o.StepAsideWhileGameRuns)
            {
                _presence.StayBehind(game);
                if (!_presence.InFront) { _log.Line($"games: {why}; staying behind the game (setting ShellStepsAsideForGames off)"); return; }
                // Not in front yet (a long load): the shell stays in front of it, and the game
                // comes over it when its window takes the front (hiding now showed the desk for
                // 100 to 140 ms when it came, desk simulation 2026-11-20). One that is still not in
                // front LetThroughAfter later is let through by hiding, as before.
                _log.Line($"games: {why}; the game is not in front yet; the shell stays in front of it for up to {LetThroughAfter.TotalSeconds:0} s more (ShellStepsAsideForGames off)");
                _delay(LetThroughAfter, stop.Token).ContinueWith(t =>
                {
                    if (t.IsCanceled) return;
                    _post(() =>
                    {
                        if (!IsPlaying || !_presence.InFront) return;
                        // As at the cover time with the shell hiding: the agent's loading screen
                        // first, so the shell going shows it and not the desk, then handed back to
                        // automatic covering (which helps a waiting full-screen window forward).
                        _log.Line($"games: the game is still not in front {LetThroughAfter.TotalSeconds:0} s later; the loading screen comes up and the shell steps aside so it can come through");
                        var (art, logo) = _presence.CoverArt(game);
                        _askCover(new CoverForGame(game.Id, StartingText(game), art, logo)).ContinueWith(_ => _post(() =>
                        {
                            if (!IsPlaying) return;
                            _presence.StepAside(game);
                            _ = _send(new ReleaseGameCover(game.Id));
                        }), TaskScheduler.Default);
                    });
                }, TaskScheduler.Default);
                return;
            }
            _log.Line($"games: {why}; the shell steps aside");
            _presence.StepAside(game);
        }

        // The hand-over rules (Core LaunchCover) decide; this only carries out their steps.
        void Evaluate()
        {
            lock (gate)
            {
                if (!IsPlaying || stop.IsCancellationRequested || cover.SteppedAside) return;
                switch (cover.Next(_clock()))
                {
                    case LaunchStep.AskCurtain:
                        _log.Line("games: " + cover.Why);
                        var (art, logo) = _presence.CoverArt(game);
                        _askCover(new CoverForGame(game.Id, StartingText(game), art, logo)).ContinueWith(t =>
                        {
                            bool up = t.IsCompletedSuccessfully && t.Result;
                            _post(() =>
                            {
                                _log.Line(up ? "games: the agent's loading screen is up" : "games: the agent has no loading screen up");
                                lock (gate) cover.CurtainAnswered(up);
                                Evaluate();
                            });
                        }, TaskScheduler.Default);
                        break;
                    case LaunchStep.StepAside:
                        StepAside(cover.Why);
                        if (cover.AskedCurtain) _ = _send(new ReleaseGameCover(game.Id));
                        return;
                }
                if (cover.NextDeadline() is not { } at) return;
                int mine = ++timer;
                _delay(TimeSpan.FromSeconds(Math.Max(0, at - _clock())), stop.Token).ContinueWith(t =>
                {
                    if (t.IsCanceled || mine != Volatile.Read(ref timer)) return;
                    _post(Evaluate);
                }, TaskScheduler.Default);
            }
        }

        void OnFront(bool inFront) => _post(() =>
        {
            if (!IsPlaying) return;
            _log.Line(inFront ? "games: the shell is in front again" : "games: the shell lost the front (the game or a launcher took it)");
            if (!inFront) gameFrontSince = _clock();
            else if (State is GameRunState.Running or GameRunState.Lingering && gameFrontSince >= 0 && _clock() - gameFrontSince >= ClosingAfterFrontSeconds)
                Closing("the shell is back in front after the game had it");
            lock (gate) cover.ShellFront(inFront, _clock());
            Evaluate();
        });

        void OnState(GameRunState state)
        {
            State = state;
            _log.Line($"games: {game.Name} is {state}");
            if (state == GameRunState.Starting && started is null)
                started = _send(new GameStarted(game.Id));
            else if (state is GameRunState.Running or GameRunState.Lingering)
            {
                if (state == GameRunState.Lingering) Closing("its window has closed");
                lock (gate) cover.GameProcessSeen();
                Evaluate();
            }
        }

        _presence.FrontChanged += OnFront;
        Evaluate();

        GameRunResult result;
        try
        {
            result = await Task.Run(() => _run.Run(game, s => _post(() => OnState(s)), CancellationToken.None)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Warn($"games: running {game.Name} failed: {ex.Message}");
            result = new GameRunResult(GameEndReason.NeverStarted, TimeSpan.Zero, DateTime.UtcNow, Launched: false);
        }
        finally
        {
            _presence.FrontChanged -= OnFront;
        }
        stop.Cancel();

        // State callbacks were posted to this thread; let any still queued run first.
        var flushed = new TaskCompletionSource();
        _post(() => flushed.SetResult());
        await flushed.Task.ConfigureAwait(true);

        if (result.Launched)
        {
            if (started is not null) await started.ConfigureAwait(true); // GameEnded always follows GameStarted
            else await _send(new GameStarted(game.Id)).ConfigureAwait(true);
            await _send(new GameEnded(game.Id)).ConfigureAwait(true);
        }
        _log.Line($"games: {game.Name} ended: {result.Reason}, played {result.PlayTime:hh\\:mm\\:ss}" + (result.Launched ? "" : " (never launched)"));

        if (result.Launched) Closing("it has ended");
        State = GameRunState.Ended;
        bool toFront = _o.ReturnWhenGameEnds || !steppedAside || !_o.StepAsideWhileGameRuns;
        if (!toFront) _log.Line("games: waiting for the agent to bring the shell back (ReturnWhenGameEnds off)");
        if (AfterRun is { } after)
        {
            try { await after(game, result).ConfigureAwait(true); }
            catch (Exception ex) { _log.Warn($"games: putting the TV back after {game.Name} failed ({ex.Message})"); }
        }
        _presence.Return(game, result, toFront);
        // Only now is another game let in: while the TV's picture and sound were put back above, a
        // second Play showed its loading screen, and this game's Return then took it away (GPT
        // review of rc.44). Until here a Play is ignored, as while the game ran.
        Current = null;
        Finished?.Invoke(game, result);
        return result;
    }
}
