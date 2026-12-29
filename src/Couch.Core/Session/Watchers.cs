using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Session;

public static class ControllerRules
{
    /// <summary>
    /// Test-Controller: is the couch controller connected? With a hardware ID, a present and
    /// working HID device must match it (a virtual VR/streaming pad does not count); without
    /// one, any controller counts.
    /// </summary>
    public static bool CouchControllerOn(CouchSettings s, IController c) =>
        s.ControllerHardwareId.Length > 0
            ? c.HidDevicePresent(s.ControllerHardwareId)
            : c.ConnectedMask() != 0;

    /// <summary>
    /// Get-IdleThreshold: CouchIdleSeconds, or with 0 the screen-off time minus 5 s (at least 60),
    /// or 300 if that cannot be read.
    /// </summary>
    public static int IdleThreshold(CouchSettings s, IIdle idle)
    {
        if (s.CouchIdleSeconds > 0) return s.CouchIdleSeconds;
        try
        {
            int? sec = idle.ScreenOffSeconds();
            if (sec is > 0) return Math.Max(60, sec.Value - 5);
        }
        catch { }
        return 300;
    }
}

/// <summary>
/// Watch-Controller: the background loop for a PC that stays on. One XInput poll every 2 s
/// (every 1 s in couch mode). Step() is one turn of the loop, so tests drive it directly.
/// </summary>
public sealed class ControllerWatcher
{
    private readonly CouchSettings _s;
    private readonly SessionPorts _p;
    private readonly CouchSession _session;
    private readonly ILogger _log;
    private readonly Couch.Core.Setup.SetupGate _setup;

    private int _prevMask;
    private int _prevIdle;
    private bool _frontendSeen;
    private int _missing;
    private bool _wasCouch;
    private long _couchSince; // the session last seen (CouchSinceTicks)
    private DateTime _lastPnpCheck = DateTime.MinValue;

    /// <summary>How long the buttons are held at the desk to start couch mode (CouchChord, CouchButtons).</summary>
    public static readonly TimeSpan ChordHold = TimeSpan.FromSeconds(2);

    /// <summary>How often the buttons are read at the desk while a controller is on.</summary>
    public static readonly TimeSpan ChordPoll = TimeSpan.FromMilliseconds(200);

    /// <summary>The same when the Xbox button alone is chosen: a press of it is short.</summary>
    public static readonly TimeSpan GuidePoll = TimeSpan.FromMilliseconds(50);

    private readonly Couch.Core.Input.IGamepad? _pad;
    private readonly Couch.Core.QuickMenu.QuickMenuChord _chord;

    private Couch.Core.Input.GamepadButtons Buttons => Couch.Core.Input.PadCombo.ForCouch(_s);
    private bool _chordWatched;

    /// <param name="setup">Until setup is done, a controller never starts couch mode (FirstRun, A-13).</param>
    /// <param name="pad">The controllers' buttons, for the chord that starts couch mode; null: no chord.</param>
    public ControllerWatcher(CouchSettings settings, SessionPorts ports, CouchSession session, ILogger log, Couch.Core.Setup.SetupGate? setup = null,
        Couch.Core.Input.IGamepad? pad = null)
    {
        _pad = pad;
        _chord = new(ChordHold, () => Buttons);
        _s = settings;
        _setup = setup ?? Couch.Core.Setup.SetupGate.Open;
        _p = ports;
        _session = session;
        _log = log;
        _log.Line($"watch: started, desk counts as idle after {Threshold} s without keyboard/mouse");
        _prevMask = ports.Controller.ConnectedMask();
        _prevIdle = ports.Idle.IdleSeconds();
    }

    /// <summary>
    /// The idle threshold, worked out again when CouchIdleSeconds changes (live settings);
    /// otherwise once, as the prototype did when the watcher started.
    /// </summary>
    public int Threshold
    {
        get
        {
            int setting = _s.CouchIdleSeconds;
            if (setting != _thresholdFor)
            {
                _threshold = ControllerRules.IdleThreshold(_s, _p.Idle);
                _thresholdFor = setting;
            }
            return _threshold;
        }
    }

    private int _threshold, _thresholdFor = int.MinValue;

    public bool InCouch => _wasCouch;

    /// <summary>The "held for the player" line was logged (once per hold; cleared when the hold ends).</summary>
    private bool _heldForPlayer;

    public void Run(CancellationToken stop)
    {
        try { Loop(stop); }
        finally { KeepScreenOn(false); }
    }

    private bool _keptOn;

    /// <summary>
    /// Couch mode: Windows does not turn the TV's signal off. After 10 minutes of a paused YouTube it
    /// did (2026-12-29); on waking, the desk's monitors came on instead of the TV, and Windows refused
    /// the TV from then on. Maru's screensaver dims, and turns the TV off, by its own settings.
    /// </summary>
    private void KeepScreenOn(bool couch)
    {
        bool on = couch && _s.KeepTvSignalInCouchMode;
        if (on == _keptOn) return;
        _keptOn = on; // said once, also when Windows refuses
        try
        {
            _p.ScreenAwake.Hold(on);
            _log.Line(on ? "watch: couch mode: Windows is asked not to turn the screen off (KeepTvSignalInCouchMode)"
                : "watch: Windows may turn the screens off again");
        }
        catch (Exception ex) { _log.Warn("watch: Windows' screen-off time could not be changed: " + ex.Message); }
    }

    private void Loop(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                bool chord = Pause(TimeSpan.FromSeconds(_wasCouch ? 1 : 2), !_wasCouch && _prevMask != 0);
                if (stop.IsCancellationRequested) break;
                if (chord) EnterFromChord();
                else Step();
            }
            catch (Exception ex) { _log.Warn("watch: error, carrying on: " + ex.Message); }
        }
    }

    /// <summary>
    /// Waits this long. With a controller on at the desk its buttons are read meanwhile, and holding
    /// the chosen ones ends the wait: true. With none, or the setting off, nothing is read.
    /// </summary>
    private bool Pause(TimeSpan length, bool controllerOn)
    {
        if (_pad is null || Buttons == Couch.Core.Input.GamepadButtons.None || !controllerOn)
        {
            _chordWatched = false;
            _p.Clock.Sleep(length);
            return false;
        }
        // Buttons already held when the watching starts (the quick menu's chord on the way out) wait for a fresh press.
        if (!_chordWatched) _chord.Reset();
        _chordWatched = true;
        for (var end = _p.Clock.UtcNow + length; _p.Clock.UtcNow < end;)
        {
            _p.Clock.Sleep(Buttons == Couch.Core.Input.GamepadButtons.Guide ? GuidePoll : ChordPoll);
            if (_chord.Update(_pad.Read(), TimeSpan.FromTicks(_p.Clock.UtcNow.Ticks))) return true;
        }
        return false;
    }

    /// <summary>
    /// The buttons held at the desk: couch mode, however recently the keyboard or mouse was used. The
    /// 20-second rule guards against a controller that only connects; this is asked for.
    /// </summary>
    private void EnterFromChord()
    {
        var state = _session.State.Load();
        if (state.Couch || state.Entering) return; // started another way meanwhile
        string held = Buttons == Couch.Core.Input.GamepadButtons.Guide ? "watch: the Xbox button pressed"
            : $"watch: {Couch.Core.Input.PadCombo.Show(Buttons)} held {ChordHold.TotalSeconds:0} s";
        if (!ControllerRules.CouchControllerOn(_s, _p.Controller))
        {
            _log.Line(held + ", but the couch controller is not on - ignored");
            return;
        }
        if (!_setup.Allows("watch", _log, "ignoring the buttons")) return;
        int idle = _p.Idle.IdleSeconds();
        _log.Line($"{held} (desk idle {idle} s) -> couch");
        // Taken in before entering, as when a controller appears (Step).
        _prevMask = _p.Controller.ConnectedMask();
        _prevIdle = idle;
        _session.Enter();
    }

    public void Step()
    {
        int mask = _p.Controller.ConnectedMask();
        int idle = _p.Idle.IdleSeconds();
        var state = _session.State.Load();
        bool couch = state.Couch;
        // A new session (even one started straight after the last, without a desk poll between):
        // what was seen of the old one's frontend says nothing about this one's.
        if (couch && (!_wasCouch || state.CouchSinceTicks != _couchSince)) { _frontendSeen = false; _missing = 0; }
        _couchSince = state.CouchSinceTicks;
        _wasCouch = couch;
        KeepScreenOn(couch);

        if (!couch)
        {
            int appeared = mask & ~_prevMask;
            if (appeared != 0)
            {
                // A controller just appeared. Was it ours, and was the desk idle before it did?
                int idleBefore = _prevIdle;
                bool ours = false;
                // Buttons held since it was switched on count from here.
                if (!_chordWatched)
                {
                    _chord.JustSwitchedOn(TimeSpan.FromTicks(_p.Clock.UtcNow.Ticks));
                    _chordWatched = true;
                }
                for (int i = 0; i < 3 && !ours; i++)
                {
                    if (Pause(TimeSpan.FromSeconds(2), controllerOn: true))
                    {
                        _prevMask = mask;
                        _prevIdle = idle;
                        EnterFromChord();
                        return;
                    }
                    ours = ControllerRules.CouchControllerOn(_s, _p.Controller);
                }
                if (!ours) _log.Line("watch: a controller appeared but it is not the couch controller");
                else if (idleBefore < Threshold) _log.Line($"watch: controller on, desk in use (idle {idleBefore} s) - ignored{(Buttons == Couch.Core.Input.GamepadButtons.None ? "" : $"; {Couch.Core.Input.PadCombo.Show(Buttons)}{(Buttons == Couch.Core.Input.GamepadButtons.Guide ? "" : " held")} starts couch mode")}");
                else if (_setup.Allows("watch", _log, "ignoring the controller"))
                {
                    _log.Line($"watch: controller on, desk idle {idleBefore} s -> couch");
                    // Taken in before entering: an Enter that fails throws out of this turn, and the same
                    // controller, seen as new again every turn, switched the screens back and forth for ever.
                    _prevMask = mask;
                    _prevIdle = idle;
                    _session.Enter();
                }
                mask = _p.Controller.ConnectedMask();
            }
        }
        else
        {
            // The TV was sent to standby in couch mode (Power, the screensaver): a controller
            // switched on again (they switch themselves off while the TV is dark) wakes it.
            if ((mask & ~_prevMask) != 0 && _session.TvSleep.TryWake(_p.Clock.UtcNow))
            {
                _log.Line($"watch: before: TV in standby ({_session.TvSleep.Why}); a controller was switched on -> waking the TV and showing the PC");
                if (_s.TvControl)
                {
                    try { _p.Tv.WakeAndShowPc(); _log.Line("watch: after: the TV's wake sent"); }
                    catch (Exception ex) { _log.Warn("watch: the TV's wake failed: " + ex.Message); }
                }
                else _log.Line("watch: TV control is off (TvControl); nothing sent");
            }
            if (!string.Equals(_s.Frontend, "none", StringComparison.OrdinalIgnoreCase) && _s.RestoreDeskWhenFrontendCloses)
            {
                // Track the process, not the window: two misses in a row = closed.
                if (_p.Frontend.IsOpen()) { _frontendSeen = true; _missing = 0; }
                else if (_frontendSeen) _missing++;
                if (_missing >= 2 && _session.RestartCrashedShell("watch"))
                {
                    // The shell crashed and was started again (ShellRestartsAfterCrash): the session goes on.
                    _frontendSeen = false;
                    _missing = 0;
                }
                else if (_missing >= 2)
                {
                    _log.Line("watch: frontend closed -> desk");
                    _session.Leave(false, onlyIfCouchSince: state.CouchSinceTicks);
                    _prevMask = mask;
                    _prevIdle = idle;
                    return;
                }
            }
            // Keyboard/mouse in use while the couch controller is off = you are back at the desk.
            var now = _p.Clock.UtcNow;
            if (_heldForPlayer && !_session.Player.Holds(now, TimeSpan.FromSeconds(_s.DeskReturnGraceSeconds))) _heldForPlayer = false;
            double sinceStart = (now.Ticks - _session.State.Load().CouchSinceTicks) / (double)TimeSpan.TicksPerSecond;
            if (sinceStart >= _s.DeskReturnGraceSeconds && idle < 4 && (now - _lastPnpCheck).TotalSeconds >= 10)
            {
                _lastPnpCheck = now;
                if (!ControllerRules.CouchControllerOn(_s, _p.Controller))
                {
                    // A film from the TV remote has no controller on: never while the player is open, nor
                    // within DeskReturnGraceSeconds after it closed.
                    if (_session.Player.Holds(now, TimeSpan.FromSeconds(_s.DeskReturnGraceSeconds)))
                    {
                        if (!_heldForPlayer)
                            _log.Line($"watch: keyboard/mouse used, controller off, but the player is {(_session.Player.IsOpen ? "open" : "only just closed")}; staying in couch mode");
                        _heldForPlayer = true;
                    }
                    else
                    {
                        _log.Line("watch: keyboard/mouse used, controller off -> desk");
                        _session.Leave(true, onlyIfCouchSince: state.CouchSinceTicks);
                    }
                }
            }
        }
        _prevMask = mask;
        _prevIdle = idle;
    }
}

/// <summary>
/// Watch-Frontend: after a manual or resume entry, waits for the frontend to close and goes
/// back to the desk. Stops if a newer run took over (a different RunId in state.json).
/// </summary>
public sealed class FrontendWatcher(CouchSettings s, SessionPorts p, CouchSession session, ILogger log)
{
    public void Run(string runId, CancellationToken stop = default)
    {
        if (!s.RestoreDeskWhenFrontendCloses || string.Equals(s.Frontend, "none", StringComparison.OrdinalIgnoreCase)) return;
        var deadline = p.Clock.UtcNow.AddSeconds(90);
        while (!p.Frontend.IsOpen())
        {
            if (stop.IsCancellationRequested) return;
            // A newer run (the desk was chosen meanwhile): this session is over, nothing to wait for.
            if (session.State.Load().RunId != runId) return;
            if (p.Clock.UtcNow > deadline)
            {
                log.Line("frontend never appeared; staying in couch mode until next desk wake");
                return;
            }
            p.Clock.Sleep(TimeSpan.FromSeconds(2));
        }
        log.Line($"watching {s.Frontend} frontend");
        long since = session.State.Load().CouchSinceTicks;
        while (true)
        {
            int missing = 0;
            while (missing < 4)
            {
                if (stop.IsCancellationRequested) return;
                p.Clock.Sleep(TimeSpan.FromSeconds(3));
                if (session.State.Load().RunId != runId) return;
                if (p.Frontend.IsOpen()) missing = 0; else missing++;
            }
            if (session.State.Load().RunId != runId) return;
            // A crashed shell is started again (ShellRestartsAfterCrash); then keep watching it.
            if (session.RestartCrashedShell("frontend watcher")) continue;
            log.Line("frontend closed -> desk");
            session.Leave(false, onlyIfCouchSince: since);
            return;
        }
    }
}

/// <summary>
/// Auto mode, run on resume from sleep: couch if the controller is there, otherwise desk.
/// (This PC never sleeps, but the rule is part of the prototype, so it is ported too.)
/// </summary>
public sealed class ResumeRule(CouchSettings s, SessionPorts p, CouchSession session, ILogger log, Couch.Core.Setup.SetupGate? setup = null)
{
    /// <summary>Two resume events can fire for one wake; only the first within 20 s counts.</summary>
    public bool IsDuplicate()
    {
        long now = p.Clock.UtcNow.Ticks;
        long last = session.State.Load().LastRunTicks;
        return now - last < TimeSpan.FromSeconds(20).Ticks && now >= last;
    }

    /// <summary>Returns true if it entered couch mode.</summary>
    public bool Run()
    {
        if (!(setup ?? Couch.Core.Setup.SetupGate.Open).Allows("resume", log, "staying at the desk")) return false;
        // Give Bluetooth a moment to settle, then require two positive checks in a row so a
        // stale "still connected" from before sleep does not count.
        bool controller = false;
        int hits = 0;
        p.Clock.Sleep(TimeSpan.FromSeconds(3));
        var deadline = p.Clock.UtcNow.AddSeconds(s.ControllerWaitSeconds);
        while (p.Clock.UtcNow < deadline)
        {
            if (ControllerRules.CouchControllerOn(s, p.Controller)) hits++; else hits = 0;
            if (hits >= 2) { controller = true; break; }
            p.Clock.Sleep(TimeSpan.FromSeconds(2));
        }
        if (controller)
        {
            log.Line("controller detected -> couch");
            session.Enter();
            return true;
        }
        log.Line("no controller -> desk");
        session.Leave(true);
        return false;
    }
}
