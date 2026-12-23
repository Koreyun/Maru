namespace Couch.Core.Curtain;

public readonly record struct WindowRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>What the loading screen needs to know about other windows, and the few things it does to
/// them.</summary>
public interface ICurtainWindows
{
    nint Foreground();
    int ProcessId(nint h);
    string ClassName(nint h);
    bool IsWindow(nint h);
    bool IsVisible(nint h);
    bool IsIconic(nint h);
    WindowRect? Rect(nint h);
    /// <summary>GW_OWNER, or 0.</summary>
    nint Owner(nint h);
    bool IsToolWindow(nint h);
    int TitleLength(nint h);
    /// <summary>The window's title (the quick menu is told apart by it); "" when not known.</summary>
    string Title(nint h) => "";
    /// <summary>Top-level windows in Z order (EnumWindows).</summary>
    IReadOnlyList<nint> TopLevelWindows();
    /// <summary>"" if the process has gone.</summary>
    string ProcessName(int pid);
    bool ProcessAlive(int pid);
    bool HasVisibleWindow(int pid);
    void Kill(int pid);
    /// <summary>Tap Alt (so Windows allows the focus change), restore if minimized, bring to front.</summary>
    void BringToFront(nint h);
    /// <summary>Restore the process's main window and give it the focus.</summary>
    void RestoreMainWindow(int pid);
    void SetTopmost(nint h, bool topmost);
    /// <summary>Puts <paramref name="h"/> directly behind <paramref name="behind"/> in the z-order,
    /// without activating anything.</summary>
    void PlaceBehind(nint h, nint behind) { }
}

/// <summary>Settings the loading screen runs with (the prototype passed them to CouchCurtain.Run).</summary>
public sealed record CurtainOptions(
    string LoadingText,
    bool CoverDesktop,
    double RevealSeconds,
    IReadOnlyCollection<string> NeverCover,
    IReadOnlyCollection<string> BringToFrontApps,
    IReadOnlyCollection<string> EndLingeringGames,
    double EndLingeringAfterSeconds,
    double GameSettleSeconds = CurtainOptions.DefaultGameSettleSeconds,
    double FullScreenAssistSeconds = CurtainOptions.DefaultFullScreenAssistSeconds,
    double WindowedGameFraction = CurtainOptions.DefaultWindowedGameFraction,
    double MinimizedGameRestoreSeconds = CurtainOptions.DefaultMinimizedGameRestoreSeconds,
    bool FrontendOffTopWhileCovering = CurtainOptions.DefaultFrontendOffTopWhileCovering)
{
    /// <summary>
    /// Workaround (FrontendOffTopWhileCovering): when this screen covers everything because a
    /// desk app (or the desktop) took the front, the frontend leaves the always-on-top band.
    /// Left in it, the frontend climbed over this screen the moment it took the front again
    /// (Maru does at Play, TakeFrontAtPlay) and showed whatever its window had last presented
    /// for one frame: Home between two loading screens, on the first launch of a session. Out of the
    /// band it comes up under this screen, which
    /// slips behind it as after any cover, and the band is applied again then. False = it stays in
    /// the band, as before.
    /// </summary>
    public const bool DefaultFrontendOffTopWhileCovering = true;

    /// <summary>
    /// Workaround: a game whose window was in front and is now minimized, its process still
    /// running, is brought back after this long instead of the frontend being pulled over it. A
    /// game in exclusive full screen minimizes when something else takes the focus: 2026-12-07,
    /// Overcooked minimized as Steam's window took the front when a controller reconnected, the
    /// loading screen covered and brought Maru up 0.2 s later as if the game had ended, and the
    /// game sat minimized behind Maru until it was quit from the quick menu. 0 = off (the frontend
    /// comes back as after a game that closed).
    /// </summary>
    public const double DefaultMinimizedGameRestoreSeconds = 2;

    /// <summary>
    /// Workaround: a window started during the session that takes the front and is at least this
    /// share of the screen's width and height counts as the game, even though it does not cover
    /// the whole screen (a game in windowed or borderless mode at a lower resolution than the TV).
    /// The screen then waits directly behind it, the frontend leaves the always-on-top band, and
    /// focus going elsewhere for a moment does not cover it. Before, such a game was a "small
    /// window": covered, and the frontend was pulled over it. 0 = full screen only.
    /// </summary>
    public const double DefaultWindowedGameFraction = 0.5;

    /// <summary>
    /// Workaround: a program started during the session whose window covers the whole screen, but
    /// that has stayed behind the loading screen this long without coming forward by itself, is
    /// helped to the front (at most twice, like every assist) instead of waiting the 20 s an
    /// unlisted program waits; meanwhile the frontend is not pulled over it. A game that opened
    /// its window without taking the front (REANIMAL did) waited 21 s on 2026-11-15, and the
    /// desk simulation's such game 27.5 s. 0 = the prototype's 20 s for everything.
    /// </summary>
    public const double DefaultFullScreenAssistSeconds = 3;

    /// <summary>
    /// A game's window that has just taken the front while the loading screen covers stays
    /// covered this long before the screen fades to reveal it, so what fades in is the game's
    /// first frames, not a window that has not drawn yet. 0 = reveal at once, the prototype's way.
    /// </summary>
    public const double DefaultGameSettleSeconds = 0.75;
}

/// <summary>
/// Decides, from the active window, whether the desktop needs hiding during a couch session.
/// A port of CouchCurtain.UpdateAuto, Classify, FindLaunchedWindow, FindFrontendWindow,
/// BringToFront, ApplyTopmost and CheckLinger from prototype/CouchMode.ps1, without the
/// drawing, so the rules can be tested. Modes: 0 hidden, 1 cover everything, 2 cover with a
/// hole for a launcher, 3 wait directly behind the frontend or game.
/// </summary>
public sealed class CurtainDirector
{
    public const int KindUnknown = 0, KindFrontend = 1, KindGame = 2, KindShell = 3, KindOldApp = 4, KindWindowed = 5;

    private readonly ICurtainWindows _w;
    private readonly CurtainOptions _o;
    private readonly Action<string> _log;
    private readonly nint _self;
    private readonly int _myPid;
    private readonly HashSet<int> _preexisting;
    private readonly HashSet<string> _neverCover;
    private readonly HashSet<string> _assistEarly;
    private readonly HashSet<string> _endNames;
    private readonly Dictionary<int, bool> _oldAppCache = [];
    private readonly Dictionary<int, string> _nameCache = [];
    private readonly Dictionary<nint, int> _assisted = [];
    private readonly Dictionary<nint, double> _fullScreenSeen = [];
    private readonly HashSet<nint> _fullScreenLogged = [];
    private readonly HashSet<nint> _windowedGameLogged = [];

    private int _lastKind;
    private bool _suppressed, _sawGame;
    private double _coverSince = -1, _frontendSince, _lastAssist, _lastFrontendLook = double.NegativeInfinity;

    /// <summary>How often, while covering after a game, the frontend's window is looked for (to give
    /// it the front the moment it is back).</summary>
    public const double FrontendBackLookSeconds = 0.25;
    private nint _gameWindow, _windowedWindow, _topmostFrontend;
    private double _windowedSince;
    private nint _settlingWindow;
    private double _settlingSince;
    private int _gamePid, _lingerPid;
    private string _gameName = "", _lingerName = "";
    private double _goneAt, _lastLingerCheck, _lastLingerLog;

    public CurtainDirector(ICurtainWindows windows, CurtainOptions options, nint self, int myPid, IEnumerable<int> preexistingPids, Action<string> log)
    {
        _w = windows;
        _o = options;
        _self = self;
        _myPid = myPid;
        _log = log;
        // Everything already running when couch mode starts counts as "desk stuff".
        _preexisting = [.. preexistingPids];
        _neverCover = new(options.NeverCover, StringComparer.OrdinalIgnoreCase);
        _assistEarly = new(options.BringToFrontApps, StringComparer.OrdinalIgnoreCase);
        _endNames = new(options.EndLingeringGames, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Set by the frontend tracker; 0 while the frontend is not running.</summary>
    public int FrontendPid { get; set; }

    public int Mode { get; private set; }
    public double ModeSince { get; private set; }
    public string AutoText { get; private set; } = "";
    public nint UnderWindow { get; private set; }
    public nint BackdropBehind { get; private set; }
    public nint PendingTopmost { get; private set; }
    public double ParkUntil { get; private set; }

    /// <summary>A game's window is in front and the screen still covers it until it has drawn
    /// (GameSettleSeconds).</summary>
    public bool Settling { get; private set; }

    /// <summary>Set by the window when a requested screen ends while it must stay up: keep its
    /// wording.</summary>
    public bool CarryText { get; set; }

    /// <summary>A requested (file-driven) screen is showing: automatic covering is off.</summary>
    public void Requested()
    {
        Mode = 0;
        _coverSince = -1;
        // Looked at again here: Update does not run meanwhile, so a menu that closed as this screen
        // was asked for (Exit to desktop) counted as in front, and kept it off the top, to its end.
        QuickMenuInFront = IsQuickMenu(_w.Foreground());
    }

    // ---- what is the active window? ----

    public int Classify(nint fg, int pw, int ph)
    {
        if (fg == 0 || fg == _self) return KindUnknown;
        int pid = _w.ProcessId(fg);
        if (pid == 0 || pid == _myPid) return KindUnknown;
        string cls = _w.ClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return KindShell;
        bool iconic = _w.IsIconic(fg);
        if (pid == FrontendPid)
        {
            // Only counts as "the frontend is up" once its main window fills the screen; its
            // splash screen, or a window still opening, keeps the loading screen in front.
            if (iconic) return KindShell;
            var fr = _w.Rect(RootOwner(fg));
            if (fr is { } r && r.Width >= pw * 0.9 && r.Height >= ph * 0.9) return KindFrontend;
            // A smaller window of the frontend over its own full-screen one (Maru's quick menu):
            // keep the current decision. Before, it counted as "the frontend not up yet", so the
            // loading screen covered the quick menu and then pulled Maru over it.
            if (FindFrontendWindow(pw, ph) != 0) return KindUnknown;
            return KindShell;
        }
        if (!_oldAppCache.TryGetValue(pid, out bool old))
        {
            old = _preexisting.Contains(pid);
            if (old && _neverCover.Contains(_w.ProcessName(pid))) old = false;
            if (_oldAppCache.Count > 500) _oldAppCache.Clear();
            _oldAppCache[pid] = old;
        }
        if (old) return KindOldApp;
        if (!iconic && _w.Rect(fg) is { } g && g.Left <= 0 && g.Top <= 0 && g.Right >= pw && g.Bottom >= ph) return KindGame;
        // A large window of something launched: a game that is not full screen (WindowedGameFraction).
        double f = _o.WindowedGameFraction;
        if (!iconic && f > 0 && _w.Owner(fg) == 0 && _w.Rect(fg) is { } b && b.Width >= pw * f && b.Height >= ph * f)
        {
            if (_windowedGameLogged.Add(fg))
                _log($"{Describe(fg)} is {b.Width}x{b.Height} on a {pw}x{ph} screen: treated as the game, not covered (WindowedGameFraction {f:0.##})");
            return KindGame;
        }
        return KindWindowed;
    }

    /// <summary>The main window behind any dialogs it owns.</summary>
    public nint RootOwner(nint h)
    {
        nint current = h;
        for (int i = 0; i < 10; i++)
        {
            nint owner = _w.Owner(current);
            if (owner == 0) break;
            current = owner;
        }
        return current;
    }

    private bool Showing(nint h) => _w.IsWindow(h) && _w.IsVisible(h) && !_w.IsIconic(h);

    private nint _minimizedGame;
    private double _minimizedSince;

    /// <summary>The game's window that was minimized (MinimizedGameRestoreSeconds) is still there,
    /// minimized, its process running.</summary>
    private bool MinimizedGameWaiting()
    {
        if (_minimizedGame == 0) return false;
        nint h = _minimizedGame;
        if (_w.IsWindow(h) && _w.IsIconic(h) && _w.ProcessAlive(_w.ProcessId(h))) return true;
        _minimizedGame = 0;
        return false;
    }

    /// <summary>The frontend's quick menu (Maru's, told apart by its title).</summary>
    public bool IsQuickMenu(nint h) =>
        h != 0 && FrontendPid != 0 && _w.ProcessId(h) == FrontendPid && _w.Title(h) == Couch.Core.Brand.QuickMenuTitle;

    /// <summary>
    /// The quick menu had the front at the last <see cref="Update"/>. While it does, this screen
    /// does not put itself back on top: covering, it climbed over the always-on-top menu every
    /// half second, so a menu opened over a loading screen was hidden by it.
    /// </summary>
    public bool QuickMenuInFront { get; private set; }

    private bool QuickMenuOpen()
    {
        foreach (var h in _w.TopLevelWindows())
            if (IsQuickMenu(h) && _w.IsVisible(h)) return true;
        return false;
    }

    // ---- the decision ----

    public void Update(double now, int pw, int ph)
    {
        if (!_o.CoverDesktop || FrontendPid == 0) { Mode = 0; _coverSince = -1; QuickMenuInFront = false; return; }
        nint fg = _w.Foreground();
        // The frontend's quick menu in front: a see-through window over the whole screen, there
        // for a moment, that hands the focus back when it closes. Keep the current decision.
        // Before, it counted as the frontend, so this screen
        // went directly under the menu and over the game; and a game that minimizes when it
        // loses the focus counted as gone, so this screen covered and Maru came up under the menu.
        // A game that minimizes under the menu makes Windows hand the front to the frontend's main window for a
        // moment (Overcooked, 2026-12-23): it is still the menu's turn, not a return from the game. Before, Maru
        // went to the top of the always-on-top band, over the menu.
        QuickMenuInFront = IsQuickMenu(fg) || (_gameWindow != 0 && fg != 0 && _w.ProcessId(fg) == FrontendPid && QuickMenuOpen());
        if (QuickMenuInFront) return;
        int kind = Classify(fg, pw, ph);
        if (_gameWindow != 0 && !Showing(_gameWindow))
        {
            // The game's window has just gone. Do not wait for Windows to pick the next active
            // window: treat it as "desktop showing" straight away.
            nint gone = _gameWindow;
            _gameWindow = 0;
            if (_o.MinimizedGameRestoreSeconds > 0 && _w.IsWindow(gone) && _w.IsIconic(gone))
            {
                // Minimized, not closed (MinimizedGameRestoreSeconds): the game comes back, not the frontend.
                _minimizedGame = gone;
                _minimizedSince = now;
                _log($"game window minimized: {Describe(gone)}; it is brought back after {_o.MinimizedGameRestoreSeconds:0.##} s unless it comes back or ends (MinimizedGameRestoreSeconds)");
            }
            if (_gamePid != 0)
            {
                // Start watching whether the game's process actually goes away.
                _lingerPid = _gamePid;
                _lingerName = _gameName;
                _goneAt = now;
                _lastLingerLog = -100;
                _lastLingerCheck = 0;
            }
            if (kind == KindUnknown || fg == gone) kind = KindShell;
        }
        if (kind == KindUnknown) return; // in between windows: keep the current decision
        if (kind == KindGame)
        {
            _gameWindow = fg;
            _minimizedGame = 0;
            int gp = _w.ProcessId(fg);
            if (gp != _gamePid)
            {
                _gamePid = gp;
                _gameName = _w.ProcessName(gp);
            }
            _lingerPid = 0;
        }
        else if (kind == KindFrontend) _gameWindow = 0;
        else if (_gameWindow != 0)
        {
            // Something else took focus (an overlay, a dialog) while the game is still on
            // screen: never draw over a running game.
            if (Showing(_gameWindow))
            {
                _lastKind = kind;
                _coverSince = -1;
                UnderWindow = RootOwner(_gameWindow);
                if (Mode != 3) { Mode = 3; ModeSince = now; }
                return;
            }
            _gameWindow = 0;
        }
        if (kind != KindWindowed) _windowedWindow = 0;
        if (kind != KindGame) { _settlingWindow = 0; Settling = false; }
        if ((kind == KindFrontend || kind == KindGame) && _assisted.Count > 0) _assisted.Clear();

        int mode;
        if (kind == KindFrontend)
        {
            if (_lastKind != KindFrontend)
            {
                ParkUntil = now + 1.5; // tuck the pointer away again
                _frontendSince = now;
            }
            UnderWindow = RootOwner(fg);
            // Keep the frontend in the always-on-top band with this screen directly behind it,
            // so a desk app activated while it launches something can never flash into view.
            // Applied only once this screen has slipped behind it: doing it while this screen
            // still covers makes the frontend pop over it and flicker.
            if (UnderWindow != _topmostFrontend) PendingTopmost = UnderWindow;
            // Coming back from a game: stay covered a moment longer so the frontend's own
            // restore animation happens out of sight.
            bool covering = Mode is 1 or 2;
            mode = covering && now - _frontendSince < 0.6 ? 1 : 3;
            _sawGame = false;
            _suppressed = false;
        }
        else if (kind == KindGame)
        {
            mode = 3;
            // Covering (or a requested screen just ended) and a game's window has only now come
            // to the front: keep covering until it has had time to draw (GameSettleSeconds).
            bool covering = Mode is 1 or 2 || CarryText;
            if (fg != _settlingWindow)
            {
                _settlingWindow = fg;
                _settlingSince = now;
                if (covering && _o.GameSettleSeconds > 0) _log($"game window in front: {Describe(fg)}; covering {_o.GameSettleSeconds:0.##} s more so it has drawn (GameSettleSeconds)");
            }
            if (covering && _o.GameSettleSeconds > 0 && now - _settlingSince < _o.GameSettleSeconds)
            {
                mode = 1;
                Settling = true;
            }
            else Settling = false;
            UnderWindow = RootOwner(fg);
            // A game is in front: the frontend must not sit above it. A frontend that stays shown
            // while the game runs (Maru's ShellStepsAsideForGames off) goes directly behind the
            // game: out of sight, and the window Windows activates when the game's closes, so no
            // desk app comes up over the loading screen for a frame (the desktop flash on exit).
            PendingTopmost = 0;
            if (_topmostFrontend != 0)
            {
                if (_w.IsWindow(_topmostFrontend))
                {
                    _w.SetTopmost(_topmostFrontend, false);
                    if (_w.IsVisible(_topmostFrontend))
                    {
                        _w.PlaceBehind(_topmostFrontend, RootOwner(fg));
                        _log($"frontend behind the game: {Describe(_topmostFrontend)} waits under {Describe(fg)}");
                    }
                }
                _topmostFrontend = 0;
            }
            KeepFrontendBehind(RootOwner(fg), pw, ph, now);
            _sawGame = true;
            _suppressed = false;
        }
        else if (kind == KindWindowed)
        {
            // A small window from a game or launcher. Most are start-up windows that go full
            // screen within seconds, so keep everything covered at first; if it is still there
            // after the reveal time it probably needs you, so open a hole to show it.
            if (fg != _windowedWindow) { _windowedWindow = fg; _windowedSince = now; }
            // Something launched has the front: the frontend must not stay in the always-on-top
            // band above it.
            PendingTopmost = 0;
            if (_topmostFrontend != 0)
            {
                if (_w.IsWindow(_topmostFrontend)) _w.SetTopmost(_topmostFrontend, false);
                _log($"frontend out of the on-top band: {Describe(fg)} has the front");
                _topmostFrontend = 0;
            }
            if (now - _windowedSince < _o.RevealSeconds) mode = 1;
            else { mode = 2; BackdropBehind = fg; }
            _suppressed = false;
        }
        else
        {
            mode = _suppressed ? 0 : 1;
            // A desk app or the desktop has the front and this screen covers: the frontend leaves
            // the on-top band, or it climbs over this screen when it takes the front again
            // (FrontendOffTopWhileCovering). This screen waits directly behind it, so dropping it
            // out of the band shows this screen, never the app.
            if (mode == 1 && _o.FrontendOffTopWhileCovering && _topmostFrontend != 0)
            {
                if (_w.IsWindow(_topmostFrontend)) _w.SetTopmost(_topmostFrontend, false);
                _log($"frontend out of the on-top band while this screen covers: {Describe(fg)} has the front (FrontendOffTopWhileCovering)");
                _topmostFrontend = 0;
            }
        }
        _lastKind = kind;

        if (mode == 1)
        {
            if (_coverSince < 0)
            {
                _coverSince = now;
                AutoText = CarryText && CurrentText.Length > 0 ? CurrentText : _o.LoadingText;
                CarryText = false;
            }
            // A game that was in front is minimized, still running (MinimizedGameRestoreSeconds):
            // it gets the front back (at most twice, like every assist); meanwhile nothing below
            // pulls the frontend over it as if the game had ended.
            bool gameMinimized = MinimizedGameWaiting();
            if (gameMinimized && now - _minimizedSince >= _o.MinimizedGameRestoreSeconds && now - _lastAssist > 1.0)
            {
                _lastAssist = now;
                if (!_assisted.TryGetValue(_minimizedGame, out int tries) || tries < 2) BringToFront(_minimizedGame);
            }
            // Back from a game: the frontend shows its window again only once it has decided the
            // game ended (Maru hides while one runs), so as soon as that window is there, it gets
            // the front, looked for every FrontendBackLookSeconds rather than at the next 2.5 s
            // round below: on the TV the loading screen stood 2.7 s over a Maru that was back but
            // not in front.
            if (!gameMinimized && _sawGame && !Settling && now - _coverSince > 0.2 && now - _lastFrontendLook >= FrontendBackLookSeconds)
            {
                _lastFrontendLook = now;
                nint back = FindFrontendWindow(pw, ph);
                // A frontend that stays shown while a game runs is there all along: not while a
                // window that may be the game is still on screen (it may be changing modes).
                if (back != 0 && LaunchedWindowShowing(pw, ph) == 0)
                {
                    _lastAssist = now;
                    BringToFront(back);
                }
            }
            // Something we launched may be waiting behind the desk apps, or minimized: help it up.
            if (!gameMinimized && !Settling && now - _coverSince > 1.0 && now - _lastAssist > 2.5)
            {
                _lastAssist = now;
                nint launched = FindLaunchedWindow(pw, ph, now - _coverSince, now, out bool holding);
                if (launched != 0) BringToFront(launched);
                else if (holding)
                {
                    // A full-screen window of something launched is there but too new to help yet
                    // (FullScreenAssistSeconds): pulling the frontend over it would hide it again.
                }
                else if (now - _coverSince > 2.0 && LaunchedWindowShowing(pw, ph) == 0)
                {
                    // Nothing we launched is open any more, but the frontend is back on screen
                    // without focus (so the controller does nothing): give it the focus. Never
                    // while a window of something launched is on screen: that may be the game,
                    // and pulling the frontend over it hid it.
                    nint front = FindFrontendWindow(pw, ph);
                    if (front != 0) BringToFront(front);
                }
            }
            // Never hold the screen hostage: give up after 30 seconds. A game that has just
            // closed gets longer: some take a while to shut down, and the frontend only
            // returns once they have.
            double patience = _sawGame ? 75.0 : 30.0;
            if (now - _coverSince > patience)
            {
                _suppressed = true;
                mode = 0;
                nint launchedOpen = LaunchedWindowShowing(pw, ph);
                if (launchedOpen != 0)
                {
                    // Something launched is still on screen (it may be the game): it gets the
                    // front, not the frontend, which would hide it.
                    _log($"gave up waiting after {(int)patience} s; {Describe(launchedOpen)} is open, so it gets the front, not the frontend");
                    try { _w.BringToFront(launchedOpen); } catch { }
                }
                else
                {
                    _log($"gave up waiting after {(int)patience} s; bringing the frontend back so the controller works");
                    RestoreFrontend();
                }
            }
        }
        if (mode != 1) { _coverSince = -1; CarryText = false; }
        if (mode == 2 && Mode != 2) AutoText = _o.LoadingText;
        if (mode != Mode)
        {
            _log($"mode {Mode} -> {mode}  kind={kind}  active={Describe(fg)}");
            Mode = mode;
            ModeSince = now;
        }
    }

    /// <summary>The text on screen right now (set by the window before each Update).</summary>
    public string CurrentText { get; set; } = "";

    private void RestoreFrontend()
    {
        if (FrontendPid != 0) _w.RestoreMainWindow(FrontendPid);
    }

    // ---- helping launched programs to the front ----

    /// <summary>
    /// A window opened by something started during this session that is behind other things or
    /// minimized. Preference: full screen, then any normal one, then a minimized one.
    /// </summary>
    /// <param name="now">The time (for how long each full-screen window has been seen,
    /// FullScreenAssistSeconds); NaN = not tracked.</param>
    /// <param name="holding">A launched full-screen window is there but has not waited long enough to
    /// be helped yet.</param>
    public nint FindLaunchedWindow(int pw, int ph, double coverAge, double now, out bool holding)
    {
        nint best = 0;
        int bestRank = 0;
        holding = false;
        bool trackFullScreen = _o.FullScreenAssistSeconds > 0 && !double.IsNaN(now);
        foreach (var h in _w.TopLevelWindows())
        {
            if (h == _self || !_w.IsVisible(h)) continue;
            if (_w.IsToolWindow(h)) continue;
            if (_w.TitleLength(h) == 0) continue;
            if (_w.Owner(h) != 0) continue; // owned dialogs
            int pid = _w.ProcessId(h);
            if (pid == 0 || pid == _myPid || pid == FrontendPid) continue;
            if (_preexisting.Contains(pid)) continue;
            if (_assisted.TryGetValue(h, out int count) && count >= 2) continue;
            if (!_nameCache.TryGetValue(pid, out var name)) { name = _w.ProcessName(pid); _nameCache[pid] = name; }
            // Games bring themselves forward once they have finished starting, and poking them
            // while they start can upset them. So only the listed apps are helped quickly;
            // anything else is left alone for 20 seconds.
            bool quick = _assistEarly.Contains(name);
            if (!quick && coverAge < 20.0)
            {
                // FullScreenAssistSeconds: a full-screen window that has waited behind the loading
                // screen this long has finished opening; help it rather than keep it hidden.
                // A game-sized window (WindowedGameFraction) counts as well as a full-screen one.
                double big = _o.WindowedGameFraction > 0 ? Math.Min(_o.WindowedGameFraction, 0.9) : 0.9;
                if (!trackFullScreen || _w.IsIconic(h) || _w.Rect(h) is not { } full || full.Width < pw * big || full.Height < ph * big) continue;
                if (!_fullScreenSeen.TryGetValue(h, out double since)) _fullScreenSeen[h] = since = now;
                if (now - since < _o.FullScreenAssistSeconds) { holding = true; continue; }
                if (_fullScreenLogged.Add(h))
                    _log($"assist: {Describe(h)} has covered the screen behind the loading screen for {now - since:0.#} s without coming forward (FullScreenAssistSeconds {_o.FullScreenAssistSeconds:0.##})");
            }
            bool allowSmallOrMinimized = !quick || coverAge > 3.0;
            int rank;
            if (_w.IsIconic(h)) rank = allowSmallOrMinimized ? 1 : 0;
            else if (_w.Rect(h) is { } r && r.Width >= pw * 0.9 && r.Height >= ph * 0.9) rank = 3;
            else if (allowSmallOrMinimized && _w.Rect(h) is { } s && s.Width >= 200 && s.Height >= 150) rank = 2;
            else rank = 0;
            if (rank > bestRank) { bestRank = rank; best = h; }
        }
        return best;
    }

    /// <summary>
    /// A window of something started during the session that is on screen and big enough to be
    /// the game (full screen, or WindowedGameFraction of it), or 0. The frontend is never pulled
    /// over one. Small launcher windows and minimized ones do not count.
    /// </summary>
    public nint LaunchedWindowShowing(int pw, int ph)
    {
        double f = _o.WindowedGameFraction > 0 ? Math.Min(_o.WindowedGameFraction, 0.9) : 0.9;
        nint best = 0;
        long bestArea = 0;
        foreach (var h in _w.TopLevelWindows())
        {
            if (h == _self || !_w.IsVisible(h) || _w.IsIconic(h)) continue;
            if (_w.IsToolWindow(h) || _w.TitleLength(h) == 0 || _w.Owner(h) != 0) continue;
            int pid = _w.ProcessId(h);
            if (pid == 0 || pid == _myPid || pid == FrontendPid || _preexisting.Contains(pid)) continue;
            if (_w.Rect(h) is not { } r || r.Width < pw * f || r.Height < ph * f) continue;
            long area = (long)r.Width * r.Height;
            if (area > bestArea) { bestArea = area; best = h; }
        }
        return best;
    }

    /// <summary>The frontend's own full-screen window, if it is open (not minimized) but not in
    /// front.</summary>
    public nint FindFrontendWindow(int pw, int ph)
    {
        int fpid = FrontendPid;
        if (fpid == 0) return 0;
        foreach (var h in _w.TopLevelWindows())
        {
            if (!_w.IsVisible(h) || _w.IsIconic(h)) continue;
            if (_w.ProcessId(h) != fpid) continue;
            if (_w.Owner(h) != 0) continue;
            if (_assisted.TryGetValue(h, out int count) && count >= 3) continue;
            if (_w.Rect(h) is { } r && r.Width >= pw * 0.9 && r.Height >= ph * 0.9) return h;
        }
        return 0;
    }

    private void BringToFront(nint h)
    {
        _assisted.TryGetValue(h, out int count);
        _assisted[h] = count + 1;
        _log("assist: bringing to front  " + Describe(h) + (_w.IsIconic(h) ? "  (was minimized)" : ""));
        try { _w.BringToFront(h); } catch { }
    }

    /// <summary>How often, while a game has the front, the frontend's place under it is checked.</summary>
    public const double FrontendBehindLookSeconds = 0.5;
    private double _lastBehindLook = double.NegativeInfinity;
    private int _behindFixes;

    /// <summary>
    /// A game has the front but the frontend's full-screen window (one that stays shown while games
    /// run) sits above it in the Z order: it goes back directly under the game. 2026-12-01: Red Dead
    /// recreated its window going full screen, Windows activated Maru for a moment, and Maru stayed
    /// above the game's new window, so the TV showed Maru's backdrop while the game played behind it.
    /// </summary>
    private void KeepFrontendBehind(nint game, int pw, int ph, double now)
    {
        if (FrontendPid == 0 || now - _lastBehindLook < FrontendBehindLookSeconds) return;
        _lastBehindLook = now;
        foreach (var h in _w.TopLevelWindows())
        {
            if (h == game) return; // the game comes first: nothing of the frontend's is above it
            if (h == _self || !_w.IsVisible(h) || _w.IsIconic(h) || _w.Owner(h) != 0) continue;
            if (_w.ProcessId(h) != FrontendPid) continue;
            if (_w.Title(h) == Couch.Core.Brand.QuickMenuTitle) continue; // the quick menu stays over the game
            if (_w.Rect(h) is not { } r || r.Width < pw * 0.9 || r.Height < ph * 0.9) continue;
            _w.SetTopmost(h, false);
            _w.PlaceBehind(h, game);
            if (_behindFixes++ < 20) _log($"frontend was above the game: {Describe(h)} put back under {Describe(game)}");
            return;
        }
    }

    /// <summary>Puts the frontend in the always-on-top band (once this screen is behind it).</summary>
    public void ApplyTopmost()
    {
        nint p = PendingTopmost;
        PendingTopmost = 0;
        if (p == 0 || !_w.IsWindow(p)) return;
        _w.SetTopmost(p, true);
        _topmostFrontend = p;
        _log("frontend kept on top");
    }

    // ---- games that keep running after their window closed ----

    public void CheckLinger(double now)
    {
        if (_lingerPid == 0) return;
        if (now - _lastLingerCheck < 2.0) return;
        _lastLingerCheck = now;
        double age = now - _goneAt;
        if (!_w.ProcessAlive(_lingerPid))
        {
            _log($"game process {_lingerName} finished {(int)age} s after its window closed");
            _lingerPid = 0;
            return;
        }
        if (_w.HasVisibleWindow(_lingerPid))
        {
            // It opened another window: still running normally, not lingering.
            _goneAt = now;
            return;
        }
        if (age - _lastLingerLog >= 10.0)
        {
            _lastLingerLog = age;
            _log($"game process {_lingerName} still running {(int)age} s after its window closed");
        }
        if (_o.EndLingeringAfterSeconds > 0 && _endNames.Contains(_lingerName) && age >= _o.EndLingeringAfterSeconds)
        {
            try
            {
                _w.Kill(_lingerPid);
                _log($"ended lingering game process {_lingerName} after {(int)age} s");
            }
            catch (Exception ex) { _log($"could not end {_lingerName}: {ex.Message}"); }
            _lingerPid = 0;
            return;
        }
        if (age > 300) _lingerPid = 0;
    }

    public string Describe(nint h)
    {
        if (h == 0) return "(none)";
        string name = "?";
        try { name = _w.ProcessName(_w.ProcessId(h)); if (name.Length == 0) name = "?"; } catch { }
        return name + " [" + _w.ClassName(h) + "]";
    }
}
