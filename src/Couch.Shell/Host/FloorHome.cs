using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// Home's and Watch's layout: the top shelf fills the page with the risen
/// cover's picture, its words at the top left; one floor runs across near the foot with one shelf of
/// covers on it, the shelves' names in a line over them. Up and Down change shelf: the next one
/// fades in on the same floor, so the page itself never scrolls. Each shelf has the buttons over it
/// as its own: Up from a cover, on any shelf, goes to them, and Up again to the shelf before
/// (<see cref="HandleAction"/>; it went past them, so only the first shelf's could be reached). The shelves stand one under the other in a scroller this moves (never a glide), so
/// where focus goes is worked out as on every page (FocusController).
/// </summary>
public sealed class FloorHome : Panel
{
    private readonly TopShelf _shelf;
    private readonly StackPanel _stack = new();
    private readonly ScrollViewer _deck;
    private readonly StackPanel _names = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = T.Floor.ShelfNameGap,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.HomeNamesY, 0, 0),
    };
    private readonly FloorLine _line = new() { Margin = new Thickness(0, T.Floor.HomeLineY, 0, 0) };
    private List<FloorShelf> _rows = [];

    /// <summary>The covers' band: from over the tallest cover to the page's foot.</summary>
    public static double DeckHeight => T.ReferenceHeight - T.Floor.HomeDeckTop;

    public FloorHome(TopShelf shelf)
    {
        _shelf = shelf;
        _shelf.Floor = true;
        _deck = new ScrollViewer
        {
            Content = _stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalAlignment = VerticalAlignment.Top,
            Height = DeckHeight,
            Margin = new Thickness(0, T.Floor.HomeDeckTop, 0, 0),
        };
        FocusScroller.SetManaged(_deck, true);
        Children.Add(_shelf);
        Children.Add(_names);
        Children.Add(_deck);
        Children.Add(_line); // over the covers' shadows
        AddHandler(GotFocusEvent, OnFocus, RoutingStrategies.Bubble);
        Loaded += (_, _) => MarkShown(); // the names' widths are known once they are styled
        // Nothing else moves the band (the right stick scrolls a page's first scroller).
        _deck.ScrollChanged += (_, _) => Place();
        _deck.LayoutUpdated += (_, _) => Place();
    }

    /// <summary>Changes land at once (screenshots).</summary>
    public bool Instant { get; set; }

    /// <summary>The shelves, first to last.</summary>
    public IReadOnlyList<FloorShelf> RowBlocks => _rows;

    /// <summary>The band's scroller (tests).</summary>
    public ScrollViewer RowsScroller => _deck;

    /// <summary>The shelf with focus, or -1 (the buttons, or nothing).</summary>
    public int FocusedRow { get; private set; } = -1;

    /// <summary>The shelf on the floor now.</summary>
    public int ShownRow { get; private set; }

    private bool _buttonsHere;

    /// <summary>The buttons were gone to from a shelf under the first: they act for its risen cover, and it stays on the floor.</summary>
    public bool BelowTop => _buttonsHere && ShownRow > 0;

    /// <summary>The shelf names as shown over the covers (tests).</summary>
    public StackPanel Names => _names;

    /// <summary>The risen cover: the one whose picture the page shows.</summary>
    public Control? CurrentCover => ShownRow < _rows.Count ? _rows[ShownRow].CurrentCover : null;

    /// <summary>The name under the floor, in page places (the hint bar keeps clear of it).</summary>
    public Rect? NameBox => ShownRow < _rows.Count && _rows[ShownRow].ShownName.Length > 0
        ? _rows[ShownRow].NameBox.Translate(new Vector(0, T.Floor.HomeDeckTop)) : null;

    /// <summary>The risen cover changed: the page shows its picture and words.</summary>
    public event Action<Control>? CoverShown;

    /// <summary>
    /// Puts these shelves on the floor. The one named as the last one shown stays on it, if it is still
    /// there; on it, the cover tagged <paramref name="key"/> is risen (none when it has none).
    /// </summary>
    public void SetRows(IEnumerable<(string Title, IReadOnlyList<Control> Covers)> rows, object? key)
    {
        string? shown = ShownRow < _rows.Count && (FocusedRow >= 0 || BelowTop) ? _rows[ShownRow].Title : null;
        _stack.Children.Clear();
        _names.Children.Clear();
        var made = new List<FloorShelf>();
        foreach (var (title, covers) in rows)
        {
            var shelf = new FloorShelf(T.Floor.Home, T.Floor.HomeLineY - T.Floor.HomeDeckTop, line: false, keepsCurrent: true) { Title = title, Height = DeckHeight };
            int at = key is null ? -1 : covers.ToList().FindIndex(c => Same(c.Tag, key));
            shelf.SetCovers(covers, at);
            shelf.CoverFocused += cover => CoverShown?.Invoke(cover);
            made.Add(shelf);
            _stack.Children.Add(shelf);
            var name = new TextBlock { Text = title, TextWrapping = TextWrapping.NoWrap };
            name.Classes.Add("shelf-name");
            _names.Children.Add(name);
        }
        _rows = made;
        _line.IsVisible = _names.IsVisible = made.Count > 0;
        ShownRow = Math.Max(0, made.FindIndex(r => r.Title == shown));
        _buttonsHere &= ShownRow > 0;
        // The buttons have to act for a cover that stands there: the one they were on may be gone.
        if (BelowTop && _rows[ShownRow].Current < 0) _rows[ShownRow].SetCurrent(0);
        MarkShown();
        Place();
    }

    private static bool Same(object? tag, object key) => tag is string a && key is string b ? string.Equals(a, b, StringComparison.OrdinalIgnoreCase) : Equals(tag, key);

    private void OnFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual v) return;
        int row = _rows.FindIndex(r => r.IsVisualAncestorOf(v));
        FocusedRow = row;
        if (row >= 0) { _buttonsHere = false; Show(row); return; }
        if (!_shelf.IsVisualAncestorOf(v)) return;
        if (e.NavigationMethod == NavigationMethod.Pointer) _buttonsHere = true; // a click on them is for what they show
        // The buttons: they act on the risen cover, so it is always one that can be seen. B from far
        // down or along comes here with the rows back at their start: the first shelf, its first cover.
        Avalonia.Threading.Dispatcher.UIThread.Post(Settle, Avalonia.Threading.DispatcherPriority.Input);
    }

    /// <summary>
    /// Up from any cover: the first of the buttons, for that cover. Up (or LT) from the buttons of a shelf under the
    /// first: the shelf before, on the cover it was left on. Down from any of the buttons: the cover they
    /// act for (from "+" over a shelf of one or two covers Down found none under it). The first shelf's own Up from the
    /// buttons is the page's (Watch's line of places, Home's edge). The page asks this first.
    /// </summary>
    public bool HandleAction(NavAction action)
    {
        if (action is not (NavAction.Up or NavAction.PageUp or NavAction.Down) || ShownRow >= _rows.Count || FocusController.Focused(this) is not { } focused) return false;
        if (_shelf.IsVisualAncestorOf(focused))
        {
            int row = action == NavAction.Down ? ShownRow : ShownRow - 1;
            if (row < 0) return false;
            var cover = _rows[row].CurrentCover ?? _rows[row].Covers.FirstOrDefault(c => c.Focusable && c.IsVisible);
            return cover?.Focus(NavigationMethod.Directional) == true;
        }
        if (action != NavAction.Up || !_rows[ShownRow].IsVisualAncestorOf(focused)) return false;
        // Play, wherever along the shelf the cover stands, as in Music and on a show's page.
        if (FocusController.Candidates(_shelf).FirstOrDefault() is not { } to) return false;
        _buttonsHere = true;
        return to.Focus(NavigationMethod.Directional);
    }

    /// <summary>B on the buttons of a shelf under the first: they are the first shelf's again.</summary>
    public void ToTop()
    {
        _buttonsHere = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(Settle, Avalonia.Threading.DispatcherPriority.Input);
    }

    private void Settle()
    {
        if (FocusedRow >= 0 || BelowTop || _rows.Count == 0) return;
        bool moved = ShownRow != 0;
        Show(0);
        var first = _rows[0];
        double at = first.Current * first.Stand.Pitch - FocusScroller.TargetOffset(first.Scroller).X;
        if (first.Current >= 0 && at > -1 && at + first.Stand.FocusWidth <= T.ReferenceWidth - T.SafeArea.Horizontal)
        {
            if (moved) CoverShown?.Invoke(first.CurrentCover!);
            return;
        }
        if (first.Current < 0 && !moved) return; // the page's own choice, which no cover stands for
        first.SetCurrent(0);
        if (first.CurrentCover is { } cover) CoverShown?.Invoke(cover);
    }

    /// <summary>The next shelf takes the floor: there at once, fading in where the last one stood.</summary>
    private void Show(int row)
    {
        if (row == ShownRow) return;
        ShownRow = row;
        var shelf = _rows[row];
        if (!Instant && IsLoaded)
        {
            CouchMotion.Arrive(shelf);
        }
        Place();
        MarkShown();
    }

    private void Place()
    {
        double y = ShownRow * DeckHeight;
        if (Math.Abs(_deck.Offset.Y - y) < 0.5 || _deck.Extent.Height < y + DeckHeight - 1) return;
        _deck.Offset = new Vector(0, y);
    }

    /// <summary>The shown shelf's name is primary, the others quiet. A long line moves along with it, and only whole names show: none is cut by the screen's edge.</summary>
    private void MarkShown()
    {
        double room = T.ReferenceWidth - 2 * T.SafeArea.Horizontal, right = 0, shift = 0;
        for (int i = 0; i < _names.Children.Count; i++)
        {
            var name = _names.Children[i];
            name.Classes.Set("tertiary", i != ShownRow);
            if (IsLoaded) name.Measure(Size.Infinity);
            right += name.DesiredSize.Width + (i == 0 ? 0 : T.Floor.ShelfNameGap);
            if (i == ShownRow) shift = Math.Max(0, right - room);
        }
        double left = -shift;
        foreach (var name in _names.Children)
        {
            name.Opacity = left > -0.5 && left + name.DesiredSize.Width <= room + 0.5 ? 1 : 0;
            left += name.DesiredSize.Width + T.Floor.ShelfNameGap;
        }
        _names.RenderTransform = shift > 0 ? new TranslateTransform(-shift, 0) : null;
    }
}
