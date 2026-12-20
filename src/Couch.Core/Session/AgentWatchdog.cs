namespace Couch.Core.Session;

/// <summary>What the shell's watchdog wants done now.</summary>
public enum WatchdogSignal
{
    Nothing,
    /// <summary>The agent has been gone long enough during couch mode: show the calm notice with Back to the desk.</summary>
    ShowNotice,
    /// <summary>The agent is back while the notice is up: take it away.</summary>
    CloseNotice,
}

/// <summary>
/// The shell's side of desk safety: the agent is what switches the
/// screens back, so if the link to it drops during couch mode for longer than
/// AgentLostNoticeSeconds (default 5 s; 0 = never), the shell offers Back to the desk, which
/// starts maru-agent's desk command itself (DeskArgs). Shown once per outage; taken away when the agent is back.
/// Pure: the shell feeds it the link's changes, what it last knew of couch mode, and the time.
/// </summary>
public sealed class AgentWatchdog(TimeSpan noticeAfter)
{
    private readonly object _gate = new();
    private bool _up, _everUp, _inCouch, _shown;
    private DateTime _downSince;

    public TimeSpan NoticeAfter => noticeAfter;

    /// <summary>True while the notice is up.</summary>
    public bool NoticeShown { get { lock (_gate) return _shown; } }

    /// <summary>Whether couch mode was on, as the agent last said (Status) or the shell saw (ShowYourself).</summary>
    public bool InCouch { get { lock (_gate) return _inCouch; } }

    public void CouchKnown(bool inCouch)
    {
        lock (_gate) _inCouch = inCouch;
    }

    public void LinkChanged(bool up, DateTime now)
    {
        lock (_gate)
        {
            if (up == _up) return;
            _up = up;
            if (up) _everUp = true;
            else _downSince = now;
        }
    }

    public WatchdogSignal Tick(DateTime now)
    {
        lock (_gate)
        {
            if (_up)
            {
                if (!_shown) return WatchdogSignal.Nothing;
                _shown = false;
                return WatchdogSignal.CloseNotice;
            }
            if (_shown || !_everUp || !_inCouch || noticeAfter <= TimeSpan.Zero) return WatchdogSignal.Nothing;
            if (now - _downSince < noticeAfter) return WatchdogSignal.Nothing;
            _shown = true;
            return WatchdogSignal.ShowNotice;
        }
    }

    /// <summary>
    /// maru-agent's arguments for Back to the desk: `desk`, the same leave as the tray's Desk mode
    /// (it also rolls back an entry left halfway, CouchSession.Leave), under the session lock. Not
    /// `fixdesk`, which at the desk would apply the last session's desk snapshot again. A test
    /// instance never acts for real (a desk simulation's dry run); otherwise live only when the
    /// agent that went away ran live.
    /// </summary>
    public static IReadOnlyList<string> DeskArgs(bool testInstance, bool agentWasLive) =>
        testInstance ? ["desk", DeskSimulation.Flag]
        : agentWasLive ? ["desk", "--live"]
        : ["desk"];
}
