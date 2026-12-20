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
/// Every film (or show) as a grid of posters, under the same chips as the games grid: the sort
/// (A to Z, Recently added, Year, Rating), Unwatched and the genre. The choice is remembered per
/// grid (views.json). Artwork loads as rows come near the screen.
/// </summary>
public sealed class MediaGridPage : MediaPage, IInitialFocus, IStaysUnder
{
    private readonly MediaGridViewModel _vm;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
    private WrapPanel? _grid;

    public MediaGridPage(MediaShell shell, MediaGridKind kind) : base(shell)
    {
        _vm = new MediaGridViewModel(shell.Library, kind);
        // A sort remembered from MoreMediaSortOrders falls back to the default once the setting is off.
        _vm.View = MediaGridViewModel.Offered(MediaView.Decode(shell.Views.Get(_vm.MemoryKey)), kind, shell.MoreSortOrders());
    }

    /// <summary>The sort and filter on show (tests).</summary>
    public MediaView View => _vm.View;

    /// <summary>The cursor starts on the first poster; on the chips only when nothing matches.</summary>
    public Avalonia.Input.InputElement? InitialFocus =>
        (_grid?.Children.FirstOrDefault() ?? _chips.Children.FirstOrDefault()) as Avalonia.Input.InputElement;

    /// <summary>A chip changed the view: remember it for this grid and show it.</summary>
    public void Change(MediaView view)
    {
        _vm.View = view;
        Shell.Views.Set(_vm.MemoryKey, view.Encode());
        Shell.Log.Information("{Line:l}", $"media: {_vm.MemoryKey} grid view {view.Encode()}");
        int chip = Host.FocusController.Focused(this) is Control focused ? _chips.Children.IndexOf(focused) : -1;
        Rebuild();
        if (chip >= 0)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (chip < _chips.Children.Count) _chips.Children[chip].Focus(Avalonia.Input.NavigationMethod.Directional);
            }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// The grid changes with the library and with its own chips. Without this, B from a film's page
    /// built every poster again (781 films: a second before anything moved, seen on a TV 2026-12-15).
    /// </summary>
    protected override object? BuildStamp() => (Shell.Changes.Version, _vm.View, Shell.MoreSortOrders());

    void IStaysUnder.Covered() { }

    void IStaysUnder.ShownAgain() => RebuildIfChanged();

    protected override void Build()
    {
        _vm.Load();
        Canvas.Children.Clear();
        (_chips.Parent as Panel)?.Children.Remove(_chips);
        _grid = null;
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
        _chips.Children.Add(Chip("Unwatched", f.UnwatchedOnly, f.UnwatchedOnly ? "Show all" : "Only unwatched",
            () => Change(view with { Filter = f with { UnwatchedOnly = !f.UnwatchedOnly } })));
        if (_vm.Genres.Count > 0 || f.Genre is not null)
            _chips.Children.Add(Chip(f.Genre ?? "All genres", f.Genre is not null, "Choose", () => Sheets.Pick(this, "Genre", _vm.Title,
                [new SheetChoice("All genres", f.Genre is null, () => Change(view with { Filter = f with { Genre = null } })),
                 .. _vm.Genres.Select(g => new SheetChoice(g, string.Equals(f.Genre, g, System.StringComparison.OrdinalIgnoreCase), () => Change(view with { Filter = f with { Genre = g } })))])));
        // Films: the Watch space's own collections (Under 2 hours, Film series, the decades), one at a time.
        if (_vm.Kind == MediaGridKind.Films)
        {
            var plain = f with { UnderTwoHours = false, SeriesOnly = false, Decade = null };
            _chips.Children.Add(Chip(_vm.CollectionLabel, _vm.CollectionLabel != MediaGridViewModel.AllCollections, "Choose", () => Sheets.Pick(this, "Collection", _vm.Title,
                [new SheetChoice(MediaGridViewModel.AllCollections, plain == f, () => Change(view with { Filter = plain })),
                 new SheetChoice(Couch.Media.Browse.WatchCollections.UnderTwoHoursName, f.UnderTwoHours, () => Change(view with { Filter = plain with { UnderTwoHours = true } })),
                 new SheetChoice(Couch.Media.Browse.WatchCollections.SeriesName, f.SeriesOnly, () => Change(view with { Filter = plain with { SeriesOnly = true } })),
                 .. _vm.Decades.Select(d => new SheetChoice(Couch.Media.Browse.WatchCollections.DecadeName(d), f.Decade == d, () => Change(view with { Filter = plain with { Decade = d } })))])));
        }

        // The one grid header, the chips in its toolbar slot, so the first row sits where the games grid's does.
        var header = PageParts.GridHeader(PageParts.PageHeader(_vm.Title, PageParts.Subtitle(_vm.CountText)), _chips);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(header);
        if (_vm.Tiles.Count == 0)
        {
            // A filter that finds nothing: the notice where the grid would be; the chips stay to change it.
            var notice = EmptyNotice(_vm.Empty);
            Grid.SetRow(notice, 1);
            layout.Children.Add(notice);
            Canvas.Children.Add(layout);
            return;
        }

        _grid = PageParts.TileGrid();
        // Room around the grid for the focus lift and its shadow, as on the games grid.
        _grid.Margin = PageParts.GridMargin;
        foreach (var item in _vm.Tiles) _grid.Children.Add(PageParts.GridTile(Tile(item, wide: false)));
        // As on the games grid: the header stays, the grid scrolls under it and fades at its top edge.
        var scroller = Scroller(_grid, horizontal: false);
        PageParts.GridAboveHints(scroller);
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        Canvas.Children.Add(layout);
    }
}
