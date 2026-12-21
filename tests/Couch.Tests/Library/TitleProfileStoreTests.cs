using Couch.Core.Profiles;
using Couch.Library.Data;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>Item 10: a title's own picture and sound kept in library.db's title_profiles side table, with no schema change.</summary>
public sealed class TitleProfileStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string Db()
    {
        Directory.CreateDirectory(_dir);
        return Path.Combine(_dir, "library.db");
    }

    [Fact]
    public void A_profile_is_kept_per_title_and_an_empty_one_forgets_it()
    {
        string db = Db();
        var store = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        var p = new TitleProfile { Width = 1920, Height = 1080, Rate = "120", Hdr = false, AudioDeviceId = "{x}", AudioDeviceName = "Receiver" };
        store.Set(TitleKeys.Game("steam:1"), p);
        store.Set(TitleKeys.Film(12), new TitleProfile { Rate = "23.976" });

        var again = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        Assert.Equal(p, again.Get("GAME:STEAM:1"));
        Assert.Equal("23.976", again.Get("film:12")!.Rate);
        Assert.Null(again.Get(TitleKeys.Show(3)));

        again.Set(TitleKeys.Film(12), TitleProfile.Empty);
        Assert.Null(again.Get("film:12"));
    }

    [Fact]
    public void The_table_is_read_once_while_nothing_changes_and_again_after_any_write()
    {
        // Overnight 2026-12-09 (speed): every focus move asked for a profile and opened library.db.
        string db = Db();
        var store = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        store.Set("game:a", new TitleProfile { Hdr = true });
        Assert.True(store.Get("game:a")!.Hdr);
        for (int i = 0; i < 20; i++) Assert.Null(store.Get("game:b"));
        Assert.True(store.Get("GAME:A")!.Hdr);
        Assert.Equal(1, store.TableReads);

        // Its own writes are seen at once: a change, a new title, and forgetting one.
        store.Set("game:a", new TitleProfile { Hdr = false });
        store.Set("game:b", new TitleProfile { Rate = "60" });
        Assert.False(store.Get("game:a")!.Hdr);
        Assert.Equal("60", store.Get("game:b")!.Rate);
        store.Set("game:b", null);
        Assert.Null(store.Get("game:b"));

        // A write by another connection (another program, a restored file) is seen too.
        var other = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        int reads = store.TableReads;
        other.Set("film:7", new TitleProfile { Rate = "23.976" });
        Assert.Equal("23.976", store.Get("film:7")!.Rate);
        Assert.Equal(reads + 1, store.TableReads);
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM title_profiles WHERE title_key = 'film:7'";
            cmd.ExecuteNonQuery();
        }
        Assert.Null(store.Get("film:7"));
    }

    [Fact]
    public void Keys_match_as_the_column_does_only_a_to_z_fold()
    {
        string db = Db();
        var store = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        store.Set(@"game:folder:d:\games\pokémon", new TitleProfile { Hdr = true });
        Assert.True(store.Get(@"GAME:FOLDER:D:\GAMES\POKéMON")!.Hdr);
        Assert.Null(store.Get(@"game:folder:d:\games\pokÉmon")); // SQLite's NOCASE leaves É and é apart
    }

    [Fact]
    public void A_damaged_saved_profile_still_reads_as_none()
    {
        string db = Db();
        var store = new SqliteTitleProfiles(db, Serilog.Core.Logger.None);
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO title_profiles (title_key, profile, updated) VALUES ('game:x', '{not json', '')";
            cmd.ExecuteNonQuery();
        }
        Assert.Null(store.Get("game:x"));
        Assert.Null(store.Get("game:x"));
    }

    [Fact]
    public void The_side_table_leaves_the_library_schema_version_alone()
    {
        string db = Db();
        _ = new SqliteGameLibrary(db, Serilog.Core.Logger.None);
        long Version()
        {
            using var c = new SqliteConnection($"Data Source={db};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            return (long)cmd.ExecuteScalar()!;
        }
        long before = Version();
        new SqliteTitleProfiles(db, Serilog.Core.Logger.None).Set("game:a", new TitleProfile { Hdr = true });
        Assert.Equal(before, Version());
    }

    [Fact]
    public void The_in_memory_store_behaves_the_same()
    {
        var store = new InMemoryTitleProfiles();
        store.Set("film:1", new TitleProfile { Hdr = true });
        Assert.True(store.Get("FILM:1")!.Hdr);
        store.Set("film:1", null);
        Assert.Null(store.Get("film:1"));
    }
}
