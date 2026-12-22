using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>What a <see cref="CouchIllustration"/> shows: one scene for each of setup's steps.</summary>
public enum IllustrationScene { Welcome, TvScreen, DeskScreens, MainDesk, PairTv, Sound, Controller, Test, Done }

/// <summary>
/// A calm line drawing of what a setup step is about (rc.44 UI review, 6; 2026-12-13): the
/// TV, the desk screens, the network, the sound, the controller. Every line is one stroke width
/// (Size.IllustrationStroke) in TextSecondary, and the part the step is about is drawn in Maru's
/// wood with a faint wood fill, so the eye goes there first. Everything stands on one wood floor
/// (Size.IllustrationFloorY, the same place in every scene) with the lamp's pool under that part, as
/// the covers do on the pages. Drawn on a fixed canvas
/// (Size.IllustrationWidth by IllustrationHeight); put it in a Viewbox to fit the room there is.
/// No words, no photographs, nothing focusable.
/// </summary>
public sealed class CouchIllustration : Control
{
    public static readonly StyledProperty<IllustrationScene> SceneProperty =
        AvaloniaProperty.Register<CouchIllustration, IllustrationScene>(nameof(Scene));

    static CouchIllustration() => AffectsRender<CouchIllustration>(SceneProperty);

    public CouchIllustration()
    {
        Width = T.Size.IllustrationWidth;
        Height = T.Size.IllustrationHeight;
        IsHitTestVisible = false;
        Focusable = false;
    }

    public IllustrationScene Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    public override void Render(DrawingContext dc)
    {
        var line = new Pen(Brush("TextSecondary"), T.Size.IllustrationStroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var woodBrush = Brush("WoodBrush");
        var wood = new Pen(woodBrush, T.Size.IllustrationStroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        IBrush fill = woodBrush is ISolidColorBrush s
            ? new SolidColorBrush(s.Color, T.Size.IllustrationFillAlpha)
            : Brushes.Transparent;
        var d = new Drawer(dc, line, wood, fill);
        double floor = T.Size.IllustrationFloorY;
        // Under the lines, as light falls on a floor: the lamp, then the floor itself.
        var (lampAt, lampWidth) = LampOf(Scene);
        lampWidth += T.Size.IllustrationLampReach;
        double pool = T.Size.IllustrationHeight - floor; // gone by the canvas's foot
        dc.DrawRectangle(Brush("LampWall"), null, new Rect(lampAt - lampWidth / 2, floor - pool, lampWidth, pool));
        dc.DrawRectangle(Brush("LampPool"), null, new Rect(lampAt - lampWidth / 2, floor, lampWidth, pool));
        dc.DrawRectangle(Brush("FloorWoodLine"), null, new Rect(0, floor, T.Size.IllustrationWidth, T.Floor.WoodLineHeight));
        switch (Scene)
        {
            case IllustrationScene.Welcome:
                d.Tv(60, 300, 180, hi: false);
                d.Controller(470, 0.75, hi: true);
                break;
            case IllustrationScene.TvScreen:
            case IllustrationScene.DeskScreens:
            case IllustrationScene.MainDesk:
                d.Tv(20, 316, 190, hi: Scene == IllustrationScene.TvScreen);
                d.Monitor(366, 130, 84, hi: Scene != IllustrationScene.TvScreen, taskbar: Scene == IllustrationScene.MainDesk);
                d.Monitor(520, 46, 108, hi: Scene == IllustrationScene.DeskScreens, taskbar: false);
                break;
            case IllustrationScene.PairTv:
                d.Tv(24, 290, 174, hi: true);
                d.Tower(472, 80, 136);
                d.Waves(448, floor - 100, Math.PI, 3, 26, 26);
                break;
            case IllustrationScene.Sound:
                d.Tv(150, 300, 180, hi: false);
                d.Waves(130, floor - 120, Math.PI, 3, 20, 24);
                d.Waves(470, floor - 120, 0, 3, 20, 24);
                break;
            case IllustrationScene.Controller:
                d.Controller(300, 1.5, hi: true);
                break;
            case IllustrationScene.Test:
                d.Controller(100, 0.75, hi: false);
                d.Arrow(206, floor - 56, 300);
                d.Tv(330, 246, 150, hi: true);
                d.Play(453, floor - 112, 30);
                break;
            case IllustrationScene.Done:
                d.Check(300, 100);
                break;
        }
    }

    /// <summary>What the lamp stands over: the middle of the part the step is about, and its width.</summary>
    private static (double At, double Width) LampOf(IllustrationScene scene) => scene switch
    {
        IllustrationScene.Welcome => (470, 170),
        IllustrationScene.TvScreen => (178, 316),
        IllustrationScene.DeskScreens => (466, 200),
        IllustrationScene.MainDesk => (431, 130),
        IllustrationScene.PairTv => (169, 290),
        IllustrationScene.Test => (453, 246),
        IllustrationScene.Done => (300, 200),
        _ => (300, 300),
    };

    /// <summary>The shapes the scenes are made of, all in the canvas's own units.</summary>
    private readonly struct Drawer(DrawingContext dc, Pen line, Pen wood, IBrush fill)
    {
        private Pen PenFor(bool hi) => hi ? wood : line;

        // What stands on the floor: the line's own half width above it.
        private static double Stand => T.Size.IllustrationFloorY - T.Size.IllustrationStroke / 2;

        public void Tv(double x, double w, double h, bool hi)
        {
            var pen = PenFor(hi);
            double foot = Stand, y = foot - 18 - h;
            dc.DrawRectangle(hi ? fill : null, pen, new RoundedRect(new Rect(x, y, w, h), 12));
            double cx = x + w / 2;
            dc.DrawLine(pen, new Point(cx, y + h), new Point(cx, foot));
            dc.DrawLine(pen, new Point(cx - 44, foot), new Point(cx + 44, foot));
        }

        public void Monitor(double x, double w, double h, bool hi, bool taskbar)
        {
            var pen = PenFor(hi);
            double foot = Stand, y = foot - 22 - h;
            dc.DrawRectangle(hi ? fill : null, pen, new RoundedRect(new Rect(x, y, w, h), 8));
            if (taskbar) dc.DrawLine(pen, new Point(x + 12, y + h - 14), new Point(x + w - 12, y + h - 14));
            double cx = x + w / 2;
            dc.DrawLine(pen, new Point(cx, y + h), new Point(cx, foot));
            dc.DrawLine(pen, new Point(cx - Math.Min(28, w / 2 + 6), foot), new Point(cx + Math.Min(28, w / 2 + 6), foot));
        }

        public void Tower(double x, double w, double h)
        {
            double y = Stand - h;
            dc.DrawRectangle(null, line, new RoundedRect(new Rect(x, y, w, h), 10));
            dc.DrawEllipse(null, line, new Point(x + w / 2, y + 26), 7, 7);
            dc.DrawLine(line, new Point(x + 16, y + h - 26), new Point(x + w - 16, y + h - 26));
        }

        /// <summary>Arcs of about 80° opening toward <paramref name="toward"/> (radians, 0 = right).</summary>
        public void Waves(double cx, double cy, double toward, int count, double first, double gap)
        {
            const double half = 40 * Math.PI / 180;
            for (int i = 0; i < count; i++)
            {
                double r = first + i * gap;
                var from = new Point(cx + r * Math.Cos(toward - half), cy + r * Math.Sin(toward - half));
                var to = new Point(cx + r * Math.Cos(toward + half), cy + r * Math.Sin(toward + half));
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(from, false);
                    c.ArcTo(to, new Size(r, r), 0, false, SweepDirection.Clockwise);
                    c.EndFigure(false);
                }
                dc.DrawGeometry(null, wood, g);
            }
        }

        /// <summary>A game controller: body and grips, two sticks, a d-pad and four face buttons.</summary>
        public void Controller(double cx, double scale, bool hi)
        {
            var pen = PenFor(hi);
            double cy = Stand - 71 * scale; // its grips' lowest point
            Point P(double x, double y) => new(cx + x * scale, cy + y * scale);
            var body = new StreamGeometry();
            using (var c = body.Open())
            {
                c.BeginFigure(P(-70, -50), true);
                c.CubicBezierTo(P(-40, -58), P(40, -58), P(70, -50));
                c.CubicBezierTo(P(95, -44), P(105, -10), P(110, 30));
                c.CubicBezierTo(P(115, 60), P(100, 75), P(85, 70));
                c.CubicBezierTo(P(70, 66), P(55, 40), P(40, 32));
                c.LineTo(P(-40, 32));
                c.CubicBezierTo(P(-55, 40), P(-70, 66), P(-85, 70));
                c.CubicBezierTo(P(-100, 75), P(-115, 60), P(-110, 30));
                c.CubicBezierTo(P(-105, -10), P(-95, -44), P(-70, -50));
                c.EndFigure(true);
            }
            dc.DrawGeometry(hi ? fill : null, pen, body);
            // Thinner details read as one drawing at any scale.
            var detail = new Pen(pen.Brush, pen.Thickness * 0.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            dc.DrawEllipse(null, detail, P(-48, -18), 13 * scale, 13 * scale);
            dc.DrawEllipse(null, detail, P(22, 10), 11 * scale, 11 * scale);
            dc.DrawLine(detail, P(-30, 4), P(-30, 20));
            dc.DrawLine(detail, P(-38, 12), P(-22, 12));
            foreach (var (bx, by) in new[] { (50.0, -32.0), (64.0, -18.0), (36.0, -18.0), (50.0, -4.0) })
                dc.DrawEllipse(null, detail, P(bx, by), 4.5 * scale, 4.5 * scale);
        }

        public void Arrow(double x1, double y, double x2)
        {
            dc.DrawLine(wood, new Point(x1, y), new Point(x2, y));
            dc.DrawLine(wood, new Point(x2, y), new Point(x2 - 16, y - 14));
            dc.DrawLine(wood, new Point(x2, y), new Point(x2 - 16, y + 14));
        }

        public void Play(double cx, double cy, double size)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(cx - size * 0.45, cy - size * 0.6), true);
                c.LineTo(new Point(cx + size * 0.65, cy));
                c.LineTo(new Point(cx - size * 0.45, cy + size * 0.6));
                c.EndFigure(true);
            }
            dc.DrawGeometry(null, wood, g);
        }

        public void Check(double cx, double r)
        {
            double cy = Stand - r;
            dc.DrawEllipse(fill, wood, new Point(cx, cy), r, r);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(cx - r * 0.42, cy + r * 0.02), false);
                c.LineTo(new Point(cx - r * 0.1, cy + r * 0.34));
                c.LineTo(new Point(cx + r * 0.46, cy - r * 0.3));
                c.EndFigure(false);
            }
            dc.DrawGeometry(null, new Pen(wood.Brush, wood.Thickness * 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
        }
    }
}
