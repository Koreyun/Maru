using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Media.Browse;
using Couch.Shell.Host;
using Couch.Shell.Gallery;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Watch's Films and Shows (<see cref="WatchPage"/>, whose line of places says the name and how many):
/// every one, its posters on floors one under another, under the same chips as the games grid: the sort
/// (A to Z, Recently added, Year, Highest rated), the genre, Unwatched, and for films Under 2 hours, the
/// decade and Film series, all of which may be on together. The choice is remembered per grid
/// (views.json). Only the rows near the screen have covers, used again as the list goes by
/// (<see cref="Design.Controls.FloorGrid.Fill"/>), so a long list is as quick as a short one.
/// </summary>
public sealed class MediaGridPage : MediaPage, IInitialFocus, IStaysUnder
{
    private readonly MediaGridViewModel _vm;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.GamesChipGap };
    private readonly FloorGridFrame _frame;
    private Design.Controls.FloorGrid? _grid;
    private Covers? _covers;
    private int _openedAt;

    protected override Control? InsteadOfGone => _grid?.CoverAt(_openedAt);

    /// <summary>Rows near the screen still to be made (tests).</summary>
    public int ToFill => _grid?.ToMake ?? 0;

    public MediaGridPage(MediaShell shell, MediaGridKind kind) : base(shell)
    {
        _vm = new MediaGridViewModel(shell.Library, kind);
        // A sort remembered from MoreMediaSortOrders falls back to the default once the setting is off.
        _vm.View = MediaGridViewModel.Offered(MediaView.Decode(shell.Views.Get(_vm.MemoryKey)), kind, shell.MoreSortOrders());
        _frame = new FloorGridFrame(ShellRoutes.Media, new StatusCorner(shell.Capture, shell.Log), _chips, named: false, tabs: !shell.Remote);
    }

    /// <summary>The sort and filter on show (tests).</summary>
    public MediaView View => _vm.View;

    /// <summary>The cursor starts on the first poster; on the chips only when nothing matches.</summary>
    public Avalonia.Input.InputElement? InitialFocus =>
        (_grid?.Children.FirstOrDefault() ?? _chips.Children.FirstOrDefault()) as Avalonia.Input.InputElement;

    public override Avalonia.Input.InputElement? Top => _chips.Children.FirstOrDefault() as Avalonia.Input.InputElement ?? base.Top;

    public override void Arrive() => _frame.Arrive();

    /// <summary>A chip changed the view: remember it for this grid and show it.</summary>
    public void Change(MediaView view)
    {
        _vm.View = view;
        Shell.Views.Set(_vm.MemoryKey, view.Encode());
        Shell.Log.Information("{Line:l}", $"media: {_vm.MemoryKey} grid view {view.Encode()}");
        int chip = Host.FocusController.Focused(this) is Control focused ? _chips.Children.IndexOf(focused) : -1;
        // Chosen from the chips, a new order is read from its start. Without this the list opened wherever
        // the last cover now stands (Shortest first, on a film of 2 h 22, seen 2026-12-22).
        if (chip >= 0) ForgetPlace();
        Rebuild();
        if (chip < 0) return;
        // At once, the new chips laid out for it: left for later, the frame's own rule after a press
        // (something always has the focus) put it on Watch's line, on Up next, and Watch went there.
        UpdateLayout();
        FocusChip(chip);
        // And after Rebuild's own, which goes to the last cover.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => FocusChip(chip), Avalonia.Threading.DispatcherPriority.Background);
    }

    private void FocusChip(int chip)
    {
        if (chip < _chips.Children.Count) _chips.Children[chip].Focus(Avalonia.Input.NavigationMethod.Directional);
    }

    /// <summary>
    /// The grid changes with the library and with its own chips. Without this, B from a film's page
    /// built every poster again (781 films: a second before anything moved, seen on a TV 2026-12-15).
    /// </summary>
    protected override object? BuildStamp() => (Shell.Changes.Version, _vm.View, Shell.MoreSortOrders());

    void IStaysUnder.Covered() { }

    void IStaysUnder.ShownAgain()
    {
        RebuildIfChanged();
        _grid?.Resume(); // rows still to come waited while the page was hidden
    }

    /// <summary>The covers of <see cref="_vm"/>'s list, as the grid needs them.</summary>
    private sealed class Covers(MediaGridPage page, System.Collections.Generic.IReadOnlyList<MediaTileItem> items) : Design.Controls.IFloorCovers
    {
        private static readonly int Pixels = ArtworkLoader.PixelsFor(T.Floor.Grid.FocusWidth);
        private readonly System.Collections.Generic.Dictionary<Design.Controls.CouchTile, ArtworkLoader.PictureAsk> _asked = [];

        public int Count => items.Count;

        /// <summary>The list is made again: nobody waits for this one's pictures.</summary>
        public void LetGo()
        {
            foreach (var asked in _asked.Values) asked.Dispose();
        }

        public Design.Controls.CouchTile Make()
        {
            var tile = new Design.Controls.CouchMediaTile();
            tile.Click += (_, _) => { if (page.ItemOf(tile) is { } item) page.Go(item.Target); };
            return tile;
        }

        public void Show(Design.Controls.CouchTile cover, int index)
        {
            var item = items[index];
            cover.StandsAnew();
            page.StandFor((Design.Controls.CouchMediaTile)cover, item);
            _asked[cover] = page.Shell.Artwork.Ask(item.Poster ?? item.Art, Pixels, PictureNeed.Near, img => cover.Source = img);
        }

        public void OnScreen(Design.Controls.CouchTile cover, bool on)
        {
            if (_asked.TryGetValue(cover, out var asked)) asked.Need = on ? PictureNeed.Now : PictureNeed.Near;
        }

        public void Clear(Design.Controls.CouchTile cover)
        {
            if (_asked.Remove(cover, out var asked)) asked.Dispose();
            cover.Source = null;
            page.StandFor((Design.Controls.CouchMediaTile)cover, null);
        }
    }

    /// <summary>The place of the cover the cursor was on last, in a list; -1 when it is not there.</summary>
    private int PlaceOfLast() => LastFocused is { } key ? _vm.Tiles.ToList().FindIndex(t => key.Equals((t.Kind, t.Id))) : -1;

    protected override void Build()
    {
        int was = PlaceOfLast();
        _vm.Load();
        Canvas.Children.Clear();
        _grid = null;
        _covers?.LetGo();
        _covers = null;
        if (!_vm.HasAny)
        {
            Canvas.Children.Add(EmptyNotice(_vm.Empty));
            return;
        }

        var view = _vm.View;
        var f = view.Filter;
        _chips.Children.Clear();
        _chips.Children.Add(Chip(MediaGridViewModel.SortName(view.Sort), false, "Sort", () => Sheets.Pick(this, "Sort by", _vm.Title,
            [.. MediaGridViewModel.SortsFor(_vm.Kind, Shell.MoreSortOrders()).Select(o => new SheetChoice(MediaGridViewModel.SortName(o), o == view.Sort, () => Change(view with { Sort = o })))])));
        if (_vm.Genres.Count > 0 || f.Genre is not null)
            _chips.Children.Add(Chip(f.Genre ?? "All genres", f.Genre is not null, "Choose", () => Sheets.Pick(this, "Genre", _vm.Title,
                [new SheetChoice("All genres", f.Genre is null, () => Change(view with { Filter = f with { Genre = null } })),
                 .. _vm.Genres.Select(g => new SheetChoice(g, string.Equals(f.Genre, g, System.StringComparison.OrdinalIgnoreCase), () => Change(view with { Filter = f with { Genre = g } })))])));
        _chips.Children.Add(Chip("Unwatched", f.UnwatchedOnly, f.UnwatchedOnly ? "Show all" : "Only unwatched",
            () => Change(view with { Filter = f with { UnwatchedOnly = !f.UnwatchedOnly } })));
        if (_vm.HasShort || f.UnderTwoHours)
            _chips.Children.Add(Chip(WatchCollections.UnderTwoHoursName, f.UnderTwoHours, f.UnderTwoHours ? "Show all" : "Only short ones",
                () => Change(view with { Filter = f with { UnderTwoHours = !f.UnderTwoHours } })));
        if (_vm.Decades.Count > 1 || f.Decade is not null)
            _chips.Children.Add(Chip(f.Decade is { } on ? WatchCollections.DecadeName(on) : MediaGridViewModel.AnyDecade, f.Decade is not null, "Choose", () => Sheets.Pick(this, "Decade", _vm.Title,
                [new SheetChoice(MediaGridViewModel.AnyDecade, f.Decade is null, () => Change(view with { Filter = f with { Decade = null } })),
                 .. _vm.Decades.Select(d => new SheetChoice(WatchCollections.DecadeName(d), f.Decade == d, () => Change(view with { Filter = f with { Decade = d } })))])));
        if (_vm.HasSeries || f.SeriesOnly)
            _chips.Children.Add(Chip(WatchCollections.SeriesName, f.SeriesOnly, f.SeriesOnly ? "Show all" : "Only series",
                () => Change(view with { Filter = f with { SeriesOnly = !f.SeriesOnly } })));
        // The line of places says how many there are; with a filter on, how many it leaves.
        if (f.Narrowing > 0)
        {
            var left = new TextBlock { Text = _vm.CountText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(T.Space.M, 0, 0, 0) };
            left.Classes.AddRange(["caption", "tertiary", "numeric"]);
            _chips.Children.Add(left);
        }

        Canvas.Children.Add(_frame);
        if (_vm.Tiles.Count == 0)
        {
            // A filter that finds nothing: the notice where the covers would be; the chips stay to change it.
            _frame.Show(EmptyNotice(_vm.Empty));
            return;
        }

        _grid = new Design.Controls.FloorGrid { RangeOf = _vm.RangeOf };
        // Open where the cursor goes back to; a film that is gone (watched, with Unwatched on): at its neighbours.
        int at = _chips.IsKeyboardFocusWithin ? 0 : PlaceOfLast() is >= 0 and var now ? now : Math.Max(0, was);
        _openedAt = Math.Min(at, _vm.Tiles.Count - 1);
        _grid.Fill(_covers = new Covers(this, _vm.Tiles), at);
        _frame.Show(Host.FloorGridFrame.Scroller(_grid));
    }
}
