using Couch.Core.Logging;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Launching;

/// <summary>Settings for deciding when a game has ended. Each workaround can be switched off.</summary>
public sealed record GameExitOptions
{
    /// <summary>
    /// Give up if no process of the game appears this long after launching (a store that
    /// shows an update first can take a while). 0 = wait for ever.
    /// </summary>
    public double StartTimeoutSeconds { get; init; } = 300;

    /// <summary>
    /// After the game's last process has gone, wait this long before calling it ended: a
    /// launcher in the game folder hands over to the real game, and some games restart
    /// themselves (after a settings change, an anti-cheat check).
    /// </summary>
    public double HandoffSeconds { get; init; } = 10;

    /// <summary>
    /// Workaround for the 11 to 13 s wait after quitting (setting GameEndSettleSeconds): a game
    /// that had been playing with its window for <see cref="SettleAfterPlayingSeconds"/> or more
    /// counts as ended this long after its last process has gone, instead of HandoffSeconds. A
    /// launcher handing over, or a game restarting itself at start-up, happens before that, so it
    /// keeps the full hand-off. 0 = off: always HandoffSeconds.
    /// </summary>
    public double SettleSeconds { get; init; } = 2;

    /// <summary>How long a game must have had its window before a quit only waits SettleSeconds.</summary>
    public double SettleAfterPlayingSeconds { get; init; } = 60;

    /// <summary>
    /// Parts of a process name that mark a launcher in the game folder (LariLauncher,
    /// REDprelauncher, LauncherPatcher): when the last process to go was one, it may be handing
    /// over to the game however long it was up, so the full hand-off applies.
    /// </summary>
    public IReadOnlyCollection<string> LauncherNameParts { get; init; } = ["launcher"];

    /// <summary>
    /// Store launchers outside the game folder that a game's own starter hands over to (Rockstar's
    /// Launcher, Ubisoft Connect, the EA app): one of these started after the launch, while the game
    /// has shown no window yet, keeps the hand-off waiting up to StartTimeoutSeconds, logged. Empty: off.
    /// </summary>
    public IReadOnlyCollection<string> HandOffLaunchers { get; init; } =
        ["Launcher", "RockstarService", "upc", "UbisoftConnect", "EADesktop", "EALauncher", "EABackgroundService"];

    /// <summary>How often the runner looks (CheckLinger in the prototype looked every 2 s).</summary>
    public double PollSeconds { get; init; } = 2;

    /// <summary>
    /// How often the runner looks once the game's window or every process has gone (the end is
    /// near): a 2 s poll added up to 2 s to the wait after quitting.
    /// </summary>
    public double EndingPollSeconds { get; init; } = 0.5;

    /// <summary>
    /// Workaround (from the prototype's CheckLinger): a game whose window has closed but whose
    /// process keeps running counts as ended after this long. 0 = only when the process ends.
    /// </summary>
    public double LingerGiveUpSeconds { get; init; } = 300;

    /// <summary>Workaround (prototype setting): games ended if still running this long after their window closed. Empty = never.</summary>
    public IReadOnlyCollection<string> EndLingeringGames { get; init; } = [];

    public double EndLingeringAfterSeconds { get; init; } = 10;

    /// <summary>
    /// Helpers that live in game folders but are not the game, and may outlive it: crash
    /// reporters. They never count as "the game is running".
    /// </summary>
    public IReadOnlyCollection<string> IgnoredProcessNames { get; init; } =
    [
        "UnityCrashHandler64", "UnityCrashHandler32", "CrashReportClient", "crashpad_handler",
        "CrashSender", "steamerrorreporter", "steamerrorreporter64",
    ];

    public static GameExitOptions From(Couch.Core.Settings.CouchSettings s) => new()
    {
        EndLingeringGames = s.EndLingeringGames,
        EndLingeringAfterSeconds = s.EndLingeringAfterSeconds,
        SettleSeconds = s.GameEndSettleSeconds,
    };
}

public enum GameRunState
{
    /// <summary>Launched; no process of the game seen yet (a launcher or store may be up).</summary>
    Starting,
    Running,
    /// <summary>The game's window has closed but its process is still there.</summary>
    Lingering,
    Ended,
}

public enum GameEndReason
{
    None,
    /// <summary>Every process of the game ended.</summary>
    Exited,
    /// <summary>No process of the game ever appeared before the start timeout.</summary>
    NeverStarted,
    /// <summary>Its window closed and the process kept running past LingerGiveUpSeconds.</summary>
    LingeredTooLong,
    Cancelled,
}

/// <summary>
/// Decides, from the process list, when a launched game has ended. The game is every
/// process started from inside its install folder (or with its executable's name, when
/// Windows will not give a path), so a launcher in the game folder handing over to the real
/// game is one run. Store launchers (steam, EpicGamesLauncher) live elsewhere and never
/// count. Rules ported from CheckLinger in prototype/CouchMode.ps1 (via
/// Couch.Core.Curtain.CurtainDirector): track the process, not the window; a game that
/// lingers without a window is only ended when it is listed in EndLingeringGames; a game
/// that is still starting (no window yet) is never touched.
/// Call <see cref="Step"/> every PollSeconds with the time in seconds since launch.
/// </summary>
public sealed class GameExitTracker
{
    private readonly Game _game;
    private readonly IProcessWatcher _watcher;
    private readonly GameExitOptions _o;
    private readonly ILogger _log;
    private readonly string? _folder;
    private readonly string? _exeName;
    private readonly HashSet<string> _ignored;
    private readonly HashSet<string> _endNames;
    private readonly HashSet<int> _seenPids = [];
    private readonly HashSet<int> _ended = [];
    private readonly HashSet<int> _hadWindow = [];

    private double _goneSince = -1, _windowGoneAt = -1, _lastLingerLog = -100, _windowSince = -1, _waitFor;
    private bool _sawWindow, _waitingForStore;
    private HashSet<int>? _launchersBefore; // store launchers already running at the first look

    private bool IsHandOffLauncher(RunningProcess p) =>
        _o.HandOffLaunchers.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && !IsGameProcess(p);
    private List<string> _lastNames = [];

    public GameExitTracker(Game game, IProcessWatcher watcher, GameExitOptions options, ILogger log)
    {
        _game = game;
        _watcher = watcher;
        _o = options;
        _log = log;
        _folder = string.IsNullOrWhiteSpace(game.InstallDirectory) ? null : Normalize(game.InstallDirectory) + "\\";
        // A drive root would make every program on that drive "the game".
        if (_folder is { Length: <= 3 })
        {
            _log.Warn($"game: {game.Name} install folder {_folder} is a drive root; watching its executable name only");
            _folder = null;
        }
        _exeName = string.IsNullOrWhiteSpace(game.Executable) ? null : Path.GetFileNameWithoutExtension(game.Executable.Replace('/', '\\'));
        _ignored = new(options.IgnoredProcessNames, StringComparer.OrdinalIgnoreCase);
        _endNames = new(options.EndLingeringGames, StringComparer.OrdinalIgnoreCase);
        if (_folder is null && _exeName is null)
            _log.Warn($"game: {game.Name} has no install folder or executable; its end cannot be seen, only the start timeout applies");
    }

    public GameRunState State { get; private set; } = GameRunState.Starting;
    public GameEndReason Reason { get; private set; }

    /// <summary>When a process of the game was first and last seen (seconds since launch), or -1.</summary>
    public double FirstSeen { get; private set; } = -1;
    public double LastSeen { get; private set; } = -1;

    /// <summary>Time with the game's processes running, from first seen to last seen.</summary>
    public TimeSpan PlayTime => FirstSeen < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(LastSeen - FirstSeen);

    /// <summary>The game's processes in the last step.</summary>
    public IReadOnlyList<RunningProcess> Current { get; private set; } = [];

    /// <summary>The game's window or every one of its processes has gone: the end may be near, so look more often.</summary>
    public bool Ending => State != GameRunState.Ended && (_goneSince >= 0 || State == GameRunState.Lingering);

    /// <summary>Seconds until the next look: <see cref="GameExitOptions.EndingPollSeconds"/> while <see cref="Ending"/>.</summary>
    public double NextPollSeconds => Ending && _o.EndingPollSeconds > 0 ? Math.Min(_o.EndingPollSeconds, _o.PollSeconds) : _o.PollSeconds;

    public bool IsGameProcess(RunningProcess p)
    {
        if (_ignored.Contains(p.Name)) return false;
        if (_folder is not null && p.Path is { Length: > 0 } path)
            return Normalize(path).StartsWith(_folder, StringComparison.OrdinalIgnoreCase);
        // No folder, or Windows would not give the path: fall back to the executable's name.
        return _exeName is not null && string.Equals(p.Name, _exeName, StringComparison.OrdinalIgnoreCase);
    }

    public GameRunState Step(double now)
    {
        if (State == GameRunState.Ended) return State;
        var all = _watcher.List();
        _launchersBefore ??= [.. all.Where(IsHandOffLauncher).Select(p => p.Pid)];
        var mine = all.Where(IsGameProcess).ToList();
        Current = mine;
        if (mine.Count > 0) Seen(now, mine);
        else NotSeen(now);
        return State;
    }

    public void Cancel(double now)
    {
        if (State == GameRunState.Ended) return;
        End(now, GameEndReason.Cancelled, "tracking cancelled");
    }

    private void Seen(double now, List<RunningProcess> mine)
    {
        string names = Names(mine);
        if (State == GameRunState.Starting)
        {
            FirstSeen = now;
            State = GameRunState.Running;
            _log.Line($"game: {_game.Name} started {(int)now} s after launch: {names}");
        }
        else if (_goneSince >= 0)
        {
            _log.Line($"game: {_game.Name} is back after {(int)(now - _goneSince)} s (hand-off or restart): {names}");
        }
        foreach (var p in mine)
            if (_seenPids.Add(p.Pid)) _log.Line($"game: {_game.Name} process {p.Name} ({p.Pid}) {p.Path ?? "(path unknown)"}");
        _goneSince = -1;
        LastSeen = now;
        _lastNames = mine.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        bool window = false;
        foreach (var p in mine)
            if (_watcher.HasVisibleWindow(p.Pid)) { window = true; _hadWindow.Add(p.Pid); }
        if (window)
        {
            if (State == GameRunState.Lingering) _log.Line($"game: {_game.Name} opened another window; running normally");
            if (!_sawWindow) _windowSince = now;
            _sawWindow = true;
            _windowGoneAt = -1;
            State = GameRunState.Running;
            return;
        }
        // Never seen a window: still starting up. Leave it alone.
        if (!_sawWindow) return;

        if (_windowGoneAt < 0)
        {
            _windowGoneAt = now;
            _lastLingerLog = -100;
            State = GameRunState.Lingering;
            _log.Line($"game: {_game.Name} window closed; process still running: {names}");
        }
        double age = now - _windowGoneAt;
        if (age - _lastLingerLog >= 10.0)
        {
            _lastLingerLog = age;
            _log.Line($"game: {_game.Name} still running {(int)age} s after its window closed: {names}");
        }
        if (_o.EndLingeringAfterSeconds > 0 && age >= _o.EndLingeringAfterSeconds)
        {
            // Only a process whose own window has been seen: a launcher that closes its window while the
            // listed game is still loading had the game ended before it ever showed.
            foreach (var p in mine.Where(p => _endNames.Contains(p.Name) && _hadWindow.Contains(p.Pid) && _ended.Add(p.Pid)))
            {
                _log.Line($"game: EndLingeringGames: ending {p.Name} ({p.Pid}), {(int)age} s after its window closed");
                try
                {
                    _watcher.Kill(p.Pid);
                    _log.Line($"game: ended {p.Name} ({p.Pid})");
                }
                catch (Exception ex) { _log.Warn($"game: could not end {p.Name} ({p.Pid}): {ex.Message}"); }
            }
        }
        if (_o.LingerGiveUpSeconds > 0 && age >= _o.LingerGiveUpSeconds)
            End(now, GameEndReason.LingeredTooLong, $"window closed {(int)age} s ago and {names} still running (LingerGiveUpSeconds); treating it as ended");
    }

    private void NotSeen(double now)
    {
        if (State == GameRunState.Starting)
        {
            if (_o.StartTimeoutSeconds > 0 && now >= _o.StartTimeoutSeconds)
                End(now, GameEndReason.NeverStarted, $"no process of the game appeared within {(int)_o.StartTimeoutSeconds} s");
            return;
        }
        if (_goneSince < 0)
        {
            _goneSince = now;
            // It played with its window long enough: a real quit, so only a short settle. A
            // launcher or a restart at start-up comes sooner and keeps the full hand-off.
            double played = _sawWindow ? (LastSeen - _windowSince) : 0;
            bool launcher = _lastNames.Any(n => _o.LauncherNameParts.Any(part => n.Contains(part, StringComparison.OrdinalIgnoreCase)));
            bool quit = _o.SettleSeconds > 0 && _sawWindow && played >= _o.SettleAfterPlayingSeconds && !launcher;
            _waitFor = quit ? Math.Min(_o.SettleSeconds, _o.HandoffSeconds) : _o.HandoffSeconds;
            _log.Line(quit
                ? $"game: {_game.Name} no process running after {(int)played} s with its window; waiting {_waitFor:0.#} s in case it starts again (GameEndSettleSeconds)"
                : $"game: {_game.Name} no process running; waiting {_waitFor:0} s in case it hands over or restarts" +
                  (_o.SettleSeconds <= 0 ? " (GameEndSettleSeconds is off)" : launcher ? $" ({string.Join(", ", _lastNames)} looks like a launcher)" : _sawWindow ? $" (its window was up only {(int)played} s)" : " (it never showed a window)"));
        }
        if (now - _goneSince >= _waitFor && !_sawWindow && _o.StartTimeoutSeconds > 0 && now - _goneSince < _o.StartTimeoutSeconds
            && _watcher.List().FirstOrDefault(p => IsHandOffLauncher(p) && _launchersBefore?.Contains(p.Pid) != true) is { } store)
        {
            if (!_waitingForStore)
                _log.Line($"game: {_game.Name} handed over to {store.Name} ({store.Pid}), started after the launch; waiting up to {(int)_o.StartTimeoutSeconds} s for the game (HandOffLaunchers)");
            _waitingForStore = true;
            return;
        }
        if (now - _goneSince >= _waitFor)
            End(now, GameEndReason.Exited, $"finished{(_windowGoneAt >= 0 ? $" {(int)(LastSeen - _windowGoneAt)} s after its window closed" : "")}");
    }

    private void End(double now, GameEndReason reason, string why)
    {
        State = GameRunState.Ended;
        Reason = reason;
        _log.Line($"game: {_game.Name} ended ({reason}): {why}; played {PlayTime:hh\\:mm\\:ss}");
    }

    private static string Names(IEnumerable<RunningProcess> ps) => string.Join(", ", ps.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase));

    private static string Normalize(string path)
    {
        string p = path.Trim().Replace('/', '\\');
        while (p.EndsWith('\\')) p = p[..^1];
        return p;
    }
}
