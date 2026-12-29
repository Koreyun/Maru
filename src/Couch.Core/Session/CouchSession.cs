using Couch.Core.IO;
using Couch.Core.Support;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Serilog;

namespace Couch.Core.Session;

/// <summary>Everything a session needs, in one place so the agent wires it once.</summary>
public sealed record SessionPorts(
    IDisplays Displays,
    IDisplaySteps DisplaySteps,
    IHdr Hdr,
    IAudio Audio,
    ITv Tv,
    IController Controller,
    IIdle Idle,
    IDesktop Desktop,
    IFrontend Frontend,
    ICurtain Curtain,
    IClock Clock,
    ISessionLock Lock,
    IFileSystem Files)
{
    /// <summary>The TV's modes, for matching its refresh rate to a film (P8). None unless the agent
    /// wires the real one.</summary>
    public Couch.Core.Displays.IDisplayModes DisplayModes { get; init; } = Couch.Core.Displays.NoDisplayModes.Instance;

    /// <summary>The TV's mode and HDR, for a title's own picture. None unless the agent wires the
    /// real one.</summary>
    public Couch.Core.Displays.ITvPicture TvPicture { get; init; } = Couch.Core.Displays.NoTvPicture.Instance;

    /// <summary>Notification banners (CouchQuiet). None unless the agent wires the real one.</summary>
    public IDoNotDisturb DoNotDisturb { get; init; } = NoQuiet.Instance;

    /// <summary>Windows Update's active hours (CouchQuiet). None unless the agent wires the real
    /// one.</summary>
    public IUpdateRestarts UpdateRestarts { get; init; } = NoQuiet.Instance;

    /// <summary>Other programs' taskbar flashes (CouchQuiet). None unless the agent wires the real
    /// one.</summary>
    public ITaskbarFlashes Flashes { get; init; } = NoQuiet.Instance;

    /// <summary>Windows' Auto HDR (CouchQuiet). None unless the agent wires the real one.</summary>
    public IAutoHdr AutoHdr { get; init; } = NoQuiet.Instance;

    /// <summary>Windows' screen-off time, held off in couch mode (ControllerWatcher). None unless the
    /// agent wires the real one.</summary>
    public IScreenAwake ScreenAwake { get; init; } = NoQuiet.Instance;

    /// <summary>Sleep, shut down and restart (Couch.Core.Power.PowerControl). None unless the agent
    /// wires the real one.</summary>
    public IPower Power { get; init; } = NoQuiet.Instance;

    /// <summary>The desktop's icons. None unless the agent wires the real ones.</summary>
    public Couch.Core.Desktop.IDesktopIcons DesktopIcons { get; init; } = Couch.Core.Desktop.NoDesktopIcons.Instance;

    /// <summary>Who answers "Can you see this?" on a new TV (PictureCheck); null: nobody can, so it is never asked.</summary>
    public IPictureAnswer? PictureAnswer { get; init; }

    /// <summary>The TV's own volume keys. None unless the agent wires the TV driver.</summary>
    public Couch.Core.Audio.ITvVolume TvVolume { get; init; } = Couch.Core.Audio.NoTvVolume.Instance;
}

/// <summary>
/// Entering and leaving couch mode: Enter-Couch and Leave-Couch from prototype/CouchMode.ps1,
/// in the same order, with the same waits and the same log lines. Both run under the session
/// lock and decide from state.json, so two callers (the controller watcher and the frontend
/// watcher, say) can never enter or leave twice.
/// </summary>
public sealed class CouchSession
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(60);

    private readonly CouchSettings _s;
    private readonly SessionPorts _p;
    private readonly SessionFiles _files;
    private readonly IStateStore _state;
    private readonly ILogger _log;
    private readonly AudioSwitcher _audio;
    private readonly Couch.Core.Desktop.IconKeeper _icons;
    private readonly PictureCheck _picture;

    public CouchSession(CouchSettings settings, SessionPorts ports, SessionFiles files, IStateStore state, ILogger log)
    {
        _s = settings;
        _p = ports;
        _files = files;
        _state = state;
        _log = log;
        _audio = new AudioSwitcher(ports.Audio, ports.Clock, log);
        Quiet = new CouchQuiet(settings, ports, log);
        Displays = new DisplaySwitcher(settings, ports.Displays, ports.DisplaySteps, ports.Files, files, ports.Clock, log)
        {
            GiveUp = () => _deskWanted,
            WaitsForTv = () => { EnterWaits = true; if (_s.ShowSplash) { _waitWords = true; _p.Curtain.Ask("Waiting for the TV", ""); } },
        };
        _icons = new Couch.Core.Desktop.IconKeeper(ports.DesktopIcons, ports.Files, files.Icons, log);
        _picture = new PictureCheck(ports.Files, files.TvsSeen, ports.Curtain, ports.Clock, log);
        // Restores only (the shell's player makes the switch): no couch-mode condition on the way out.
        RefreshRate = new Couch.Core.Displays.RefreshRateSwitcher(() => _s, () => _p.DisplayModes, () => _state.Load().Couch, ports.Files, () => files.RefreshRate, log);
        // Likewise restores only (the shell applies a title's profile): no couch-mode condition on
        // the way out.
        TitleProfile = new Couch.Core.Profiles.TitleProfileSwitcher(() => _s, () => _p.TvPicture, () => _p.Audio, () => _state.Load().Couch, ports.Files, () => files.TitleProfile, log);
    }

    /// <summary>The TV's picture and the sound from before a title's own profile, put back on leaving
    /// and in a rollback (title-profile.json).</summary>
    public Couch.Core.Profiles.TitleProfileSwitcher TitleProfile { get; }

    /// <summary>The TV sent to standby during couch mode (Power, the screensaver): a controller
    /// switched on wakes it (ControllerWatcher).</summary>
    public Couch.Core.Power.TvSleepState TvSleep { get; } = new();

    /// <summary>The TV's refresh rate, put back on leaving and in a rollback if a film had switched
    /// it (refresh-rate.json).</summary>
    public Couch.Core.Displays.RefreshRateSwitcher RefreshRate { get; }

    public DisplaySwitcher Displays { get; }

    /// <summary>Notifications, update restarts and taskbar flashes while couch mode runs.</summary>
    public CouchQuiet Quiet { get; }

    public IStateStore State => _state;

    /// <summary>
    /// Couch mode has just started: the frontend is open (or starting) and the loading screen
    /// still covers the TV. The agent sends ShowYourself to a connected shell here. Raised on
    /// the thread that entered (the controller watcher, the tray or a command), under the
    /// session lock, so handlers must be quick.
    /// </summary>
    public event Action? Started;

    /// <summary>
    /// Couch mode has just ended (Leave, also when the desk is put back at a start): the desk is
    /// back and the state says desk. Raised on the leaving thread, under the session lock: quick handlers.
    /// </summary>
    public event Action? Left;

    /// <summary>Nobody answered "Can you see this?" on a new TV, and the desk is back: the tray says why.</summary>
    public event Action? NobodyAnswered;

    // An Enter that waits for a slow TV, or for an answer on a new one, and the desk asked for meanwhile.
    private volatile bool _entering, _deskWanted;
    private bool _waitWords;

    /// <summary>Entering couch mode stands still: a slow TV is waited for, or a question is on the TV.</summary>
    public bool EnterWaits { get; private set; }

    /// <summary>The desk is wanted while couch mode is still being entered: its waits end, and it goes back by itself. False when nothing is being entered.</summary>
    public bool StopEntering()
    {
        if (!_entering) return false;
        _deskWanted = true;
        return true;
    }

    /// <summary>The shell's video player, as it last said (PlayerChanged); the desk-return rule waits
    /// for it.</summary>
    public PlayerActivity Player { get; } = new();

    private void Sleep(int ms) => _p.Clock.Sleep(TimeSpan.FromMilliseconds(ms));

    private int _entersWaiting;

    /// <summary>
    /// Couch mode is asked for again while a leave runs (Return home, then at once another pick in
    /// Ondol): the leave cuts its own waits short (the windows' recheck, its last settles), so the
    /// new session starts seconds sooner. Nothing on the screens or the sound is skipped.
    /// </summary>
    private bool EnterWaiting => Volatile.Read(ref _entersWaiting) > 0;

    /// <summary>Sleeps, but stops at once when couch mode is asked for again. True when it slept the
    /// whole time.</summary>
    private bool SleepUnlessEnterWaits(int ms)
    {
        for (int left = ms; left > 0; left -= 100)
        {
            if (EnterWaiting) return false;
            Sleep(Math.Min(100, left));
        }
        return !EnterWaiting;
    }

    /// <summary>When the last leave skipped its windows' recheck (couch mode asked again); the next
    /// Enter keeps that leave's list.</summary>
    private DateTime? _recheckSkippedUtc;

    /// <summary>How soon after a leave that skipped the recheck its window list stands for the
    /// desk.</summary>
    public static readonly TimeSpan ReuseWindowsAfterSkip = TimeSpan.FromSeconds(30);

    private bool FrontendNone => string.Equals(_s.Frontend, "none", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Enter-Couch. Returns true if this call did the switch (false if already in couch mode).
    /// Desk safety: before the first change the state says
    /// "entering", and each step is saved as it starts (EnterStep). If a step throws, every step
    /// begun is undone in reverse order (logged), the state goes back to desk, and the exception
    /// goes on to the caller. A crash or kill in the middle is undone on the next start
    /// (RecoveryRule, RollBackEntry).
    /// </summary>
    public bool Enter()
    {
        TvSleep.Forget(); // entering wakes the TV itself
        // A leave still running sees this ask waiting and cuts its own waits short (EnterWaiting).
        Interlocked.Increment(ref _entersWaiting);
        IDisposable held;
        try { held = _p.Lock.Acquire(LockTimeout); }
        finally { Interlocked.Decrement(ref _entersWaiting); }
        using var _ = held;
        bool entered = false, began = false, heldFrontend = false;
        CouchState? s = null;
        try
        {
            _deskWanted = _waitWords = false;
            _entering = true;
            s = _state.Load();
            if (!s.Couch && s.Entering)
            {
                // An earlier entry was left halfway (its agent died and nothing rolled it back).
                // Starting over would forget its steps, and save the window positions and the
                // animation value again from the half-switched desk; undo it first, as Leave does.
                RollBack(s, "an earlier entry was left halfway; undoing it before entering again");
                s = _state.Load();
            }
            if (!s.Couch)
            {
                BeginEntering(s);
                began = true;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                bool overlap = _s.ShowSplash && _s.CurtainOverlapsEnter;
                _p.Desktop.WakeDisplay();
                // Wake the TV and put it on the PC's input (in the background; takes a few seconds).
                if (_s.TvControl) { Mark(s, EnterStep.Tv); _p.Tv.WakeAndShowPc(); }
                if (_s.ShowSplash)
                {
                    Mark(s, EnterStep.LoadingScreen);
                    if (overlap) _p.Curtain.Begin(_s.SplashStartText); else _p.Curtain.Show(_s.SplashStartText);
                }
                // The shell loads while the screens switch, its window held until they have.
                if (_s.ShellStartsDuringSwitch && !FrontendNone && _p.Frontend.CanStartHeld && !_p.Frontend.IsOpen())
                {
                    Mark(s, EnterStep.Frontend);
                    _log.Line(_p.Frontend.StartHeld() + "; its window waits for the screens (ShellStartsDuringSwitch)");
                    heldFrontend = true;
                }
                // Remember the desk's sound devices before the displays change (Windows moves them
                // to the TV by itself once it is a display), also with no couch device set: then
                // Windows' own move is all that happens, and leaving still puts the desk's back.
                _audio.RememberDesk(s, _s);
                Mark(s, EnterStep.DeskSound);
                if (_s.RestoreWindowPositions && _recheckSkippedUtc is { } skipped && _p.Clock.UtcNow - skipped < ReuseWindowsAfterSkip
                    && _p.Files.FileExists(_files.Windows))
                {
                    // Back moments after a leave that skipped its recheck: the desk is that leave's list,
                    // not what the screen shows now (a window may have shrunk late since).
                    _log.Line("windows: couch mode again right after leaving; keeping the list the leave just put back");
                    _recheckSkippedUtc = null;
                    Mark(s, EnterStep.Windows);
                }
                else if (_s.RestoreWindowPositions)
                {
                    try
                    {
                        // An earlier session's list goes first: if this capture fails, Leave
                        // would otherwise move windows to where they stood back then.
                        if (_p.Files.FileExists(_files.Windows)) _p.Files.Delete(_files.Windows);
                        var saved = _p.Desktop.SaveWindows();
                        _p.Files.CreateDirectory(_files.Directory);
                        _p.Files.WriteAllText(_files.Windows, string.Join("\r\n", saved));
                        _log.Line($"windows: remembered {saved.Count} window positions");
                        Mark(s, EnterStep.Windows);
                    }
                    catch (Exception ex) when (ex is not CrashTestException) { _log.Line("windows: could not remember positions: " + ex.Message); }
                }
                else if (_p.Files.FileExists(_files.Windows))
                {
                    // RestoreWindowPositions is off now; switched on during this session, leaving would
                    // move the windows to an earlier session's places.
                    try { _p.Files.Delete(_files.Windows); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Line("windows: could not remove an earlier session's list: " + ex.Message); }
                }
                RememberIcons(s);
                long remembered = timer.ElapsedMilliseconds;
                if (overlap) _p.Curtain.WaitShown(); // the screens change only under the loading screen
                long covered = timer.ElapsedMilliseconds;
                Mark(s, EnterStep.Displays);
                Displays.SetCouchDisplay(s);
                if (Displays.TvMissing && _s.StayAtDeskWhenTvMissing)
                {
                    // Nothing on the TV to show: opening full screen on the desk's monitors, with the
                    // animations off and the sound moved, is not couch mode.
                    // What was begun is undone; the curtain goes in the finally.
                    _log.Warn("couch: the TV did not come on as a display; staying at the desk (StayAtDeskWhenTvMissing)");
                    RollBack(s, "the TV did not come on as a display");
                    return false;
                }
                EnterWaits = false;
                if (_waitWords) { _waitWords = false; _p.Curtain.Ask(_s.SplashStartText, ""); }
                if (!PictureSeen(s))
                {
                    RollBack(s, "nobody confirmed the picture on the TV");
                    NobodyAnswered?.Invoke();
                    return false;
                }
                if (heldFrontend) _p.Frontend.ScreensReady();
                _log.Line($"couch: timings: desk remembered at {remembered} ms, loading screen up at {covered} ms, screens switched at {timer.ElapsedMilliseconds} ms" +
                          (overlap ? " (CurtainOverlapsEnter)" : ""));
                _state.Save(s); // SetCouchDisplay may have put the Win+P preset in the state
                // Before the window shows: with animations on, its first show plays Windows' zoom on the TV.
                if (_s.DisableWindowAnimationsInCouchMode)
                {
                    // Saved before it is switched off, so a crash right after still puts it back.
                    s.SavedMinAnimate = _p.Desktop.GetMinAnimate();
                    Mark(s, EnterStep.Animations);
                    _p.Desktop.SetMinAnimate(0);
                }
                Mark(s, EnterStep.Couch);
                s.Couch = true;
                s.CouchSinceTicks = _p.Clock.UtcNow.Ticks;
                _state.Save(s);
                entered = true;
                // Still under the loading screen: the TV's one blank for the rate films fit, instead of one per film.
                try { RefreshRate.UseFilmFriendlyRate(); }
                catch (Exception ex) when (ex is not CrashTestException) { _log.Warn($"refresh rate: couch mode: {ex.Message}; the TV keeps its rate"); }
            }

            if (!heldFrontend && StartFrontend() && entered) Mark(s, EnterStep.Frontend);

            if (entered)
            {
                // Hand-off (curtain -> frontend): a Couch shell that is already running is told
                // to come forward now, while the loading screen still covers everything, so
                // the window the cover waits for is the shell and the desktop never shows.
                // Only when this call switched to the TV: a second Enter during a game must
                // never pull the shell over the game.
                Started?.Invoke();
                // The quiet steps come after the window is told to show: nobody sees them, and they
                // took about a second on the TV (the notification service's restart alone 300 ms)
                // that the shell's window waited for. Each is still saved before it changes anything.
                // Notifications off, update restarts held, taskbar flashes stopped: each saved first.
                Quiet.Enter(s, Mark);
                _state.Save(s);
                _p.Desktop.ParkCursor();
                // Move the sound to the TV while the frontend is still loading, and tell the
                // loading screen so its ambient tone follows.
                if (_s.CouchAudioDevice.Length > 0)
                {
                    _audio.SwitchTo(_s.CouchAudioDevice, 15, _s.CouchAudioSettleSeconds, s);
                    _state.Save(s);
                    _p.Curtain.AudioChanged();
                }
                if (!FrontendNone) WaitFrontendWindow(25);
                _p.Desktop.ParkCursor();
                if (_s.ShowSplash) _p.Curtain.Hide();
                FinishEntering(s);
            }
            return entered;
        }
        catch (Exception ex) when (began && s is not null)
        {
            RollBack(s, $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally
        {
            _entering = EnterWaits = false;
            _p.Curtain.Hide();
        }
    }

    /// <summary>A test-only switch (MARU_CRASH_TEST=enter:STEP, CrashTest): Enter throws as this step
    /// starts, to prove the rollback.</summary>
    public string? CrashTestStep { get; set; }

    /// <summary>The process that runs this session (saved in the state, so a later start can tell
    /// whether it is still running).</summary>
    public int ProcessId { get; init; } = Environment.ProcessId;

    private void BeginEntering(CouchState s)
    {
        s.Entering = true;
        s.EnterSteps = [];
        s.SessionPid = ProcessId;
        s.SessionBootTicks = _p.Clock.BootTimeUtc.Ticks;
        s.ShellRestarts = 0;
        s.SavedPointer = _s.RestoreIconsAndPointer && _p.Desktop.PointerAt() is { } at ? FormattableString.Invariant($"{at.X},{at.Y}") : "";
        _state.Save(s);
    }

    /// <summary>
    /// Asks "Can you see this?" on a TV nobody has answered on yet. True when it is known, answered on,
    /// or cannot be asked about.
    /// </summary>
    private bool PictureSeen(CouchState s)
    {
        if (!_s.AskOnNewTv || _p.PictureAnswer is not { } answer || _s.TvMonitorId.Length == 0
            || !string.Equals(_s.CouchDisplay, "tv", StringComparison.OrdinalIgnoreCase) || _picture.Knows(_s.TvMonitorId)) return true;
        // Couch mode worked here before the question existed: that TV is known.
        if (s.CouchSinceTicks > 0 && !_p.Files.FileExists(_files.TvsSeen))
        {
            _picture.Remember(_s.TvMonitorId, "couch mode was used before");
            return true;
        }
        if (!_s.ShowSplash) _p.Curtain.Show(PictureCheck.Question);
        EnterWaits = true;
        if (!_picture.Ask(_s.TvMonitorId, answer, () => _deskWanted)) return false;
        EnterWaits = false;
        if (_s.ShowSplash) _p.Curtain.Ask(_s.SplashStartText, ""); else _p.Curtain.End();
        return true;
    }

    private void RememberIcons(CouchState s)
    {
        try
        {
            if (!_s.RestoreIconsAndPointer) { _icons.Forget(); return; }
            // Right after a leave whose settling was cut short, as with the windows: its list is the desk.
            if (_iconsCutShortUtc is { } cut && _p.Clock.UtcNow - cut < ReuseWindowsAfterSkip && _icons.Saved)
                _log.Line("icons: couch mode again right after leaving; keeping the places the leave just put back");
            else if (!_icons.Remember()) return;
            Mark(s, EnterStep.Icons);
        }
        catch (Exception ex) when (ex is not CrashTestException) { _log.Line("icons: could not remember them: " + ex.Message); }
        finally { _iconsCutShortUtc = null; }
    }

    private DateTime? _iconsCutShortUtc;

    private void RestoreIcons()
    {
        if (!_s.RestoreIconsAndPointer) return;
        try
        {
            _icons.PutBack(ms =>
            {
                if (SleepUnlessEnterWaits(ms)) return true;
                _iconsCutShortUtc = _p.Clock.UtcNow;
                return false;
            });
        }
        catch (Exception ex) { _log.Line("icons: could not put them back: " + ex.Message); }
    }

    /// <summary>The pointer where it was before couch mode, or in the middle of the main screen when that is not known or no longer on a screen.</summary>
    private void RestorePointer(string saved)
    {
        var parts = saved.Split(',');
        if (_s.RestoreIconsAndPointer && parts.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y) && _p.Desktop.MovePointer(x, y))
        {
            _log.Line($"pointer: put back at {x}, {y}");
            return;
        }
        _p.Desktop.CenterCursor();
    }

    /// <summary>Saved as the step starts: undoing a step that had not really begun only puts back
    /// what was there.</summary>
    private void Mark(CouchState s, string step)
    {
        s.EnterSteps = [.. s.EnterSteps, step];
        _state.Save(s);
        if (string.Equals(CrashTestStep, step, StringComparison.OrdinalIgnoreCase))
            throw new CrashTestException($"crash test: Enter fails as the '{step}' step starts (MARU_CRASH_TEST)");
    }

    private void FinishEntering(CouchState s)
    {
        s.Entering = false;
        s.EnterSteps = [];
        _state.Save(s);
    }

    /// <summary>
    /// Undoes the steps of a failed or interrupted Enter, newest first, each guarded and logged,
    /// then the state says desk. Called under the session lock.
    /// </summary>
    private void RollBack(CouchState s, string why)
    {
        var steps = s.EnterSteps.ToList();
        var reverse = Enumerable.Reverse(steps).ToList();
        _log.Warn($"enter: failed {(steps.Count == 0 ? "before the first step" : $"in the '{steps[^1]}' step")} ({why}); rolling back [{string.Join(", ", reverse)}], newest first");
        if (_s.ShowSplash && steps.Contains(EnterStep.LoadingScreen)) Guard("loading screen", () => _p.Curtain.Show(_s.SplashLeaveText));
        RestoreRefreshRate("rolling back");
        RestoreTitleProfile("rolling back");
        foreach (var step in reverse)
        {
            _log.Line($"rollback: {step}: undoing");
            bool ok = Guard(step, () => Undo(step, s));
            _log.Line($"rollback: {step}: {(ok ? "undone" : "could not be undone (see above); carrying on with the rest")}");
        }
        Guard("the TV's own rate", RefreshRate.LeaveFilmFriendlyRate);
        // The screens did not come back (the TV is still the only one): the state keeps the
        // displays step, so Desk mode and the next start's recovery try them again.
        bool screensLeft = steps.Contains(EnterStep.Displays) && _s.KeepCouchWhenDeskNotBack && Displays.DeskCertainlyMissing();
        s.Couch = false;
        s.Entering = screensLeft;
        s.EnterSteps = screensLeft ? [EnterStep.Displays] : [];
        s.SavedAudioId = "";
        s.SavedCommsAudioId = "";
        s.SavedMinAnimate = -1;
        string pointer = s.SavedPointer;
        s.SavedPointer = "";
        // SavedDoNotDisturb, SavedActiveHours and SavedAutoHdr are cleared by their own restore, only when it worked.
        s.ShellRestarts = 0;
        _state.Save(s);
        Guard("pointer", () => RestorePointer(pointer));
        _log.Line(screensLeft
            ? "rollback: done, but the desk monitors are still off; the state keeps the displays step so Desk mode or the next start tries again (KeepCouchWhenDeskNotBack)"
            : "rollback: done; the state says desk");
    }

    private void Undo(string step, CouchState s)
    {
        switch (step)
        {
            case EnterStep.Frontend:
                CloseFrontend();
                break;
            case EnterStep.Couch:
                s.Couch = false; // saved with the rest at the end
                break;
            case EnterStep.Animations:
                if (s.SavedMinAnimate >= 0)
                {
                    _log.Line($"rollback: window animations: before {_p.Desktop.GetMinAnimate()}; putting back {s.SavedMinAnimate}");
                    _p.Desktop.SetMinAnimate(s.SavedMinAnimate);
                    _log.Line($"rollback: window animations: after {_p.Desktop.GetMinAnimate()}");
                }
                break;
            case EnterStep.Displays:
                Displays.RestoreDeskDisplay(s);
                RefreshHdr();
                break;
            case EnterStep.Windows:
                RestoreWindows();
                break;
            case EnterStep.Icons:
                RestoreIcons();
                break;
            case EnterStep.DeskSound:
                _log.Line($"rollback: sound: before {Dash(_audio.CurrentId())}; putting back {Dash(s.SavedAudioId)}");
                if (s.SavedAudioId.Length > 0) _audio.Restore(s.SavedAudioId, _s.DeskAudioWaitSeconds);
                if (s.SavedCommsAudioId.Length > 0) _audio.RestoreCommunications(s.SavedCommsAudioId, _s.DeskAudioWaitSeconds);
                _log.Line($"rollback: sound: after {Dash(_audio.CurrentId())}");
                break;
            case EnterStep.LoadingScreen:
                _p.Curtain.End();
                break;
            case EnterStep.Tv:
                TvOnExit();
                break;
            case EnterStep.DoNotDisturb or EnterStep.UpdateHold or EnterStep.TaskbarFlashes or EnterStep.AutoHdr:
                Quiet.Undo(step, s, "rollback");
                break;
            default:
                _log.Line($"rollback: '{step}' is not a step this version knows; nothing to undo");
                break;
        }
    }

    private bool Guard(string what, Action action)
    {
        try { action(); return true; }
        catch (Exception ex) { _log.Warn($"rollback: {what}: {ex.GetType().Name}: {ex.Message}"); return false; }
    }

    private void LeaveStep(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not CrashTestException) { _log.Warn($"leave: {what}: {ex.GetType().Name}: {ex.Message}; carrying on with the rest"); }
    }

    private static string Dash(string s) => s.Length == 0 ? "-" : s;

    /// <summary>
    /// Desk safety on start (RecoveryRule): a session the state shows and whose agent is gone.
    /// Left in couch mode: the normal Leave (frontend closed too). Left while entering: the
    /// steps begun are undone in reverse order. False when there was nothing to do.
    /// </summary>
    public bool RecoverDesk(RecoveryCheck check)
    {
        switch (check.Kind)
        {
            case RecoveryKind.LeftInCouch:
                _log.Line("recovery: leaving couch mode the normal way (the frontend is closed too)");
                return Leave(closeFrontend: true);
            case RecoveryKind.LeftEntering:
                return RollBackEntry("the agent that was entering couch mode is gone");
            default:
                return false;
        }
    }

    /// <summary>Undoes an Enter that never finished (its steps are in the state). False when no entry
    /// is halfway.</summary>
    public bool RollBackEntry(string why)
    {
        using var _ = _p.Lock.Acquire(LockTimeout);
        try
        {
            var s = _state.Load();
            if (!s.Entering) return false;
            RollBack(s, why);
            return true;
        }
        finally
        {
            _p.Curtain.End();
        }
    }

    /// <summary>
    /// The frontend went away during couch mode (both watchers ask this before leaving). The
    /// Maru shell that crashed is started again per ShellExitRule; true means "keep the session"
    /// (started again, or another watcher already did). False: leave as before (the caller logs
    /// its own line and calls Leave). Under the session lock, so two watchers never start two shells.
    /// </summary>
    public bool RestartCrashedShell(string who)
    {
        bool maruShell = string.Equals(_s.Frontend, "couch", StringComparison.OrdinalIgnoreCase);
        if (!maruShell) return false;
        using var _ = _p.Lock.Acquire(LockTimeout);
        var s = _state.Load();
        if (!s.Couch) return false;
        if (_p.Frontend.IsOpen())
        {
            _log.Line($"{who}: the shell is running again; staying in couch mode");
            return true;
        }
        var (action, line) = ShellExitRule.Decide(maruShell, _p.Frontend.ExitCode(), s.ShellRestarts, _s.ShellRestartsAfterCrash);
        _log.Line($"{who}: {line}");
        if (action != ShellExitAction.Restart) return false;
        s.ShellRestarts++;
        _state.Save(s);
        _log.Line(_p.Frontend.Start());
        return true;
    }

    /// <summary>
    /// The shell asks for the loading screen before it steps aside for a game that has not come
    /// to the front (LaunchCover): shows it with the game's wording and art and waits until it
    /// is on screen. False, and nothing shown, outside couch mode (no loading screen runs then)
    /// or with ShowSplash off. Not under the session lock: it never changes the session.
    /// </summary>
    public bool CoverForGame(string text, string? artFile, string? logoFile)
    {
        bool couch = _state.Load().Couch;
        if (!couch || !_s.ShowSplash)
        {
            _log.Line($"loading screen: before: {(couch ? "couch mode, ShowSplash off" : "not in couch mode")}; not shown for the game; after: unchanged");
            return false;
        }
        _log.Line($"loading screen: before: the shell is in front, a game is starting; showing \"{text}\" (art: {(artFile is null ? "none" : "yes")}, logo: {(logoFile is null ? "none" : "yes")})");
        _p.Curtain.ShowForGame(text, artFile, logoFile);
        _log.Line("loading screen: after: up over the shell; the shell may step aside");
        return true;
    }

    /// <summary>The shell has stepped aside: the loading screen goes back to covering by itself (it
    /// stays while nothing else is in front).</summary>
    public void ReleaseGameCover()
    {
        if (!_state.Load().Couch) return;
        _log.Line("loading screen: before: up for the game; handed back to automatic covering; after: it stays until the game is in front");
        _p.Curtain.Hide();
    }

    /// <summary>
    /// Leave-Couch. Does nothing if not in couch mode. An Enter that never finished (the state
    /// still says entering, and the lock is free, so nothing is running it) is rolled back
    /// instead, so Desk mode always brings the desk back.
    /// </summary>
    /// <param name="onlyIfCouchSince">
    /// The session this request is about (its CouchSinceTicks), for a watcher that decided while
    /// another thread held the session lock. A newer session started in between is left alone:
    /// the frontend watcher saw the old shell gone after "Return home" and, once the lock was free,
    /// ended the session the TV had just asked for.
    /// </param>
    public bool Leave(bool closeFrontend, long? onlyIfCouchSince = null)
    {
        using var _ = _p.Lock.Acquire(LockTimeout);
        // Before the try: its finally takes the loading screen away, which would be the new session's.
        var now = _state.Load();
        if (onlyIfCouchSince is { } since && now.Couch && now.CouchSinceTicks != since)
        {
            _log.Line("leave: a newer couch session started after this was asked for; it is left as it is");
            return false;
        }
        TvSleep.Forget(); // leaving sends the TV home or to sleep as TvOnExit says
        try
        {
            var s = _state.Load();
            if (!s.Couch)
            {
                if (!s.Entering) return false;
                RollBack(s, "the desk was asked for while an entry was left halfway");
                return true;
            }

            // Each step guarded: one that throws (Steam's close link, a TV that does not answer)
            // used to skip every step after it, so the sound and the window animations stayed
            // as couch mode set them.
            LeaveStep("tv", TvOnExit);
            if (_s.ShowSplash) LeaveStep("loading screen", () => _p.Curtain.Show(_s.SplashLeaveText));
            if (closeFrontend) LeaveStep("frontend", CloseFrontend);
            // While the TV is still a screen: its own refresh rate, if a film switched it (P8).
            RestoreRefreshRate("leaving couch mode");
            // Then a title's own picture and sound (after the film's rate, which was set on top of
            // it; before the desk's sound comes back below).
            RestoreTitleProfile("leaving couch mode");
            Exception? displays = null;
            try
            {
                Displays.RestoreDeskDisplay(s);
                // Every way back can end without an error and the TV still the only screen (the
                // capture refused, MultiMonitorTool missing or ignored): that is not the desk.
                if (_s.KeepCouchWhenDeskNotBack && Displays.DeskCertainlyMissing())
                    throw new DeskNotBackException("Windows shows none of the desk monitors on after putting the desk back (KeepCouchWhenDeskNotBack)");
            }
            catch (Exception ex) when (ex is not CrashTestException)
            {
                displays = ex;
                _log.Warn($"leave: displays: {ex.GetType().Name}: {ex.Message}; putting back the rest, then the state stays couch so Desk mode can try again");
            }
            LeaveStep("the TV's own rate", RefreshRate.LeaveFilmFriendlyRate);
            // The desk's screens back on: a screen Windows turned off while the TV was the only
            // one (the display-off timer runs on in couch mode) can stay dark with its signal back;
            // some monitors do. The same nudge as entering couch mode.
            LeaveStep("wake the desk screens", () => { _p.Desktop.WakeDisplay(); _log.Line("leave: screens: nudged the mouse so every desk screen wakes with its signal back"); });
            RefreshHdr();
            LeaveStep("windows", RestoreWindows);
            LeaveStep("icons", RestoreIcons);

            if (s.SavedAudioId.Length > 0) _audio.Restore(s.SavedAudioId, _s.DeskAudioWaitSeconds);
            if (s.SavedCommsAudioId.Length > 0) _audio.RestoreCommunications(s.SavedCommsAudioId, _s.DeskAudioWaitSeconds);
            LeaveStep("a title's sound", TitleProfile.SoundSettled);
            if (s.SavedMinAnimate >= 0) LeaveStep("window animations", () => _p.Desktop.SetMinAnimate(s.SavedMinAnimate));
            // Notifications, Windows Update's active hours, the flash watch and Auto HDR, exactly as before couch mode.
            Quiet.Leave(s);
            // The screens are still the TV's: as before, the caller hears it and the state says couch.
            if (displays is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(displays);

            s.Couch = false;
            s.SavedAudioId = "";
            s.SavedCommsAudioId = "";
            s.SavedMinAnimate = -1;
            string pointer = s.SavedPointer;
            s.SavedPointer = "";
            // SavedDoNotDisturb, SavedActiveHours and SavedAutoHdr are cleared by their own restore, only when it worked.
            s.Entering = false;
            s.EnterSteps = [];
            s.ShellRestarts = 0;
            _state.Save(s);
            try { Left?.Invoke(); }
            catch (Exception ex) { _log.Warn($"leave: after leaving: {ex.Message}"); }
            RestorePointer(pointer);
            if (!SleepUnlessEnterWaits(1200)) _log.Line("leave: couch mode is asked for again; the last settle is cut short");
            return true;
        }
        finally
        {
            _p.Curtain.End();
            SleepUnlessEnterWaits(500);
        }
    }

    /// <summary>True when this call started it (so a failed Enter closes it again).</summary>
    private bool StartFrontend()
    {
        if (FrontendNone) return false;
        if (_p.Frontend.IsOpen()) { _log.Line($"{_s.Frontend} frontend already open"); return false; }
        _log.Line(_p.Frontend.Start());
        return true;
    }

    private void TvOnExit()
    {
        if (!_s.TvControl) return;
        if (string.Equals(_s.TvOnExit, "home", StringComparison.OrdinalIgnoreCase)) _p.Tv.GoHome();
        else if (string.Equals(_s.TvOnExit, "sleep", StringComparison.OrdinalIgnoreCase)) _p.Tv.Sleep();
    }

    /// <summary>refresh-rate.json left by a film (the shell crashed or is still closing): the TV's
    /// own rate, guarded and logged.</summary>
    private void RestoreRefreshRate(string why)
    {
        try { RefreshRate.Restore(why); }
        catch (Exception ex) { _log.Warn($"refresh rate: putting the TV's rate back failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>title-profile.json left by a game or a film (the shell crashed or is still closing):
    /// the TV and the sound as before, guarded and logged.</summary>
    private void RestoreTitleProfile(string why)
    {
        try { TitleProfile.Restore(why); }
        catch (Exception ex) { _log.Warn($"title profile: putting the TV and the sound back failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    private void RefreshHdr()
    {
        if (!_s.RefreshHdrOnReturn) return;
        // Workaround (setting RefreshHdrOnReturn): a desk monitor with HDR on comes back
        // choppy after a game ran on the TV until HDR is switched off and on again.
        try
        {
            Sleep(700);
            _log.Line("hdr: refreshed -> " + _p.Hdr.Refresh(1200) + "  (0 = ok)");
        }
        catch (Exception ex) { _log.Line("hdr: refresh failed: " + ex.Message); }
    }

    private void RestoreWindows()
    {
        if (!_s.RestoreWindowPositions || !_p.Files.FileExists(_files.Windows)) return;
        try
        {
            Sleep(1500); // let Windows finish its own shuffling first
            var lines = _p.Files.ReadAllText(_files.Windows)
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            int n = _p.Desktop.RestoreWindows(lines);
            _log.Line($"windows: put {n} windows back where they were");
            SayNotAnswering();
            RecheckWindows(lines);
        }
        catch (Exception ex) { _log.Line("windows: could not restore positions: " + ex.Message); }
    }

    /// <summary>
    /// The workaround WindowRecheckSeconds: a Chromium window that took its DPI change late shrank to a
    /// third, or minimized, after it was put back. Read them again a
    /// moment later and put back any that moved, logged before and after.
    /// </summary>
    private void RecheckWindows(IReadOnlyList<string> saved)
    {
        if (_s.WindowRecheckSeconds <= 0) return;
        if (!SleepUnlessEnterWaits(_s.WindowRecheckSeconds * 1000))
        {
            // A window could still shrink late, so the new session must not take the desk from
            // the screen: it keeps this list (Enter, ReuseWindowsAfterSkip).
            _recheckSkippedUtc = _p.Clock.UtcNow;
            _log.Line("windows: couch mode is asked for again; the recheck is skipped, and the new session keeps this list of where the windows belong");
            return;
        }
        var moved = WindowLine.Moved(saved, _p.Desktop.SaveWindows());
        if (moved.Count == 0)
        {
            _log.Line($"windows: still where they were {_s.WindowRecheckSeconds} s later (WindowRecheckSeconds)");
            return;
        }
        _log.Line($"windows: {moved.Count} moved again within {_s.WindowRecheckSeconds} s (a late scaling change?); putting them back once more (WindowRecheckSeconds)");
        int again = _p.Desktop.RestoreWindows(moved);
        var after = _p.Desktop.SaveWindows();
        var still = WindowLine.Moved(moved, after);
        _log.Line($"windows: put {again} back again; {(still.Count == 0 ? "all where they were" : still.Count + " still not as saved")}");
        SayNotAnswering();
        // Which ones, so a desk left changed can be traced (December logs only said how many).
        foreach (var s in still)
            _log.Line($"windows: still not as saved: saved {s}, now {WindowLine.Current(s, after) ?? "gone"}");
    }

    private void SayNotAnswering()
    {
        if (_p.Desktop.NotAnswering is { Count: > 0 } stuck)
            _log.Warn($"windows: passed over, the program does not answer: {string.Join(", ", stuck)}");
    }

    private void CloseFrontend()
    {
        if (!_p.Frontend.IsOpen()) return;
        _log.Line(_p.Frontend.Close());
    }

    /// <summary>Waits until the frontend has a window on screen (so the cover can come off).</summary>
    private void WaitFrontendWindow(int seconds)
    {
        var deadline = _p.Clock.UtcNow.AddSeconds(seconds);
        while (_p.Clock.UtcNow < deadline)
        {
            if (_p.Frontend.HasWindow()) { Sleep(2000); return; }
            Sleep(500);
        }
    }

    /// <summary>FixDesk mode: put the desk screens right (monitors on, TV off).</summary>
    public void FixDesk()
    {
        _log.Line("manual: fix desk");
        Displays.RestoreDeskDisplay(_state.Load());
    }

    /// <summary>
    /// What every manual or resume run does first: a new run ID, so an older frontend watcher
    /// knows a newer run took over.
    /// </summary>
    public string StartRun()
    {
        var s = _state.Load();
        s.RunId = Guid.NewGuid().ToString();
        s.LastRunTicks = _p.Clock.UtcNow.Ticks;
        // Not over a state that could not be read: that would say "at the desk" for a couch session.
        if (!s.NotRead) _state.Save(s);
        return s.RunId;
    }
}
