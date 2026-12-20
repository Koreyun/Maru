using System.Collections.Generic;
using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Linq;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// All games as cover tiles: a title with the count, a row of chips (the sort, Favourites, the
/// store, the genre, installed only, hidden) and the grid. A chip that picks one of several opens
/// a sheet; a chip that switches something flips. The choice is remembered (views.json), so the
/// grid opens the way it was left. Pressing a tile opens its details page.
/// </summary>
public sealed class GameGridPage : UserControl, IInitialFocus, IOptionsSource
{
    private readonly GamesContext _ctx;
    private readonly GameGridViewModel _vm;
    private readonly TextBlock _count = PageParts.Subtitle("");
    private readonly WrapPanel _grid = PageParts.TileGrid();
    private readonly StackPanel _options = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
    private readonly PageToast _toast = new();
    private readonly ContentControl _empty = new() { IsVisible = false };
    private readonly StackPanel _header;
    private readonly ContentControl _refresh = new();
    private int _builtVersion = -1, _builtSteam = -1;
    private bool _focusedOnce;

    /// <param name="start">The view to open on (a Games row's See all); null opens the remembered one.</param>
    public GameGridPage(GamesContext ctx, GameView? start = null)
    {
        _ctx = ctx;
        _vm = new GameGridViewModel(ctx.Library, start ?? GameView.Decode(ctx.Views.Get(GameView.MemoryKey)), ctx.Marks,
            ctx.Steam is { } steam ? () => steam.NotInstalled(ctx.Library.Games) : null);

        // The one grid header (games, films, shows): title, count, the chips in the toolbar slot;
        // Refresh sits at the header's right, so the chips have the whole line to themselves.
        _header = Ui.PageHeader(_vm.Title, _count);
        var top = new DockPanel { LastChildFill = true };
        _refresh.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(_refresh, Dock.Right);
        top.Children.Add(_refresh);
        top.Children.Add(_header);
        var header = PageParts.GridHeader(top, _options);
        // Room around the grid for the focus lift; the last row scrolls up above the hint bar.
        _grid.Margin = PageParts.GridMargin;
        // The header stays; the grid scrolls under it and fades out at its top edge as a list does,
        // and a row cut under the chips is hidden, so nothing is ever sliced by a line.
        var scroll = Ui.Scroller(_grid, horizontal: false);
        PageParts.GridAboveHints(scroll);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(header);
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        // With no games, the empty notice stands where the grid would be.
        Grid.SetRow(_empty, 1);
        layout.Children.Add(_empty);
        Content = ScreenCanvas.Wrap(new Panel { Children = { layout, _toast.View } });
        Ui.KeepFocusInView(this);
        AddHandler(GotFocusEvent, (_, e) => _lastGame = e.Source is Control { Tag: string id } tile && ReferenceEquals(tile.Parent, _grid) ? id : null, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Build();
    }

    /// <summary>The sort and filter on show (tests).</summary>
    public GameView View => _vm.View;

    /// <summary>X on a game: Play, Details, Favourite, Add to collection, Hide.</summary>
    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(InputElement focused) => GameOptions.For(_ctx, focused);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ctx.Library.Changed += OnLibraryChanged;
        if (_ctx.Steam is { } steam) steam.Changed += OnSteamChanged;
        if (_builtVersion != _ctx.Library.Version || ShowsSteam && _builtSteam != _ctx.Steam!.Version || ChipChanged) Rebuild(keepFocus: true);
        // The first time, the cursor starts on the first game rather than on the chips.
        if (!_focusedOnce && !_ctx.Capture)
        {
            _focusedOnce = true;
            Dispatcher.UIThread.Post(FocusFirstGame, DispatcherPriority.Background);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ctx.Library.Changed -= OnLibraryChanged;
        if (_ctx.Steam is { } steam) steam.Changed -= OnSteamChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLibraryChanged() => Rebuild(keepFocus: true);

    /// <summary>The view shows games Steam has not installed: what Steam does changes them.</summary>
    private bool ShowsSteam => _ctx.Steam is not null && !_vm.InstalledOnly;

    private int _builtNotInstalled;
    private bool ChipChanged => _ctx.Steam is not null && _vm.NotInstalledCount > 0 != _builtNotInstalled > 0;

    /// <summary>A download started (its game leaves Not installed), or the owned games arrived.</summary>
    private void OnSteamChanged()
    {
        // The first of them bring the Not installed chip, also while only installed games show.
        if (ShowsSteam || ChipChanged) Rebuild(keepFocus: true);
    }

    private void FocusFirstGame() => InitialFocus?.Focus(Avalonia.Input.NavigationMethod.Directional);

    /// <summary>The cursor starts on the first game, or on the empty state's button; not on the chips above.</summary>
    public Avalonia.Input.InputElement? InitialFocus =>
        (_grid.Children.FirstOrDefault(c => c.Focusable) ?? (_empty.Content as Control)?.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault()
            ?? (_options.IsVisible ? _options.Children.FirstOrDefault() : null)) as Avalonia.Input.InputElement;

    /// <summary>The game the cursor was last on, or null when it left the grid for a chip: after a game or a page on top, it goes back there.</summary>
    private string? _lastGame;

    private void Rebuild(bool keepFocus)
    {
        var focused = FocusController.Focused(this) as Control;
        string? id = focused is null ? _lastGame : focused.Tag as string;
        int option = focused is null ? -1 : _options.Children.IndexOf(focused);
        bool onRefresh = focused is not null && ReferenceEquals(focused, _refresh.Content);
        // Where the focused tile stood, so focus can go to its neighbour if its game went.
        var before = keepFocus && id is not null ? _grid.Children.Select(c => (Tag: c.Tag as string ?? "", Group: 0)).ToList() : [];
        Build();
        if (!keepFocus || focused is null && id is null || _ctx.Capture) return;
        Dispatcher.UIThread.Post(() => KeptFocus.WhenInFront(this, () =>
        {
            if (onRefresh && _refresh.Content is CouchButton again && again.IsEnabled) again.Focus(Avalonia.Input.NavigationMethod.Directional);
            else if (option >= 0 && option < _options.Children.Count) _options.Children[option].Focus(Avalonia.Input.NavigationMethod.Directional);
            else if (!Ui.FocusGameOrNeighbour(this, id, before)) FocusController.FocusInitial(this, null);
        }), DispatcherPriority.Background);
    }

    /// <summary>A chip changed the view: remember it (never the collection: that is where you came from) and show it.</summary>
    public void Change(GameView view)
    {
        _vm.View = view;
        _ctx.Views.Set(GameView.MemoryKey, view.Encode());
        _ctx.Log.Information("{Line:l}", $"games: grid view {view.Encode()}{(view.Filter.CollectionId is { } c ? $" (collection {c})" : "")}");
        Rebuild(keepFocus: true);
    }

    private static CouchChip Chip(string text, bool selected, string hint, System.Action press)
    {
        var chip = new CouchChip { Content = text, IsSelected = selected };
        HintText.SetActivate(chip, hint);
        chip.Click += (_, _) => press();
        return chip;
    }

    private void Build()
    {
        _builtVersion = _ctx.Library.Version;
        _builtSteam = _ctx.Steam?.Version ?? 0;
        _builtNotInstalled = _vm.NotInstalledCount;
        _count.Text = _vm.CountText;
        if (_header.Children.FirstOrDefault() is TextBlock heading) heading.Text = _vm.Title;

        _options.Children.Clear();
        var view = _vm.View;
        var f = view.Filter;
        // The sort: one chip, its sheet lists the four orders.
        _options.Children.Add(Chip(_vm.SortLabel, false, "Sort", () => Sheets.Pick(this, "Sort by", "Games",
            [.. GameGridViewModel.SortOrders.Select(s => new SheetChoice(GameText.SortName(s), s == view.Sort, () => Change(view with { Sort = s })))])));
        _options.Children.Add(Chip("Favourites", f.FavouritesOnly, f.FavouritesOnly ? "Show all" : "Only favourites",
            () => Change(view with { Filter = f with { FavouritesOnly = !f.FavouritesOnly } })));
        // Only choices that can do something: one store, no genres or no hidden games need no chip.
        if (_vm.Stores.Count > 1 || f.Store is not null)
            _options.Children.Add(Chip(_vm.StoreLabel, f.Store is not null, "Choose", () => Sheets.Pick(this, "Store", "Games",
                [new SheetChoice("All stores", f.Store is null, () => Change(view with { Filter = f with { Store = null } })),
                 .. _vm.Stores.Select(s => new SheetChoice(GameText.Store(s), f.Store == s, () => Change(view with { Filter = f with { Store = s } })))])));
        if (_vm.Genres.Count > 0 || f.Genre is not null)
            _options.Children.Add(Chip(_vm.GenreLabel, f.Genre is not null, "Choose", () => Sheets.Pick(this, "Genre", "Games",
                [new SheetChoice("All genres", f.Genre is null, () => Change(view with { Filter = f with { Genre = null } })),
                 .. _vm.Genres.Select(g => new SheetChoice(g, string.Equals(f.Genre, g, System.StringComparison.OrdinalIgnoreCase), () => Change(view with { Filter = f with { Genre = g } })))])));
        // Maru's own collections: Couch co-op, Short games, Recently played, Not played yet.
        _options.Children.Add(Chip(_vm.SmartLabel, f.Smart is not null, "Choose", () => Sheets.Pick(this, "Collection", "Games",
            [new SheetChoice(GameGridViewModel.AllCollections, f.Smart is null, () => Change(view with { Filter = f with { Smart = null } })),
             .. GameSmartCollections.All.Select(s => new SheetChoice(GameSmartCollections.Name(s), f.Smart == s, () => Change(view with { Filter = f with { Smart = s } })))])));
        // How far you got (P7): Any status, then the six; Not played also finds games never started.
        _options.Children.Add(Chip(_vm.CompletionLabel, f.Completion is not null, "Choose", () => Sheets.Pick(this, "Completion", "Games",
            [new SheetChoice("Any status", f.Completion is null, () => Change(view with { Filter = f with { Completion = null } })),
             .. GameMarks.Statuses.Select(s => new SheetChoice(GameMarks.Name(s), f.Completion == s, () => Change(view with { Filter = f with { Completion = s } })))])));
        if (_vm.NotInstalledCount > 0 || !f.InstalledOnly)
            _options.Children.Add(Chip("Installed", f.InstalledOnly && !f.NotInstalledOnly, f.InstalledOnly ? "Show all" : "Only installed",
                () => Change(view with { Filter = f with { InstalledOnly = !f.InstalledOnly, NotInstalledOnly = false } })));
        // The Steam games you own and have not installed, and games kept for their history.
        if (_ctx.Steam is not null && (_vm.NotInstalledCount > 0 || f.NotInstalledOnly))
            _options.Children.Add(Chip(SteamTiles.NotInstalledTitle, f.NotInstalledOnly, f.NotInstalledOnly ? "Show all" : "Only not installed",
                () => Change(view with { Filter = f with { NotInstalledOnly = !f.NotInstalledOnly, InstalledOnly = f.NotInstalledOnly } })));
        if (_vm.ShowHidden || _vm.HiddenCount > 0)
            _options.Children.Add(Chip("Hidden", f.ShowHidden, f.ShowHidden ? "Hide them" : "Show them",
                () => Change(view with { Filter = f with { ShowHidden = !f.ShowHidden } })));
        if (_ctx.Library.CanRefresh)
        {
            var refresh = Ui.Button(_ctx.Library.IsRefreshing ? "Refreshing…" : "Refresh library", Refresh);
            refresh.IsEnabled = !_ctx.Library.IsRefreshing;
            _refresh.Content = refresh;
        }
        else _refresh.Content = null;

        // An empty or still-loading library: the notice alone says so and holds the one action;
        // the chips (nothing to sort or filter) step aside. A filter that found nothing keeps them.
        _options.IsVisible = _vm.ShowsChips;
        _refresh.IsVisible = _vm.ShowsChips;

        _grid.Children.Clear();
        // Nothing to show: the shared empty (or busy) notice where the grid would be.
        _empty.Content = _vm.Empty is { } empty ? Host.EmptyStateView.Build(empty, OnEmptyAction) : null;
        _empty.IsVisible = _empty.Content is not null;
        if (_vm.FirstScan)
        {
            // The first look for games: placeholder covers where the grid will be, so nothing
            // moves when the games arrive; they take no focus (B and the menus still work).
            for (int i = 0; i < T.Size.GridColumns * 2; i++) _grid.Children.Add(EmptyStateView.Placeholder(PageParts.GridTile(new CouchTile())));
        }
        foreach (var game in _vm.Items)
        {
            // A Steam game you own and have not installed: dimmed, and A asks to install it.
            if (_ctx.Steam is not null && !game.Installed && game.Store == GameStore.Steam)
            {
                _grid.Children.Add(PageParts.GridTile(SteamTiles.NotInstalled(game, _ctx)));
                continue;
            }
            var tile = PageParts.GridTile(Ui.LazyCoverTile(game, _ctx, GameText.TileSubtitle(game) ?? (game.Installed ? null : "Not installed")));
            tile.Click += (_, _) => _ctx.Navigate(ShellRoutes.GameDetails, game.Id);
            _grid.Children.Add(tile);
        }
    }

    private void OnEmptyAction(Host.EmptyAction action)
    {
        _ctx.Log.Information("{Line:l}", $"games: {action} from the grid's notice");
        switch (action)
        {
            case Host.EmptyAction.RefreshLibrary: Refresh(); break;
            case Host.EmptyAction.TryAgain: TryAgain(); break;
            // Every game again: the filters go, the sort stays (it never hides a game).
            case Host.EmptyAction.ShowAll: Change(_vm.View with { Filter = new GameFilter { CollectionId = _vm.View.Filter.CollectionId } }); break;
        }
    }

    private async void TryAgain()
    {
        try
        {
            var summary = await _ctx.Library.TryAgainAsync();
            if (summary is not null) _toast.Show("Library updated: " + summary, ToastKind.Success);
        }
        catch (System.Exception ex) { _ctx.Log.Warning("{Line:l}", $"games: try again failed: {ex.Message}"); }
    }

    private async void Refresh()
    {
        try
        {
            var summary = await _ctx.Library.RefreshAsync();
            _toast.Show(summary is null ? _ctx.Library.LastRefresh ?? "The library could not be refreshed." : "Library updated: " + summary,
                summary is null ? ToastKind.Error : ToastKind.Success);
        }
        catch (System.Exception ex) { _ctx.Log.Warning("{Line:l}", $"games: refresh failed: {ex.Message}"); }
    }
}
