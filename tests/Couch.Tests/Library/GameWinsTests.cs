using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Couch.Tests.Library;

/// <summary>
/// P7, small couch wins for games: Surprise me's pick, completion status and your rating (the
/// rules, the game_marks side table and its seeding from Playnite), the grid's Completion filter
/// and Your rating sort, and the pages shown as QR codes.
/// </summary>
public class GameWinsTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private static Game G(string id, string name, bool installed = true, bool hidden = false, string[]? genres = null, TimeSpan play = default,
        DateTime? lastPlayed = null, GameStore store = GameStore.Steam, bool launch = true) => new()
    {
        Id = Game.MakeId(store, id), Store = store, StoreId = id, Name = name, Installed = installed, Hidden = hidden,
        Genres = genres ?? ["Action"], PlayTime = play, LastPlayedUtc = lastPlayed, AddedUtc = Now.AddDays(-10),
        Launch = launch ? new LaunchTarget(Uri: "steam://rungameid/" + id) : new LaunchTarget(),
    };

    // ---- Surprise me ----

    private static readonly Game[] Mixed =
    [
        G("1", "Hades"), G("2", "Celeste"), G("3", "Balatro"),
        G("4", "Hidden One", hidden: true),
        G("5", "Wallpaper Engine", genres: ["Utilities"]),
        G("6", "Old Game", installed: false),
        G("7", "Broken Launch", launch: false),
    ];

    [Fact]
    public void Surprise_never_picks_a_hidden_game_an_app_or_one_that_cannot_start_while_installed_games_are_there()
    {
        var names = GameSurprise.Candidates(Mixed, []).Select(g => g.Name).ToList();
        Assert.Equal(["Hades", "Celeste", "Balatro"], names);
        // An app shown anyway is still not a game.
        var shownApp = Mixed[4] with { ShownAnyway = true };
        Assert.DoesNotContain(shownApp, GameSurprise.Candidates([shownApp, Mixed[0]], []));
    }

    [Fact]
    public void Surprise_falls_back_to_games_kept_for_their_history_only_when_nothing_is_installed()
    {
        var old = G("6", "Old Game", installed: false);
        Assert.Equal([old], GameSurprise.Candidates([old, G("4", "Hidden", hidden: true)], []));
        Assert.Empty(GameSurprise.Candidates([G("4", "Hidden", hidden: true), G("5", "App", genres: ["Utilities"])], []));
        Assert.Null(GameSurprise.Pick([], [], new Random(1)));
    }

    [Fact]
    public void Surprise_avoids_the_last_five_picks_and_completed_or_abandoned_games_while_others_are_left()
    {
        var games = Enumerable.Range(1, 7).Select(i => G(i.ToString(), "Game " + i)).ToList();
        var recent = new[] { "steam:1", "steam:2", "steam:3", "steam:4", "steam:5" };
        Assert.Equal(["Game 6", "Game 7"], GameSurprise.Candidates(games, recent).Select(g => g.Name));

        var marks = new Dictionary<string, GameMark>(StringComparer.OrdinalIgnoreCase)
        {
            ["steam:6"] = new(CompletionStatus.Completed), ["steam:7"] = new(CompletionStatus.Abandoned),
        };
        // Finished games step aside first; then every game left was picked lately: anything but the very last one.
        var left = GameSurprise.Candidates(games, recent, marks).Select(g => g.Id).ToList();
        Assert.DoesNotContain("steam:6", left);
        Assert.DoesNotContain("steam:1", left);
        Assert.Equal(["steam:2", "steam:3", "steam:4", "steam:5"], left);
    }

    [Fact]
    public void Surprise_never_picks_the_same_game_twice_in_a_row_unless_it_is_the_only_one()
    {
        var games = new[] { G("1", "A"), G("2", "B") };
        var random = new Random(7);
        IReadOnlyList<string> recent = [];
        string? last = null;
        for (int i = 0; i < 200; i++)
        {
            var pick = GameSurprise.Pick(games, recent, random)!;
            Assert.NotEqual(last, pick.Id);
            last = pick.Id;
            recent = GameSurprise.Remember(recent, pick.Id);
        }
        var only = G("9", "Only");
        Assert.Same(only, GameSurprise.Pick([only], ["steam:9"], random));
    }

    [Fact]
    public void Surprise_is_uniform_among_the_candidates()
    {
        var games = Enumerable.Range(1, 6).Select(i => G(i.ToString(), "Game " + i)).ToList();
        var random = new Random(12345);
        var counts = games.ToDictionary(g => g.Id, _ => 0);
        const int draws = 60_000;
        for (int i = 0; i < draws; i++) counts[GameSurprise.Pick(games, [], random)!.Id]++;
        // Chi-squared with 5 degrees of freedom: 20.5 is the 0.1 % critical value.
        double expected = draws / 6.0;
        double chi = counts.Values.Sum(c => (c - expected) * (c - expected) / expected);
        Assert.True(chi < 20.5, $"chi-squared {chi:0.0}: {string.Join(", ", counts.Values)}");
    }

    [Fact]
    public void Surprise_remembers_five_picks_newest_first_and_round_trips_through_views_json()
    {
        IReadOnlyList<string> recent = [];
        foreach (var id in new[] { "a", "b", "c", "d", "e", "f", "c" }) recent = GameSurprise.Remember(recent, id);
        Assert.Equal(["c", "f", "e", "d", "b"], recent);
        Assert.Equal(recent, GameSurprise.Decode(GameSurprise.Encode(recent)));
        Assert.Empty(GameSurprise.Decode(null));
        Assert.Empty(GameSurprise.Decode(""));
    }

    // ---- completion and rating: the rules ----

    [Fact]
    public void Ratings_stay_between_one_and_five_and_zero_clears()
    {
        Assert.Null(GameMarks.ClampRating(0));
        Assert.Null(GameMarks.ClampRating(-3));
        Assert.Null(GameMarks.ClampRating(null));
        Assert.Equal(3, GameMarks.ClampRating(3));
        Assert.Equal(5, GameMarks.ClampRating(9));
        Assert.Equal(["Not played", "Playing", "Beaten", "Completed", "Abandoned", "On hold"], GameMarks.Statuses.Select(GameMarks.Name));
    }

    [Fact]
    public void Not_played_also_means_a_game_never_started_unless_you_said_otherwise()
    {
        var fresh = G("1", "Fresh");
        var played = G("2", "Played", play: TimeSpan.FromHours(2), lastPlayed: Now);
        Assert.Equal(CompletionStatus.NotPlayed, GameMarks.StatusOf(fresh, GameMark.None));
        Assert.Null(GameMarks.StatusOf(played, GameMark.None));
        Assert.Equal(CompletionStatus.Beaten, GameMarks.StatusOf(played, new GameMark(CompletionStatus.Beaten)));
        Assert.Equal(CompletionStatus.OnHold, GameMarks.StatusOf(fresh, new GameMark(CompletionStatus.OnHold)));
    }

    // ---- completion and rating: storage ----

    private static string TempDb()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maru-tests", "game-marks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, SqliteGameLibrary.FileName);
    }

    private static readonly ILogger Log = Serilog.Core.Logger.None;

    [Fact]
    public void Marks_are_kept_in_a_side_table_without_changing_the_schema_version()
    {
        string db = TempDb();
        var library = new SqliteGameLibrary(db, Log);
        int version = library.SchemaVersion;
        library.Save(G("440", "Team Fortress 2"));

        var marks = new SqliteGameMarks(db, Log, () => Now);
        marks.SetCompletion("steam:440", CompletionStatus.Beaten);
        marks.SetRating("STEAM:440", 4);
        marks.SetRating("steam:10", 9);

        var again = new SqliteGameMarks(db, Log).Marks();
        Assert.Equal(new GameMark(CompletionStatus.Beaten, 4), again["steam:440"]);
        Assert.Equal(new GameMark(null, 5), again["steam:10"]);
        // The library opens as before (an older build reads only its own tables) and the version is unchanged.
        var reopened = new SqliteGameLibrary(db, Log);
        Assert.Equal(version, reopened.SchemaVersion);
        Assert.Equal("Team Fortress 2", reopened.Find("steam:440")!.Name);

        // Clearing both leaves no mark.
        marks.SetCompletion("steam:440", null);
        marks.SetRating("steam:440", 0);
        Assert.False(marks.Marks().ContainsKey("steam:440"));
    }

    [Fact]
    public void A_new_library_has_no_marks()
    {
        string db = TempDb();
        new SqliteGameLibrary(db, Log);
        Assert.Empty(new SqliteGameMarks(db, Log).Marks());
    }

    [Fact]
    public void A_library_with_an_old_import_table_opens_and_keeps_its_marks()
    {
        // library.db files from before 2026-12-14 can hold a playnite_history table and marks seeded
        // from it (source 'playnite'). Maru no longer reads that table; the marks stay the person's.
        string db = TempDb();
        new SqliteGameLibrary(db, Log);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE playnite_history (playnite_id TEXT PRIMARY KEY, game_id TEXT, completion_status TEXT, user_score INTEGER, play_seconds INTEGER);
                INSERT INTO playnite_history VALUES ('p1', 'steam:440', 'Beaten', 85, 100);
                """;
            cmd.ExecuteNonQuery();
            cmd.CommandText = SqliteGameMarks.SideTable + "INSERT INTO game_marks VALUES ('gog:1', 'OnHold', 2, 'playnite', '2026-11-16T00:00:00Z');";
            cmd.ExecuteNonQuery();
        }
        var marks = new SqliteGameMarks(db, Log).Marks();
        Assert.Equal(new GameMark(CompletionStatus.OnHold, 2), marks["gog:1"]);
        Assert.False(marks.ContainsKey("steam:440"));
    }

    [Fact]
    public void Marks_in_memory_behave_like_the_saved_ones()
    {
        var marks = new InMemoryGameMarks();
        marks.SetRating("steam:1", 3);
        marks.SetCompletion("STEAM:1", CompletionStatus.Playing);
        Assert.Equal(new GameMark(CompletionStatus.Playing, 3), marks.Marks()["steam:1"]);
        marks.SetRating("steam:1", 0);
        Assert.Equal(new GameMark(CompletionStatus.Playing), marks.Marks()["steam:1"]);
    }

    // ---- the grid's filter and sort ----

    private static readonly Game[] Shelf =
    [
        G("1", "Alan Wake", play: TimeSpan.FromHours(3), lastPlayed: Now),
        G("2", "Balatro", play: TimeSpan.FromHours(30), lastPlayed: Now),
        G("3", "Celeste"),
        G("4", "Doom", play: TimeSpan.FromHours(1), lastPlayed: Now),
    ];

    private static readonly Dictionary<string, GameMark> ShelfMarks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam:1"] = new(CompletionStatus.Beaten, 3),
        ["steam:2"] = new(CompletionStatus.Playing, 5),
        ["steam:4"] = new(null, 3),
    };

    private static List<string> Names(IEnumerable<Game> games) => [.. games.Select(g => g.Name)];

    [Fact]
    public void The_grid_filters_by_completion_and_not_played_finds_untouched_games()
    {
        GameView V(CompletionStatus s) => new(GameSortOrder.Name, new GameFilter { Completion = s });
        Assert.Equal(["Alan Wake"], Names(GameBrowse.Apply(Shelf, V(CompletionStatus.Beaten), marks: ShelfMarks)));
        Assert.Equal(["Balatro"], Names(GameBrowse.Apply(Shelf, V(CompletionStatus.Playing), marks: ShelfMarks)));
        Assert.Equal(["Celeste"], Names(GameBrowse.Apply(Shelf, V(CompletionStatus.NotPlayed), marks: ShelfMarks)));
        Assert.Empty(GameBrowse.Apply(Shelf, V(CompletionStatus.Abandoned), marks: ShelfMarks));
        // Without marks, only Not played can match.
        Assert.Empty(GameBrowse.Apply(Shelf, V(CompletionStatus.Beaten)));
        Assert.Equal(1, new GameFilter { Completion = CompletionStatus.Beaten }.Narrowing);
    }

    [Fact]
    public void The_grid_sorts_by_your_rating_rated_first_then_A_to_Z()
    {
        Assert.Equal(["Balatro", "Alan Wake", "Doom", "Celeste"], Names(GameBrowse.Apply(Shelf, GameView.Default with { Sort = GameSortOrder.Rating }, marks: ShelfMarks)));
        Assert.Equal(["Alan Wake", "Balatro", "Celeste", "Doom"], Names(GameBrowse.Apply(Shelf, GameView.Default with { Sort = GameSortOrder.Rating })));
    }

    [Fact]
    public void The_completion_filter_and_the_rating_sort_are_remembered_and_old_views_still_read()
    {
        var view = new GameView(GameSortOrder.Rating, new GameFilter { Completion = CompletionStatus.OnHold });
        Assert.Contains("completion=OnHold", view.Encode());
        Assert.Equal(view, GameView.Decode(view.Encode()));
        // A view saved before (no completion) is the same text as ever, and an unknown status is ignored.
        Assert.DoesNotContain("completion", GameView.Default.Encode());
        Assert.Null(GameView.Decode("sort=Name;completion=Finished").Filter.Completion);
    }

    // ---- links for the phone ----

    [Fact]
    public void A_steam_game_links_straight_to_its_store_page_and_its_PCGamingWiki_article()
    {
        var links = GameLinks.For(G("1091500", "Cyberpunk 2077"));
        Assert.Equal([GameLinkKind.Store, GameLinkKind.PcGamingWiki, GameLinkKind.HowLongToBeat], links.Select(l => l.Kind));
        Assert.Equal("https://store.steampowered.com/app/1091500/", links[0].Url);
        Assert.Equal("Steam store page", links[0].Label);
        Assert.Equal("https://www.pcgamingwiki.com/api/appid.php?appid=1091500", links[1].Url);
        Assert.Equal("https://howlongtobeat.com/?q=Cyberpunk%202077", links[2].Url);
    }

    [Fact]
    public void Other_stores_and_folder_games_get_searches_by_name()
    {
        var epic = GameLinks.For(G("Fortnite", "Fortnite™", store: GameStore.Epic));
        Assert.Equal("https://store.epicgames.com/browse?q=Fortnite", epic[0].Url);
        Assert.Equal("https://www.pcgamingwiki.com/w/index.php?search=Fortnite", epic[1].Url);

        var gog = GameLinks.For(G("1456460669", "Baldur's Gate 3", store: GameStore.Gog));
        Assert.Equal("https://www.gog.com/en/games?query=Baldur%27s%20Gate%203", gog[0].Url);

        // A folder game has no store: only the two sites.
        var folder = GameLinks.For(G("dosbox", "Doom & Destiny", store: GameStore.Folder));
        Assert.Equal([GameLinkKind.PcGamingWiki, GameLinkKind.HowLongToBeat], folder.Select(l => l.Kind));
        Assert.Equal("https://howlongtobeat.com/?q=Doom%20%26%20Destiny", folder[1].Url);
    }
}
