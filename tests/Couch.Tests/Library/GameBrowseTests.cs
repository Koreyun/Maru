using Couch.Core.Browse;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Tests.Fakes;

namespace Couch.Tests.Library;

/// <summary>The games grid's sort and filter, the Games space's rows, and that the choice is remembered.</summary>
public sealed class GameBrowseTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Game G(string name, GameStore store = GameStore.Steam, int addedDaysAgo = 30, int? playedDaysAgo = null, double hours = 0,
        bool favourite = false, bool hidden = false, bool installed = true, params string[] genres) => new()
    {
        Id = Game.MakeId(store, name), Store = store, StoreId = name, Name = name,
        AddedUtc = Now.AddDays(-addedDaysAgo), LastPlayedUtc = playedDaysAgo is { } d ? Now.AddDays(-d) : null,
        StorePlayTime = TimeSpan.FromHours(hours), Favourite = favourite, Hidden = hidden, Installed = installed, Genres = genres,
    };

    private static readonly Game[] Library =
    [
        G("Cyberpunk", addedDaysAgo: 40, playedDaysAgo: 1, hours: 120, genres: ["RPG", "Action"]),
        G("Alan Wake", GameStore.Epic, addedDaysAgo: 2, hours: 5, genres: ["Action"]),
        G("Balatro", addedDaysAgo: 10, playedDaysAgo: 5, hours: 300, favourite: true, genres: ["Strategy", "Indie"]),
        G("Doom", GameStore.Folder, addedDaysAgo: 100, genres: []),
        G("Wallpaper Engine", addedDaysAgo: 1, genres: ["Utilities"]),
        G("Old Game", installed: false, playedDaysAgo: 400, hours: 50),
        G("Hidden One", hidden: true, genres: ["Action"]),
    ];

    private static string[] Names(IEnumerable<Game> games) => [.. games.Select(g => g.Name)];

    [Fact]
    public void Each_sort_orders_as_its_name_says()
    {
        Assert.Equal(["Alan Wake", "Balatro", "Cyberpunk", "Doom"], Names(GameBrowse.Apply(Library, GameView.Default)));
        Assert.Equal(["Cyberpunk", "Balatro", "Alan Wake", "Doom"], Names(GameBrowse.Apply(Library, GameView.Default with { Sort = GameSortOrder.Recent })));
        Assert.Equal(["Balatro", "Cyberpunk", "Alan Wake", "Doom"], Names(GameBrowse.Apply(Library, GameView.Default with { Sort = GameSortOrder.MostPlayed })));
        Assert.Equal(["Alan Wake", "Balatro", "Cyberpunk", "Doom"], Names(GameBrowse.Apply(Library, GameView.Default with { Sort = GameSortOrder.RecentlyAdded })));
    }

    [Fact]
    public void Filters_narrow_and_installed_and_hidden_open_up()
    {
        GameView V(GameFilter f) => new(GameSortOrder.Name, f);
        Assert.Equal(["Alan Wake"], Names(GameBrowse.Apply(Library, V(new GameFilter { Store = GameStore.Epic }))));
        Assert.Equal(["Alan Wake", "Cyberpunk"], Names(GameBrowse.Apply(Library, V(new GameFilter { Genre = "action" }))));
        Assert.Equal(["Balatro"], Names(GameBrowse.Apply(Library, V(new GameFilter { FavouritesOnly = true }))));
        // Off: games kept for their history appear; hidden games and apps only when asked for.
        Assert.Contains("Old Game", Names(GameBrowse.Apply(Library, V(new GameFilter { InstalledOnly = false }))));
        var withHidden = Names(GameBrowse.Apply(Library, V(new GameFilter { ShowHidden = true })));
        Assert.Contains("Hidden One", withHidden);
        Assert.Contains("Wallpaper Engine", withHidden);
        Assert.Equal(0, new GameFilter().Narrowing);
        Assert.Equal(2, new GameFilter { Store = GameStore.Steam, FavouritesOnly = true }.Narrowing);
    }

    [Fact]
    public void A_collection_filter_shows_only_its_games()
    {
        var c = new GameCollection(7, "Couch co-op", [Library[1].Id, Library[3].Id], Now);
        Assert.Equal(["Alan Wake", "Doom"], Names(GameBrowse.Apply(Library, new GameView(GameSortOrder.Name, new GameFilter { CollectionId = 7 }), [c])));
        Assert.Empty(GameBrowse.Apply(Library, new GameView(GameSortOrder.Name, new GameFilter { CollectionId = 8 }), [c]));
    }

    [Fact]
    public void The_filter_choices_come_from_the_library()
    {
        Assert.Equal([GameStore.Steam, GameStore.Epic, GameStore.Folder], GameBrowse.Stores(Library));
        // "Not installed" offers what its own games have.
        var gone = new Game { Id = "gog:9", Store = GameStore.Gog, StoreId = "9", Name = "Gone", Installed = false, Genres = ["Chess"] };
        Game[] all = [.. Library, gone];
        var notInstalled = new GameFilter { InstalledOnly = false, NotInstalledOnly = true };
        Assert.Contains(GameStore.Gog, GameBrowse.Stores(all, notInstalled));
        Assert.Contains("Chess", GameBrowse.Genres(all, notInstalled));
        Assert.Contains("Chess", GameBrowse.Genres(all, new GameFilter { InstalledOnly = false }));
        Assert.DoesNotContain(GameStore.Gog, GameBrowse.Stores(all, new GameFilter { InstalledOnly = true }));
        // Most games first; software genres never offered.
        Assert.Equal(["Action", "Indie", "RPG", "Strategy"], GameBrowse.Genres(Library));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("sort=Sideways;store=Nintendo;installed=maybe")]
    public void A_view_round_trips_and_nonsense_falls_back_to_the_default(string text)
    {
        var view = new GameView(GameSortOrder.MostPlayed, new GameFilter { InstalledOnly = false, Store = GameStore.Gog, Genre = "Role-playing & more", FavouritesOnly = true, ShowHidden = true });
        Assert.Equal(view, GameView.Decode(view.Encode()));
        var fallback = GameView.Decode(text);
        Assert.Equal(GameView.Default.Sort, fallback.Sort);
        Assert.Null(fallback.Filter.Store);
    }

    [Fact]
    public void A_collection_is_where_you_came_from_and_is_not_remembered()
    {
        var view = new GameView(GameSortOrder.Name, new GameFilter { CollectionId = 3 });
        Assert.Null(GameView.Decode(view.Encode()).Filter.CollectionId);
    }

    [Fact]
    public void The_sort_and_filter_are_remembered_across_a_restart()
    {
        var files = new FakeFileSystem();
        const string path = @"C:\Users\test\AppData\Local\Maru\views.json";
        var view = new GameView(GameSortOrder.Recent, new GameFilter { Store = GameStore.Steam });
        new ViewMemory(files, path).Set(GameView.MemoryKey, view.Encode());
        Assert.Equal(view, GameView.Decode(new ViewMemory(files, path).Get(GameView.MemoryKey)));
        // A broken file means the defaults, never a crash.
        files.Files[path] = "{ not json";
        Assert.Null(new ViewMemory(files, path).Get(GameView.MemoryKey));
        // A write that fails keeps the choice while Maru runs.
        files.FailWrites = true;
        var memory = new ViewMemory(files, path);
        memory.Set("films", "sort=Year");
        Assert.Equal("sort=Year", memory.Get("films"));
    }

    [Fact]
    public void The_space_rows_are_continue_recent_favourites_collections_installed_stores_then_genres()
    {
        var games = Library.Append(G("Halo", genres: ["Action", "Shooter"])).ToArray();
        var rows = GameBrowse.SpaceRows(games, [new GameCollection(1, "Couch co-op", [games[0].Id, games[2].Id], Now), new GameCollection(2, "Empty", [], Now)]);
        Assert.Equal(
            [GameRowKind.ContinuePlaying, GameRowKind.RecentlyAdded, GameRowKind.Favourites, GameRowKind.Collection, GameRowKind.Installed,
             GameRowKind.Store, GameRowKind.Store, GameRowKind.Store, GameRowKind.Genre],
            rows.Select(r => r.Kind));
        Assert.Equal(["Cyberpunk", "Balatro"], Names(rows[0].Games));           // played, most recent first, nothing uninstalled
        Assert.Equal("Couch co-op", rows[3].Label);                             // the empty collection has no row
        Assert.Equal(["Steam", "Epic", "Folder"], rows.Where(r => r.Kind == GameRowKind.Store).Select(r => r.Label));
        Assert.Equal("Action", rows[^1].Label);                                 // genres need two games
        Assert.Equal(new GameFilter { Store = GameStore.Epic }, rows[6].SeeAll.Filter);
        Assert.DoesNotContain(rows, r => r.Games.Any(g => g.IsHidden || !g.Installed));
    }

    [Fact]
    public void One_store_gets_no_store_rows_and_long_rows_end_with_see_all()
    {
        var many = Enumerable.Range(1, GameBrowse.RowLimit + 3).Select(i => G("Game " + i.ToString("00"))).ToArray();
        var rows = GameBrowse.SpaceRows(many, []);
        Assert.DoesNotContain(rows, r => r.Kind == GameRowKind.Store);
        var installed = rows.Single(r => r.Kind == GameRowKind.Installed);
        Assert.Equal(GameBrowse.RowLimit, installed.Games.Count);
        Assert.True(installed.More);
        Assert.Equal(GameBrowse.RowLimit + 3, installed.Total);
    }
}
