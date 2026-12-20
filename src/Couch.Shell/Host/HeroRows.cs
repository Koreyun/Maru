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
using Avalonia.VisualTree;
using Couch.Core.Design;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// A top shelf over rows of tiles, laid out by the tvOS rule (Core HeroRowsPlan): on the shelf or
/// the first row, the shelf is full size with one whole row under it and the next row's title
/// peeking; each Down past that moves the rows up by one row and shrinks the shelf to its compact
/// height (name and details only); Up to the first row restores it. The focused row is always
/// whole on screen with its title, rows that would be cut by the bottom edge never show their
/// tiles, and rows scrolled away above fade out. Home and Films and shows use it, so both move
/// the same way. Every row starts on the safe margin and keeps the focused tile there
/// (FocusScroller's row rule).
/// </summary>
public sealed class HeroRows : Grid, ISettlingLayout
{
    private readonly TopShelf _hero;
    private readonly Panel _heroHost = new() { ClipToBounds = false };
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll;
    private readonly List<Row> _list = [];
    private readonly ScrollFollower _height = new(T.Size.TopShelfHeight);
    private bool _running, _planned;
    private TimeSpan _last;

    private sealed record Row(Control Block, Control Title, Control Tiles);

    public HeroRows(TopShelf hero)
    {
        _hero = hero;
        RowDefinitions = new RowDefinitions("Auto,*");
        // The shelf fills its host, whose height the plan moves; the art inside keeps its frame.
        hero.Height = double.NaN;
        hero.VerticalAlignment = VerticalAlignment.Stretch;
        _heroHost.Height = T.Size.TopShelfHeight;
        _heroHost.Children.Add(hero);
        Children.Add(_heroHost);

        // Room after the last row, so even the last row can scroll up to the top place. The rows
        // reach ShelfEdgeFade up under the shelf's foot, where they fade in: a row sliding away
        // under the shrinking shelf softens out instead of being cut by a hard line.
        _rows.Margin = new Thickness(0, T.Size.ShelfEdgeFade, 0, T.ReferenceHeight);
        _scroll = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        FocusScroller.SetManaged(_scroll, true);
        _scroll.Margin = new Thickness(0, -T.Size.ShelfEdgeFade, 0, 0);
        _scroll.OpacityMask = ScreenCanvas.Resource<IBrush>("ShelfEdgeFade");
        SetRow(_scroll, 1);
        Children.Add(_scroll);

        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble);
        LayoutUpdated += (_, _) => { if (!_planned && _list.Count > 0 && _list.All(r => r.Block.Bounds.Height > 0)) Apply(animate: false); };
    }

    /// <summary>Changes land at once (screenshots).</summary>
    public bool Instant { get; set; }

    /// <summary>The row holding focus, or -1 (the shelf, or nothing yet).</summary>
    public int FocusedRow { get; private set; } = -1;

    /// <summary>Where the page stands now (target values; the motion may still be on its way).</summary>
    public HeroRowsLayout Plan { get; private set; } = HeroRowsPlan.For(-1, [], T.Type.Subtitle.LineHeight);

    /// <summary>The rows, top to bottom (for tests and screenshots).</summary>
    public IReadOnlyList<Control> RowBlocks => [.. _list.Select(r => r.Block)];

    /// <summary>The scroller the rows move in.</summary>
    public ScrollViewer RowsScroller => _scroll;

    /// <summary>The shelf's height once its motion ends (the rows sit right under it).</summary>
    public double TargetShelfHeight => _height.Target;

    /// <summary>The rows sit under the shelf: while it grows or shrinks, they are where they will be once it has.</summary>
    public Vector SettledShift(Visual child) =>
        ReferenceEquals(child, _scroll) ? new Vector(0, _height.Target - _heroHost.Bounds.Height) : default;

    /// <summary>
    /// How far a focused tile reaches above its row at rest: half of what the lift adds to the
    /// tallest tile a row holds (a cover or Watch's feature card), its ring standing off the edge,
    /// lifted too, and a pixel either side for the spring's overshoot and the ring's soft edge.
    /// </summary>
    public static double FocusReach =>
        Math.Max(T.Size.TileHeight, T.Size.TileFeatureHeight) * (T.Focus.Scale - 1) / 2
        + (T.Focus.TileRingGap + T.Focus.TileRingWidth) * T.Focus.Scale + 2;

    /// <summary>What the focused tile reaches above the gap under a row's title (the scroller is stretched up by this).</summary>
    public static double RingReach => Math.Max(0, Math.Ceiling(FocusReach - T.Space.M));

    /// <summary>How far a row's title is drawn above its place, clear of the lifted tile's ring.</summary>
    public const double TitleClearance = T.Space.Xs;

    /// <summary>Replaces the rows. Each is a title and a horizontal panel of tiles (same-size tiles, Xl apart).</summary>
    public void SetRows(IEnumerable<(string Title, Panel Tiles)> rows)
    {
        _rows.Children.Clear();
        _list.Clear();
        foreach (var (title, tiles) in rows)
        {
            var label = PageParts.RowTitle(title);
            label.Margin = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal, 0);
            // The lifted tile's ring reached about 3 px into the title's letters ("Under 2 hours"):
            // the title is drawn a little higher, into the room under the row above. Drawn only:
            // every row keeps its place and height (there is no height to spare above the hints).
            label.RenderTransform = new Avalonia.Media.TranslateTransform(0, -TitleClearance);
            // The gap under the title leaves room for the lift; the room after the tiles, for its shadow.
            // The row's scroller clips, and the lifted tile's ring stands further out than that gap
            // (its top was cut off on every row, overnight sweep 2026-12-14): the scroller reaches up
            // over the title's foot by the difference and the tiles move down by as much, so nothing
            // moves on screen and the rows keep their heights.
            tiles.Margin = new Thickness(T.SafeArea.Horizontal, T.Space.M + RingReach, T.Size.RowEndRoom, T.Space.Xxl);
            var scroller = new ScrollViewer
            {
                Content = tiles,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, -RingReach, 0, 0),
            };
            PageParts.FadeLeadingEdge(scroller);
            var block = new StackPanel { Children = { label, scroller } };
            _rows.Children.Add(block);
            _list.Add(new Row(block, label, scroller));
        }
        FocusedRow = -1;
        _planned = false;
        InvalidateMeasure();
    }

    /// <summary>The plan for a focus position from the rows as laid out (heights in design pixels).</summary>
    public HeroRowsLayout PlanFor(int focusedRow) =>
        HeroRowsPlan.For(focusedRow, [.. _list.Select(r => r.Block.Bounds.Height)],
            _list.Count > 0 ? _list[0].Title.Bounds.Height : T.Type.Subtitle.LineHeight);

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual v) return;
        int index = _list.FindIndex(r => r.Block.IsVisualAncestorOf(v));
        if (index == FocusedRow && _planned) return;
        FocusedRow = index;
        Apply(animate: true);
    }

    private void Apply(bool animate)
    {
        if (_list.Any(r => r.Block.Bounds.Height <= 0)) return; // not laid out yet: LayoutUpdated comes back
        _planned = true;
        Plan = PlanFor(FocusedRow);
        bool now = !animate || Instant || !FocusScroller.Animate || TopLevel.GetTopLevel(this) is null;
        _hero.Compact = Plan.Compact;
        if (!Plan.Compact) _hero.FitHeight = Plan.HeroHeight;
        for (int i = 0; i < _list.Count; i++)
        {
            var show = Plan.Rows[i];
            SetOpacity(_list[i].Title, show == RowShow.Hidden ? 0 : 1, now);
            SetOpacity(_list[i].Tiles, show == RowShow.Full ? 1 : 0, now);
        }
        FocusScroller.GlideTo(_scroll, 0, Plan.Offset);
        // Reduced motion: the shelf's height lands at once (the rows' fades above are its cross-fade).
        if (now || CouchMotion.Reduced)
        {
            _height.Jump(Plan.HeroHeight);
            _heroHost.Height = Plan.HeroHeight;
            return;
        }
        _height.SetTarget(Plan.HeroHeight);
        if (_height.Settled) { _heroHost.Height = Plan.HeroHeight; return; }
        if (_running) return;
        _running = true;
        _last = TimeSpan.MinValue;
        TopLevel.GetTopLevel(this)!.RequestAnimationFrame(Frame);
    }

    /// <summary>
    /// A row going away (scrolled off above, or no longer fitting) fades out quickly (Swap), so the
    /// scroller's edge never slices a row still visible; a row coming in fades in with the glide.
    /// </summary>
    private static void SetOpacity(Control c, double value, bool now)
    {
        if (c.Opacity == value) return;
        if (now)
        {
            c.Transitions = null;
            c.Opacity = value;
            return;
        }
        CouchMotion.TakeOver(c, value < c.Opacity
            ? [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.SwapTime, Easing = CouchMotion.SwapEasing }]
            : [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ScrollTime, Easing = CouchMotion.ScrollEasing }]);
        c.Opacity = value;
    }

    /// <summary>The shelf's height follows the same spring as the scroll, so shelf and rows move as one.</summary>
    private void Frame(TimeSpan now)
    {
        var dt = _last == TimeSpan.MinValue ? TimeSpan.FromMilliseconds(16) : now - _last;
        _last = now;
        _heroHost.Height = _height.Step(FocusScroller.FrameStep(dt));
        if (_height.Settled || TopLevel.GetTopLevel(this) is not { } top)
        {
            _heroHost.Height = _height.Target;
            _running = false;
            return;
        }
        top.RequestAnimationFrame(Frame);
    }
}
