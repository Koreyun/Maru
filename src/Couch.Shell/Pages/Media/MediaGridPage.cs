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
/// (views.json). Artwork loads as rows come near the screen; the rows themselves are made as the page is
/// shown, the first ones at once and then one a frame (setting ShellStageRowTiles), so a long list comes
/// up as quickly as a short one.
/// </summary>
public sealed class MediaGridPage : MediaPage, IInitialFocus, IStaysUnder
{
    private readonly MediaGridViewModel _vm;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.GamesChipGap };
    private readonly FloorGridFrame _frame;
    private Design.Controls.FloorGrid? _grid;

    /// <summary>The rows there before the first frame: those on screen, and the one under them.</summary>
    private const int FirstRows = 3;

    private bool _filling;
    private TimeSpan _lastFrame = TimeSpan.MinValue;

    /// <summary>Covers still to be made (tests).</summary>
    public int ToFill => _grid is null ? 0 : _vm.Tiles.Count - _grid.Children.Count;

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

    void IStaysUnder.ShownAgain()
    {
        RebuildIfChanged();
        Fill();
    }

    /// <summary>
    /// Makes the rest of the covers, a row each frame, once a frame has drawn the first ones: 785 at once
    /// held the interface for over a second. Waits while the page is hidden (a hidden cover is only
    /// measured when it is shown again, all of them in one go).
    /// </summary>
    public void Fill()
    {
        if (_filling || ToFill <= 0) return;
        _filling = true;
        NextRow(add: false);
    }

    private void NextRow(bool add)
    {
        if (ToFill <= 0 || TopLevel.GetTopLevel(this) is not { } top || !IsEffectivelyVisible) { _filling = false; return; }
        top.RequestAnimationFrame(frame =>
        {
            if (add && frame != _lastFrame && IsEffectivelyVisible) AddCovers(_grid?.Children.Count + T.Floor.GridColumns ?? 0);
            _lastFrame = frame;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => NextRow(add: true), Avalonia.Threading.DispatcherPriority.Background);
        });
    }

    private void AddCovers(int until)
    {
        if (_grid is null) return;
        _grid.Children.AddRange(_vm.Tiles.Skip(_grid.Children.Count).Take(until - _grid.Children.Count).Select(FloorTile).ToList());
    }

    /// <summary>How many covers to make at once: the first rows, or down to the cover the cursor goes back to.</summary>
    private int AtOnce(int was)
    {
        if (!StagedTiles.Enabled) return _vm.Tiles.Count;
        int last = 0;
        if (LastFocused is { } key && !_chips.IsKeyboardFocusWithin)
        {
            int now = _vm.Tiles.ToList().FindIndex(t => key.Equals((t.Kind, t.Id)));
            last = Math.Max(now, now < 0 ? was : 0); // gone (watched, with Unwatched on): its neighbours'
        }
        return (last / T.Floor.GridColumns + FirstRows) * T.Floor.GridColumns;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Fill();
    }

    protected override void Build()
    {
        int was = LastFocused is { } key && _grid is { } old ? old.Children.ToList().FindIndex(c => key.Equals(c.Tag)) : 0;
        _vm.Load();
        Canvas.Children.Clear();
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
        AddCovers(AtOnce(was));
        _frame.Show(Host.FloorGridFrame.Scroller(_grid));
        if (IsLoaded) Fill();
    }
}
