using Couch.Library.Data;
using Couch.Library.Enrichment;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Couch.Media.Browse;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>
/// The collections Maru makes by itself (FEATURE-RESEARCH item 23): Couch co-op from the Steam
/// store's categories (kept in game_info), Short games, Recently played, Not played yet; and the
/// Watch space's Under 2 hours, Film series and By decade. Each row needs three titles.
/// </summary>
public sealed class SmartCollectionsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game G(string name, int addedDaysAgo = 30, int? playedDaysAgo = null, double hours = 0, bool hidden = false,
        bool installed = true, IReadOnlyList<string>? categories = null) => new()
    {
        Id = Game.MakeId(GameStore.Steam, name), Store = GameStore.Steam, StoreId = name, Name = name,
        AddedUtc = Now.AddDays(-addedDaysAgo), LastPlayedUtc = playedDaysAgo is { } d ? Now.AddDays(-d) : null,
        StorePlayTime = TimeSpan.FromHours(hours), Hidden = hidden, Installed = installed,
        Info = new GameInfo { Categories = categories },
    };

    private static string[] Names(IEnumerable<Game> games) => [.. games.Select(g => g.Name)];

    // ---- games ----

    [Fact]
    public void Couch_coop_is_local_co_op_or_shared_split_screen_from_the_store()
    {
        var games = new[]
        {
            G("Overcooked", categories: ["Single-player", "Shared/Split Screen Co-op", "Online Co-op"]),
            G("Mario Kart-like", categories: ["Shared/Split Screen PvP"]),
            G("It Takes Two", categories: ["Shared/Split Screen"]),
            G("Old names", categories: ["Local Co-op"]),
            G("Online only", categories: ["Online Co-op", "Remote Play Together"]),
            G("Never asked"),
            G("Hidden couch", hidden: true, categories: ["Shared/Split Screen"]),
        };
        Assert.Equal(["It Takes Two", "Mario Kart-like", "Old names", "Overcooked"], Names(GameSmartCollections.Games(SmartCollection.CouchCoop, games, null, Now)));
    }

    [Fact]
    public void Short_games_are_beaten_in_under_ten_hours_of_your_own_play()
    {
        var games = new[] { G("Short", hours: 4), G("Long", hours: 30), G("Unplayed"), G("Completed", hours: 9.5), G("Abandoned", hours: 2) };
        var marks = new Dictionary<string, GameMark>(StringComparer.OrdinalIgnoreCase)
        {
            [games[0].Id] = new(CompletionStatus.Beaten),
            [games[1].Id] = new(CompletionStatus.Beaten),
            [games[2].Id] = new(CompletionStatus.Beaten), // no play time: not known to be short
            [games[3].Id] = new(CompletionStatus.Completed),
            [games[4].Id] = new(CompletionStatus.Abandoned),
        };
        Assert.Equal(["Completed", "Short"], Names(GameSmartCollections.Games(SmartCollection.ShortGames, games, marks, Now)));
        // IGDB's time to beat, when known, decides on its own (Maru keeps none yet: the rule takes it as a function).
        Assert.True(GameSmartCollections.IsShort(games[2] with { }, GameMark.None, _ => TimeSpan.FromHours(6)));
        Assert.False(GameSmartCollections.IsShort(games[0], marks[games[0].Id], _ => TimeSpan.FromHours(40)));
        Assert.Equal(TimeSpan.FromHours(10), GameSmartCollections.ShortUnder);
    }

    [Fact]
    public void Recently_played_is_the_last_thirty_days_and_not_played_yet_is_newest_first()
    {
        var games = new[] { G("Yesterday", playedDaysAgo: 1), G("Last month", playedDaysAgo: 29), G("Long ago", playedDaysAgo: 45), G("New", addedDaysAgo: 1), G("Older", addedDaysAgo: 9), G("Gone", installed: false) };
        Assert.Equal(["Yesterday", "Last month"], Names(GameSmartCollections.Games(SmartCollection.RecentlyPlayed, games, null, Now)));
        var marks = new Dictionary<string, GameMark> { [games[2].Id] = new(CompletionStatus.NotPlayed) }; // set by hand
        Assert.Equal(["New", "Older", "Long ago"], Names(GameSmartCollections.Games(SmartCollection.NotPlayedYet, games, marks, Now)));
    }

    [Fact]
    public void A_smart_row_needs_three_games_and_its_see_all_opens_the_grid_on_it()
    {
        var coop = new[] { "Shared/Split Screen Co-op" };
        var few = new[] { G("A", categories: coop), G("B", categories: coop), G("C", playedDaysAgo: 1), G("D", playedDaysAgo: 2) };
        var rows = GameBrowse.SpaceRows(few, [], null, Now);
        Assert.DoesNotContain(rows, r => r is { Kind: GameRowKind.Smart, Label: nameof(SmartCollection.CouchCoop) });
        var enough = few.Append(G("E", categories: coop)).ToArray();
        var row = GameBrowse.SpaceRows(enough, [], null, Now).Single(r => r is { Kind: GameRowKind.Smart, Label: nameof(SmartCollection.CouchCoop) });
        Assert.Equal(["A", "B", "E"], Names(row.Games));
        Assert.Equal(SmartCollection.CouchCoop, row.SeeAll.Filter.Smart);
        Assert.Equal(["A", "B", "E"], Names(GameBrowse.Apply(enough, row.SeeAll, null, null, Now)));
        // Recently played that would repeat Continue playing is left out.
        Assert.DoesNotContain(GameBrowse.SpaceRows(enough, [], null, Now), r => r is { Kind: GameRowKind.Smart, Label: nameof(SmartCollection.RecentlyPlayed) });
        var many = Enumerable.Range(1, 12).Select(i => G("P" + i, playedDaysAgo: i)).ToArray();
        Assert.Contains(GameBrowse.SpaceRows(many, [], null, Now), r => r is { Kind: GameRowKind.Smart, Label: nameof(SmartCollection.RecentlyPlayed), Total: 12 });
        // Without a clock (older callers) there are no smart rows at all.
        Assert.DoesNotContain(GameBrowse.SpaceRows(enough, []), r => r.Kind == GameRowKind.Smart);
    }

    [Fact]
    public void The_smart_filter_is_remembered_by_name()
    {
        var view = new GameView(GameSortOrder.Name, new GameFilter { Smart = SmartCollection.ShortGames });
        Assert.Contains("smart=ShortGames", view.Encode());
        Assert.Equal(SmartCollection.ShortGames, GameView.Decode(view.Encode()).Filter.Smart);
        Assert.Null(GameView.Decode("sort=Name;smart=Nonsense").Filter.Smart);
        Assert.Equal(1, view.Filter.Narrowing);
        Assert.Equal("Couch co-op", GameSmartCollections.Name(SmartCollection.CouchCoop));
        Assert.Equal("Not played yet", GameSmartCollections.Name(SmartCollection.NotPlayedYet));
    }

    [Fact]
    public void The_store_categories_are_read_by_id_and_kept_in_game_info()
    {
        const string json = """
            {"620":{"success":true,"data":{"name":"Portal 2","type":"game",
              "categories":[{"id":2,"description":"Einzelspieler"},{"id":39,"description":"Geteilter Bildschirm (Koop)"},{"id":9001,"description":"Something new"}]}}}
            """;
        var d = SteamStoreClient.ParseDetails("620", json)!;
        // Known ids in Steam's English words, whatever language the store answered in; the rest as written.
        Assert.Equal(["Single-player", "Shared/Split Screen Co-op", "Something new"], d.Categories);
        Assert.Equal(d.Categories, d.Info.Categories);
        Assert.True(GameSmartCollections.IsCouchCoop(G("Portal 2") with { Info = d.Info }));

        string db = Path.Combine(_dir, "library.db");
        var lib = new SqliteGameLibrary(db, Serilog.Core.Logger.None);
        lib.Save(G("Portal 2") with { Info = d.Info with { Description = "Puzzles." } });
        Assert.Equal(d.Categories, lib.All().Single().Info.Categories);
        // A later save whose details carry no categories keeps the stored ones.
        lib.Save(G("Portal 2") with { Info = new GameInfo { Description = "Puzzles again." } });
        Assert.Equal(d.Categories, lib.All().Single().Info.Categories);
        // Asked with none given is kept as asked (empty), so the store is not asked again.
        lib.Save(G("Quiet") with { Info = new GameInfo { Categories = [] } });
        Assert.Empty(lib.All().Single(g => g.Name == "Quiet").Info.Categories!);
    }

    [Fact]
    public void A_steam_game_never_asked_for_its_categories_is_asked_once_and_only_of_steam()
    {
        var full = G("Portal 2") with
        {
            Artwork = new GameArtwork("c", "h", "l"), Genres = ["Puzzle"],
            Info = new GameInfo { Description = "x", AgeRating = new Couch.Core.Browse.AgeRating("PEGI", "12") },
        };
        Assert.True(LibraryEnricher.NeedsWork(full));
        Assert.True(LibraryEnricher.NeedsCategories(full));
        Assert.False(LibraryEnricher.NeedsDetails(full)); // IGDB has nothing to add
        Assert.Contains("categories", AskedLedger.Lacking(full));
        var asked = full with { Info = full.Info with { Categories = [] } };
        Assert.False(LibraryEnricher.NeedsWork(asked));
        var epic = full with { Store = GameStore.Epic, Id = "epic:x" };
        Assert.False(LibraryEnricher.NeedsWork(epic)); // only Steam's store has them
    }

    [Fact]
    public void An_older_library_file_gets_the_categories_column_and_keeps_its_schema()
    {
        string db = Path.Combine(_dir, "old.db");
        Directory.CreateDirectory(_dir);
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = SqliteGameLibrary.Migrations[0] + SqliteGameLibrary.Migrations[1] + "PRAGMA user_version = 2;" + SqliteGameLibrary.SideTables[0];
            cmd.ExecuteNonQuery();
        }
        var lib = new SqliteGameLibrary(db, Serilog.Core.Logger.None);
        Assert.Equal(2, lib.SchemaVersion);
        lib.Save(G("Portal 2") with { Info = new GameInfo { Categories = ["Shared/Split Screen"] } });
        Assert.Equal(["Shared/Split Screen"], lib.All().Single().Info.Categories);
        _ = new SqliteGameLibrary(db, Serilog.Core.Logger.None); // opening again adds nothing twice
    }

    // ---- films ----

    private static MediaFacts F(string title, int? year, double? minutes, bool watched = false, bool started = false, int? series = null) =>
        new(title, Now, year, null, watched, []) { Minutes = minutes, Started = started, SeriesId = series, SeriesName = series is null ? null : "Series " + series };

    [Fact]
    public void Under_two_hours_is_unwatched_films_that_run_under_120_minutes_shortest_first()
    {
        var films = new[] { F("Long", 2001, 150), F("Short", 2002, 95), F("Watched", 2003, 80, watched: true), F("Started", 2004, 90, started: true),
            F("Unknown", 2005, null), F("Just under", 2006, 119), F("Exactly two hours", 2007, 120) };
        Assert.Equal(["Short", "Just under"], WatchCollections.UnderTwoHours(films, f => f).Select(f => f.Title));
        var view = new MediaView(MediaSortOrder.Name, new MediaFilter { UnderTwoHours = true });
        Assert.Equal(["Just under", "Short"], MediaBrowse.Apply(films, view, f => f).Select(f => f.Title));
        Assert.True(MediaView.Decode(view.Encode()).Filter.UnderTwoHours);
    }

    [Fact]
    public void Film_series_need_three_films_here_and_come_in_release_order()
    {
        var films = new[] { F("Alien 3", 1992, 1, series: 8091), F("Alien", 1979, 1, series: 8091), F("Aliens", 1986, 1, series: 8091), F("Heat", 1995, 1),
            F("Before Sunrise", 1995, 1, series: 1), F("Before Sunset", 2004, 1, series: 1) };
        var series = WatchCollections.Series(films, f => f);
        var only = Assert.Single(series);
        Assert.Equal("Series 8091", only.Name);
        Assert.Equal(["Alien", "Aliens", "Alien 3"], only.Films.Select(f => f.Title));
        var view = new MediaView(MediaSortOrder.Name, new MediaFilter { SeriesOnly = true });
        Assert.Equal(5, MediaBrowse.Apply(films, view, f => f).Count); // the filter: any series
    }

    [Fact]
    public void By_decade_rows_need_three_films_and_go_newest_first()
    {
        var films = new[] { F("A", 1981, 1), F("B", 1985, 1), F("C", 1989, 1), F("D", 1990, 1), F("E", 2021, 1), F("F", 2024, 1), F("G", 2020, 1), F("H", null, 1) };
        var decades = WatchCollections.Decades(films, f => f);
        Assert.Equal([2020, 1980], decades.Select(d => d.Decade));
        Assert.Equal("From the 1980s", WatchCollections.DecadeRow(1980));
        Assert.Equal("1980s", WatchCollections.DecadeName(1980));
        Assert.Equal(1990, WatchCollections.Decade(1999));
        var view = new MediaView(MediaSortOrder.Name, new MediaFilter { Decade = 1980 });
        Assert.Equal(["A", "B", "C"], MediaBrowse.Apply(films, view, f => f).Select(f => f.Title));
        Assert.Equal(1980, MediaView.Decode(view.Encode()).Filter.Decade);
        Assert.Null(MediaView.Decode("decade=1985").Filter.Decade); // not a decade
    }
}
