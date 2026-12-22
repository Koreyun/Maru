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
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// Home's and Watch's layout: the top shelf fills the page with the risen
/// cover's picture, its words at the top left; one floor runs across near the foot with one shelf of
/// covers on it, the shelves' names in a line over them. Up and Down change shelf: the next one
/// fades in on the same floor, so the page itself never scrolls. Up from the first goes to the
/// buttons. The shelves stand one under the other in a scroller this moves (never a glide), so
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
        string? shown = ShownRow < _rows.Count && FocusedRow >= 0 ? _rows[ShownRow].Title : null;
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
        MarkShown();
        Place();
    }

    private static bool Same(object? tag, object key) => tag is string a && key is string b ? string.Equals(a, b, StringComparison.OrdinalIgnoreCase) : Equals(tag, key);

    private void OnFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual v) return;
        int row = _rows.FindIndex(r => r.IsVisualAncestorOf(v));
        FocusedRow = row;
        if (row >= 0) { Show(row); return; }
        if (!_shelf.IsVisualAncestorOf(v)) return;
        // The buttons: they act on the risen cover, so it is always one that can be seen. B from far
        // down or along comes here with the rows back at their start: the first shelf, its first cover.
        Avalonia.Threading.Dispatcher.UIThread.Post(Settle, Avalonia.Threading.DispatcherPriority.Input);
    }

    private void Settle()
    {
        if (FocusedRow >= 0 || _rows.Count == 0) return;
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
