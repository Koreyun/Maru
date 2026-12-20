using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;

namespace Couch.Core.Ipc;

/// <summary>
/// What the agent does with a message from the shell. Leaving goes through the same
/// CouchSession.Leave as the tray's "Desk mode", so the session's ports decide whether it is a
/// dry run, and Leave's own lock and state check make a second press do nothing.
/// </summary>
public sealed class ShellRequests(CouchSession session, ILogger log, Func<IpcMessage, Task>? reply = null, Func<TimeSpan, Task>? delay = null,
    Couch.Core.Power.PowerControl? power = null, Action<string>? toggleMouseMode = null, Couch.Core.Audio.TvVolumeControl? tvVolume = null,
    Action<string>? toggleFpsCounter = null, Action<string>? updateFromCouch = null)
{
    /// <summary>
    /// A loading screen brought up for a game goes back to covering by itself this long after
    /// it came up, even if the shell never says it has stepped aside (it may have closed).
    /// </summary>
    public static readonly TimeSpan GameCoverReleaseAfter = TimeSpan.FromSeconds(15);

    private int _cover;
    private volatile string? _runningGame;
    private readonly object _gameGate = new();

    /// <summary>
    /// The game started from Maru that is running now (not a web app), as the shell last said, or
    /// null. Mouse mode's shortcut is not taken while one runs: View and a stick click are the game's.
    /// </summary>
    public string? RunningGame => _runningGame;

    private volatile string? _runningWebApp;

    /// <summary>
    /// The web app started from Maru that is running now (its app id, "youtube"), as the shell last
    /// said, or null. The controller is turned into keys only while one that wants it runs (Core AppKeys).
    /// </summary>
    public string? RunningWebApp => _runningWebApp;

    /// <summary>The shell went (closed or crashed): whatever it was running is no longer known.</summary>
    public void ShellGone()
    {
        if (Interlocked.Exchange(ref _runningGame, null) is { } was) log.Line($"shell: gone while {was} ran; no game is counted as running");
        if (Interlocked.Exchange(ref _runningWebApp, null) is { } app) log.Line($"shell: gone while the web app {app} ran; no web app is counted as running");
        if (session.Player.IsOpen) log.Line("shell: gone while the player was open; the player counts as closed now");
        session.Player.ShellGone(DateTime.UtcNow);
    }

    /// <summary>Handles one message. Leave takes several seconds: call it off the pipe's thread.</summary>
    public void Handle(IpcMessage message)
    {
        switch (message)
        {
            case UserChoseDesk:
                Leave("shell: the user chose Exit to desk");
                break;
            case UserChoseExit:
                Leave("shell: the user chose Exit");
                break;
            case UpdateFromCouch:
                if (updateFromCouch is null) log.Line("shell: Install and restart chosen on the TV, but this agent cannot apply updates; nothing done");
                else updateFromCouch("shell: Install and restart chosen on the TV");
                break;
            case GameStarted g:
                log.Line("shell: game started " + g.GameId);
                if (Couch.Core.WebApps.WebAppIds.AppId(g.GameId) is { } startedApp) lock (_gameGate) _runningWebApp = startedApp;
                else lock (_gameGate) _runningGame = g.GameId;
                break;
            case GameEnded g:
                log.Line("shell: game ended " + g.GameId);
                // By value: each message off the pipe has its own string, so a reference compare never matched.
                lock (_gameGate)
                {
                    if (string.Equals(_runningGame, g.GameId, StringComparison.Ordinal)) _runningGame = null;
                    if (string.Equals(_runningWebApp, Couch.Core.WebApps.WebAppIds.AppId(g.GameId), StringComparison.Ordinal)) _runningWebApp = null;
                }
                break;
            case PlayerChanged p:
                log.Line($"shell: the player {(p.Open ? "opened" : "closed")}");
                session.Player.Changed(p.Open, DateTime.UtcNow);
                break;
            case CoverForGame c:
                Cover(c);
                break;
            case ShellCrashed c:
                // Nothing to switch yet: the shell shows its crash screen (the person chooses), or it is
                // ending and the frontend watchers apply ShellExitRule once its process has gone.
                log.Warn($"shell: crashed{(c.Fatal ? " and is ending" : "; it shows its crash screen")}: {c.Summary} (report: {c.ReportFile ?? "none"})");
                break;
            case ToggleMouseMode m:
                if (toggleMouseMode is null) log.Line($"shell: mouse mode asked ({m.Why}), but this agent has no mouse mode; nothing done");
                else toggleMouseMode("shell: " + m.Why);
                break;
            case ToggleFpsCounter f:
                if (toggleFpsCounter is null) log.Line($"shell: FPS counter asked ({f.Why}), but this agent has no FPS counter; nothing done");
                else toggleFpsCounter("shell: " + f.Why);
                break;
            case PowerRequest p:
                Power(p);
                break;
            case TvVolumeRequest v:
                TvVolume(v);
                break;
            case ReleaseGameCover r:
                log.Line("shell: stepped aside for " + r.GameId);
                Interlocked.Increment(ref _cover);
                session.ReleaseGameCover();
                break;
            default:
                log.Line("shell: nothing to do for " + message.GetType().Name);
                break;
        }
    }

    private void Cover(CoverForGame c)
    {
        log.Line($"shell: asks for the loading screen before it steps aside for {c.GameId}");
        int id = Interlocked.Increment(ref _cover);
        bool shown = session.CoverForGame(c.Text, c.ArtFile, c.LogoFile);
        if (reply is not null) reply(new GameCovered(c.GameId, shown)).GetAwaiter().GetResult();
        if (!shown) return;
        // Never left up by a shell that went away: hand it back after a while.
        _ = (delay ?? Task.Delay)(GameCoverReleaseAfter).ContinueWith(_ =>
        {
            if (Volatile.Read(ref _cover) != id) return;
            log.Line($"shell: did not say it stepped aside for {c.GameId} in {GameCoverReleaseAfter.TotalSeconds:0} s; the loading screen covers by itself again");
            session.ReleaseGameCover();
        }, TaskScheduler.Default);
    }

    private void Power(PowerRequest p)
    {
        if (Couch.Core.Power.PowerActions.Parse(p.Action) is not { } action)
        {
            log.Warn($"shell: power: '{p.Action}' is not a power action this version knows; nothing done");
            return;
        }
        if (power is null)
        {
            log.Warn($"shell: power: {p.Action} asked ({p.Why}), but this agent has no power control; nothing done");
            return;
        }
        power.Run(action, "shell: " + p.Why);
    }

    private void TvVolume(TvVolumeRequest v)
    {
        if (Couch.Core.Audio.TvVolumeKeys.Parse(v.Key) is not { } key)
        {
            log.Warn($"shell: tv volume: '{v.Key}' is not a volume key this version knows; nothing done");
            return;
        }
        if (tvVolume is null)
        {
            log.Warn($"shell: tv volume {v.Key} asked ({v.Why}), but this agent has no TV volume; nothing done");
            return;
        }
        tvVolume.Press(key, "shell: " + v.Why);
    }

    private void Leave(string why)
    {
        session.StartRun();
        log.Line(why);
        if (!session.Leave(closeFrontend: true)) log.Line("shell: not in couch mode; nothing to leave");
    }
}
