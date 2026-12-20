using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Agent.Curtain;
using Couch.Core.Design;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Performance;
using Couch.Platform.Windows.Performance;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Agent;

/// <summary>
/// The FPS counter: frames per second of the program in front, in a small
/// mark at the safe area's top left of the TV, switched in the quick menu (ToggleFpsCounter). Off
/// when the agent starts. Drawn by the agent, like mouse mode's mark: never takes the focus or a
/// click, topmost, on the main screen, its own thread and message loop. While it is on, Windows'
/// present events are read (EtwPresentEvents) and the number is updated once a second; it shows
/// only while a shell is connected (couch mode). Off, nothing is read.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class FpsCounter : IDisposable
{
    private readonly AgentHost _host;
    private readonly ShellLink _link;
    private readonly FpsCounterState _state;
    private readonly FrameRateMeter _meter = new();
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread? _thread;
    private Mark? _form;
    private IPresentEvents? _events;
    private DateTime _lastTake;
    private string? _lastProblem;

    public FpsCounter(AgentHost host, ShellLink link)
    {
        _host = host;
        _link = link;
        _state = new FpsCounterState(host.Log);
        _state.Changed += on =>
        {
            link.Tell(new FpsCounterChanged(on));
            Apply(on);
        };
    }

    /// <summary>The quick menu's FPS counter row.</summary>
    public void Toggle(string why) => _state.Toggle(why);

    /// <summary>The shell connected: it is told whether the counter is on.</summary>
    public void TellShell()
    {
        _link.Tell(new FpsCounterChanged(_state.On));
        if (_state.On) Apply(true); // counting again, if it stopped when the last shell went
    }

    /// <summary>
    /// The shell went: the mark goes at once. Only Tick did this, and Tick never runs when Windows
    /// refused the events: "No FPS" then stayed on top of the desk.
    /// </summary>
    public void ShellGone()
    {
        if (_form is not { } form) return; // never shown
        try { form.BeginInvoke(() => { if (!_link.IsShellConnected) StopCounting(form); }); }
        catch (InvalidOperationException) { }
    }

    private void Apply(bool on)
    {
        var form = Form();
        if (form is null) return;
        try { form.BeginInvoke(() => { if (on) StartCounting(form); else StopCounting(form); }); }
        catch (InvalidOperationException) { }
    }

    private void StartCounting(Mark form)
    {
        if (_events is null)
        {
            var events = new EtwPresentEvents();
            if (!events.Start(out string problem))
            {
                events.Dispose();
                if (problem != _lastProblem) _host.Log.Warn("fps counter: frames cannot be counted: " + problem);
                _lastProblem = problem;
                form.ShowText("No FPS");
                return;
            }
            if (problem.Length > 0) _host.Log.Line("fps counter: started, but " + problem);
            else _host.Log.Line($"fps counter: reading Windows' present events ({EtwPresentEvents.SessionName})");
            _events = events;
            _lastTake = DateTime.UtcNow;
            _ = events.Take();
        }
        form.ShowText(_meter.Text);
        form.Every(TimeSpan.FromSeconds(1), () => Tick(form));
    }

    private void StopCounting(Mark form)
    {
        form.Every(TimeSpan.Zero, null);
        form.Hide();
        _events?.Dispose();
        _events = null;
    }

    private void Tick(Mark form)
    {
        if (_events is null) return;
        var now = DateTime.UtcNow;
        var presents = _events.Take();
        _meter.Add(presents, (now - _lastTake).TotalSeconds, FrontProcessId());
        _lastTake = now;
        if (_link.IsShellConnected) form.ShowText(_meter.Text);
        else
        {
            // At the desk: nothing on the desk's screens, and nothing read. Before, the present
            // events stayed read every second for as long as the tray ran, after one couch session
            // with the counter on. It stays on: the next shell to connect starts it again (TellShell).
            StopCounting(form);
            _host.Log.Line("fps counter: the shell has gone; frames are not read until one is back (the counter stays on)");
        }
    }

    private static int FrontProcessId()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0) return 0;
        GetWindowThreadProcessId(fg, out uint pid);
        return (int)pid;
    }

    private Mark? Form()
    {
        lock (_gate)
        {
            if (_thread is null)
            {
                _thread = new Thread(() =>
                {
                    _form = new Mark();
                    _ = _form.Handle;
                    _ready.Set();
                    Application.Run(new ApplicationContext());
                }) { IsBackground = true, Name = "fps counter" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }
        return _ready.Wait(TimeSpan.FromSeconds(2)) ? _form : null;
    }

    public void Dispose()
    {
        if (_form is { } f)
        {
            try { f.BeginInvoke(() => { StopCounting(f); f.Close(); Application.ExitThread(); }); }
            catch (InvalidOperationException) { }
        }
        else _events?.Dispose();
        _ready.Dispose();
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    /// <summary>The mark: the design system's solid glass pill, Subtitle text, at the safe area's top left.</summary>
    private sealed class Mark : System.Windows.Forms.Form
    {
        private readonly System.Windows.Forms.Timer _timer = new();
        private Action? _tick;
        private string _text = "";
        private Rectangle _screen;

        public Mark()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = ToColor(T.Themes.Dark.BgBase);
            DoubleBuffered = true;
            _timer.Tick += (_, _) => _tick?.Invoke();
        }

        public void Every(TimeSpan interval, Action? tick)
        {
            _tick = tick;
            _timer.Stop();
            if (tick is null || interval <= TimeSpan.Zero) return;
            _timer.Interval = (int)interval.TotalMilliseconds;
            _timer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                // As mouse mode's mark: layered and transparent, so it never takes a click.
                const int Topmost = 0x8, Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x08000000;
                var cp = base.CreateParams;
                cp.ExStyle |= Topmost | Transparent | ToolWindow | Layered | NoActivate;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetLayeredWindowAttributes(Handle, 0, 255, 0x2);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

        private double ScreenScale => (Screen.PrimaryScreen?.Bounds.Height ?? 1080) / T.ReferenceHeight;

        public void ShowText(string text)
        {
            // Placed again when the main screen changed size under it (a game's own resolution).
            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            bool sizeChanged = text.Length != _text.Length || !Visible || screen != _screen;
            _screen = screen;
            _text = text;
            if (sizeChanged)
            {
                double s = ScreenScale;
                using var g = CreateGraphics();
                using var font = new Font(CurtainFont.TextFamily, (float)(T.Type.Subtitle.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
                // Measured with the widest digits, so the pill keeps its size as the number changes.
                var a = g.MeasureString(new string('8', Math.Max(0, text.Length - 4)) + " FPS", font);
                int padX = (int)(T.Space.L * s), padY = (int)(T.Space.M * s);
                int w = (int)Math.Ceiling(a.Width) + 2 * padX, h = (int)Math.Ceiling(a.Height) + 2 * padY;
                Bounds = new Rectangle(screen.Left + (int)(T.SafeArea.Horizontal * s), screen.Top + (int)(T.SafeArea.Vertical * s), w, h);
                using var path = Rounded(new Rectangle(0, 0, w, h), (int)(T.Radius.Card * s));
                Region = new Region(path);
            }
            if (!Visible) base.Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            double s = ScreenScale;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var fill = new SolidBrush(ToColor(T.Themes.Dark.Glass.Over(T.Themes.Dark.BgBase)))) g.FillRectangle(fill, ClientRectangle);
            using (var edge = new Pen(ToColor(T.Themes.Dark.GlassEdge.Over(T.Themes.Dark.BgBase)), 1))
            using (var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (int)(T.Radius.Card * s)))
                g.DrawPath(edge, path);
            using var font = new Font(CurtainFont.TextFamily, (float)(T.Type.Subtitle.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
            using var primary = new SolidBrush(ToColor(T.Colors.TextPrimary));
            g.DrawString(_text, font, primary, (float)(T.Space.L * s), (float)(T.Space.M * s));
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = Math.Max(1, radius * 2);
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Color ToColor(DesignColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
