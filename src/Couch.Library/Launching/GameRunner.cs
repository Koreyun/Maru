using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Library.Data;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Launching;

/// <param name="AdminDeclined">
/// The game asks for administrator rights and Windows' prompt was cancelled (error 1223): at the
/// couch nobody can answer it with a controller.
/// </param>
public sealed record GameRunResult(GameEndReason Reason, TimeSpan PlayTime, DateTime LaunchedUtc, bool Launched, bool AdminDeclined = false);

/// <summary>
/// Launches a game, follows it with a <see cref="GameExitTracker"/> until it has ended, and
/// records the play time and last played. Blocking: run it off the interface thread.
/// <see cref="StateChanged"/> lets the Shell show "starting" / "closing" and come back only
/// once the game has really gone.
/// </summary>
public sealed class GameRunner
{
    private readonly IGameLauncher _launcher;
    private readonly IProcessWatcher _watcher;
    private readonly IGameLibrary? _library;
    private readonly IClock _clock;
    private readonly GameExitOptions _o;
    private readonly ILogger _log;

    public GameRunner(IGameLauncher launcher, IProcessWatcher watcher, IGameLibrary? library, IClock clock, GameExitOptions options, ILogger log)
    {
        _launcher = launcher;
        _watcher = watcher;
        _library = library;
        _clock = clock;
        _o = options;
        _log = log;
    }

    /// <summary>ERROR_CANCELLED: the administrator prompt was answered No, or closed.</summary>
    private const int ErrorCancelled = 1223;

    public event Action<Game, GameRunState>? StateChanged;

    public GameRunResult Run(Game game, CancellationToken cancel = default)
    {
        if (game.Launch.IsEmpty)
        {
            _log.Warn($"game: {game.Name} ({game.Id}) has nothing to launch");
            return new(GameEndReason.NeverStarted, TimeSpan.Zero, _clock.UtcNow, Launched: false);
        }
        var tracker = new GameExitTracker(game, _watcher, _o, _log);
        // Already running (started from the desk, or a second press)? Then this run tracks it.
        var before = _watcher.List().Where(tracker.IsGameProcess).ToList();
        _log.Line($"game: launch {game.Name} ({game.Id}) via {game.Launch}; watching {game.InstallDirectory ?? game.Executable ?? "(nothing)"}; " +
                  (before.Count == 0 ? "not running before" : "already running: " + string.Join(", ", before.Select(p => $"{p.Name} ({p.Pid})"))));
        DateTime launched = _clock.UtcNow;
        try { _launcher.Start(game.Launch); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            _log.Warn($"game: could not launch {game.Name}: it asks for administrator rights and Windows' prompt was cancelled (1223): {ex.Message}");
            return new(GameEndReason.NeverStarted, TimeSpan.Zero, launched, Launched: false, AdminDeclined: true);
        }
        catch (Exception ex)
        {
            _log.Warn($"game: could not launch {game.Name}: {ex.Message}");
            return new(GameEndReason.NeverStarted, TimeSpan.Zero, launched, Launched: false);
        }
        StateChanged?.Invoke(game, GameRunState.Starting);

        var last = GameRunState.Starting;
        while (true)
        {
            double now = (_clock.UtcNow - launched).TotalSeconds;
            if (cancel.IsCancellationRequested) { tracker.Cancel(now); break; }
            var state = tracker.Step(now);
            if (state != last)
            {
                last = state;
                StateChanged?.Invoke(game, state);
            }
            if (state == GameRunState.Ended) break;
            _clock.Sleep(TimeSpan.FromSeconds(tracker.NextPollSeconds));
        }

        var played = tracker.PlayTime;
        if (tracker.FirstSeen >= 0 && _library is not null)
        {
            try { _library.RecordPlay(game.Id, launched.AddSeconds(tracker.FirstSeen), played); }
            catch (Exception ex) { _log.Warn($"game: could not record the play time of {game.Name}: {ex.Message}"); }
        }
        return new(tracker.Reason, played, launched, Launched: true);
    }
}
