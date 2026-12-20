namespace Couch.Core.Session;

/// <summary>
/// The shell's video player as the agent last heard (PlayerChanged): open now, or when it last
/// closed. The desk-return rule (keyboard or mouse with the couch controller off) never fires
/// while the player is open or soon after it closed: a film started from the TV remote has no
/// controller on, and a touch at the desk ended couch mode mid-film.
/// </summary>
public sealed class PlayerActivity
{
    private readonly object _gate = new();
    private bool _open;
    private DateTime _closedUtc = DateTime.MinValue;

    public bool IsOpen { get { lock (_gate) return _open; } }

    public void Changed(bool open, DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_open && !open) _closedUtc = nowUtc;
            _open = open;
        }
    }

    /// <summary>The shell went: whatever it played has stopped now.</summary>
    public void ShellGone(DateTime nowUtc) => Changed(false, nowUtc);

    /// <summary>Open, or closed less than <paramref name="grace"/> ago.</summary>
    public bool Holds(DateTime nowUtc, TimeSpan grace)
    {
        lock (_gate) return _open || nowUtc - _closedUtc < grace;
    }
}
