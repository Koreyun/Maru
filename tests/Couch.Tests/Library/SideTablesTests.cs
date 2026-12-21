using Couch.Core.Browse;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>
/// The store's details and the person's collections live in side tables of library.db: kept
/// across reopening and scans, and a file from an older Maru (schema 2, no side tables) opens,
/// keeps its schema version, and still reads as the older Maru expects.
/// </summary>
public sealed class SideTablesTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Steam(string id, string name) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = @"D:\Games\" + name, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id), AddedUtc = Now,
    };

    private SqliteConnection Raw()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private object? Scalar(string sql)
    {
        using var c = Raw();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    /// <summary>A library.db as the build before this one wrote it: schema 2's two steps only, one game in it.</summary>
    private void WriteOldSchemaFile()
    {
        Directory.CreateDirectory(_dir);
        using var c = Raw();
        for (int v = 0; v < 2; v++)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = SqliteGameLibrary.Migrations[v] + $"\nPRAGMA user_version = {v + 1};";
            cmd.ExecuteNonQuery();
        }
        using var insert = c.CreateCommand();
        insert.CommandText = """
            INSERT INTO games (id, store, store_id, name, launch_uri, added, favourite, play_seconds, genres)
            VALUES ('steam:440', 'Steam', '440', 'Team Fortress 2', 'steam://rungameid/440', '2026-01-02T00:00:00.0000000Z', 1, 3600, 'Action')
            """;
        insert.ExecuteNonQuery();
    }

    [Fact]
    public void An_older_file_opens_keeps_its_version_and_gains_the_side_tables()
    {
        WriteOldSchemaFile();
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        // The version stays: an older Maru refuses only a higher one, so it still opens this file.
        Assert.Equal(2, lib.SchemaVersion);
        Assert.Equal(2, SqliteGameLibrary.CurrentVersion);
        var game = Assert.Single(lib.All());
        Assert.Equal("Team Fortress 2", game.Name);
        Assert.True(game.Favourite);
        Assert.Equal(GameInfo.None, game.Info);
        Assert.Equal(1L, Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'game_info'"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'collections'"));
        // Opening again changes nothing (IF NOT EXISTS).
        _ = new SqliteGameLibrary(DbPath, _log.Logger);
        Assert.Single(new SqliteGameLibrary(DbPath, _log.Logger).All());
    }

    [Fact]
    public void An_older_Maru_still_reads_and_writes_the_games_table_as_before()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Save(Steam("10", "Portal") with { Info = new GameInfo { Description = "A test.", AgeRating = new AgeRating("PEGI", "12") } });
        var collection = lib.CreateCollection("Puzzles", Now);
        lib.AddToCollection(collection.Id, "steam:10", Now);

        // What the older build does: SELECT * FROM games, and its own upsert naming its own columns.
        using (var c = Raw())
        {
            using var read = c.CreateCommand();
            read.CommandText = "SELECT * FROM games";
            using (var r = read.ExecuteReader())
            {
                Assert.True(r.Read());
                Assert.Equal("Portal", r.GetString(r.GetOrdinal("name")));
                Assert.ThrowsAny<Exception>(() => r.GetOrdinal("description")); // nothing new in the old table
            }
            using var write = c.CreateCommand();
            write.CommandText = "UPDATE games SET name = 'Portal (renamed by old build)' WHERE id = 'steam:10'";
            write.ExecuteNonQuery();
        }
        var back = Assert.Single(new SqliteGameLibrary(DbPath, _log.Logger).All());
        Assert.Equal("Portal (renamed by old build)", back.Name);
        Assert.Equal("A test.", back.Info.Description);                       // the side table outlived it
        Assert.Equal(["steam:10"], lib.Collections().Single().GameIds);
    }

    [Fact]
    public void Details_survive_a_round_trip_and_a_plain_scan_keeps_them()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var info = new GameInfo
        {
            Description = "Night City.", Developer = "CD PROJEKT RED", Publisher = "CD PROJEKT RED",
            Released = new DateOnly(2020, 12, 10), ReleaseYear = 2020, AgeRating = new AgeRating("PEGI", "18"),
            Screenshots = [@"C:\art\shot1.jpg", @"C:\art\shot2.jpg"],
        };
        lib.Save(Steam("1091500", "Cyberpunk 2077") with { Info = info });
        Assert.Equal(info, lib.Find("steam:1091500")!.Info);

        // A scan reads no details (only the online lookup does): the saved ones stay.
        lib.Merge([new ImportResult(GameStore.Steam, true, [Steam("1091500", "Cyberpunk 2077")], [], [])], Now);
        Assert.Equal(info, lib.Find("steam:1091500")!.Info);

        // A scan that read some (Steam's appinfo: the developer) fills only what it read.
        var appinfo = Steam("1091500", "Cyberpunk 2077") with { Info = new GameInfo { Developer = "CDPR" } };
        lib.Merge([new ImportResult(GameStore.Steam, true, [appinfo], [], [])], Now);
        var merged = lib.Find("steam:1091500")!.Info;
        Assert.Equal("CDPR", merged.Developer);
        Assert.Equal("Night City.", merged.Description);
        Assert.Equal(new AgeRating("PEGI", "18"), merged.AgeRating);
    }

    [Fact]
    public void Collections_are_kept_in_order_once_each_and_go_without_their_games()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Save(Steam("1", "One"));
        lib.Save(Steam("2", "Two"));
        var party = lib.CreateCollection("  Party  ", Now);
        var later = lib.CreateCollection("Later", Now.AddMinutes(1));
        Assert.Equal("Party", party.Name);
        lib.AddToCollection(party.Id, "steam:2", Now);
        lib.AddToCollection(party.Id, "steam:1", Now.AddSeconds(1));
        lib.AddToCollection(party.Id, "steam:2", Now.AddSeconds(2)); // again: no change
        lib.AddToCollection(999, "steam:1", Now);                    // no such collection: nothing

        var reopened = new SqliteGameLibrary(DbPath, _log.Logger);
        var all = reopened.Collections();
        Assert.Equal(["Party", "Later"], all.Select(c => c.Name));
        Assert.Equal(["steam:2", "steam:1"], all[0].GameIds);

        reopened.RemoveFromCollection(party.Id, "STEAM:2");
        Assert.Equal(["steam:1"], reopened.Collections()[0].GameIds);
        reopened.DeleteCollection(party.Id);
        Assert.Equal([later.Id], reopened.Collections().Select(c => c.Id));
        Assert.Equal(2, reopened.All().Count); // the games stay
        Assert.Throws<ArgumentException>(() => reopened.CreateCollection("   ", Now));
    }

    [Fact]
    public void The_library_state_offers_collections_and_logs_each_change()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Save(Steam("1", "One"));
        var state = new Couch.Shell.Pages.Games.GameLibraryState(lib, null, () => Now, _log.Logger);
        state.Reload();
        Assert.True(state.CanCollect);
        int version = state.Version;
        var made = state.CreateCollection("Favourite racers", "steam:1");
        Assert.NotNull(made);
        Assert.True(state.Version > version);
        Assert.Equal(["steam:1"], Assert.Single(state.Collections).GameIds);
        state.RemoveFromCollection(made!.Id, "steam:1");
        Assert.Empty(state.Collections[0].GameIds);
        Assert.True(_log.Any("collection 'Favourite racers' made"));
    }
}
