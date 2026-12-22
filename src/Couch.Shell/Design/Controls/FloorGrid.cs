using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// Every cover there is, standing on floors one under another (DESIGN.md, "All games, films and
/// shows"): nine to a floor, a floor every Floor.ShelfPitch as on the Games page. The one with focus
/// rises from the middle of its foot, so none has to step aside, with the lamp under it and its name
/// below; what the row holds ("A to C") is said over it (<see cref="RangeOf"/>).
///
/// A long list is given to it with <see cref="Fill"/> (FloorGrid.Rows.cs): only the rows near the
/// screen have covers then, and a row left behind is used again for one coming up.
/// </summary>
public sealed partial class FloorGrid : WrapPanel
{
    private readonly Canvas _behind = new() { IsHitTestVisible = false, ZIndex = -1 }, _over = new() { IsHitTestVisible = false, ZIndex = 1 };
    private readonly FloorLight _lamp = new(T.Floor.Grid.FocusWidth, T.Floor.Grid.FocusHeight) { Opacity = 0 };
    private readonly Border _contact = FloorShelf.Glow("FloorContact", T.Floor.Grid.FocusWidth + T.Floor.ContactReach, T.Floor.ContactHeight, 0, 0);
    private readonly TextBlock _name = new() { TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = T.Size.TopShelfTextWidth, Opacity = 0 };
    private int _rows = -1;
    private bool _labelsStale = true;
    private int _laid;
    private CouchTile? _named;

    public FloorGrid()
    {
        Orientation = Orientation.Horizontal;
        ItemSpacing = T.Floor.GridGap;
        LineSpacing = T.Floor.ShelfPitch - T.Floor.Grid.Height;
        ClipToBounds = false;
        _name.Classes.Add("floor-name");
        _over.Children.Add(_name);
        // Drawn with the covers, never two of them: focus and the wrapping see only the covers.
        VisualChildren.AddRange([_behind, _over]);
        LogicalChildren.AddRange([_behind, _over]); // the theme reaches them
        Children.CollectionChanged += (_, e) =>
        {
            if (_source is not null) return; // told row by row (FloorGrid.Rows.cs)
            // Whole rows put after the last one (a long list filled in as it is shown) leave the rest as laid.
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add || e.NewStartingIndex < _laid || _laid % T.Floor.GridColumns != 0) _labelsStale = true;
            foreach (var cover in e.NewItems?.OfType<Control>() ?? []) Stand(cover);
        };
        AddHandler(GotFocusEvent, (_, e) => { if (e.Source is CouchTile t && ReferenceEquals(t.Parent, this)) { Light(t); NearFocus(); } }, RoutingStrategies.Bubble);
        // Once focus has landed: from cover to cover the lamp slides, and goes out only when focus leaves.
        AddHandler(LostFocusEvent, (_, _) => Dispatcher.UIThread.Post(() => { if (IsLoaded && !IsKeyboardFocusWithin) Light(null); }, DispatcherPriority.Input), RoutingStrategies.Bubble);
    }

    /// <summary>What a row says over it, from its first cover's place to its last's; null: nothing.</summary>
    public Func<int, int, string?>? RangeOf { get; set; }

    /// <summary>The name under the floor as shown (tests).</summary>
    public string ShownName => _named?.Title ?? "";

    /// <summary>The words over the rows, top to bottom (tests).</summary>
    public System.Collections.Generic.IReadOnlyList<string> Ranges => [.. _over.Children.OfType<TextBlock>().Where(t => t != _name && t.IsVisible).OrderBy(Canvas.GetTop).Select(t => t.Text ?? "")];

    /// <summary>From the top of the grid's first cover up to the top of its row's words: the room a page leaves over it.</summary>
    public static double RoomOver => FloorShelf.FloorUnderLabel(T.Floor.Grid) - T.Floor.Grid.Height;

    private static void Stand(Control cover)
    {
        cover.Classes.Set("floor", true);
        cover.Classes.Set("low", true);
        cover.Classes.Set("middle", true);
        cover.Width = T.Floor.Grid.Width;
        cover.Height = T.Floor.Grid.Height;
    }

    private void Light(CouchTile? cover)
    {
        foreach (var c in Children)
        {
            bool on = ReferenceEquals(c, cover);
            if (c.Classes.Contains("current") != on) c.Classes.Set("current", on);
        }
        bool was = _named is not null;
        _named = cover;
        // Up from dark where the cover is; from cover to cover it slides.
        foreach (var part in new Control[] { _lamp, _contact })
            CouchMotion.TakeOver(part, was && IsLoaded && !CouchMotion.Reduced ? [.. FloorShelf.Slide(), .. FloorShelf.Fade()] : FloorShelf.Fade());
        _name.Transitions = null;
        _name.Opacity = 0;
        if (cover is not null)
        {
            FloorShelf.Say(_name, cover.Title ?? "", cover.Subtitle ?? "");
            Place();
            _name.Transitions = IsLoaded ? CouchMotion.SwapIn() : null;
            _name.Opacity = 1;
        }
        _lamp.Opacity = _contact.Opacity = cover is null ? 0 : 1;
    }

    /// <summary>The lamp, the contact shadow and the name, where the lit cover stands.</summary>
    private void Place()
    {
        if (_named is not { } cover) return;
        double middle = cover.Bounds.Center.X, floor = cover.Bounds.Bottom;
        _lamp.RenderTransform = FloorMotion.SlideTo(middle - _lamp.Width / 2, floor - _lamp.Wall);
        _contact.RenderTransform = FloorMotion.SlideTo(middle - _contact.Width / 2, floor - T.Floor.ContactHeight / 2);
        _name.Measure(Size.Infinity);
        double left = middle - T.Floor.Grid.FocusWidth / 2, right = Math.Max(Bounds.Width, cover.Bounds.Right);
        double grown = T.Type.Caption.LineHeight * (ShellAccessibility.Current.TextScale - 1);
        Canvas.SetLeft(_name, Math.Max(0, Math.Min(left, right - _name.DesiredSize.Width)));
        Canvas.SetTop(_name, floor + T.Floor.NameGapLow - grown / 2);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = _source is null ? base.MeasureOverride(availableSize) : MeasureRows();
        _behind.Measure(size);
        _over.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = _source is null ? base.ArrangeOverride(finalSize) : ArrangeRows(finalSize);
        if (_source is null) LayFloors();
        _behind.Arrange(new Rect(size));
        _over.Arrange(new Rect(size));
        Place();
        return size;
    }

    /// <summary>A floor under every row and what the row holds over it: written again only when the covers changed.</summary>
    private void LayFloors()
    {
        int columns = Math.Max(1, Children.TakeWhile(c => c.Bounds.Y == Children[0].Bounds.Y).Count());
        int rows = (Children.Count + columns - 1) / columns;
        if (!_labelsStale && rows == _rows) return;
        int from = _labelsStale || columns != T.Floor.GridColumns || rows < _rows ? 0 : _rows;
        _labelsStale = false;
        _rows = rows;
        _laid = Children.Count;
        if (from == 0)
        {
            _behind.Children.Clear();
            _over.Children.Clear();
            _behind.Children.AddRange([_lamp, _contact]); // over every floor line
            _over.Children.Add(_name);
        }
        for (int r = from; r < rows; r++)
        {
            var line = NewLine();
            Canvas.SetTop(line, FloorOf(r));
            _behind.Children.Insert(_behind.Children.Count - 2, line);
            if (RangeOf?.Invoke(r * columns, Math.Min(Children.Count, (r + 1) * columns) - 1) is not { } range) continue;
            var words = NewWords();
            words.Text = range;
            Canvas.SetTop(words, WordsOver(r));
            _over.Children.Insert(_over.Children.Count - 1, words);
        }
    }

    private static double FloorOf(int row) => row * T.Floor.ShelfPitch + T.Floor.Grid.Height;

    private static double WordsOver(int row) =>
        FloorOf(row) - T.Floor.Grid.FocusHeight - T.Floor.ShelfNameOver - T.Type.Caption.LineHeight * ShellAccessibility.Current.TextScale;

    private static FloorLine NewLine()
    {
        var line = new FloorLine { Width = T.ReferenceWidth };
        Canvas.SetLeft(line, -T.SafeArea.Horizontal);
        return line;
    }

    private static TextBlock NewWords()
    {
        var words = new TextBlock { TextWrapping = TextWrapping.NoWrap };
        words.Classes.AddRange(["shelf-name", "tertiary"]);
        return words;
    }
}
