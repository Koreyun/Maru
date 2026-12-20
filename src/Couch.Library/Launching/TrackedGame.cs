using Couch.Core.Logging;
using Couch.Core.QuickMenu;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Launching;

/// <summary>
/// The game the shell is running, for the quick menu: whoever launches a game calls
/// <see cref="Track"/> and, when it has ended, <see cref="Clear"/>. Quit ends exactly the
/// processes the exit tracker counts as the game (started from its install folder, or with its
/// executable's name; crash reporters excluded), never a store launcher or anything else.
/// The quick menu asks before calling it; a dry run never calls it (QuickMenuDryRun.Game).
/// </summary>
public sealed class TrackedGame(IProcessWatcher processes, ILogger log) : IRunningGame
{
    private readonly object _gate = new();
    private Game? _game;
    // When the game's earliest process started (the quick menu's "Playing for"); looked up until found.
    private DateTime? _started;
    // The process that start was read from: once it has ended, the start is looked up again.
    private int _startedPid;
    // When a look found no start (Milliseconds): the next look waits StartLookEvery.
    private long? _lookedAt;

    /// <summary>
    /// While no start is known (the launcher alone, or the game's process not readable), the
    /// processes are listed again at most this often, not on every read of <see cref="Current"/>.
    /// </summary>
    public static readonly TimeSpan StartLookEvery = TimeSpan.FromSeconds(1);

    /// <summary>A steady clock in milliseconds (Environment.TickCount64); tests move their own.</summary>
    public Func<long> Milliseconds { get; init; } = () => Environment.TickCount64;

    /// <summary>
    /// Look up when the game started (the quick menu shows "Playing for"; QuickMenuShowsTime).
    /// Off: <see cref="Current"/> never lists processes and its StartedUtc stays null.
    /// </summary>
    public bool LooksUpStart { get; set; }

    public RunningGameInfo? Current
    {
        get
        {
            lock (_gate)
            {
                if (_game is not { } g) return null;
                if (LooksUpStart)
                {
                    // The same game started again (quit and played again, no quick menu between, so
                    // no Track): the process the start came from is gone, so the count starts anew.
                    if (_started is { } known && processes.StartedUtc(_startedPid) != known) { _started = null; _lookedAt = null; }
                    long now = Milliseconds();
                    if (_started is null && (_lookedAt is not { } at || now - at >= (long)StartLookEvery.TotalMilliseconds))
                    {
                        _started = EarliestStart(g, out _startedPid);
                        _lookedAt = _started is null ? now : null;
                    }
                }
                return new RunningGameInfo(g.Id, g.Name, _started);
            }
        }
    }

    public void Track(Game game)
    {
        lock (_gate) { _game = game; _started = null; _lookedAt = null; }
        log.Line($"game: quick menu now knows {game.Name} ({game.Id}) is running");
    }

    public void Clear()
    {
        lock (_gate) { _game = null; _started = null; _lookedAt = null; }
    }

    /// <summary>The start of the game's oldest process (the same processes Quit would end), or null with none or none known.</summary>
    private DateTime? EarliestStart(Game game, out int pid)
    {
        pid = 0;
        try
        {
            var tracker = new GameExitTracker(game, processes, new GameExitOptions(), log);
            var first = processes.List().Where(tracker.IsGameProcess)
                .Select(p => (p.Pid, Started: processes.StartedUtc(p.Pid)))
                .Where(x => x.Started is not null)
                .OrderBy(x => x.Started)
                .FirstOrDefault();
            pid = first.Pid;
            return first.Started;
        }
        catch (Exception ex)
        {
            log.Warn($"game: could not read when {game.Name} started: {ex.Message}");
            return null;
        }
    }

    public QuitResult Quit()
    {
        Game? game;
        lock (_gate) game = _game;
        if (game is null) return new(false, "no game is running");

        var tracker = new GameExitTracker(game, processes, new GameExitOptions(), log);
        var mine = processes.List().Where(tracker.IsGameProcess).ToList();
        log.Line($"game: quit {game.Name}: before: {(mine.Count == 0 ? "no process running" : string.Join(", ", mine.Select(p => $"{p.Name} ({p.Pid})")))}");
        if (mine.Count == 0) return new(false, "no process of the game is running");

        var failed = new List<RunningProcess>();
        foreach (var p in mine)
        {
            try
            {
                processes.Kill(p.Pid);
                log.Line($"game: quit {game.Name}: ended {p.Name} ({p.Pid})");
            }
            catch (Exception ex)
            {
                failed.Add(p);
                log.Warn($"game: quit {game.Name}: could not end {p.Name} ({p.Pid}): {ex.Message}");
            }
        }
        var left = processes.List().Where(tracker.IsGameProcess).ToList();
        log.Line($"game: quit {game.Name}: after: {(left.Count == 0 ? "no process running" : string.Join(", ", left.Select(p => $"{p.Name} ({p.Pid})")))}");
        // One that ended by itself meanwhile (a helper goes with its game) is gone all the same.
        failed.RemoveAll(p => left.All(l => l.Pid != p.Pid));
        return failed.Count == 0
            ? new(true, $"ended {mine.Count} process{(mine.Count == 1 ? "" : "es")}")
            : new(false, "could not end " + string.Join(", ", failed.Select(p => p.Name)));
    }
}
