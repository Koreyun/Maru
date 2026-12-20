using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.Versioning;
using Couch.Agent.Curtain;
using Couch.Core.Design;
using Couch.Core.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Agent;

/// <summary>
/// What mouse mode shows on the TV, drawn by the agent because the
/// shell is out of the way while a launcher or web app has the TV: a toast as it turns on or off
/// (the design system's toast: solid glass, Subtitle text, the hint in Caption) at the safe
/// area's top right, then, while it stays on, a small "Mouse mode" mark there. Never takes the
/// focus or a click (no activation, clicks pass through), topmost, on the main screen. Its own
/// thread and message loop, so it works under `tray` and `couch` alike.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class MouseModeIndicator : IMouseModeIndicator, IDisposable
{
    /// <summary>How long the toast stays before it becomes the small mark (on) or goes (off): the design system's toast hold.</summary>
    public static readonly TimeSpan ToastHold = TimeSpan.FromSeconds(2.5);

    private readonly object _gate = new();
    private Thread? _thread;
    private Pill? _form;
    private readonly ManualResetEventSlim _ready = new(false);

    /// <summary>The shortcut the hint names is on (setting MouseModeShortcut); off, the hint would name one that does nothing.</summary>
    public bool HintShown { get; set; } = true;

    public void Show(bool on, string text)
    {
        var form = Form();
        if (form is null) return;
        try { form.BeginInvoke(() => form.Toast(on, text, HintShown)); }
        catch (InvalidOperationException) { }
    }

    private Pill? Form()
    {
        lock (_gate)
        {
            if (_thread is null)
            {
                _thread = new Thread(() =>
                {
                    _form = new Pill();
                    _ = _form.Handle; // the window exists before anyone posts to it
                    _ready.Set();
                    Application.Run(new ApplicationContext());
                }) { IsBackground = true, Name = "mouse mode indicator" };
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
            try { f.BeginInvoke(() => { f.Close(); Application.ExitThread(); }); }
            catch (InvalidOperationException) { }
        }
        _ready.Dispose();
    }

    private sealed class Pill : System.Windows.Forms.Form
    {
        private readonly System.Windows.Forms.Timer _timer = new();
        private string _title = "", _hint = "";
        private bool _on;

        public Pill()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = ToColor(T.Themes.Dark.BgBase);
            DoubleBuffered = true;
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                if (_on) Place(MouseModeState.MarkText, "");
                else Hide();
            };
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                // WS_EX_TRANSPARENT alone does not let clicks through a top-level window to another
                // program; with WS_EX_LAYERED it does. The mark sits where sites put close and profile
                // buttons, so it must never take a click.
                const int Topmost = 0x8, Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x08000000;
                var cp = base.CreateParams;
                cp.ExStyle |= Topmost | Transparent | ToolWindow | Layered | NoActivate;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // A layered window draws nothing until it has its attributes: fully opaque, as before.
            const int LwaAlpha = 0x2;
            SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

        public void Toast(bool on, string title, bool hint)
        {
            _on = on;
            Place(title, on && hint ? MouseModeState.OnHint : "");
            _timer.Stop();
            _timer.Interval = (int)ToastHold.TotalMilliseconds;
            _timer.Start();
        }

        private double ScreenScale => (Screen.PrimaryScreen?.Bounds.Height ?? 1080) / T.ReferenceHeight;

        private void Place(string title, string hint)
        {
            _title = title;
            _hint = hint;
            double s = ScreenScale;
            using var g = CreateGraphics();
            using var big = new Font(CurtainFont.TextFamily, (float)(T.Type.Subtitle.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
            using var small = new Font(CurtainFont.TextFamily, (float)(T.Type.Caption.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
            var a = g.MeasureString(title, big);
            var b = hint.Length > 0 ? g.MeasureString(hint, small) : SizeF.Empty;
            int padX = (int)(T.Space.L * s), padY = (int)(T.Space.M * s);
            int w = (int)Math.Ceiling(Math.Max(a.Width, b.Width)) + 2 * padX;
            int h = (int)Math.Ceiling(a.Height + b.Height) + 2 * padY;
            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            Bounds = new Rectangle(screen.Right - (int)(T.SafeArea.Horizontal * s) - w, screen.Top + (int)(T.SafeArea.Vertical * s), w, h);
            using var path = Rounded(new Rectangle(0, 0, w, h), (int)(T.Radius.Card * s));
            Region = new Region(path);
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            double s = ScreenScale;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            // Solid glass, as every toast over a game (the frosted fallback: Glass over BgBase).
            using (var fill = new SolidBrush(ToColor(T.Themes.Dark.Glass.Over(T.Themes.Dark.BgBase)))) g.FillRectangle(fill, ClientRectangle);
            using (var edge = new Pen(ToColor(T.Themes.Dark.GlassEdge.Over(T.Themes.Dark.BgBase)), 1))
            using (var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (int)(T.Radius.Card * s)))
                g.DrawPath(edge, path);
            using var big = new Font(CurtainFont.TextFamily, (float)(T.Type.Subtitle.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
            using var small = new Font(CurtainFont.TextFamily, (float)(T.Type.Caption.Size * s), FontStyle.Regular, GraphicsUnit.Pixel);
            using var primary = new SolidBrush(ToColor(T.Colors.TextPrimary));
            using var secondary = new SolidBrush(ToColor(T.Colors.TextSecondary.Over(T.Themes.Dark.Glass.Over(T.Themes.Dark.BgBase))));
            float x = (float)(T.Space.L * s), y = (float)(T.Space.M * s);
            g.DrawString(_title, big, primary, x, y);
            if (_hint.Length > 0) g.DrawString(_hint, small, secondary, x, y + g.MeasureString(_title, big).Height);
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
