using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Curtain;
using Couch.Platform.Windows.Curtain;

namespace Couch.Agent.Curtain;

/// <summary>
/// The loading screen: a straight port of the CouchCurtain form in prototype/CouchMode.ps1
/// (look, sound, timing and stacking unchanged; port first). It runs in its own process
/// (`maru-agent curtain`) for the length of a couch session and is driven by the same marker
/// files as before: splash.on (show, with its text), splash.shown (written once fully on
/// screen), curtain.run (keep running), audio.changed (restart the tone on the new device).
/// The decisions about covering the desktop are in Core (CurtainDirector).
///
/// LESSONS.md: it must be fully opaque (alpha 255, never 99.9 percent), it never takes focus,
/// and it puts the frontend "on top" only after it has slipped behind it.
///
/// Its look comes from the design system's loading-screen values (Couch.Core.Design.LoadingLook,
/// drawn by CurtainPainter), so it matches the shell's LoadingScreen. Behaviour, timing of the
/// cover and stacking are the prototype's, unchanged.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class CouchCurtain : Form
{
    public sealed record Options(
        string Directory,
        string WatchProcess,
        string LeaveText,
        string LoadingText,
        double SoundVolume,
        CurtainOptions Director,
        Couch.Core.Design.DesignTokens.ThemePalette? Theme = null,
        string? WatchPath = null,
        bool DeskSimulation = false,
        bool ReduceMotion = false);

    private readonly CurtainDirector _director;
    private readonly string _onFile, _runFile, _shownFile, _audioFile, _logFile, _artFile;
    private readonly string _frontendName, _leaveText;
    private readonly string? _watchPath;
    private readonly bool _deskSim;
    private int _originX, _originY;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private Native.WinEventProc? _hookProc; // kept in a field so it is not garbage collected
    private bool _inTick, _isUnder, _artVisible = true, _lastFile, _fileDriven;
    private nint _stackedUnder;
    private double _textAt, _lastTick, _shownAt;
    private Rectangle _lastHole = Rectangle.Empty;

    // Ambient tone
    private readonly float _soundMax;
    private volatile bool _wavReady;
    private byte[]? _wav;
    private System.Media.SoundPlayer? _player;
    private bool _soundOn;
    private float _soundVol, _lastSetVol = -1f;
    private long _audioStamp, _playedStamp;

    private volatile bool _want, _exitFlag;
    private volatile string _pendingText = "", _pendingDetail = "";
    private long _autoUntil;

    private bool _shown, _ready;
    private string? _shownArt, _shownLogo;
    private float _opacity;
    private string _text = "", _detail = "", _layoutKey = "";
    private int _frame;
    private readonly CurtainPainter _painter;

    // The game a loading screen is for (splash.art: its wording, frosted art and logo files), read by
    // the checker.
    private volatile string _gameText = "", _gameArt = "", _gameLogo = "";

    // Window fades (seconds): in when a loading screen is asked for, out when it leaves.
    private static readonly float FadeInSeconds = (float)Couch.Core.Design.LoadingLook.WindowFadeIn.TotalSeconds;
    private static readonly float FadeOutSeconds = (float)Couch.Core.Design.DesignTokens.Motion.LoadingOut.Duration.TotalSeconds;

    private CouchCurtain(Options o)
    {
        _soundMax = (float)Math.Clamp(o.SoundVolume / 100.0, 0.0, 1.0);
        _audioFile = Path.Combine(o.Directory, "audio.changed");
        _logFile = Path.Combine(o.Directory, "curtain.log");
        try
        {
            var info = new FileInfo(_logFile);
            if (info.Exists && info.Length > 300000) info.Delete();
        }
        catch { }
        _onFile = Path.Combine(o.Directory, "splash.on");
        _runFile = Path.Combine(o.Directory, "curtain.run");
        _shownFile = Path.Combine(o.Directory, "splash.shown");
        _artFile = Path.Combine(o.Directory, "splash.art");
        _painter = new CurtainPainter(o.Theme, o.ReduceMotion);
        _frontendName = o.WatchProcess;
        _watchPath = o.WatchPath;
        _deskSim = o.DeskSimulation;
        _leaveText = o.LeaveText;

        var preexisting = new List<int>();
        try
        {
            foreach (var p in Process.GetProcesses()) { preexisting.Add(p.Id); p.Dispose(); }
        }
        catch { }

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = CurtainPainter.ToColor(Couch.Core.Design.LoadingLook.Ground);
        Opacity = 0.0;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        _timer.Interval = 30;
        _timer.Tick += OnTick;

        _director = new CurtainDirector(new WindowsCurtainWindows(), o.Director, Handle, Environment.ProcessId, preexisting, Log);
        Log($"look: design system loading screen (theme {o.Theme?.Id ?? "dark"}); wording in {_painter.FontSource}; " +
            $"a game's window stays covered {o.Director.GameSettleSeconds:0.##} s after it comes to the front (GameSettleSeconds); " +
            $"a launched full-screen window waiting behind it is helped forward after {o.Director.FullScreenAssistSeconds:0.##} s (FullScreenAssistSeconds, 0 = off); " +
            $"a launched window of at least {o.Director.WindowedGameFraction:0.##} of the screen counts as the game (WindowedGameFraction, 0 = full screen only); " +
            $"a game minimized while it runs is brought back after {o.Director.MinimizedGameRestoreSeconds:0.##} s (MinimizedGameRestoreSeconds, 0 = off); " +
            $"the frontend leaves the always-on-top band while this screen covers for a desk app: {(o.Director.FrontendOffTopWhileCovering ? "on" : "off")} (FrontendOffTopWhileCovering)");
        if (Couch.Core.TestInstance.Active) Log(Couch.Core.TestInstance.Describe() + "; following only " + (_watchPath ?? "(no shell found)"));
        if (_deskSim) Log("desk simulation: covering the main desk screen only, and the mouse pointer is never moved");
    }

    // Never take keyboard/controller focus away from the game frontend.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return cp;
        }
    }

    public static void Run(Options o)
    {
        // Per-monitor DPI awareness: draw in real pixels so it is sharp on a 4K TV.
        try { if (!Native.SetProcessDpiAwarenessContext(-4)) Native.SetProcessDPIAware(); }
        catch { try { Native.SetProcessDPIAware(); } catch { } }
        var c = new CouchCurtain(o);
        if (c.Handle == 0) return;
        Cursor.Hide();
        var checker = new Thread(c.Checker) { IsBackground = true };
        checker.Start();
        // React the instant the active window changes, not just on the next timer tick.
        try
        {
            c._hookProc = c.OnWinEvent;
            Native.SetWinEventHook(0x0003, 0x0017, 0, c._hookProc, 0, 0, 0);
        }
        catch { }
        c._timer.Start();
        Application.Run();
    }

    // Sets how solid the screen is. 1 = completely opaque (nothing behind it can show through).
    private void SetAlpha(float a)
    {
        byte v = (byte)(Math.Clamp(a, 0f, 1f) * 255f + 0.5f);
        try { Native.SetLayeredWindowAttributes(Handle, 0, v, 2); } catch { }
    }

    // Background thread: watches the marker files and the frontend process.
    private void Checker()
    {
        Process? tracked = null;
        int searchCountdown = 0;
        if (_soundMax > 0f)
        {
            try { _wav = BuildWav(); _wavReady = true; } catch { }
        }
        while (true)
        {
            try
            {
                if (!File.Exists(_runFile)) { _exitFlag = true; return; }
                try
                {
                    long stamp = File.Exists(_audioFile) ? File.GetLastWriteTimeUtc(_audioFile).Ticks : 0;
                    Interlocked.Exchange(ref _audioStamp, stamp);
                }
                catch { }
                ReadGame();
                bool on = File.Exists(_onFile);
                if (on)
                {
                    string s = "";
                    try { s = File.ReadAllText(_onFile).Trim(); } catch { }
                    if (s.Length > 0) (_pendingText, _pendingDetail) = Couch.Core.Design.LoadingLook.Lines(s);
                    Interlocked.Exchange(ref _autoUntil, 0);
                }
                if (_frontendName.Length > 0)
                {
                    if (tracked != null)
                    {
                        bool exited;
                        try { exited = tracked.HasExited; } catch { exited = true; }
                        if (exited)
                        {
                            // Frontend closed: cover the desktop at once, before anything else reacts.
                            tracked.Dispose();
                            tracked = null;
                            _director.FrontendPid = 0;
                            searchCountdown = 0;
                            if (!on)
                            {
                                _pendingText = _leaveText;
                                _pendingDetail = "";
                                Interlocked.Exchange(ref _autoUntil, DateTime.UtcNow.AddSeconds(25).Ticks);
                            }
                        }
                    }
                    else if (--searchCountdown <= 0)
                    {
                        searchCountdown = 5;
                        var found = Process.GetProcessesByName(_frontendName);
                        foreach (var f in found)
                        {
                            if (tracked == null && OwnShell(f)) tracked = f; else f.Dispose();
                        }
                        if (tracked != null)
                        {
                            try { _director.FrontendPid = tracked.Id; } catch { }
                            Interlocked.Exchange(ref _autoUntil, 0);
                        }
                    }
                }
                _want = on || DateTime.UtcNow.Ticks < Interlocked.Read(ref _autoUntil);
            }
            catch { }
            Thread.Sleep(100);
        }
    }

    /// <summary>A test instance (MARU_INSTANCE) follows only the shell built beside it; the normal
    /// Maru any process of that name.</summary>
    private bool OwnShell(Process p)
    {
        string? path = null;
        try { path = p.MainModule?.FileName; } catch { }
        return Couch.Core.TestInstance.OwnsShell(path, _watchPath, Couch.Core.TestInstance.Name);
    }

    private void ReadGame()
    {
        try
        {
            if (!File.Exists(_artFile)) { _gameText = ""; return; }
            var lines = File.ReadAllLines(_artFile);
            _gameArt = lines.Length > 1 ? lines[1].Trim() : "";
            _gameLogo = lines.Length > 2 ? lines[2].Trim() : "";
            _gameText = lines.Length > 0 ? lines[0].Trim() : "";
        }
        catch { }
    }

    // Eight seconds of a soft, slowly shifting chord (A, E and B over a low A). Every pitch and
    // every swell fits the eight seconds a whole number of times, so it loops without a click.
    private static byte[] BuildWav()
    {
        const int rate = 44100;
        const double seconds = 8.0;
        int n = (int)(rate * seconds);
        double[] freq = [55.0, 110.0, 110.25, 164.75, 165.0, 220.0, 220.375, 329.625, 440.125, 493.875];
        double[] amp = [0.22, 0.50, 0.34, 0.30, 0.24, 0.22, 0.17, 0.13, 0.06, 0.05];
        int[] swell = [1, 2, 1, 3, 2, 1, 3, 2, 3, 1];
        double[] phase = [0.0, 1.3, 2.1, 0.7, 4.0, 5.2, 3.3, 0.2, 2.9, 1.1];
        var left = new float[n];
        var right = new float[n];
        double peak = 0.0001;
        const double twoPi = Math.PI * 2.0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate;
            double l = 0.0, r = 0.0;
            for (int p = 0; p < freq.Length; p++)
            {
                double s = Math.Sin(twoPi * freq[p] * t);
                double w = twoPi * swell[p] * t / seconds + phase[p];
                l += amp[p] * (0.72 + 0.28 * Math.Sin(w)) * s;
                r += amp[p] * (0.72 + 0.28 * Math.Sin(w + 1.1)) * s;
            }
            left[i] = (float)l;
            right[i] = (float)r;
            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        double scale = 0.5 * 32767.0 / peak;
        using var ms = new MemoryStream(44 + n * 4);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8);
        bw.Write(36 + n * 4);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)2);
        bw.Write(rate);
        bw.Write(rate * 4);
        bw.Write((short)4);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(n * 4);
        for (int i = 0; i < n; i++)
        {
            bw.Write((short)(left[i] * scale));
            bw.Write((short)(right[i] * scale));
        }
        bw.Flush();
        return ms.ToArray();
    }

    private void SetVolume(float v)
    {
        if (Math.Abs(v - _lastSetVol) < 0.004f) return;
        _lastSetVol = v;
        uint x = (uint)(Math.Clamp(v, 0f, 1f) * 65535f);
        try { Native.waveOutSetVolume(0, x | (x << 16)); } catch { }
    }

    private void StopSound()
    {
        if (!_soundOn) return;
        _soundOn = false;
        _soundVol = 0f;
        try { _player?.Stop(); _player?.Dispose(); } catch { }
        _player = null;
        _lastSetVol = -1f;
        try { Native.waveOutSetVolume(0, 0xFFFFFFFF); } catch { } // leave this app's mixer level at full
    }

    // Fades the tone in while a loading screen is in front, and out when it leaves.
    private void UpdateSound(bool wanted, float dt)
    {
        if (_soundMax <= 0f || !_wavReady) return;
        long stamp = Interlocked.Read(ref _audioStamp);
        if (wanted)
        {
            if (!_soundOn || stamp != _playedStamp)
            {
                // (Re)start on whatever the current sound output is.
                try
                {
                    _player?.Stop();
                    _player?.Dispose();
                    SetVolume(_soundVol * _soundMax);
                    _player = new System.Media.SoundPlayer(new MemoryStream(_wav!));
                    _player.PlayLooping();
                    _soundOn = true;
                    _playedStamp = stamp;
                }
                catch { _soundOn = false; }
            }
            _soundVol = Math.Min(1f, _soundVol + dt / 1.5f);
            if (_soundOn) SetVolume(_soundVol * _soundMax);
        }
        else if (_soundOn)
        {
            _soundVol = Math.Max(0f, _soundVol - dt / 0.6f);
            if (_soundVol <= 0f) StopSound();
            else SetVolume(_soundVol * _soundMax);
        }
    }

    private void Log(string line)
    {
        try { File.AppendAllText(_logFile, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + "\r\n"); } catch { }
    }

    // Windows tells us the displays changed: re-fit straight away instead of on the next tick.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x007E) OnTick(null, EventArgs.Empty);
    }

    private void OnWinEvent(nint hook, uint evt, nint hWnd, int idObject, int idChild, uint thread, uint time)
    {
        if (evt is 0x0003 or 0x0016 or 0x0017) OnTick(null, EventArgs.Empty);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_inTick) return;
        _inTick = true;
        try { Tick(); }
        catch { }
        finally { _inTick = false; }
    }

    private void ApplyTopmost()
    {
        if (_director.PendingTopmost == 0) return;
        _director.ApplyTopmost();
        _stackedUnder = 0;
    }

    private void StackUnder()
    {
        nint under = _director.UnderWindow;
        _stackedUnder = under;
        if (under == 0 || !Native.IsWindow(under)) return;
        if (Native.SetWindowPos(Handle, under, 0, 0, 0, 0, 0x13)) return;
        // Windows refuses some games' windows as the one to go under: this screen then stayed in the
        // on-top band over the game,
        // showing its plain background while the game played. Out of that band and to the bottom
        // instead, which is under the game too; a game that closes brings it to the front again.
        int error = Marshal.GetLastWin32Error();
        bool down = Native.SetWindowPos(Handle, -2, 0, 0, 0, 0, 0x13) & Native.SetWindowPos(Handle, 1, 0, 0, 0, 0, 0x13);
        Log($"could not go directly under {_director.Describe(under)} (error {error}); went to the bottom instead: {(down ? "done" : "failed")}");
    }

    private void ClearHole()
    {
        if (Region != null) { var old = Region; Region = null; old.Dispose(); }
        _lastHole = Rectangle.Empty;
    }

    // Park the screen directly behind the frontend/game window, showing only the background.
    // Whenever that window goes away, this is what appears instead of the desktop.
    private void GoUnder()
    {
        _isUnder = true;
        ClearHole();
        _artVisible = false;
        ApplyTopmost();
        StackUnder();
        Invalidate();
        Update();
        _opacity = 1f;
        SetAlpha(1f);
        _timer.Interval = 15; // keep checking every frame so a closing game is caught at once
    }

    private void Tick()
    {
        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.1, now - _lastTick);
        _lastTick = now;

        if (_exitFlag)
        {
            _timer.Stop();
            StopSound();
            try { File.Delete(_shownFile); } catch { }
            Hide();
            Application.ExitThread();
            return;
        }

        int pw = Native.GetSystemMetrics(0), ph = Native.GetSystemMetrics(1);
        int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77), vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);
        // Desk simulation: only the main desk screen stands for the TV (the other screens stay the desk's).
        if (_deskSim) (vx, vy, vw, vh) = (0, 0, pw, ph);
        (_originX, _originY) = (vx, vy);
        bool file = _want;
        if (file != _lastFile && !file) _director.CarryText = true; // keep the same wording if we must stay up
        if (file != _lastFile) { _lastFile = file; Log("requested=" + file + "  text=" + _pendingText + "  frontendPid=" + _director.FrontendPid); }
        _director.CurrentText = _text;
        if (file) _director.Requested();
        else _director.Update(now, pw, ph);
        _director.CheckLinger(now);

        int autoMode = _director.Mode;
        bool front = file || autoMode == 1 || autoMode == 2;
        bool under = !front && autoMode == 3;
        bool backdrop = !file && autoMode == 2;
        if (!_deskSim && now < _director.ParkUntil && !front) Native.SetCursorPos(30000, 30000);
        UpdateSound(front, dt);

        var desktop = new Rectangle(vx, vy, vw, vh);
        string key = vx + "," + vy + "," + vw + "," + vh + "," + pw + "," + ph;
        bool full = false;
        if (front || under)
        {
            if (Bounds != desktop) Bounds = desktop;
            if (key != _layoutKey) { _layoutKey = key; full = true; _lastHole = new Rectangle(-1, -1, 0, 0); }
        }

        if (front)
        {
            string wantedText = file ? _pendingText : _director.AutoText;
            bool restack = false;
            string wantedDetail = _pendingDetail;
            if (wantedDetail != _detail) { _detail = wantedDetail; full = true; }
            if (wantedText != _text) { _text = wantedText; _textAt = now; full = true; }
            // The game's art and logo, while the wording is the one they were handed over with.
            bool forGame = _gameText.Length > 0 && _gameText == _text;
            string? art = forGame && _gameArt.Length > 0 ? _gameArt : null, logo = forGame && _gameLogo.Length > 0 ? _gameLogo : null;
            if (art != _shownArt || logo != _shownLogo)
            {
                _shownArt = art;
                _shownLogo = logo;
                string? problem = _painter.SetGame(art, logo);
                Log($"art: {(art is null ? "none" : "the game's frosted art")}, logo: {(logo is null ? "none" : "yes")}" + (problem is null ? "" : "; " + problem));
                full = true;
            }
            if (file != _fileDriven) { _fileDriven = file; restack = true; }
            if (!_artVisible) { _artVisible = true; full = true; }

            if (!_shown)
            {
                _shown = true;
                _ready = false;
                _shownAt = now;
                // Covering the desktop on its own must be instant; a requested screen fades in.
                if (!file) { _opacity = 1f; SetAlpha(1f); }
                Show();
                restack = true;
                full = true;
            }
            else if (_isUnder)
            {
                // Was waiting behind the frontend/game: come to the front at once.
                _shownAt = now;
                _opacity = 1f;
                SetAlpha(1f);
                restack = true;
                full = true;
            }
            _isUnder = false;
            _timer.Interval = 16;
            if (_opacity < 1f)
            {
                _opacity = Math.Min(1f, _opacity + dt / FadeInSeconds);
                SetAlpha(_opacity);
            }
            _frame++;
            // Reveal mode: stay on top of everything (taskbar included) but cut a hole exactly
            // where the launcher/dialog window is, so it can be seen and used.
            var hole = Rectangle.Empty;
            nint behind = _director.BackdropBehind;
            if (backdrop && behind != 0)
            {
                Native.RECT wr;
                bool ok;
                try { ok = Native.DwmGetWindowAttribute(behind, 9, out wr, 16) == 0; }
                catch { wr = default; ok = false; }
                if (!ok) ok = Native.GetWindowRect(behind, out wr);
                if (ok && wr.right > wr.left && wr.bottom > wr.top)
                    hole = new Rectangle(wr.left - vx, wr.top - vy, wr.right - wr.left, wr.bottom - wr.top);
            }
            if (hole != _lastHole)
            {
                _lastHole = hole;
                var old = Region;
                if (hole.IsEmpty) Region = null;
                else
                {
                    var cut = new Region(new Rectangle(0, 0, vw, vh));
                    cut.Exclude(hole);
                    Region = cut;
                }
                old?.Dispose();
                full = true;
            }
            // Not over the quick menu (always on top as well): it would hide it
            // (CurtainDirector.QuickMenuInFront).
            if ((restack || _frame % 30 == 0) && !_director.QuickMenuInFront) Native.SetWindowPos(Handle, -1, 0, 0, 0, 0, 0x13);
            if (full) { Invalidate(); Update(); }
            else if (!(backdrop && now - _director.ModeSince > 20.0)) // a long-lived hole screen stops animating
            {
                Invalidate(CurtainPainter.AnimatedArea(-vx, -vy, pw, ph));
            }
            if (file && !_ready && _opacity >= 1f)
            {
                _ready = true;
                try { File.WriteAllText(_shownFile, "1"); } catch { }
            }
            if (!file && _ready) { _ready = false; try { File.Delete(_shownFile); } catch { } }
        }
        else if (under)
        {
            if (_ready) { _ready = false; try { File.Delete(_shownFile); } catch { } }
            if (!_shown)
            {
                _shown = true;
                _opacity = 0f;
                SetAlpha(0f);
                Show();
                GoUnder();
            }
            else if (!_isUnder)
            {
                // Fade out to reveal the frontend/game, then slip in behind it.
                _opacity = Math.Max(0f, _opacity - dt / FadeOutSeconds);
                SetAlpha(_opacity);
                if (_opacity <= 0f) GoUnder();
                else
                {
                    Invalidate(CurtainPainter.AnimatedArea(-vx, -vy, pw, ph));
                }
            }
            else
            {
                ApplyTopmost();
                if (_director.UnderWindow != _stackedUnder) StackUnder();
                if (full) Invalidate();
            }
        }
        else if (_shown)
        {
            // Not needed at all: fade out and hide.
            if (_ready) { _ready = false; try { File.Delete(_shownFile); } catch { } }
            _opacity = Math.Max(0f, _opacity - dt / FadeOutSeconds);
            SetAlpha(_opacity);
            if (_opacity <= 0f || _isUnder)
            {
                _shown = false;
                _isUnder = false;
                Hide();
                ClearHole();
                _opacity = 0f;
                _timer.Interval = 30;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int pw = Native.GetSystemMetrics(0), ph = Native.GetSystemMetrics(1);
        int ox = -_originX, oy = -_originY;
        _painter.Paint(e.Graphics, ox, oy, pw, ph,
            new CurtainPainter.Frame(_clock.Elapsed.TotalSeconds, _shownAt, _textAt, _text, _artVisible, Detail: _detail));
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        public delegate void WinEventProc(nint hook, uint evt, nint hWnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(nint value);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool IsWindow(nint hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(nint hWnd, uint colorKey, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventProc callback, uint processId, uint threadId, uint flags);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hWnd, int attribute, out RECT value, int size);
        [DllImport("winmm.dll")] public static extern int waveOutSetVolume(nint device, uint volume);
    }
}
