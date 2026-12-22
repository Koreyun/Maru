using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>What a long list of covers is made from.</summary>
public interface IFloorCovers
{
    int Count { get; }

    /// <summary>A cover that shows nothing yet.</summary>
    CouchTile Make();

    /// <summary>The cover stands for this item from now on, whatever it showed before.</summary>
    void Show(CouchTile cover, int index);

    /// <summary>The cover is on screen (true) or only near it: what is on screen loads first.</summary>
    void OnScreen(CouchTile cover, bool on);

    /// <summary>The cover shows nothing now and waits to be used again.</summary>
    void Clear(CouchTile cover);
}

/// <summary>
/// A long list on the floors: every one of 785 films as a control made each press walk them all, each
/// frame of a glide tell them all where they stood, and going to a tile dim them all. Only the rows on
/// screen and <see cref="Around"/> either side of them have covers here, so a list costs the same
/// however long it is. A row that is left behind is used again for one coming up, each cover in its
/// own column (a run up or down keeps its column by the cover it started from).
///
/// Always there besides: the first row (B goes to it, and a page starts on it) and the rows around the
/// cover with focus. Children stay in the list's order.
/// </summary>
public sealed partial class FloorGrid
{
    /// <summary>Rows kept ready over and under what is on screen, and over and under the focus: LT and RT go nearly a screen.</summary>
    public const int Around = 3;

    /// <summary>The rows there before the first frame: those on screen, and the one under them.</summary>
    private const int FirstRows = 3;

    private sealed class Row(int index, List<CouchTile> covers)
    {
        public int Index = index;
        public readonly List<CouchTile> Covers = covers;
        public readonly FloorLine Line = NewLine();
        public readonly TextBlock Words = NewWords();
        public bool? OnScreen;
    }

    private IFloorCovers? _source;
    private readonly SortedList<int, Row> _made = [];
    private readonly Stack<Row> _spare = new();
    private ScrollViewer? _scroller;
    private int _openAt;
    private bool _opening; // the rows it opens at are kept until the cursor has come to them
    private bool _asked;
    private TimeSpan _lastRow = TimeSpan.MinValue;

    private int RowCount => _source is null ? 0 : (_source.Count + T.Floor.GridColumns - 1) / T.Floor.GridColumns;

    /// <summary>Rows near the screen still to be made (tests).</summary>
    public int ToMake => _source is null ? 0 : Wanted().Count(r => !_made.ContainsKey(r));

    /// <summary>Shows this list, with the rows around item <paramref name="at"/> there at once.</summary>
    public void Fill(IFloorCovers source, int at = 0)
    {
        _source = source;
        _openAt = Math.Clamp(at, 0, Math.Max(0, source.Count - 1)) / T.Floor.GridColumns;
        _opening = true;
        _behind.Children.Clear();
        _over.Children.Clear();
        _behind.Children.AddRange([_lamp, _contact]); // over every floor line
        _over.Children.Add(_name);
        MakeRows(all: !StagedTiles.Enabled);
    }

    /// <summary>The item a cover stands for, or -1.</summary>
    public int IndexOf(CouchTile cover)
    {
        foreach (var row in _made.Values)
            if (row.Covers.IndexOf(cover) is >= 0 and var column) return row.Index * T.Floor.GridColumns + column;
        return -1;
    }

    /// <summary>The cover that stands for an item, or null when its row is not there.</summary>
    public CouchTile? CoverAt(int index) =>
        _made.TryGetValue(index / T.Floor.GridColumns, out var row) && _source is not null && index < _source.Count ? row.Covers[index % T.Floor.GridColumns] : null;

    /// <summary>Goes on making the rows near the screen (the page is shown again).</summary>
    public void Resume() => MakeRows(all: !StagedTiles.Enabled);

    private bool LaidOut => _scroller is { Viewport.Height: > 0 };

    /// <summary>The rows on screen now, or where the list opens before it has been laid out.</summary>
    private (int First, int Last) Seen()
    {
        if (_scroller is not { Viewport.Height: > 0 } sv) return (_openAt, _openAt + FirstRows - 1);
        double top = sv.Offset.Y - Margin.Top;
        // A row's name stands in the gap under it, its words in the one over it.
        return (Math.Max(0, (int)Math.Floor(top / T.Floor.ShelfPitch)), (int)Math.Floor((top + sv.Viewport.Height + RoomOver) / T.Floor.ShelfPitch));
    }

    private int FocusRow() => _named is { } cover && IndexOf(cover) is >= 0 and var i ? i / T.Floor.GridColumns : -1;

    /// <summary>The rows that should be there, those needed soonest first.</summary>
    private List<int> Wanted()
    {
        var rows = new List<int>();
        int last = RowCount - 1;
        void Add(int r) { if (r >= 0 && r <= last && !rows.Contains(r)) rows.Add(r); }
        var (first, foot) = Seen();
        for (int r = first; r <= foot; r++) Add(r);
        Add(0);
        int focus = FocusRow();
        if (focus >= 0) { Add(focus); Add(focus + 1); Add(focus - 1); }
        if (_opening) for (int r = _openAt - 1; r < _openAt + FirstRows - 1; r++) Add(r);
        if (!LaidOut) return rows; // the rest once it is known what fits
        for (int d = 1; d <= Around; d++)
        {
            Add(foot + d);
            Add(first - d);
            if (focus >= 0) { Add(focus + d); Add(focus - d); }
        }
        return rows;
    }

    /// <summary>
    /// Makes what is missing: what is on screen or next to the focus now, the rest a row a frame
    /// (setting ShellStageRowTiles), all of it at once with <paramref name="all"/>.
    /// </summary>
    private void MakeRows(bool all, int more = 0)
    {
        if (_source is null) return;
        var wanted = Wanted();
        var (first, foot) = Seen();
        int focus = FocusRow();
        bool changed = false;
        foreach (int r in _made.Keys.Where(r => !wanted.Contains(r)).ToList())
        {
            // Left where it stands while nothing needs it: a few rows more than wanted cost nothing.
            if (_made.Count + _spare.Count <= wanted.Count) break;
            PutAway(_made[r]);
            changed = true;
        }
        bool missing = false;
        foreach (int r in wanted)
        {
            if (_made.ContainsKey(r)) continue;
            bool now = all || r >= first && r <= foot || r == 0 || _opening && Math.Abs(r - _openAt) <= 1 || focus >= 0 && Math.Abs(r - focus) <= 1 || !LaidOut;
            if (!now && more-- <= 0) { missing = true; continue; }
            Put(r);
            changed = true;
        }
        foreach (var row in _made.Values)
        {
            bool on = row.Index >= first && row.Index <= foot;
            if (row.OnScreen == on) continue;
            row.OnScreen = on;
            foreach (var cover in row.Covers) if (cover.IsVisible) _source.OnScreen(cover, on);
        }
        if (changed) { InvalidateMeasure(); InvalidateArrange(); }
        if (missing) AskForRow();
    }

    /// <summary>One row more with the next frame, once this one is drawn. Waits while the page is hidden (<see cref="Resume"/>).</summary>
    private void AskForRow()
    {
        if (_asked || TopLevel.GetTopLevel(this) is not { } top) return;
        _asked = true;
        top.RequestAnimationFrame(frame =>
        {
            _asked = false;
            if (!IsEffectivelyVisible) return;
            bool another = frame != _lastRow; // a render that comes again within the same frame time waits
            _lastRow = frame;
            MakeRows(all: false, more: another ? 1 : 0);
        });
    }

    private void PutAway(Row row)
    {
        _made.Remove(row.Index);
        foreach (var cover in row.Covers)
        {
            _source!.Clear(cover);
            cover.IsVisible = false;
        }
        row.Line.IsVisible = row.Words.IsVisible = false;
        row.OnScreen = null;
        _spare.Push(row);
    }

    private void Put(int index)
    {
        // A row nobody wants, which was left standing.
        if (_spare.Count == 0)
        {
            var wanted = Wanted();
            if (_made.Count >= wanted.Count && _made.Values.FirstOrDefault(r => !wanted.Contains(r.Index)) is { } idle) PutAway(idle);
        }
        int first = index * T.Floor.GridColumns, count = Math.Min(T.Floor.GridColumns, _source!.Count - first);
        // In the list's order: before the next row that is there (a row waiting to be used stands anywhere, unseen).
        var next = _made.Values.FirstOrDefault(r => r.Index > index);
        int place = next is null ? Children.Count : Children.IndexOf(next.Covers[0]);
        if (_spare.TryPop(out var row))
        {
            int from = Children.IndexOf(row.Covers[0]);
            if (from != place && from + row.Covers.Count != place) Children.MoveRange(from, row.Covers.Count, from < place ? place - 1 : place); // down: where its last one ends up
        }
        else
        {
            row = new Row(index, NewCovers(count));
            Children.InsertRange(place, row.Covers);
            _behind.Children.Insert(_behind.Children.Count - 2, row.Line);
            _over.Children.Insert(_over.Children.Count - 1, row.Words);
        }
        if (row.Covers.Count < count) // made for the list's last row, which is a short one
        {
            var more = NewCovers(count - row.Covers.Count);
            Children.InsertRange(Children.IndexOf(row.Covers[^1]) + 1, more);
            row.Covers.AddRange(more);
        }
        row.Index = index;
        _made[index] = row;
        for (int c = 0; c < row.Covers.Count; c++)
        {
            var cover = row.Covers[c];
            cover.IsVisible = c < count;
            if (c < count) _source.Show(cover, first + c);
        }
        row.Line.IsVisible = true;
        Canvas.SetTop(row.Line, FloorOf(index));
        row.Words.Text = RangeOf?.Invoke(first, first + count - 1) ?? "";
        row.Words.IsVisible = row.Words.Text.Length > 0;
        Canvas.SetTop(row.Words, WordsOver(index));
    }

    private List<CouchTile> NewCovers(int count)
    {
        var covers = new List<CouchTile>();
        for (int i = 0; i < count; i++)
        {
            covers.Add(_source!.Make());
            Stand(covers[i]);
        }
        return covers;
    }

    private Size MeasureRows()
    {
        foreach (var cover in Children) cover.Measure(Size.Infinity);
        int rows = RowCount;
        return new Size(T.Floor.GridColumns * (T.Floor.Grid.Width + T.Floor.GridGap) - T.Floor.GridGap, rows == 0 ? 0 : rows * T.Floor.ShelfPitch - LineSpacing);
    }

    private Size ArrangeRows(Size finalSize)
    {
        foreach (var row in _made.Values)
            for (int c = 0; c < row.Covers.Count; c++)
                row.Covers[c].Arrange(new Rect(c * (T.Floor.Grid.Width + T.Floor.GridGap), row.Index * T.Floor.ShelfPitch, T.Floor.Grid.Width, T.Floor.Grid.Height));
        return finalSize;
    }

    /// <summary>The focus came to a cover: the rows it can go to next are there before the next press.</summary>
    private void NearFocus()
    {
        if (_source is null) return;
        _opening = false;
        MakeRows(all: !StagedTiles.Enabled);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroller = this.FindAncestorOfType<ScrollViewer>();
        if (_scroller is not null) _scroller.PropertyChanged += OnScrolled;
        if (_source is not null) MakeRows(all: !StagedTiles.Enabled);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scroller is not null) _scroller.PropertyChanged -= OnScrolled;
        _scroller = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScrolled(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_source is not null && (e.Property == ScrollViewer.OffsetProperty || e.Property == ScrollViewer.ViewportProperty)) MakeRows(all: !StagedTiles.Enabled);
    }
}
