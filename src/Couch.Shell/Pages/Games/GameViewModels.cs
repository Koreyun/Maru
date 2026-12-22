using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Library.Games;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The games grid: the library through a sort and a filter (Library GameBrowse: Recently
/// played, A to Z, Most played, Recently added, Your rating; installed, store, genre, favourites,
/// hidden, completion, a collection). Pure; the page draws <see cref="Items"/> and its chips from the
/// labels here.
/// </summary>
public sealed class GameGridViewModel(GameLibraryState state, GameView? view = null, GameMarksState? marks = null, Func<IReadOnlyList<Game>>? notInstalled = null)
{
    public GameLibraryState State { get; } = state;

    /// <summary>
    /// The library's games, and the Steam games you own that are not installed, which only a
    /// not-installed view shows.
    /// </summary>
    public IReadOnlyList<Game> Games
    {
        get
        {
            if (notInstalled?.Invoke() is not { Count: > 0 } extra) return State.Games;
            var have = State.Games.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. State.Games, .. extra.Where(g => !have.Contains(g.Id))];
        }
    }

    public bool NotInstalledOnly { get => View.Filter.NotInstalledOnly; set => View = View with { Filter = View.Filter with { NotInstalledOnly = value } }; }

    /// <summary>Your completion and rating (the Completion filter, the Your rating sort); none when
    /// null.</summary>
    public GameMarksState? Marks { get; } = marks;

    /// <summary>The sort and the filter in use (the page saves it, without the collection, in
    /// views.json).</summary>
    public GameView View { get; set; } = view ?? GameView.Default;

    public GameSortOrder Sort { get => View.Sort; set => View = View with { Sort = value }; }

    public bool ShowHidden { get => View.Filter.ShowHidden; set => View = View with { Filter = View.Filter with { ShowHidden = value } }; }

    public bool FavouritesOnly { get => View.Filter.FavouritesOnly; set => View = View with { Filter = View.Filter with { FavouritesOnly = value } }; }

    public bool InstalledOnly { get => View.Filter.InstalledOnly; set => View = View with { Filter = View.Filter with { InstalledOnly = value } }; }

    public GameStore? Store { get => View.Filter.Store; set => View = View with { Filter = View.Filter with { Store = value } }; }

    public string? Genre { get => View.Filter.Genre; set => View = View with { Filter = View.Filter with { Genre = value } }; }

    public IReadOnlyList<Game> Items => GameBrowse.Apply(Games, View, State.Collections, Marks?.All, State.UtcNow);

    /// <summary>One of Maru's own collections (Couch co-op, Short games, Recently played, Not played
    /// yet), or null for all games.</summary>
    public SmartCollection? Smart { get => View.Filter.Smart; set => View = View with { Filter = View.Filter with { Smart = value } }; }

    /// <summary>The collection chip's words: the one chosen, else "All collections".</summary>
    public string SmartLabel => Smart is { } s ? GameSmartCollections.Name(s) : AllCollections;

    public const string AllCollections = "All collections";

    public CompletionStatus? Completion { get => View.Filter.Completion; set => View = View with { Filter = View.Filter with { Completion = value } }; }

    public string CompletionLabel => GameMarkText.FilterLabel(Completion);

    /// <summary>The collection the grid shows, when it was opened from a collection's row.</summary>
    public Couch.Library.Data.GameCollection? Collection =>
        View.Filter.CollectionId is { } id ? State.Collections.FirstOrDefault(c => c.Id == id) : null;

    /// <summary>The page's name: the collection's, else "All games".</summary>
    public string Title => Collection?.Name ?? "All games";

    /// <summary>What a row of the grid holds, by name ("A to C"); any other order says nothing over its rows.</summary>
    public string? RangeOf(int first, int last) => Sort == GameSortOrder.Name && last < Items.Count
        ? Couch.Core.Browse.RowRange.Of(Couch.Core.Browse.RowRange.Initial(Items[first].Name), Couch.Core.Browse.RowRange.Initial(Items[last].Name)) : null;

    /// <summary>Installed games that are hidden, so the page can say how many the toggle would
    /// show.</summary>
    public int HiddenCount => State.Games.Count(g => g.Installed && g.IsHidden);

    /// <summary>Games kept for their history (no store has them installed now): the Installed chip
    /// only matters with some.</summary>
    public int NotInstalledCount => Games.Count(g => !g.Installed);

    /// <summary>The stores and genres the filter sheets offer (from the games there are).</summary>
    public IReadOnlyList<GameStore> Stores => GameBrowse.Stores(Games, View.Filter);
    public IReadOnlyList<string> Genres => GameBrowse.Genres(Games, View.Filter);

    /// <summary>Steps the sort through its orders (a test and keyboard shortcut; the page opens the
    /// sort sheet).</summary>
    public void NextSort() => Sort = Sort switch
    {
        GameSortOrder.Name => GameSortOrder.Recent,
        GameSortOrder.Recent => GameSortOrder.MostPlayed,
        GameSortOrder.MostPlayed => GameSortOrder.RecentlyAdded,
        GameSortOrder.RecentlyAdded => GameSortOrder.Rating,
        _ => GameSortOrder.Name,
    };

    public static readonly IReadOnlyList<GameSortOrder> SortOrders = [GameSortOrder.Recent, GameSortOrder.Name, GameSortOrder.MostPlayed, GameSortOrder.RecentlyAdded, GameSortOrder.Rating];

    public string SortLabel => GameText.SortName(Sort);
    public string StoreLabel => Store is { } s ? GameText.Store(s) : "All stores";
    public string GenreLabel => Genre ?? "All genres";
    public string HiddenLabel => ShowHidden ? "Showing hidden" : HiddenCount == 0 ? "No hidden games" : $"Show hidden ({HiddenCount})";

    /// <summary>
    /// The very first look for games is running and nothing is in the library yet: the grid
    /// shows placeholder tiles where the covers will be (the layout of the real grid, no spinner).
    /// </summary>
    public bool FirstScan => Items.Count == 0 && State.IsRefreshing && State.Games.Count == 0;

    /// <summary>What the grid says when it has no games to show: null when it has some (or shows
    /// placeholders).</summary>
    public Couch.Shell.Host.EmptyState? Empty
    {
        get
        {
            if (Items.Count > 0 || FirstScan) return null;
            if (State.IsRefreshing)
                return new("Looking for your games", Couch.Shell.Host.States.LookingForGames,
                    Couch.Shell.Design.Controls.NoticeKind.Busy);
            if (State.Problem is { } problem && State.Games.Count == 0 && Collection is null)
                return Couch.Shell.Host.EmptyState.From(problem);
            if (Collection is not null)
                return new("Nothing in this collection yet", "Open a game's options, choose Add to collection, and it appears here.");
            if (FavouritesOnly && View.Filter.Narrowing == 1)
                return new("No favourites yet", "Open a game and choose Add to favourites, and it appears here.");
            if (View.Filter.Narrowing > 0 && State.Games.Any(g => g.Installed))
                return new("No games match", "Change the chips above, or show every game.",
                    Couch.Shell.Design.Controls.NoticeKind.Info, Couch.Shell.Host.EmptyAction.ShowAll);
            return new("No games found", Couch.Shell.Host.States.NoInstalledGames,
                Couch.Shell.Design.Controls.NoticeKind.Info,
                State.CanRefresh ? Couch.Shell.Host.EmptyAction.RefreshLibrary : Couch.Shell.Host.EmptyAction.None);
        }
    }

    /// <summary>The chips step aside only when the library itself is empty (nothing to sort or
    /// filter).</summary>
    public bool ShowsChips => Items.Count > 0 || View.Filter.Narrowing > 0 || Collection is not null || HiddenCount > 0; // all hidden: Hidden shows them again

    /// <summary>"8 games", "1 game", or why there are none.</summary>
    public string CountText
    {
        get
        {
            int n = Items.Count;
            if (n > 0) return n == 1 ? "1 game" : $"{n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} games";
            // The first look shows placeholder tiles and no card, so the count line says it; a
            // later look shows the card titled the same, so the line leaves it to the card.
            if (State.IsRefreshing) return FirstScan ? "Looking for your games…" : "";
            // Otherwise the card under the title says why, once: "No games found" over "No games
            // found" said it twice, and over "Your games could not be read" or "Nothing in this
            // collection yet" it said something else.
            return "";
        }
    }
}

/// <summary>One fact on the details page: an uppercase label over its value.</summary>
public sealed record GameFact(string Label, string Value);

/// <summary>A game's details page: what it is, how much it was played, and Play, favourite and
/// hide.</summary>
public sealed class GameDetailsViewModel(GameLibraryState state, string gameId, TimeZoneInfo? zone = null)
{
    public GameLibraryState State { get; } = state;
    public string GameId { get; } = gameId;

    /// <summary>Null when the game has left the library (the page then goes back).</summary>
    public Game? Game => State.Find(GameId);

    public string Title => Game?.Name ?? "";

    public bool CanPlay => Game is { Installed: true } g && !g.Launch.IsEmpty;

    /// <summary>How much room the game takes, once read (the page reads it on a worker); null: not known.</summary>
    public long? SizeBytes { get; set; }

    /// <summary>HDR for this game as its picture and sound profile sets it; null: no choice made.</summary>
    public bool? Hdr { get; set; }

    /// <summary>The facts on the floor, at most five: what helps to decide to play it now. One that is not known is left out.</summary>
    public IReadOnlyList<GameFact> Facts
    {
        get
        {
            if (Game is not { } g) return [];
            var list = new List<GameFact> { new("Last played", GameText.LastPlayed(g.LastPlayedUtc, State.UtcNow, zone)) };
            if (SizeBytes is { } size) list.Add(new("Size", GameText.Size(size)));
            if (GameText.ControllerSupport(g) is { } pads) list.Add(new("Controller", pads));
            if (Hdr is { } hdr) list.Add(new("HDR", hdr ? "On" : "Off"));
            list.Add(new("Store", GameText.Store(g.Store)));
            return list;
        }
    }

    /// <summary>The rest of what is known, further down the page.</summary>
    public IReadOnlyList<GameFact> MoreFacts
    {
        get
        {
            if (Game is not { } g) return [];
            var list = new List<GameFact>();
            // The line under the name already says the genres and the developer ("Action · Valve"):
            // a fact repeats it only when it says more (a genre the line leaves out).
            var genres = g.Genres.Take(MaxGenres).ToList();
            if (genres.Count > 0 && !GameText.LineSaysGenres(g, genres)) list.Add(new("Genre", string.Join(", ", genres)));
            if (g.AddedUtc != default) list.Add(new("Added", GameText.Date(g.AddedUtc, zone)));
            if (GameText.Released(g.Info) is { } released) list.Add(new("Released", released));
            // The developer is always in the line under the name; the publisher only here.
            if (g.Info.Publisher is { } pub && pub != g.Info.Developer) list.Add(new("Publisher", pub));
            if (g.Info.AgeRating is { } rating) list.Add(new("Age rating", rating.Badge));
            return list;
        }
    }

    /// <summary>The meta line under the name: genres, developer, year, time played.</summary>
    public string Details => Game is { } g ? GameText.PageLine(g) : "";

    /// <summary>The age rating's badge, or null.</summary>
    public string? Rating => Game?.Info.AgeRating?.Badge;

    /// <summary>The store's synopsis, in full (two lines under the facts; whole further down when it is longer).</summary>
    public string? Synopsis => Game?.Info.Description;

    /// <summary>Screenshots that are on this PC (cached by the online details; URLs never cached are
    /// left out).</summary>
    public IReadOnlyList<string> Screenshots => Game is { } g ? GameArt.Screenshots(g) : [];

    /// <summary>Genres shown on the details page; more would not fit the fact column.</summary>
    public const int MaxGenres = 3;

    public string? InstallFolder => Game?.InstallDirectory;

    public string FavouriteLabel => GameText.FavouriteChoice(Game?.Favourite == true);
    public string HideLabel => GameText.HideChoice(Game?.IsHidden == true);

    public void ToggleFavourite()
    {
        if (Game is { } g) State.SetFavourite(g.Id, !g.Favourite);
    }

    public void ToggleHidden()
    {
        if (Game is { } g) State.SetHidden(g.Id, !g.IsHidden);
    }
}
