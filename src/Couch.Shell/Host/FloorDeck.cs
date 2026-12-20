using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// Shelves that share one wood floor, one at a time, their names in a line over the covers (Music;
/// Home's own is FloorHome, which also moves Home's picture). Up and Down change shelf and the next
/// one fades in where the last one stood, so the page itself never scrolls. The shelves stand one
/// under the other in a scroller this moves, so where focus goes is worked out as on every page.
/// </summary>
public sealed class FloorDeck : Panel
{
    private readonly T.Floor.Stand _stand;
    private readonly double _top, _height;
    private readonly StackPanel _stack = new();
    private readonly ScrollViewer _deck;
    private readonly StackPanel _names;
    private readonly FloorLine _line;
    private List<FloorShelf> _rows = [];

    /// <param name="stand">The covers' size.</param>
    /// <param name="lineY">The floor, from the top of the page.</param>
    public FloorDeck(T.Floor.Stand stand, double lineY)
    {
        _stand = stand;
        _top = lineY - stand.FocusHeight - T.Space.L;
        _height = T.ReferenceHeight - _top;
        _names = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Floor.ShelfNameGap,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(T.SafeArea.Horizontal, lineY - stand.FocusHeight - T.Floor.ShelfNameOver - T.Type.Caption.LineHeight * ShellAccessibility.Current.TextScale, 0, 0),
        };
        _line = new FloorLine(wood: true) { Margin = new Thickness(0, lineY, 0, 0) };
        _deck = new ScrollViewer
        {
            Content = _stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalAlignment = VerticalAlignment.Top,
            Height = _height,
            Margin = new Thickness(0, _top, 0, 0),
        };
        FocusScroller.SetManaged(_deck, true);
        Children.Add(_names);
        Children.Add(_deck);
        Children.Add(_line); // over the covers' shadows
        AddHandler(GotFocusEvent, OnFocus, RoutingStrategies.Bubble);
        // Nothing else moves the band (the right stick scrolls a page's first scroller).
        _deck.ScrollChanged += (_, _) => Place();
        _deck.LayoutUpdated += (_, _) => Place();
    }

    /// <summary>Changes land at once (screenshots).</summary>
    public bool Instant { get; set; }

    /// <summary>The shelves, first to last.</summary>
    public IReadOnlyList<FloorShelf> RowBlocks => _rows;

    /// <summary>The shelf on the floor now.</summary>
    public int ShownRow { get; private set; }

    /// <summary>The shelf names over the covers (tests).</summary>
    public IReadOnlyList<string> Names => [.. _names.Children.OfType<TextBlock>().Select(t => t.Text ?? "")];

    /// <summary>The name under the floor, in page places (the hint bar keeps clear of it).</summary>
    public Rect? NameBox => ShownRow < _rows.Count && _rows[ShownRow].ShownName.Length > 0 ? _rows[ShownRow].NameBox.Translate(new Vector(0, _top)) : null;

    /// <summary>Puts these shelves on the floor; the one shown stays, by its name, with the cover of this tag risen.</summary>
    public void SetRows(IEnumerable<(string Title, IReadOnlyList<Control> Covers)> rows, string? key = null)
    {
        string? shown = ShownRow < _rows.Count ? _rows[ShownRow].Title : null;
        _stack.Children.Clear();
        _names.Children.Clear();
        _rows = [];
        foreach (var (title, covers) in rows)
        {
            var shelf = new FloorShelf(_stand, _height - (T.ReferenceHeight - _line.Margin.Top), line: false) { Title = title, Height = _height };
            shelf.SetCovers(covers, key is null ? 0 : Math.Max(0, covers.ToList().FindIndex(c => Equals(c.Tag, key))));
            _rows.Add(shelf);
            _stack.Children.Add(shelf);
            var name = new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
            name.Classes.Add("shelf-name");
            _names.Children.Add(name);
        }
        _line.IsVisible = _rows.Count > 0;
        ShownRow = Math.Max(0, _rows.FindIndex(r => r.Title == shown));
        Place();
        MarkShown();
    }

    private void OnFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual v || _rows.FindIndex(r => r.IsVisualAncestorOf(v)) is not (>= 0 and var row) || row == ShownRow) return;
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
        double y = ShownRow * _height;
        if (Math.Abs(_deck.Offset.Y - y) < 0.5 || _deck.Extent.Height < y + _height - 1) return;
        _deck.Offset = new Vector(0, y);
    }

    private void MarkShown()
    {
        for (int i = 0; i < _names.Children.Count; i++) _names.Children[i].Classes.Set("tertiary", i != ShownRow);
    }
}
