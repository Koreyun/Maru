namespace Couch.Core.WebApps;

public enum WebAppPhase
{
    /// <summary>Not launched yet.</summary>
    Idle,
    /// <summary>Edge was started (or the app's minimised window restored); no window of it seen yet.</summary>
    Starting,
    /// <summary>The app's window is up.</summary>
    Running,
    /// <summary>Guide asked for Maru: the app is being closed or minimised.</summary>
    Returning,
    /// <summary>The run is over: the app closed by itself, was closed or minimised by Guide, or never started.</summary>
    Ended,
}

/// <summary>What the caller does next to the app's windows and processes.</summary>
public enum WebAppCommand
{
    None,
    /// <summary>Start Edge with the app's command line.</summary>
    Start,
    /// <summary>The app is still running (minimised earlier): restore its window and bring it to the front, never a second window.</summary>
    Restore,
    /// <summary>Ask the app's windows to close (WM_CLOSE): Edge saves and ends as when its X is clicked.</summary>
    Close,
    /// <summary>Minimise the app's windows; the app keeps running.</summary>
    Minimise,
    /// <summary>The app did not close within CloseGraceSeconds (a "Leave site?" question, say): end its processes, and only its.</summary>
    ForceClose,
    /// <summary>The run is over; the shell takes the TV back.</summary>
    Finish,
}

public sealed record WebAppSessionOptions
{
    /// <summary>How long a closed app may take to go before its processes are ended (a workaround, logged).</summary>
    public double CloseGraceSeconds { get; init; } = 5;

    /// <summary>Give up if no window of the app appears this long after the launch.</summary>
    public double StartTimeoutSeconds { get; init; } = 60;

    /// <summary>How long the app's window must stay gone before the run counts as over (the person closed the app).</summary>
    public double GoneSeconds { get; init; } = 1;

    /// <summary>How often WebAppRun looks at the app's processes.</summary>
    public double PollSeconds { get; init; } = 0.25;
}

/// <summary>
/// One web app's run from the tile press to Maru's return, as rules without Windows (WebAppRun in
/// the shell carries out its commands and feeds it what it sees). The game's hand-off is reused
/// as it is (GamePlayController, LaunchCover, the curtain); this adds what a game does not have:
/// an app already running (minimised by an earlier Guide) is restored instead of started twice,
/// and Guide ends the run on purpose: Close or Minimise (setting WebAppReturn). With Close the
/// run finishes as soon as the windows are asked to close (the shell is already back in front),
/// and the processes are ended if they are still there after CloseGraceSeconds.
/// B is never taken: it belongs to the app.
/// </summary>
public sealed class WebAppSession(WebAppSessionOptions? options = null)
{
    private readonly WebAppSessionOptions _o = options ?? new();
    private double _launchedAt = -1, _closedAt = -1, _goneSince = -1;
    private bool _seen, _forced;

    public WebAppPhase Phase { get; private set; } = WebAppPhase.Idle;

    /// <summary>What Guide chose, once it was pressed.</summary>
    public WebAppReturnMode? ReturnedBy { get; private set; }

    /// <summary>Why the run ended, for the log.</summary>
    public string Why { get; private set; } = "";

    /// <summary>The tile was pressed: start Edge, or restore the app that is still running.</summary>
    public WebAppCommand Launch(bool alreadyRunning, double now)
    {
        if (Phase != WebAppPhase.Idle) return WebAppCommand.None;
        Phase = WebAppPhase.Starting;
        _launchedAt = now;
        Why = alreadyRunning ? "already running: its window is brought back" : "started";
        return alreadyRunning ? WebAppCommand.Restore : WebAppCommand.Start;
    }

    /// <summary>A look at the app's processes: whether any is running and whether one has a window.</summary>
    public WebAppCommand Seen(bool running, bool hasWindow, double now)
    {
        switch (Phase)
        {
            case WebAppPhase.Starting:
                if (hasWindow)
                {
                    _seen = true;
                    Phase = WebAppPhase.Running;
                    return WebAppCommand.None;
                }
                if (now - _launchedAt >= _o.StartTimeoutSeconds) return End($"no window of the app appeared within {_o.StartTimeoutSeconds:0} s");
                return WebAppCommand.None;
            case WebAppPhase.Running:
                // Closed by the person inside the app (its own exit, Alt+F4): over, once it has
                // stayed gone for GoneSeconds (one look can fall between two windows).
                if (running && hasWindow) { _goneSince = -1; return WebAppCommand.None; }
                if (_goneSince < 0) _goneSince = now;
                return now - _goneSince >= _o.GoneSeconds ? End(running ? "its window closed" : "it closed by itself") : WebAppCommand.None;
            default:
                return WebAppCommand.None;
        }
    }

    /// <summary>Guide (or the quick menu chord) asked for Maru while the app runs.</summary>
    public WebAppCommand ReturnRequested(WebAppReturnMode mode, double now)
    {
        if (Phase is not (WebAppPhase.Starting or WebAppPhase.Running)) return WebAppCommand.None;
        Phase = WebAppPhase.Returning;
        ReturnedBy = mode;
        _closedAt = now;
        return mode == WebAppReturnMode.Minimise ? WebAppCommand.Minimise : WebAppCommand.Close;
    }

    /// <summary>The command for Guide was carried out: the run is over.</summary>
    public WebAppCommand Done()
    {
        if (Phase != WebAppPhase.Returning) return WebAppCommand.None;
        return End(ReturnedBy == WebAppReturnMode.Minimise ? "minimised by Guide; it keeps running" : "closed by Guide");
    }

    /// <summary>
    /// After a Close by Guide: whether the app's processes must be ended now (still running after
    /// CloseGraceSeconds). Asked by a background check once the run is over; true at most once.
    /// </summary>
    public bool MustForceClose(bool stillRunning, double now)
    {
        if (ReturnedBy != WebAppReturnMode.Close || _forced || !stillRunning || _closedAt < 0) return false;
        if (now - _closedAt < _o.CloseGraceSeconds) return false;
        _forced = true;
        return true;
    }

    /// <summary>Whether a window of the app was ever seen (a run that never showed one did not start).</summary>
    public bool Started => _seen;

    private WebAppCommand End(string why)
    {
        Phase = WebAppPhase.Ended;
        Why = why;
        return WebAppCommand.Finish;
    }
}
