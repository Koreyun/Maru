using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Library.Games;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// Which space a Home row belongs to: its See all tile opens that space. Continue holds both
/// spaces (games, films, episodes) and has no See all: each space keeps its own Continue row.
/// </summary>
public enum HomeSpace { Games, Watch, Continue, Apps, Wishlist }

/// <summary>One tile of Home's Continue row: a game, or a film or episode (<see cref="Film"/>), and
/// why it is there (<see cref="About"/>).</summary>
public sealed record HomeContinueItem(Couch.Core.Browse.ContinueCandidate About, Game? Game, HomeFilm? Film)
{
    public string Title => Game?.Name ?? Film?.Title ?? "";
}

/// <summary>
/// A row on the home screen: games, or films and shows from the media library (its
/// <see cref="Games"/> is empty then). Every row ends with See all, to its space.
/// </summary>
public sealed record HomeRow(string Title, HomeSpace Space, IReadOnlyList<Game> Games)
{
    /// <summary>The films and shows of a Watch row.</summary>
    public IReadOnlyList<HomeFilm> Films { get; init; } = [];

    public bool IsFilms => Space == HomeSpace.Watch;

    /// <summary>The games, films and episodes of the Continue row, most recent activity first.</summary>
    public IReadOnlyList<HomeContinueItem> Continue { get; init; } = [];

    public bool IsContinue => Space == HomeSpace.Continue;

    /// <summary>The web apps of the Apps row (Core WebApp), in the list's order.</summary>
    public IReadOnlyList<Couch.Core.WebApps.WebApp> Apps { get; init; } = [];

    public bool IsApps => Space == HomeSpace.Apps;

    /// <summary>The wishlist games of the Out this week row (Core OutThisWeek), in its order.</summary>
    public IReadOnlyList<Couch.Core.Browse.OutThisWeekPick> Wishlist { get; init; } = [];

    public bool IsWishlist => Space == HomeSpace.Wishlist;

    /// <summary>The row stands for more than it holds (the space has the rest).</summary>
    public bool More { get; init; }
}

/// <summary>
/// What Home is showing: its rows; placeholder rows while the very first look for games runs
/// (the layout of real rows, never a spinner); or, with nothing to show, one notice: the
/// library's problem (an error with Try again) or "Nothing here yet".
/// </summary>
public enum HomeLook { Rows, FirstScan, Problem, NothingYet }

/// <summary>What the top shelf shows: the featured game, or a message when there is none.</summary>
public sealed record ShelfContent(string Title, string Details, string? Description, Game? Game);

/// <summary>
/// The home screen is "Up next", a short mix of the two spaces: one Continue row, then Recently added
/// to Games and
/// Recently added to Watch. Those two say their space and end with See all, which opens it; the
/// libraries themselves live in the spaces, so Home stays one short page of what you would pick
/// up next. Empty rows are left out; hidden games and apps that are not games (GameKind) never
/// show, nor does anything removed from Continue until it is played again. Pure: built from a
/// library snapshot, so tested without a window.
/// </summary>
public sealed class HomeViewModel
{
    /// <summary>The most tiles a Home row holds: Home is a glance, the spaces hold the rest.</summary>
    public const int RowLimit = 10;

    /// <summary>The one row of games, films and episodes to carry on with.</summary>
    public const string Continue = "Continue";
    public const string NewInGames = "Recently added to Games";
    public const string NewInWatch = "Recently added to Watch";

    /// <summary>Your watchlist, under Continue: what you meant to watch, ready when nothing is in
    /// progress.</summary>
    public const string WatchlistRow = "Your watchlist";

    /// <summary>
    /// Play together: with a second pad connected, the
    /// Couch co-op collection (GameSmartCollections) comes first, most recently played first.
    /// Gone again when the pad drops, so Home is back in its usual order.
    /// </summary>
    public const string PlayTogetherRow = "Play together";

    /// <summary>How many pads bring <see cref="PlayTogetherRow"/>: a second player.</summary>
    public const int PlayTogetherPads = 2;

    /// <summary>The web apps: the last row, under what you would pick up next; no See all, it holds
    /// them all.</summary>
    public const string AppsRow = "Apps";

    /// <summary>
    /// The Steam wishlist games out within a week either way, under
    /// what you have: something new to look at, never in the way. No See all; gone when nothing is due.
    /// </summary>
    public const string OutThisWeekRow = "Out this week";

    private readonly GameLibraryState _state;
    private readonly TimeZoneInfo? _zone;
    private readonly Func<IHomeFilms?> _films;
    private readonly ContinueRemovals _removals;
    private readonly Func<IReadOnlyList<Couch.Core.WebApps.WebApp>> _apps;
    private string? _featuredId;

    public HomeViewModel(GameLibraryState state, TimeZoneInfo? zone = null, Func<IHomeFilms?>? films = null, ContinueRemovals? removals = null,
        Func<IReadOnlyList<Couch.Core.WebApps.WebApp>>? apps = null, Func<Couch.Core.Profiles.ProfileScope>? profile = null, Func<int>? pads = null,
        Func<IReadOnlyList<Couch.Core.Browse.OutThisWeekPick>>? outThisWeek = null)
    {
        _outThisWeek = outThisWeek ?? (() => []);
        _pads = pads ?? (() => 0);
        _state = state;
        _zone = zone;
        _films = films ?? (() => null);
        _removals = removals ?? ContinueRemovals.InMemory();
        _apps = apps ?? (() => []);
        _profile = profile ?? (() => Couch.Core.Profiles.ProfileScope.Everyone);
    }

    private readonly Func<Couch.Core.Profiles.ProfileScope> _profile;
    private readonly Func<int> _pads;
    private readonly Func<IReadOnlyList<Couch.Core.Browse.OutThisWeekPick>> _outThisWeek;

    /// <summary>Whether a second pad is connected, so <see cref="PlayTogetherRow"/> leads Home.</summary>
    public bool Together => _pads() >= PlayTogetherPads;

    /// <summary>The co-op games for <see cref="PlayTogetherRow"/>: played before first (most recent
    /// first), then A to Z.</summary>
    public static IReadOnlyList<Game> PlayTogether(IEnumerable<Game> games) =>
        GameQueries.Sorted(GameQueries.Visible(games).Where(GameSmartCollections.IsCouchCoop), GameSort.RecentlyPlayed);

    /// <summary>
    /// Everything that could be in Continue, before removals: games played before (installed,
    /// not hidden, not apps) and the films and episodes the media library says carry on; for a
    /// profile other than Everyone only what it played itself, at its own time.
    /// </summary>
    private List<HomeContinueItem> Candidates(IReadOnlyList<Game> games, IHomeFilms? watch)
    {
        var scope = _profile();
        var all = new List<HomeContinueItem>();
        void Add(HomeContinueItem item)
        {
            if (scope.Continue(item.About) is { } seen) all.Add(item with { About = seen });
        }
        foreach (var g in GameQueries.Visible(games).Where(g => g.LastPlayedUtc is not null))
            Add(new(new(Couch.Core.Browse.ContinueCandidate.GameKey(g.Id), Couch.Core.Browse.ContinueKind.Game, g.LastPlayedUtc!.Value), g, null));
        foreach (var f in watch?.ContinueWatching() ?? [])
            if (f.About is { } about) Add(new(about, null, f));
        return all;
    }

    /// <summary>Home's Continue row: <see cref="Candidates"/> through Core ContinueRule (most recent
    /// first, removals left out, at most <see cref="RowLimit"/>).</summary>
    public IReadOnlyList<HomeContinueItem> ContinueItems(IHomeFilms? watch = null) =>
        Couch.Core.Browse.ContinueRule.Order(Candidates(_state.Games, watch ?? _films()), i => i.About, _removals.All, RowLimit);

    /// <summary>Forgets removals whose item was played since (called after a build; they hide nothing
    /// any more).</summary>
    public void ForgetSpentRemovals()
    {
        if (_removals.All.Count == 0) return;
        var activity = Candidates(_state.Games, _films()).GroupBy(i => i.About.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(i => i.About.ActivityUtc), StringComparer.OrdinalIgnoreCase);
        _removals.ForgetSpent(k => activity.TryGetValue(k, out var when) ? when : null);
    }

    public IReadOnlyList<HomeRow> Rows
    {
        get
        {
            var games = _state.Games;
            var watch = _films()?.Snapshot(); // one read of the films and shows for the whole build
            var rows = new List<HomeRow>();
            void Games(string title, IReadOnlyList<Game> list)
            {
                if (list.Count == 0) return;
                rows.Add(new HomeRow(title, HomeSpace.Games, [.. list.Take(RowLimit)]) { More = list.Count > RowLimit });
            }
            void Watch(string title, IReadOnlyList<HomeFilm> list)
            {
                if (list.Count == 0) return;
                rows.Add(new HomeRow(title, HomeSpace.Watch, []) { Films = [.. list.Take(RowLimit)], More = list.Count > RowLimit });
            }
            if (Together) Games(PlayTogetherRow, PlayTogether(games));
            var carryOn = ContinueItems(watch);
            if (carryOn.Count > 0) rows.Add(new HomeRow(Continue, HomeSpace.Continue, []) { Continue = carryOn });
            Watch(WatchlistRow, watch?.Watchlist() ?? []);
            Games(NewInGames, GameQueries.RecentlyAdded(games));
            Watch(NewInWatch, watch?.RecentlyAdded() ?? []);
            // A Kids profile sees no store (its own games only).
            var due = _profile().Kids ? [] : _outThisWeek();
            if (due.Count > 0) rows.Add(new HomeRow(OutThisWeekRow, HomeSpace.Wishlist, []) { Wishlist = [.. due.Take(RowLimit)] });
            // The web apps last: Home is what you would pick up next; the apps are always there.
            var apps = _apps();
            if (apps.Count > 0) rows.Add(new HomeRow(AppsRow, HomeSpace.Apps, []) { Apps = apps });
            return rows;
        }
    }

    /// <summary>The titles of the placeholder rows during the first scan: the rows a new library
    /// opens with.</summary>
    public static readonly IReadOnlyList<string> FirstScanRows = [NewInGames, NewInWatch];

    /// <summary>Which of Home's looks applies now (<see cref="HomeLook"/>).</summary>
    public HomeLook Look => LookOf(Rows);

    /// <summary>The look for rows already read (each read goes through every film and show).</summary>
    public HomeLook LookOf(IReadOnlyList<HomeRow> rows)
    {
        if (rows.Any(r => !r.IsApps)) return HomeLook.Rows;
        if (_state.IsRefreshing && _state.Games.Count == 0) return HomeLook.FirstScan;
        // No games or films yet: the apps alone still make Home a page of rows.
        if (rows.Count > 0) return HomeLook.Rows;
        return _state.Problem is not null ? HomeLook.Problem : HomeLook.NothingYet;
    }

    /// <summary>The one notice Home shows instead of its rows, or null when it has rows (or
    /// placeholders).</summary>
    public EmptyState? Empty => EmptyOf(Look);

    /// <summary>The notice for a look already worked out.</summary>
    public EmptyState? EmptyOf(HomeLook look) => look switch
    {
        HomeLook.Problem => EmptyState.From(_state.Problem!),
        HomeLook.NothingYet => States.NothingYet(_state.CanRefresh),
        _ => null,
    };

    /// <summary>The game the shelf shows: the last one focused, else the most recently played, else
    /// the newest.</summary>
    public Game? Featured
    {
        get
        {
            var visible = GameQueries.Visible(_state.Games).ToList();
            if (_featuredId is not null && visible.FirstOrDefault(g => string.Equals(g.Id, _featuredId, StringComparison.OrdinalIgnoreCase)) is { } f)
                return f;
            return GameQueries.ContinuePlaying(visible).FirstOrDefault() ?? GameQueries.RecentlyAdded(visible).FirstOrDefault();
        }
    }

    /// <summary>A game tile got focus: the shelf shows it. True when that changed what the shelf
    /// shows.</summary>
    public bool Feature(Game game)
    {
        bool changed = !string.Equals(Featured?.Id, game.Id, StringComparison.OrdinalIgnoreCase);
        _featuredId = game.Id;
        return changed;
    }

    public ShelfContent Shelf
    {
        get
        {
            if (Featured is { } g)
                return new ShelfContent(g.Name, GameText.ShelfLine(g, _state.UtcNow, _zone), g.Info.Description, g);
            if (_state.Problem is { } problem && !_state.IsRefreshing)
                return new ShelfContent(problem.Title, "", problem.WhatHappened, null);
            if (_state.IsRefreshing)
                return new ShelfContent("Looking for your games", "", Couch.Shell.Host.States.LookingForGames, null);
            return new ShelfContent("No games yet", "",
                Couch.Shell.Host.States.NoInstalledGames, null);
        }
    }
}
