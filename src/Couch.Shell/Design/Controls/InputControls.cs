using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>The controller buttons the hint bar can show.</summary>
public enum HintButton { A, B, X, Y, Menu, View, LB, RB, LT, RT }

/// <summary>One hint: a button and what it does right now ("Play", "Back", "Options").</summary>
public sealed record ButtonHint(HintButton Button, string Label);

/// <summary>
/// One controller button, drawn by us (never the pads' own artwork or logos): a dark disc with
/// the letter in the button's usual colour (A green, B red, X blue, Y yellow); for a PlayStation
/// pad the cross, circle, square and triangle shapes in theirs; for a Switch pad the letter in
/// the same place on that pad, in white (B where Xbox has A: the bottom button confirms on every
/// pad). Menu is three lines (+ on a Switch pad), View two small squares (− on a Switch pad),
/// the bumpers and triggers their short names. Which family: <see cref="Family"/>, the pad used last.
/// </summary>
public sealed class CouchButtonGlyph : Control
{
    public static readonly StyledProperty<HintButton> ButtonProperty = AvaloniaProperty.Register<CouchButtonGlyph, HintButton>(nameof(Button));

    private static PadFamily _family = PadFamily.Xbox;
    private static readonly List<WeakReference<CouchButtonGlyph>> Live = [];

    static CouchButtonGlyph() => AffectsRender<CouchButtonGlyph>(ButtonProperty);

    public CouchButtonGlyph()
    {
        Width = T.Size.GlyphSize;
        Height = T.Size.GlyphSize;
        lock (Live)
        {
            // Pruned as it grows, not only when the pad family changes: the hint bar makes new
            // glyphs whenever its hints change, and over a long session (the shell stays up for
            // days) the dead entries, each a weak GC handle, piled up without end.
            if (Live.Count >= _pruneAt)
            {
                Live.RemoveAll(w => !w.TryGetTarget(out _));
                _pruneAt = Math.Max(PruneFloor, Live.Count * 2);
            }
            Live.Add(new WeakReference<CouchButtonGlyph>(this));
        }
    }

    private const int PruneFloor = 256;
    private static int _pruneAt = PruneFloor;

    /// <summary>How many glyphs are remembered for a family change, dead ones included (tests: it
    /// stays bounded).</summary>
    public static int Remembered { get { lock (Live) return Live.Count; } }

    public HintButton Button { get => GetValue(ButtonProperty); set => SetValue(ButtonProperty, value); }

    /// <summary>Draw this family whatever pad is connected (the gallery shows both).</summary>
    public PadFamily? FamilyOverride { get; set; }

    private PadFamily Drawn => FamilyOverride ?? _family;

    /// <summary>Which pad's glyphs every glyph shows (the host sets it when a pad is detected).</summary>
    public static PadFamily Family
    {
        get => _family;
        set
        {
            if (_family == value) return;
            _family = value;
            lock (Live)
            {
                Live.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in Live) if (w.TryGetTarget(out var g)) g.InvalidateVisual();
            }
        }
    }

    /// <summary>The words a screen reader or the docs use for a button in the current family ("A",
    /// "Cross", "Menu").</summary>
    public static string NameOf(HintButton b, PadFamily family) => (b, family) switch
    {
        (HintButton.A, PadFamily.PlayStation) => "Cross",
        (HintButton.B, PadFamily.PlayStation) => "Circle",
        (HintButton.X, PadFamily.PlayStation) => "Square",
        (HintButton.Y, PadFamily.PlayStation) => "Triangle",
        (HintButton.Menu, PadFamily.PlayStation) => "Options",
        (HintButton.View, PadFamily.PlayStation) => "Create",
        (HintButton.LB, PadFamily.PlayStation) => "L1",
        (HintButton.RB, PadFamily.PlayStation) => "R1",
        (HintButton.LT, PadFamily.PlayStation) => "L2",
        (HintButton.RT, PadFamily.PlayStation) => "R2",
        // A Switch pad by place: its bottom button (B) does what Xbox's A does, and so on round.
        (HintButton.A, PadFamily.Switch) => "B",
        (HintButton.B, PadFamily.Switch) => "A",
        (HintButton.X, PadFamily.Switch) => "Y",
        (HintButton.Y, PadFamily.Switch) => "X",
        (HintButton.Menu, PadFamily.Switch) => "+",
        (HintButton.View, PadFamily.Switch) => "−",
        (HintButton.LB, PadFamily.Switch) => "L",
        (HintButton.RB, PadFamily.Switch) => "R",
        (HintButton.LT, PadFamily.Switch) => "ZL",
        (HintButton.RT, PadFamily.Switch) => "ZR",
        _ => b.ToString(),
    };

    /// <summary>The words for a button in sentences ("B closes"): the same as <see cref="NameOf"/>,
    /// with Switch's + and − spelt out.</summary>
    public static string WordFor(HintButton b, PadFamily family) => (b, family) switch
    {
        (HintButton.Menu, PadFamily.Switch) => "Plus",
        (HintButton.View, PadFamily.Switch) => "Minus",
        (HintButton.Menu, PadFamily.Xbox) => "Start",
        _ => NameOf(b, family),
    };

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = size / 2;
        var disc = Brush("GlyphDisc");
        var neutral = Brush("GlyphNeutral");
        bool face = Button is HintButton.A or HintButton.B or HintButton.X or HintButton.Y;
        if (face) context.DrawEllipse(disc, null, centre, r, r);
        else context.DrawRectangle(disc, null, new Rect(centre.X - r, centre.Y - r * 0.72, size, r * 1.44), r * 0.4, r * 0.4);

        double stroke = T.Size.GlyphStroke;
        if (face && Drawn == PadFamily.PlayStation)
        {
            var (key, shape) = Button switch
            {
                HintButton.A => ("GlyphCross", 0),
                HintButton.B => ("GlyphCircle", 1),
                HintButton.X => ("GlyphSquare", 2),
                _ => ("GlyphTriangle", 3),
            };
            var pen = new Pen(Brush(key), stroke, lineCap: PenLineCap.Round);
            double s = r * 0.42;
            switch (shape)
            {
                case 0:
                    context.DrawLine(pen, new Point(centre.X - s, centre.Y - s), new Point(centre.X + s, centre.Y + s));
                    context.DrawLine(pen, new Point(centre.X - s, centre.Y + s), new Point(centre.X + s, centre.Y - s));
                    break;
                case 1: context.DrawEllipse(null, pen, centre, s, s); break;
                case 2: context.DrawRectangle(null, pen, new Rect(centre.X - s, centre.Y - s, 2 * s, 2 * s)); break;
                default:
                    var tri = new StreamGeometry();
                    using (var g = tri.Open())
                    {
                        g.BeginFigure(new Point(centre.X, centre.Y - s), false);
                        g.LineTo(new Point(centre.X + s * 1.1, centre.Y + s * 0.8));
                        g.LineTo(new Point(centre.X - s * 1.1, centre.Y + s * 0.8));
                        g.EndFigure(true);
                    }
                    context.DrawGeometry(null, pen, tri);
                    break;
            }
            return;
        }
        if (Drawn == PadFamily.Switch && Button is HintButton.Menu or HintButton.View)
        {
            // + and −, drawn as strokes so they sit in the middle of the disc.
            var pen = new Pen(neutral, stroke, lineCap: PenLineCap.Round);
            double w = r * 0.38;
            context.DrawLine(pen, new Point(centre.X - w, centre.Y), new Point(centre.X + w, centre.Y));
            if (Button == HintButton.Menu) context.DrawLine(pen, new Point(centre.X, centre.Y - w), new Point(centre.X, centre.Y + w));
            return;
        }
        if (Button == HintButton.Menu)
        {
            var pen = new Pen(neutral, stroke * 0.8, lineCap: PenLineCap.Round);
            double w = r * 0.45, gap = r * 0.28;
            for (int i = -1; i <= 1; i++)
                context.DrawLine(pen, new Point(centre.X - w, centre.Y + i * gap), new Point(centre.X + w, centre.Y + i * gap));
            return;
        }
        if (Button == HintButton.View)
        {
            var pen = new Pen(neutral, stroke * 0.7);
            double s = r * 0.36, o = r * 0.14;
            context.DrawRectangle(null, pen, new Rect(centre.X - s - o, centre.Y - s + o, s * 1.5, s * 1.5));
            context.DrawRectangle(neutral, null, new Rect(centre.X - s + o * 2, centre.Y - s - o, s * 1.5, s * 1.5));
            return;
        }
        string text = NameOf(Button, Drawn);
        // Xbox letters in their colours; a Switch pad's letters are white, as on the pad.
        var brush = face && Drawn == PadFamily.Xbox ? Brush("Glyph" + Button) : neutral;
        double em = face ? T.Type.Label.Size : T.Type.Caption.Size * 0.8;
        // The design system's one font (a "CouchFont" resource was looked for here that never
        // existed, so the letters fell back to the system font, and the headless tests could not draw them).
        var typeface = new Typeface(CouchFonts.Family, FontStyle.Normal, FontWeight.Bold);
        try
        {
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em, brush);
            context.DrawText(formatted, new Point(centre.X - formatted.Width / 2, centre.Y - formatted.Height / 2));
        }
        catch (InvalidOperationException)
        {
            // No font to draw with (the headless test platform has no bold face): the disc alone,
            // never an exception on the render thread, which would end the program.
        }
    }

    private static IBrush Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) == true && v is IBrush b ? b : Brushes.Gray;
}

/// <summary>
/// The button hints at the bottom of every screen and menu ("A Play  B Back  X Options"):
/// what each button does right now. They follow focus, fade out after HintsHold without a press
/// (like a TV app's), and come back with the next press. Set <see cref="Hints"/>; call
/// <see cref="Wake"/> on every press. With no controller connected they are hidden: the glyphs
/// would name buttons nobody is holding (the TV remote, the phone or the keyboard is in use).
/// </summary>
public sealed class CouchHintBar : UserControl
{
    private static bool _padConnected = true; // until the first pad status (galleries and screenshots never set it)
    private static event System.Action? PadConnectedChanged;

    /// <summary>Whether a controller is connected (the host sets it from each pad status).</summary>
    public static bool PadConnected
    {
        get => _padConnected;
        set
        {
            if (_padConnected == value) return;
            _padConnected = value;
            PadConnectedChanged?.Invoke();
        }
    }

    /// <summary>
    /// Every hint and button word shows whatever is connected: the gallery and the off-screen
    /// captures (their pad shots set and clear pads, which must not hide the next shots' hints).
    /// </summary>
    public static bool ShowWithoutPads
    {
        get => _showWithoutPads;
        set { if (_showWithoutPads == value) return; _showWithoutPads = value; PadConnectedChanged?.Invoke(); }
    }
    private static bool _showWithoutPads;

    /// <summary>Whether button hints and button words show now: a controller is connected (or a
    /// capture).</summary>
    public static bool HintsShown => _padConnected || _showWithoutPads;

    /// <summary>
    /// The pad family changed (a PlayStation pad after an Xbox one): words built with
    /// <see cref="PadOnly(TextBlock, System.Func{PadFamily, string})"/> are written again.
    /// </summary>
    public static void FamilyChanged() => PadConnectedChanged?.Invoke();

    /// <summary>
    /// The design system's rule for anything else that names a button ("B to keep watching", the
    /// quick menu's "B closes · hold View + Start"): shown only while a controller is connected,
    /// like the hint bar, and in the words of the pad in use. Use it for every such line.
    /// </summary>
    public static T PadOnly<T>(T control) where T : Control
    {
        void Update() => control.IsVisible = HintsShown;
        control.AttachedToVisualTree += (_, _) => { PadConnectedChanged += Update; Update(); };
        control.DetachedFromVisualTree += (_, _) => PadConnectedChanged -= Update;
        Update();
        return control;
    }

    /// <inheritdoc cref="PadOnly{T}(T)"/>
    public static TextBlock PadOnly(TextBlock text, System.Func<PadFamily, string> words)
    {
        void Write() => text.Text = words(CouchButtonGlyph.Family);
        text.AttachedToVisualTree += (_, _) => { PadConnectedChanged += Write; Write(); };
        text.DetachedFromVisualTree += (_, _) => PadConnectedChanged -= Write;
        Write();
        return PadOnly(text);
    }

    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.Xl };
    private readonly Border _ink = new()
    {
        // The whole width of the screen, down to its edge (the bar stands on the safe area's corner).
        Margin = new Thickness(-T.ReferenceWidth, -T.Material.HintsInkRise, -T.ReferenceWidth, -T.SafeArea.Vertical),
        IsHitTestVisible = false,
        IsVisible = false,
    };
    private readonly DispatcherTimer _idle = new() { Interval = T.Motion.HintsHold };
    private IReadOnlyList<ButtonHint> _hints = [];

    public CouchHintBar()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        IsHitTestVisible = false;
        ClipToBounds = false; // the ink reaches well past the words
        // No box: the glyphs and words stand straight on the dark foot of the screen, ending on the
        // safe margin like everything else. Over covers or art the screen's foot goes to ink under them
        // (HintsInk: a gradient, never a blur). High contrast puts them on a solid plate instead.
        var plate = new Border { Margin = new Thickness(-T.Space.L, 0), IsHitTestVisible = false };
        plate.Bind(Border.BackgroundProperty, plate.GetResourceObservable("HintsPlate"));
        plate.Bind(Border.BorderBrushProperty, plate.GetResourceObservable("GlassEdge"));
        plate.Bind(Border.BorderThicknessProperty, plate.GetResourceObservable("PanelEdge"));
        plate.Bind(Border.CornerRadiusProperty, plate.GetResourceObservable("RadiusCard"));
        _ink.Bind(Border.BackgroundProperty, _ink.GetResourceObservable("HintsInk"));
        _row.Margin = new Thickness(0, T.Space.S);
        Content = new Panel { ClipToBounds = false, Children = { _ink, plate, _row } };
        // A fade, never the spring (CouchMotion.FadeIn): the bar coming back on a press and
        // leaving after HintsHold only changes its opacity.
        Transitions = CouchMotion.FadeIn();
        _idle.Tick += (_, _) => { _idle.Stop(); if (FadeWhenIdle) Opacity = 0; };
        AttachedToVisualTree += (_, _) => { PadConnectedChanged += PadsChanged; UpdateVisible(); };
        DetachedFromVisualTree += (_, _) => PadConnectedChanged -= PadsChanged;
    }

    /// <summary>The ink at the screen's foot under the words: on for the frame's own bar, off where the
    /// page's foot is already ink (Home's floor) and for a bar that stands elsewhere (the player's,
    /// at the top on its own scrim).</summary>
    public bool Ink { get => _ink.IsVisible; set => _ink.IsVisible = value; }

    /// <summary>Show the hints whatever is connected (the gallery's own bars).</summary>
    public bool IgnorePads { get; set; }

    // The player's paused hints never fade but are still hints: with no controller they hide too.
    private void UpdateVisible() => IsVisible = _hints.Count > 0 && (IgnorePads || HintsShown);

    // A pad has just connected: the hints come back at once (and fade as usual), not at its first press.
    private void PadsChanged()
    {
        bool was = IsVisible;
        UpdateVisible();
        if (!was && IsVisible) Wake();
    }

    /// <summary>Off for screenshots: the hints stay.</summary>
    public bool FadeWhenIdle { get; set; } = true;

    /// <summary>Draw this family's glyphs whatever pad is in use (the gallery shows each).</summary>
    public PadFamily? FamilyOverride { get; set; }

    public IReadOnlyList<ButtonHint> Hints
    {
        get => _hints;
        set
        {
            if (Same(_hints, value)) return;
            _hints = value;
            _row.Children.Clear();
            foreach (var h in value)
            {
                var label = new TextBlock { Text = h.Label, VerticalAlignment = VerticalAlignment.Center };
                label.Classes.Add("caption");
                _row.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = T.Space.S,
                    Children = { new CouchButtonGlyph { Button = h.Button, FamilyOverride = FamilyOverride }, label },
                });
            }
            // New words are a new width. Only the row would know it: the frame measures this bar by
            // hand (NavigationFrame.ShowHints), after which the parents counted as measured, kept
            // the old width, and a longer set of hints ran off the screen's right edge.
            for (Visual? v = _row; v is Layoutable l; v = v == this ? null : v.GetVisualParent()) l.InvalidateMeasure();
            UpdateVisible();
        }
    }

    /// <summary>A press: show the hints and start the idle wait again.</summary>
    public void Wake()
    {
        Opacity = 1;
        _idle.Stop();
        if (FadeWhenIdle) _idle.Start();
    }

    private static bool Same(IReadOnlyList<ButtonHint> a, IReadOnlyList<ButtonHint> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }
}

/// <summary>One choice in a menu sheet. With <paramref name="Rating"/> the row is a rating row
/// (stars; Left and Right change them).</summary>
public sealed record MenuChoice(string Title, string? Icon, Action Choose, string? Value = null, MenuRating? Rating = null);

/// <summary>A sheet row of stars (X on a game: Your rating): the stars now, and what a new number
/// does (0 clears).</summary>
public sealed record MenuRating(int Stars, Action<int> Changed);

/// <summary>
/// A menu that slides in from the right over the page (tvOS's side menu): glass, a label and a
/// title, then a row per choice. Opens with the Open motion (fading in while sliding SheetSlide
/// design pixels), closes with Close. The host's overlay layer shows it, keeps focus inside it,
/// and returns focus to where it was when it closes.
/// </summary>
public sealed class CouchSheet : ContentControl, Couch.Shell.Input.INavActionHandler
{
    /// <summary>A row that has its own meaning for a press (a rating row's Left and Right) gets it
    /// first.</summary>
    public bool HandleAction(Couch.Shell.Input.NavAction action) =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is CouchListRow row && row is Couch.Shell.Input.INavActionHandler handler
        && Rows.Contains(row) && handler.HandleAction(action);

    // The last row ends as far from the panel's edge as the eyebrow's letters start from the top
    // (the panel's padding plus the eyebrow's leading, about Space.S), with room for its lift:
    // "Back to the desk" sat tight on the edge.
    // Rows Space.Xs apart (the player's panel's spacing): at Space.S the seventh row of a full
    // sheet (the main menu's "Back to the desk") was cut by the panel's foot. Sheets.MaxRows rows fit
    // under a one-line title.
    private readonly StackPanel _body = new() { Spacing = T.Space.Xs, Margin = new Thickness(LiftRoom, 0, LiftRoom, T.Space.S) };

    /// <summary>
    /// Room each side of a side panel's rows for the lift (1.08 on a row this narrow) inside the
    /// scroller, which sits as far out into the panel's padding: the focused row was cut flush at
    /// the scroller's edges, square corners and no growth. The
    /// player's panel does the same (PlayerOverlayView).
    /// </summary>
    internal const double LiftRoom = T.Space.L;

    /// <summary>A side panel's scroller with <see cref="LiftRoom"/> either side of its rows, its rows
    /// where they were.</summary>
    internal static ScrollViewer SidePanelScroller(Control body) => new()
    {
        Content = body,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        Margin = new Thickness(-LiftRoom, 0, -LiftRoom, 0),
    };

    public CouchSheet(string label, string title, IReadOnlyList<MenuChoice> choices)
    {
        Width = T.Size.SidePanelWidth;
        HorizontalAlignment = HorizontalAlignment.Right;
        // As tall as its choices, from the top of the safe area (never a mostly empty panel).
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, T.SafeArea.Vertical, T.SafeArea.Horizontal, T.Size.HintBarReserve);
        // The eyebrow over the sheet's title ("Menu", "Options"): sentence case like every label on screen.
        // No eyebrow when there is no label (the main menu: its title says Menu, never the app's name).
        var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, IsVisible = label.Length > 0 };
        caption.Classes.Add("body");
        caption.Classes.Add("secondary");
        // A full sheet keeps its title to one line, so its last row is never under the panel's foot.
        int titleLines = choices.Count >= Couch.Shell.Host.Sheets.MaxRows ? 1 : 2;
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxLines = titleLines, TextTrimming = TextTrimming.WordEllipsis };
        heading.Classes.Add("title");
        _body.Children.Add(caption);
        _body.Children.Add(heading);
        _body.Children.Add(new Border { Height = T.Space.S });
        foreach (var c in choices)
        {
            var row = c.Rating is { } rating ? new CouchRatingRow { Number = rating.Stars } : new CouchListRow { Value = c.Value };
            row.Title = c.Title;
            row.Icon = c.Icon is { } icon && Application.Current?.TryGetResource(icon, null, out var g) == true ? g as Geometry : null;
            if (row is CouchRatingRow stars && c.Rating is { } r) stars.NumberChanged += r.Changed;
            // One more than a sheet holds (the main menu): shorter rows, so all of it is in view.
            if (choices.Count > Couch.Shell.Host.Sheets.MaxRows) row.Classes.Add("menu");
            row.Click += (_, _) => c.Choose();
            Rows.Add(row);
            _body.Children.Add(row);
        }
        // Solid: the captions of the tiles behind never show through between rows.
        var scroller = SidePanelScroller(_body);
        // Bigger text can still make a sheet taller than the screen: a row its foot would cut is
        // hidden and the end fades, as in every list (ScrollEdgeFade), until focus brings it in.
        Couch.Shell.Design.ScrollEdgeFade.Attach(scroller);
        Scroller = scroller;
        var panel = new GlassPanel { Content = scroller };
        panel.Classes.Add("solid");
        Content = panel;
        ClipToBounds = false; // the panel's shadow (GlassPanel)
        SidePanelMotion.StartAway(this);
    }

    /// <summary>The choices' rows, top to bottom.</summary>
    public List<CouchListRow> Rows { get; } = [];

    /// <summary>The viewport the rows scroll in (tests).</summary>
    public ScrollViewer Scroller { get; }

    public void Open() => SidePanelMotion.In(this);

    public void Close() => SidePanelMotion.Out(this);
}

/// <summary>
/// How a panel at the screen's right side comes and goes: in with Open while it slides SheetSlide,
/// out with Close. The sheets and the quick menu share it.
/// </summary>
public static class SidePanelMotion
{
    /// <summary>Where the panel slides in from: SheetSlide to the right, or in place with reduced
    /// motion (it only fades).</summary>
    private static ITransform Away(Control panel) => TransformOperations.Parse(FormattableString.Invariant(
        $"{(GetFromFoot(panel) ? "translateY" : "translateX")}({(CouchMotion.Reduced ? 0 : T.Size.SheetSlide)}px)"));

    /// <summary>The panel stands at the foot of the screen (the quick menu's dock): the same slide, from below.</summary>
    public static readonly AttachedProperty<bool> FromFootProperty = AvaloniaProperty.RegisterAttached<Control, bool>("FromFoot", typeof(SidePanelMotion));

    public static bool GetFromFoot(Control c) => c.GetValue(FromFootProperty);
    public static void SetFromFoot(Control c, bool value) => c.SetValue(FromFootProperty, value);

    /// <summary>Out of sight at once, before its first frame.</summary>
    public static void StartAway(Control panel)
    {
        panel.Transitions = null;
        panel.Opacity = 0;
        panel.RenderTransform = Away(panel);
    }

    public static void In(Control panel)
    {
        // The slide springs (it moves); the fade eases (CouchMotion.FadeIn: a spring on opacity
        // overshoots and dips).
        CouchMotion.TakeOver(panel,
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = CouchMotion.OpenTime, Easing = CouchMotion.PageChangeEasing },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = CouchMotion.OpenTime, Easing = CouchMotion.OpenEasing },
        ]);
        panel.Opacity = 1;
        panel.RenderTransform = TransformOperations.Parse(GetFromFoot(panel) ? "translateY(0px)" : "translateX(0px)");
    }

    public static void Out(Control panel)
    {
        CouchMotion.TakeOver(panel,
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = CouchMotion.CloseTime, Easing = CouchMotion.CloseEasing },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = CouchMotion.CloseTime, Easing = CouchMotion.CloseEasing },
        ]);
        panel.Opacity = 0;
        panel.RenderTransform = Away(panel);
    }
}

/// <summary>
/// The question dialog ("Back to the desk?"): a title, a line, and two buttons, the safe one
/// (Stay, Cancel) first and focused. Opens with the Open motion like every CouchSurface.
/// </summary>
public sealed class CouchConfirm : ContentControl
{
    public CouchConfirm(string title, string body, string confirm, Action onConfirm, string safe, Action onSafe)
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Safe = new CouchButton { Content = safe };
        Confirm = new CouchButton { Content = confirm };
        Safe.Classes.Add("primary");
        Safe.Click += (_, _) => onSafe();
        Confirm.Click += (_, _) => onConfirm();
        Dialog = new CouchDialog
        {
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            Actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { Safe, Confirm } },
        };
        Content = Dialog;
    }

    public CouchDialog Dialog { get; }

    /// <summary>The safe choice: focused when the dialog opens, and what B does.</summary>
    public CouchButton Safe { get; }

    public CouchButton Confirm { get; }
}

/// <summary>The edge bump: the focused control nudges towards where it could not go and springs
/// back.</summary>
public static class FocusFeedback
{
    public static void Bump(Control control, Couch.Shell.Input.NavAction direction)
    {
        // Reduced motion: no nudge; the Bump sound (and rumble) says it alone.
        if (CouchMotion.Reduced || control is not CouchPressable pressable) return;
        double d = T.Focus.BumpDistance;
        var (dx, dy) = direction switch
        {
            Couch.Shell.Input.NavAction.Left => (-d, 0.0),
            Couch.Shell.Input.NavAction.Right => (d, 0.0),
            Couch.Shell.Input.NavAction.Up => (0.0, -d),
            _ => (0.0, d),
        };
        // The scale it is lifted by already, so it only moves: an episode row grew as a tile does.
        double scale = FloorShelf.RiseOf(control) ?? (control is CouchListRow or CouchEpisodeRow || control.Classes.Contains("feature") ? T.Focus.WideScale : T.Focus.Scale);
        // A style state (:bumping, MediaTheme.axaml), as the press is: the lift's own transition
        // (FocusMove) carries the nudge out and back. It was a value of the control's own, cleared
        // while that transition still ran, which Avalonia does not notice: the control stayed
        // where it was nudged to until focus left it (seen on a TV, 2026-12-15).
        pressable.NudgeTo(TransformOperations.Parse(FormattableString.Invariant($"translate({dx}px, {dy}px) scale({scale})")), T.Motion.Bump.Duration);
    }

    /// <summary>
    /// The press (tvOS's click): the lifted control dips back to Focus.PressScale for the Press
    /// motion and lifts again with its own FocusMove spring, so A is felt on the control itself
    /// on the same frame, even when what it opens takes a moment. Only a control showing the
    /// focus look dips; reduced motion: none (the Select sound says it).
    /// </summary>
    public static bool Press(Control control)
    {
        if (CouchMotion.Reduced || control is not CouchPressable { ShowsFocus: true } pressable) return false;
        // A style state (:pressing, Theme.axaml), not a value of the control's own: the lift's
        // FocusMove transition carries the dip down and back.
        pressable.SetPressing(true);
        DispatcherTimer.RunOnce(() => pressable.SetPressing(false), CouchMotion.PressTime);
        return true;
    }
}
