using Couch.Core.Input;

namespace Couch.Core.QuickMenu;

/// <summary>
/// When the agent reads the pad for the quick menu chord (A-17, agent idle cost). The chord only
/// does something in couch mode with a shell connected (the agent ignores it at the desk), so
/// that is the only time the pad is read about 30 times a second. At the desk, or with no
/// shell, nothing is read and the watcher only looks again every <see cref="IdleInterval"/>.
/// Couch mode starting wakes the watcher at once (the agent's Session.Started), so the chord
/// is ready as soon as couch mode is; leaving is noticed within one idle interval.
///
/// This does not change how picking up the pad wakes couch mode: that is the controller
/// watcher's job (ControllerWatcher, one XInput poll every 2 s), and it is untouched.
///
/// Pure: the caller sleeps for what <see cref="Step"/> returns and passes the time.
/// </summary>
public sealed class QuickMenuPoller(IGamepad pad, QuickMenuChord chord, Func<bool> shellConnected, Func<bool> inCouch,
    QuickMenuChord? desk = null, Func<bool>? deskSet = null)
{
    /// <summary>How long to wait before looking again while the chord cannot matter (no shell, or at the desk).</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>How many times the pad was read (tests count reads per minute).</summary>
    public long PadReads { get; private set; }

    /// <summary>The last step's reading asked for the desk (DeskButtons). Works without a shell too: it is a way out.</summary>
    public bool DeskAsked { get; private set; }

    /// <summary>Whether the last step read the pad (couch mode, shell connected).</summary>
    public bool Watching { get; private set; }

    /// <summary>
    /// One turn: reads the pad if the chord can matter now. Returns whether the chord fired and
    /// how long to wait before the next turn. A pad that throws is the caller's to log.
    /// </summary>
    public (bool Fired, TimeSpan Wait) Step(TimeSpan now)
    {
        DeskAsked = false;
        bool menu = shellConnected();
        if (!(menu || deskSet?.Invoke() == true) || !inCouch())
        {
            if (Watching) { chord.Reset(); desk?.Reset(); }
            Watching = false;
            return (false, IdleInterval);
        }
        if (!Watching) { chord.Reset(); desk?.Reset(); } // a chord already held when watching starts must be pressed again
        Watching = true;
        PadReads++;
        var state = pad.Read();
        bool fired = chord.Update(state, now) && menu;
        DeskAsked = desk?.Update(state, now) == true;
        return (fired, QuickMenuChord.PollInterval);
    }
}

/// <summary>
/// Whether the session is in couch mode, read from state.json only when the file changed
/// (its write time and size, <paramref name="stamp"/>), so asking twice a second costs one file
/// stamp and not a read and parse. A null stamp (no file) means not in couch mode.
/// </summary>
public sealed class CouchFlag(Func<(DateTime WriteUtc, long Length)?> stamp, Func<bool> load)
{
    private (DateTime, long)? _seen;
    private bool _couch;
    private volatile bool _known; // Invalidate comes from another thread

    /// <summary>How many times state.json was actually read (tests check the cache works).</summary>
    public long Loads { get; private set; }

    public bool InCouch()
    {
        var now = stamp();
        if (now is null) { _known = true; _seen = null; _couch = false; return false; }
        if (_known && _seen == now.Value) return _couch;
        _couch = load();
        Loads++;
        _seen = now.Value;
        _known = true;
        return _couch;
    }

    /// <summary>Forget what was read, so the next ask reads the file (couch mode just started).</summary>
    public void Invalidate() => _known = false;
}
