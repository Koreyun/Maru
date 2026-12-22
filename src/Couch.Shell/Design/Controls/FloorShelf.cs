using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>A row's scrolling content that holds its tiles in a panel of its own (FocusScroller's row rule reads the tiles there).</summary>
public interface IRowContent
{
    StackPanel Row { get; }
}

/// <summary>
/// The floor: a line of wood, fading out at both ends. The whole width of the screen, never a box.
/// </summary>
public sealed class FloorLine : Border
{
    protected override Type StyleKeyOverride => typeof(FloorLine);

    public FloorLine()
    {
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Top;
        Height = T.Floor.WoodLineHeight;
        this.Bind(BackgroundProperty, this.GetResourceObservable("FloorWoodLine"));
    }
}

/// <summary>
/// The lamp: a pool of warm light on the floor under what has
/// focus, its glow up the wall behind it, and the floor's line bright where it stands. Gradients only.
/// Its floor line is <see cref="Wall"/> down from its top.
/// </summary>
public sealed class FloorLight : Panel
{
    /// <param name="width">What stands in the light: its width.</param>
    /// <param name="height">And its height.</param>
    public FloorLight(double width, double height)
    {
        Wall = height * T.Floor.LampWall;
        Width = width + T.Floor.LampReach;
        Height = Wall + T.Floor.LampHeight;
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Children.Add(Part("LampWall", Width, Wall, 0));
        Children.Add(Part("LampPool", Width, T.Floor.LampHeight, Wall));
        Children.Add(Part("LampLine", width + T.Floor.LampLineReach, T.Floor.WoodLineHeight, Wall));
    }

    /// <summary>How far the light goes up the wall.</summary>
    public double Wall { get; }

    private static Border Part(string brush, double width, double height, double top)
    {
        var b = new Border { Width = width, Height = height, Margin = new Thickness(0, top, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(brush));
        return b;
    }
}

/// <summary>
/// A cover's place on the floor. The cover itself grows, presses and bumps with its own transform;
/// its place steps aside for a risen neighbour with another, so neither upsets the other, and the
/// layout (what focus is worked out from) never moves.
/// </summary>
public sealed class FloorSlot : Decorator
{
    private double _aside;

    public FloorSlot(Control cover)
    {
        Child = cover;
        ClipToBounds = false;
        RenderTransform = FloorMotion.Slide(0);
    }

    public Control Cover => Child!;

    /// <summary>How far the cover stands aside (the risen one before it), on the lift's own motion.</summary>
    public double Aside
    {
        get => _aside;
        set
        {
            if (_aside == value) return;
            _aside = value;
            CouchMotion.TakeOver(this, CouchMotion.Reduced || !IsLoaded ? null : FloorShelf.Slide());
            RenderTransform = FloorMotion.Slide(value);
        }
    }
}

/// <summary>
/// A shelf of covers standing on a floor: the cover with focus
/// is larger, outlined in paper, with its shadow on the floor, a pool of warm lamplight under it and
/// its name below; the covers after it step aside. Everything that moves is a transform or an
/// opacity; the lamp and the shadow are gradients, not blurs, and slide from cover to cover.
/// <see cref="Current"/> is the risen cover: the one with focus, or the last that had it.
/// </summary>
public sealed class FloorShelf : Panel
{
    /// <summary>The floor's height on a shelf that shows its own name: the name, then the tallest cover.</summary>
    public static double FloorUnderLabel(T.Floor.Stand stand) => T.Type.Caption.LineHeight + T.Floor.ShelfNameOver + stand.FocusHeight;

    private readonly Content _content;
    private readonly ScrollViewer _scroll;
    private readonly FloorLight _lamp;
    private readonly Border _contact;
    private readonly TextBlock _name;
    private readonly FloorLine? _line;
    private readonly List<FloorSlot> _slots = [];
    private readonly Panel? _captions;
    private readonly double _floorY;
    private int _current = -1;
    private bool _placed;

    /// <param name="stand">The covers' size (DesignTokens.Floor.Home, Shelf or Square).</param>
    /// <param name="floorY">The floor, from the top of this control.</param>
    /// <param name="line">Draw the floor too (a page with one floor under several shelves draws its own).</param>
    /// <param name="keepsCurrent">The last cover stays risen while focus is elsewhere (Home, whose picture is that cover's).</param>
    /// <param name="namesAll">Every cover's name stands under it, the risen one's primary (a season's episodes, which their stills do not name).</param>
    public FloorShelf(T.Floor.Stand stand, double floorY, bool line = true, bool keepsCurrent = false, bool namesAll = false)
    {
        Stand = stand;
        KeepsCurrent = keepsCurrent;
        _floorY = floorY;
        ClipToBounds = false;
        bool low = Math.Abs(stand.Rise - T.Floor.Home.Rise) > 0.001; // covers that rise as Shelf's do

        // Bigger words keep to the same room: on Home about the hints' line, else clear of the next shelf's name.
        double grown = T.Type.Caption.LineHeight * (ShellAccessibility.Current.TextScale - 1);
        double nameGap = low ? T.Floor.NameGapLow - grown : T.Floor.NameGap - grown / 2;

        _lamp = new FloorLight(stand.FocusWidth, stand.FocusHeight) { Opacity = 0 };
        _lamp.Margin = new Thickness(-T.Floor.LampReach / 2, floorY - _lamp.Wall, 0, 0);
        _contact = Glow("FloorContact", stand.FocusWidth + T.Floor.ContactReach, T.Floor.ContactHeight,
            -T.Floor.ContactReach / 2, floorY - T.Floor.ContactHeight / 2);
        _name = new TextBlock
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = T.Size.TopShelfTextWidth,
            Margin = new Thickness(0, floorY + nameGap, 0, 0),
            Opacity = 0,
        };
        _name.Classes.Add("floor-name");

        Row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Floor.Gap,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, floorY - stand.Height, 0, 0),
        };
        if (namesAll) _captions = new Panel { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, floorY + nameGap, 0, 0) };
        _content = new Content(Row) { Children = { _lamp, _contact, Row, _captions ?? (Control)_name }, ClipToBounds = false, Margin = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal + stand.FocusWidth + T.Floor.Gap, T.Floor.LampHeight) };
        _scroll = new ScrollViewer
        {
            Content = _content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // A scroller always clips. The lamp reaches under the floor further than the shelf's
            // own height (it was cut into a hard-edged box there on the TV, rc.53), so the
            // scroller runs LampHeight further down than its slot (the content pads the same
            // amount back), and the shelf still takes the room it did.
            Margin = new Thickness(0, 0, 0, -T.Floor.LampHeight),
        };
        _scroll.ScrollChanged += (_, _) => { FadePassed(); PlaceName(); };
        Children.Add(_scroll);
        // Over the covers' shadows, so the line runs on under them unbroken.
        if (line) Children.Add(_line = new FloorLine { Margin = new Thickness(0, floorY, 0, 0) });
        Classes.Add(low ? "low" : "tall");
        Loaded += (_, _) => { MeasureName(); PlaceName(); };
        AddHandler(GotFocusEvent, OnCoverFocus, RoutingStrategies.Bubble);
        // Once focus has landed: moving along the shelf leaves one cover and enters the next. A page
        // that has gone by then is shown again as it was left (OnAttachedToVisualTree).
        AddHandler(LostFocusEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsLoaded) Lit = IsKeyboardFocusWithin; }, Avalonia.Threading.DispatcherPriority.Input), RoutingStrategies.Bubble);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Lit = IsKeyboardFocusWithin;
    }

    private sealed class Content(StackPanel row) : Panel, IRowContent
    {
        public StackPanel Row => row;
    }

    public T.Floor.Stand Stand { get; }

    /// <summary>What the shelf is called ("Continue"); over it once <see cref="ShowLabel"/> puts it there.</summary>
    public string Title { get; init; } = "";

    /// <summary>The shelf's name over its covers, and how many there are ("Favourites · 12"), where each shelf says its own (Games).</summary>
    public FloorShelf ShowLabel(int? count = null)
    {
        var label = new TextBlock
        {
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(T.SafeArea.Horizontal, _floorY - Stand.FocusHeight - T.Floor.ShelfNameOver - T.Type.Caption.LineHeight * ShellAccessibility.Current.TextScale, T.SafeArea.Horizontal, 0),
            Inlines = [new Avalonia.Controls.Documents.Run(Title)],
        };
        label.Classes.Add("shelf-name");
        label.Classes.Add("secondary");
        if (count is { } n) label.Inlines.Add(Quiet(" · " + n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)));
        Children.Insert(0, label);
        return this;
    }

    /// <summary>The quieter part of a name: a count, how much of a film is left.</summary>
    private static Avalonia.Controls.Documents.Run Quiet(string text)
    {
        var run = new Avalonia.Controls.Documents.Run(text) { FontWeight = (FontWeight)(int)T.Type.Caption.Weight };
        run.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, Application.Current!.GetResourceObservable("TextTertiary"));
        return run;
    }

    /// <summary>The covers' row.</summary>
    public StackPanel Row { get; }

    public bool KeepsCurrent { get; }

    /// <summary>The covers, left to right.</summary>
    public IReadOnlyList<Control> Covers => [.. _slots.Select(s => s.Cover)];

    /// <summary>The row's scroller (tests).</summary>
    public ScrollViewer Scroller => _scroll;

    /// <summary>The name under the floor as shown, its left edge on this control, and its width (the hint bar keeps clear of it).</summary>
    public string ShownName => Risen ? _shown.Title : "";
    public Rect NameBox => new(T.SafeArea.Horizontal + _nameX - Couch.Shell.Host.FocusScroller.TargetOffset(_scroll).X, _name.Margin.Top, _nameWidth, T.Type.Caption.LineHeight);

    private bool Risen => _current >= 0 && (KeepsCurrent || _lit);
    private double _nameX, _nameWidth;

    /// <summary>
    /// The name starts at its cover's left edge; under a cover near the screen's right edge it ends at
    /// the safe margin instead, so it is never cut. From where the row is going, so it stays put in a glide.
    /// </summary>
    private void PlaceName()
    {
        double end = Couch.Shell.Host.FocusScroller.TargetOffset(_scroll).X + T.ReferenceWidth - 2 * T.SafeArea.Horizontal;
        double x = Math.Max(0, Math.Min(XOf(_current), Math.Max(end - _nameWidth, XOf(_current) + Stand.FocusWidth - _nameWidth)));
        if (x == _nameX && _name.RenderTransform is not null) return;
        _nameX = x;
        _name.RenderTransform = new TranslateTransform(x, 0);
    }

    private (string Title, string Note) _shown;
    private bool _lit;

    /// <summary>Focus is on a cover here: the lamp is up, the cover outlined, the others dimmed.</summary>
    public bool Lit
    {
        get => _lit;
        internal set
        {
            if (_lit == value) return;
            _lit = value;
            Classes.Set("lit", value);
            ShowCurrent();
        }
    }

    /// <summary>The risen cover's place in the row, or -1.</summary>
    public int Current => _current;
    public Control? CurrentCover => _current >= 0 && _current < _slots.Count ? _slots[_current].Cover : null;

    /// <summary>Focus came to a cover (also when it was already the risen one).</summary>
    public event Action<Control>? CoverFocused;

    /// <summary>Stands these covers on the floor; the first is the current one unless <paramref name="current"/> says another (-1: none).</summary>
    public void SetCovers(IEnumerable<Control> covers, int current = 0)
    {
        foreach (var slot in _slots) slot.Child = null;
        _slots.Clear();
        Row.Children.Clear();
        foreach (var cover in covers)
        {
            Detach(cover);
            cover.Classes.Set("floor", true);
            cover.Classes.Set("tall", Classes.Contains("tall"));
            cover.Classes.Set("low", Classes.Contains("low"));
            cover.Classes.Set("current", false);
            cover.Width = Stand.Width;
            cover.Height = Stand.Height;
            var slot = new FloorSlot(cover);
            _slots.Add(slot);
            Row.Children.Add(slot);
        }
        NameAll();
        // The last cover can rise too: the row ends where it does, not where it stands at rest.
        if (_slots.Count > 0 && Stand.StepAside > T.Floor.Gap)
            Row.Children.Add(new Control { Width = Stand.StepAside - T.Floor.Gap, IsHitTestVisible = false });
        _current = -1;
        _placed = false;
        _lit = false;
        Classes.Set("lit", false);
        _current = Math.Clamp(current, -1, _slots.Count - 1);
        ShowCurrent();
    }

    /// <summary>Takes a cover off whatever held it, so it can stand here (a page keeps its covers over a rebuild).</summary>
    public static void Detach(Control cover)
    {
        switch (cover.Parent)
        {
            case FloorSlot slot: slot.Child = null; break;
            case Panel panel: panel.Children.Remove(cover); break;
        }
    }

    /// <summary>The scale a cover on a floor has while it shows focus (null: not on one), for the edge bump.</summary>
    public static double? RiseOf(Control c) => c.Parent is FloorGrid ? T.Floor.Grid.Rise : c.Parent is FloorSlot { Parent: StackPanel { Parent: Content { Parent: ScrollViewer { Parent: FloorShelf shelf } } } } ? shelf.Stand.Rise : null;

    private void OnCoverFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Control c || _slots.FindIndex(s => ReferenceEquals(s.Cover, c)) is not (>= 0 and var index)) return;
        bool same = index == _current;
        _current = index;
        // Once: told twice, the lamp's light was there at once instead of coming up.
        if (!_lit) Lit = true; // shows the current cover too
        else if (!same) ShowCurrent();
        CoverFocused?.Invoke(c);
    }

    /// <summary>Makes another cover the risen one without focus (the page shows its picture).</summary>
    public void SetCurrent(int index)
    {
        if (index == _current) return;
        _current = index;
        ShowCurrent();
    }

    private double XOf(int index) => Math.Max(0, index) * Stand.Pitch;

    private void ShowCurrent()
    {
        bool risen = Risen;
        for (int i = 0; i < _slots.Count; i++)
        {
            bool on = risen && i == _current;
            _slots[i].Cover.Classes.Set("current", on);
            _slots[i].ZIndex = on ? 1 : 0;
            _slots[i].Aside = risen && i > _current ? Stand.StepAside : 0;
            if (_captions?.Children[i] is not FloorSlot { Cover: TextBlock caption } under) continue;
            under.Aside = _slots[i].Aside;
            caption.MaxWidth = on ? Stand.FocusWidth : Stand.Width;
            caption.Classes.Set("tertiary", !on);
        }
        var cover = CurrentCover;
        var name = cover is CouchTile tile ? (tile.Title ?? "", tile.Subtitle ?? "") : ("", "");
        bool slides = _placed && !CouchMotion.Reduced && IsLoaded && _lamp.Opacity > 0;
        var to = FloorMotion.Slide(XOf(_current));
        foreach (var part in new Control[] { _lamp, _contact })
        {
            // Lit from dark (focus comes to this shelf): the light comes up where the cover is,
            // it does not slide in from the last one.
            CouchMotion.TakeOver(part, slides ? [.. Slide(), .. Fade()] : Fade());
            part.RenderTransform = to;
        }
        _lamp.Opacity = !risen ? 0 : _lit ? 1 : T.Floor.LampAway;
        _contact.Opacity = risen ? 1 : 0;
        if (_shown != name || !_placed)
        {
            // The name changes where it stands: out at once, the next one fades in under its cover.
            _name.Transitions = null;
            _name.Opacity = 0;
            SetName(name);
        }
        PlaceName();
        _name.Transitions = IsLoaded ? CouchMotion.SwapIn() : null;
        // Under a risen cover only; a cover with no art says its name itself, and still does here.
        _name.Opacity = risen ? 1 : 0;
        _placed = true;
        FadePassed();
    }

    private void NameAll()
    {
        if (_captions is null) return;
        _captions.Children.Clear();
        for (int i = 0; i < _slots.Count; i++)
        {
            var name = new TextBlock
            {
                Text = (_slots[i].Cover as CouchTile)?.Title, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            name.Classes.Add("floor-name");
            _captions.Children.Add(new FloorSlot(name)
            {
                Width = Stand.FocusWidth, Margin = new Thickness(XOf(i), 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            });
        }
    }

    private void SetName((string Title, string Note) name)
    {
        _shown = name;
        Say(_name, name.Title, name.Note);
        MeasureName();
    }

    /// <summary>A cover's name under a floor, and its quieter note after it.</summary>
    internal static void Say(TextBlock line, string title, string note)
    {
        line.Inlines = [new Avalonia.Controls.Documents.Run(title)];
        if (note.Length > 0) line.Inlines.Add(Quiet(" · " + note));
    }

    private void MeasureName()
    {
        if (!IsLoaded) return; // not styled yet: measured then
        _name.Measure(Size.Infinity);
        _nameWidth = _name.DesiredSize.Width;
    }

    /// <summary>The risen cover's own words changed where it stands (a download moved on): written again, no fade.</summary>
    public void RefreshName()
    {
        if (CurrentCover is CouchTile tile && _shown != (tile.Title ?? "", tile.Subtitle ?? "")) SetName((tile.Title ?? "", tile.Subtitle ?? ""));
    }

    /// <summary>
    /// Covers scrolled past the first column fade as they go, instead of standing cut at the
    /// screen's edge: worked out from the scroller's place, so it follows the glide exactly, and
    /// no mask is drawn over the row.
    /// </summary>
    private void FadePassed()
    {
        double at = _scroll.Offset.X;
        for (int i = 0; i < _slots.Count; i++)
        {
            double o = Math.Clamp(1 - (at - XOf(i)) / Stand.Pitch, 0, 1);
            if (Math.Abs(_slots[i].Opacity - o) > 0.001)
            {
                _slots[i].Opacity = o;
                if (_captions is not null) _captions.Children[i].Opacity = o;
            }
            if (XOf(i) > at + T.ReferenceWidth && _slots[i].Opacity == 1) break;
        }
    }

    internal static Transitions Slide() =>
        [new TransformOperationsTransition { Property = RenderTransformProperty, Duration = CouchMotion.FocusMoveTime, Easing = CouchMotion.FocusMoveEasing }];

    internal static Transitions Fade() =>
        [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.Reduced ? CouchMotion.ReducedFadeTime : CouchMotion.FocusFillTime, Easing = CouchMotion.Reduced ? CouchMotion.ReducedFadeEasing : CouchMotion.FocusFillEasing }];

    internal static Border Glow(string brush, double width, double height, double left, double top)
    {
        var b = new Border
        {
            Width = width,
            Height = height,
            Margin = new Thickness(left, top, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable(brush));
        return b;
    }
}
