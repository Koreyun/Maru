using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The Games space (the Games tab): the page's name and how many games are installed, the views
/// the games grid opens on (Recently played, A to Z, Favourites, a store, co-op, not started), and
/// shelves of covers standing on wood floors (Library GameBrowse.SpaceRows): Continue playing,
/// Recently added, Favourites, the person's collections, Installed, then by store and by genre. A
/// shelf cut at the limit ends with See all, which opens the games grid on the shelf's own sort and
/// filter. Continue playing (or the first shelf, before anything was played) ends with Surprise
/// me: a game at random (Library GameSurprise) opens its page, where A plays it. Moved by
/// Host/FloorShelves.
/// </summary>
public sealed class GamesSpacePage : UserControl, IOptionsSource, IInitialFocus
{
    private readonly GamesContext _ctx;
    private readonly FloorShelves _layout = new();
    private readonly TextBlock _count = new() { TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.GamesChipGap };
    private readonly ContentControl _empty = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve) };
    private int _builtVersion = -1, _builtSteam = -1;
    private string? _lastGameId;
    private readonly StagedTiles _staged = new();

    public GamesSpacePage(GamesContext ctx)
    {
        _ctx = ctx;
        // The top tabs, as on Home: LB and RB keep showing where they go.
        Tabs = PageParts.TopTabs(ShellRoutes.Games);
        Corner = new StatusCorner(ctx.Capture, ctx.Log);
        var top = new TabBarRow(Tabs, Corner) { Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0) };
        var title = Ui.Text("Games", "headline");
        title.FontWeight = (FontWeight)(int)T.Weight.Bold;
        _count.Classes.Add("body");
        _count.Classes.Add("tertiary");
        _count.Classes.Add("numeric");
        // The count stands on the title's baseline.
        _count.Margin = new Thickness(0, 0, 0, (T.Type.Headline.LineHeight - T.Type.Headline.Size) / 2);
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.L,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.GamesTitleY, 0, 0),
            Children = { title, _count },
        };
        var chips = PageParts.ChipRow(_chips, 0);
        chips.VerticalAlignment = VerticalAlignment.Top;
        chips.Margin = new Thickness(0, T.Floor.GamesChipsY - T.Focus.GlowRoomTop, 0, 0);
        Content = ScreenCanvas.Wrap(new Panel { Children = { _layout, chips, header, _empty, top } });
        Ui.KeepFocusInView(this);
        // Built before it is shown (a tab switch): the tiles past the screen's edge come a frame later (ShellStageRowTiles).
        Build(stage: !ctx.Capture);
    }

    /// <summary>The shelves (tests read where they stand).</summary>
    public FloorShelves Layout => _layout;

    /// <summary>The top tabs (tests).</summary>
    public CouchTabBar Tabs { get; }

    /// <summary>The pads and the time, as on Home.</summary>
    public StatusCorner Corner { get; }

    /// <summary>The view chips under the title (tests).</summary>
    public IReadOnlyList<CouchChip> Chips => [.. _chips.Children.OfType<CouchChip>()];

    /// <summary>The notice in place of the shelves, or null (tests).</summary>
    public CouchNotice? EmptyNotice => _empty.IsVisible ? _empty.Content as CouchNotice : null;

    /// <summary>The page starts on its first cover, not on the chips over it.</summary>
    public Avalonia.Input.InputElement? InitialFocus =>
        _empty.IsVisible ? (_empty.Content as Control)?.GetVisualDescendants().OfType<CouchButton>().FirstOrDefault()
            : _layout.RowBlocks.SelectMany(r => r.Covers).FirstOrDefault(c => c.Focusable);

    /// <summary>The rows as built, top to bottom (tests).</summary>
    public IReadOnlyList<GameRow> Rows { get; private set; } = [];

    /// <summary>Every row's title as shown, Downloads and Not installed included (tests).</summary>
    public IReadOnlyList<string> RowTitles { get; private set; } = [];

    /// <summary>The tiles still to come after the first frame (tests).</summary>
    public StagedTiles Staged => _staged;

    /// <summary>The row titles a person reads, from a row's kind and label.</summary>
    public static string Title(GameRow row) => row.Kind switch
    {
        GameRowKind.ContinuePlaying => "Continue playing",
        GameRowKind.RecentlyAdded => "Recently added",
        GameRowKind.Favourites => "Favourites",
        GameRowKind.Installed => "Installed",
        GameRowKind.Store when Enum.TryParse<GameStore>(row.Label, out var store) => GameText.StoreRow(store),
        GameRowKind.Smart when Enum.TryParse<SmartCollection>(row.Label, out var smart) => GameSmartCollections.Name(smart),
        _ => row.Label ?? "",
    };

    /// <summary>X on a game: Play, Details, Favourite, Add to collection, Hide.</summary>
    public (string Title, IReadOnlyList<MenuChoice> Choices)? OptionsFor(Avalonia.Input.InputElement focused) =>
        GameOptions.For(_ctx, focused);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ctx.Library.Changed += OnLibraryChanged;
        if (_ctx.Steam is { } steam)
        {
            steam.Changed += OnLibraryChanged;
            steam.ProgressChanged += OnDownloadsMoved;
            if (!_ctx.Capture) _ = steam.RefreshAsync(); // the Downloads row as it is now
        }
        if (_builtVersion != _ctx.Library.Version || _builtSteam != (_ctx.Steam?.Version ?? 0)) Rebuild();
        else OnDownloadsMoved(); // the downloads went on while the page was away
        _staged.ShowAfterFirstFrame(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ctx.Library.Changed -= OnLibraryChanged;
        if (_ctx.Steam is { } steam)
        {
            steam.Changed -= OnLibraryChanged;
            steam.ProgressChanged -= OnDownloadsMoved;
        }
        StageForReturn();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Coming Back lays every cover out again, so the ones nobody sees wait a frame or more, as on
    /// the first open. The shelf with focus, and any scrolled along, stay whole: they are as they were left.
    /// </summary>
    private void StageForReturn()
    {
        int first = _layout.FocusedRow;
        for (int i = 0; i < _layout.RowBlocks.Count; i++)
        {
            var shelf = _layout.RowBlocks[i];
            if (i == first || FocusScroller.TargetOffset(shelf.Scroller).X > 0) continue;
            _staged.Hide(shelf.Row, T.Floor.Shelf.Width, i == first + 1 ? 1 : StagedTiles.RowsOnScreen);
        }
    }

    private void OnLibraryChanged() => Rebuild();

    /// <summary>The Downloads row's tiles as built, by app id (their progress is updated in place).</summary>
    private readonly Dictionary<string, CouchMediaTile> _downloadTiles = new(StringComparer.Ordinal);

    /// <summary>Only the downloads' progress moved (SteamActivityState.ProgressChanged): each tile's bar and line, nothing built again.</summary>
    private void OnDownloadsMoved()
    {
        if (_ctx.Steam is not { } steam) return;
        foreach (var d in steam.Activity.Downloads)
        {
            if (!_downloadTiles.TryGetValue(d.AppId, out var tile)) { Rebuild(); return; }
            SteamTiles.Update(tile, d);
        }
        foreach (var shelf in _layout.RowBlocks) shelf.RefreshName(); // the line under the floor, when it is a download's
    }

    private void Rebuild()
    {
        var focused = FocusController.Focused(this) as Control;
        string? focusedId = focused?.Tag as string ?? _lastGameId;
        var place = Ui.PlaceOf(this, _layout.RowBlocks, _layout.FocusedRow);
        if (place is { Live: false } left && !string.Equals(left.Tag, _lastGameId, StringComparison.OrdinalIgnoreCase)) place = null; // Surprise me opened another
        bool shown = TopLevel.GetTopLevel(this) is not null;
        // Where the focused tile stood, so focus can go to its neighbour if its game went.
        var before = shown ? Ui.TileOrder(this) : [];
        Build();
        if (focused is CouchChip && _chips.Children.Count > 0) return; // the view chips put focus back themselves
        if (shown && !_ctx.Capture)
            Dispatcher.UIThread.Post(() => KeptFocus.WhenInFront(this, () => { if (place is not null && Ui.FocusPlace(_layout.RowBlocks, place)) return; if (!Ui.FocusGameOrNeighbour(this, focusedId, before)) FocusController.FocusInitial(this, null); }), DispatcherPriority.Background);
    }

    private void Build(bool stage = false)
    {
        _staged.Clear();
        _builtVersion = _ctx.Library.Version;
        _builtSteam = _ctx.Steam?.Version ?? 0;
        Rows = GameBrowse.SpaceRows(_ctx.Library.Games, _ctx.Library.Collections, _ctx.Marks.All, _ctx.Library.UtcNow);
        var rows = new List<FloorShelf>();
        foreach (var row in Rows)
        {
            var tiles = new List<Control>();
            foreach (var game in row.Games)
            {
                var tile = Ui.FloorCover(game, _ctx, T.Floor.Shelf);
                tile.GotFocus += (_, _) => _lastGameId = game.Id;
                HintText.SetActivate(tile, "Details");
                tile.Click += (_, _) => _ctx.Navigate(ShellRoutes.GameDetails, game.Id);
                tiles.Add(tile);
            }
            if (ReferenceEquals(row, Rows[0]) && SurpriseTile() is { } surprise) tiles.Add(surprise);
            if (row.More)
            {
                var view = row.SeeAll;
                tiles.Add(Ui.FloorSeeAll(Count(row.Total) + " games", () => _ctx.Navigate(ShellRoutes.GameGrid, view)));
            }
            rows.Add(FloorShelves.Shelf(Title(row), tiles, row.Total));
        }
        // The first look for games: a shelf of placeholders where the first will be (no spinner), so nothing moves when they arrive.
        bool looking = rows.Count == 0 && _ctx.Library.IsRefreshing && _ctx.Library.Games.Count == 0;
        if (looking) rows.Add(FloorShelves.Shelf("Recently added", Host.EmptyStateView.FloorPlaceholders(T.Floor.Shelf), null));
        if (_ctx.Steam is { } steam) AddSteamRows(steam, rows);
        if (stage) for (int i = 0; i < rows.Count; i++) _staged.Hide(rows[i].Row, T.Floor.Shelf.Width, i);
        RowTitles = [.. rows.Select(r => r.Title)];
        _layout.SetRows(rows);

        int installed = _ctx.Library.Games.Count(g => g.Installed && !g.IsHidden);
        _count.Text = installed > 0 ? Count(installed) + " installed" : null;
        BuildChips();
        // No games: the one notice in the middle of the page, with the one action.
        var problem = _ctx.Library.IsRefreshing ? null : _ctx.Library.Problem;
        _empty.IsVisible = rows.Count == 0;
        _empty.Content = rows.Count > 0 ? null : EmptyStateView.Build(
            problem is not null ? new EmptyState(problem.Title, problem.WhatHappened, NoticeKind.Error, EmptyAction.TryAgain)
            : new EmptyState("No games yet", Couch.Shell.Host.States.NoInstalledGames, NoticeKind.Info, _ctx.Library.CanRefresh ? EmptyAction.RefreshLibrary : EmptyAction.None),
            action => _ = action == EmptyAction.TryAgain ? _ctx.Library.TryAgainAsync() : _ctx.Library.RefreshAsync());
        _layout.IsVisible = !_empty.IsVisible;
    }

    private static string Count(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The views under the title. This page is Recently played (its first shelf), so that chip is the
    /// one in use and leads back up to it; each of the others opens the games grid on its view. A
    /// view with nothing in it is left out.
    /// </summary>
    private void BuildChips()
    {
        int focused = _chips.Children.IndexOf((FocusController.Focused(this) as Control)!);
        object? word = focused >= 0 ? (_chips.Children[focused] as CouchChip)?.Content : null;
        _chips.Children.Clear();
        var games = _ctx.Library.Games.Where(g => g.Installed && !g.IsHidden).ToList();
        if (games.Count == 0) return;
        Chip("Recently played", () => InitialFocus?.Focus(Avalonia.Input.NavigationMethod.Directional)).IsSelected = true;
        Chip("A to Z", () => Open(GameView.Default));
        if (games.Any(g => g.Favourite)) Chip("Favourites", () => Open(new GameView(GameSortOrder.Name, new GameFilter { FavouritesOnly = true })));
        var stores = GameBrowse.Stores(games);
        if (stores.Count > 1)
        {
            CouchChip? all = null;
            all = Chip("All stores", () => Sheets.Open(all!, "Games", "Store",
                [.. stores.Select(s => new MenuChoice(GameText.StoreRow(s), "IconLibrary", () => Open(new GameView(GameSortOrder.Name, new GameFilter { Store = s }))))]));
        }
        foreach (var (smart, name) in new[] { (SmartCollection.CouchCoop, "Co-op"), (SmartCollection.NotPlayedYet, "Not started") })
            if (GameSmartCollections.Games(smart, games, _ctx.Marks.All, _ctx.Library.UtcNow).Count > 0)
                Chip(name, () => Open(new GameView(GameSmartCollections.Order(smart), new GameFilter { Smart = smart })));
        if (focused >= 0)
        {
            // The same view, wherever it stands now (Favourites comes and goes before the others); gone: the one in its place.
            var to = _chips.Children.FirstOrDefault(c => Equals((c as CouchChip)?.Content, word)) ?? _chips.Children[Math.Min(focused, _chips.Children.Count - 1)];
            Dispatcher.UIThread.Post(() => to.Focus(Avalonia.Input.NavigationMethod.Directional), DispatcherPriority.Background);
        }

        void Open(GameView view) => _ctx.Navigate(ShellRoutes.GameGrid, view);
        CouchChip Chip(string text, Action press)
        {
            var chip = new CouchChip { Content = text, Classes = { "view" } };
            chip.Click += (_, _) => press();
            _chips.Children.Add(chip);
            return chip;
        }
    }

    /// <summary>
    /// Steam: Downloads first while anything downloads, queues or
    /// updates (it is what is changing now), and Not installed last (what you could have), with
    /// See all to the grid's Not installed view when it is long.
    /// </summary>
    private void AddSteamRows(SteamActivityState steam, List<FloorShelf> rows)
    {
        _downloadTiles.Clear();
        if (steam.Activity.Downloads.Count > 0)
        {
            var tiles = new List<Control>();
            foreach (var d in steam.Activity.Downloads)
            {
                var tile = SteamTiles.Download(d, _ctx);
                _downloadTiles[d.AppId] = tile;
                tiles.Add(tile);
            }
            rows.Insert(0, FloorShelves.Shelf(SteamTiles.DownloadsTitle, tiles, tiles.Count));
        }
        var missing = steam.NotInstalled(_ctx.Library.Games);
        if (missing.Count == 0) return;
        List<Control> row = [.. missing.Take(GameBrowse.RowLimit).Select(game => SteamTiles.NotInstalled(game, _ctx))];
        if (missing.Count > GameBrowse.RowLimit)
            row.Add(Ui.FloorSeeAll(Count(missing.Count) + " games", () => _ctx.Navigate(ShellRoutes.GameGrid,
                new GameView(GameSortOrder.Name, new GameFilter { InstalledOnly = false, NotInstalledOnly = true }))));
        rows.Add(FloorShelves.Shelf(SteamTiles.NotInstalledTitle, row, missing.Count));
    }

    /// <summary>Where Surprise me draws from (tests give a seeded one).</summary>
    public Random Random { get; set; } = Random.Shared;

    /// <summary>The Surprise me tile (tests), or null before the space is built or with no game to pick.</summary>
    public CouchTile? Surprise { get; private set; }

    private CouchTile? SurpriseTile()
    {
        Surprise = null;
        if (GameSurprise.Candidates(_ctx.Library.Games, [], _ctx.Marks.All).Count == 0) return null;
        // An action, not a game: the dice and the accent-tinted action look, never a grey card
        // that reads as art that failed to load.
        var tile = new CouchTile { Title = "Surprise me", Subtitle = "A game at random", Icon = Ui.Icon("IconDice") };
        tile.Classes.Add("action");
        HintText.SetActivate(tile, "Surprise me");
        tile.Click += (_, _) => SurpriseMe();
        return Surprise = tile;
    }

    /// <summary>
    /// Surprise me (the tile, or the main menu's choice): picks a game (GameSurprise's rules, the
    /// last picks remembered in views.json) and opens its page, which starts on Play, so A plays
    /// it; B comes back to its cover here. The pick is logged.
    /// </summary>
    public Game? SurpriseMe()
    {
        var recent = GameSurprise.Decode(_ctx.Views.Get(GameSurprise.MemoryKey));
        int from = GameSurprise.Candidates(_ctx.Library.Games, recent, _ctx.Marks.All).Count;
        var pick = GameSurprise.Pick(_ctx.Library.Games, recent, Random, _ctx.Marks.All);
        if (pick is null)
        {
            _ctx.Log.Information("{Line:l}", "games: surprise me found no game to pick");
            return null;
        }
        _ctx.Views.Set(GameSurprise.MemoryKey, GameSurprise.Encode(GameSurprise.Remember(recent, pick.Id)));
        _ctx.Log.Information("{Line:l}", $"games: surprise me picked {pick.Id} ({pick.Name}) from {from}, avoiding {recent.Count} recent");
        _lastGameId = pick.Id;
        _ctx.Navigate(ShellRoutes.GameDetails, pick.Id);
        return pick;
    }
}
