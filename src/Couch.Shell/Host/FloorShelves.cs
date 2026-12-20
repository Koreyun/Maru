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
using Couch.Shell.Design.Controls;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Host;

/// <summary>
/// A page of shelves, each on its own wood floor with its name over it (the Games space, DESIGN.md
/// "Games"): two fit under the page's fixed header. The shelf with focus is always the first in view,
/// so its name, its lamp and the hint bar never meet; the page moves by whole shelves.
/// </summary>
public sealed class FloorShelves : Panel
{
    private readonly StackPanel _stack = new();
    private readonly ScrollViewer _scroll;
    private List<FloorShelf> _rows = [];

    /// <summary>Where the first shelf's name starts: its floor is at Floor.GamesLineY.</summary>
    public static double Top => T.Floor.GamesLineY - FloorShelf.FloorUnderLabel(T.Floor.Shelf);

    public FloorShelves()
    {
        Margin = new Thickness(0, Top, 0, 0);
        _scroll = new ScrollViewer
        {
            Content = _stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        // Room under the last shelf for it to come first in view.
        _stack.Margin = new Thickness(0, 0, 0, T.ReferenceHeight - Top - T.Floor.ShelfPitch);
        FocusScroller.SetManaged(_scroll, true);
        Children.Add(_scroll);
        AddHandler(GotFocusEvent, OnFocus, RoutingStrategies.Bubble);
    }

    /// <summary>The shelves, top to bottom.</summary>
    public IReadOnlyList<FloorShelf> RowBlocks => _rows;

    /// <summary>The shelves' scroller (tests).</summary>
    public ScrollViewer RowsScroller => _scroll;

    /// <summary>The shelf with focus, or the last that had it.</summary>
    public int FocusedRow { get; private set; }

    /// <summary>A shelf of these covers with its name and count, not yet on the page.</summary>
    public static FloorShelf Shelf(string title, IEnumerable<Control> covers, int? count)
    {
        var shelf = new FloorShelf(T.Floor.Shelf, FloorShelf.FloorUnderLabel(T.Floor.Shelf)) { Title = title, Height = T.Floor.ShelfPitch };
        shelf.ShowLabel(count);
        shelf.SetCovers(covers);
        return shelf;
    }

    public void SetRows(IEnumerable<FloorShelf> rows)
    {
        _stack.Children.Clear();
        _rows = [.. rows];
        foreach (var row in _rows) _stack.Children.Add(row);
        FocusedRow = Math.Clamp(FocusedRow, 0, Math.Max(0, _rows.Count - 1));
    }

    private void OnFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual v || _rows.FindIndex(r => r.IsVisualAncestorOf(v)) is not (>= 0 and var row)) return;
        FocusedRow = row;
        FocusScroller.GlideTo(_scroll, 0, row * T.Floor.ShelfPitch);
    }
}
