using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

public sealed class LibraryStoreTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // On the temp folder's drive: Merge keeps games whose drive cannot be reached (bug hunt B).
    private static readonly string GamesDir = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Games", "X");

    private static Game Steam(string id, string name, string? dir = null) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = dir ?? GamesDir, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    private static ImportResult Scan(GameStore store, params Game[] games) => new(store, true, games, [], []);

    [Fact]
    public void A_new_file_gets_the_current_schema_and_reopening_changes_nothing()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        Assert.Equal(SqliteGameLibrary.CurrentVersion, lib.SchemaVersion);
        Assert.True(_log.Any("schema 0 -> 1"));
        _log.Lines.Clear();
        _ = new SqliteGameLibrary(DbPath, _log.Logger);
        Assert.False(_log.Any("schema"));
    }

    [Fact]
    public void A_file_from_a_newer_Couch_is_refused_and_left_alone()
    {
        Directory.CreateDirectory(_dir);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 99";
            cmd.ExecuteNonQuery();
        }
        var ex = Assert.Throws<InvalidOperationException>(() => new SqliteGameLibrary(DbPath, _log.Logger));
        Assert.Contains("newer", ex.Message);
    }

    [Fact]
    public void Every_field_survives_a_round_trip()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var game = new Game
        {
            Id = "gog:1", Store = GameStore.Gog, StoreId = "1", Name = "Baldur's Gate 3",
            InstallDirectory = @"D:\Baldurs Gate 3", Executable = @"D:\Baldurs Gate 3\bin\bg3.exe",
            Launch = new LaunchTarget(null, @"D:\Baldurs Gate 3\Launcher\LariLauncher.exe", "-x", @"D:\Baldurs Gate 3\Launcher"),
            Artwork = new GameArtwork(@"C:\a\cover.jpg", @"C:\a\hero.jpg", @"C:\a\logo.png", @"C:\a\icon.jpg", @"C:\a\header.jpg"),
            Installed = false, Experimental = true, PlayTime = TimeSpan.FromSeconds(3725),
            LastPlayedUtc = Now.AddDays(-1), AddedUtc = Now.AddDays(-30), Hidden = true, Favourite = true,
        };
        lib.Save(game);
        Assert.Equal(game, lib.Find("gog:1"));
        Assert.Equal(DateTimeKind.Utc, lib.Find("gog:1")!.AddedUtc.Kind);
    }

    [Fact]
    public void A_rescan_keeps_play_history_flags_and_images()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var first = lib.Merge([Scan(GameStore.Steam, Steam("10", "Old Name"))], Now);
        Assert.Equal(1, first.Added);
        lib.RecordPlay("steam:10", Now.AddHours(1), TimeSpan.FromMinutes(90));
        lib.SetFavourite("steam:10", true);
        lib.SetHidden("steam:10", true);
        lib.Save(lib.Find("steam:10")! with { Artwork = new GameArtwork(Cover: @"C:\cache\cover.jpg") });

        var second = lib.Merge([Scan(GameStore.Steam, Steam("10", "New Name") with { Artwork = new GameArtwork(Hero: @"C:\steam\hero.jpg") })], Now.AddDays(1));
        Assert.Equal(1, second.Updated);

        var g = lib.Find("steam:10")!;
        Assert.Equal("New Name", g.Name);
        Assert.Equal(TimeSpan.FromMinutes(90), g.PlayTime);
        Assert.Equal(Now.AddHours(1), g.LastPlayedUtc);
        Assert.Equal(Now, g.AddedUtc);
        Assert.True(g.Favourite);
        Assert.True(g.Hidden);
        Assert.Equal(@"C:\cache\cover.jpg", g.Artwork.Cover);
        Assert.Equal(@"C:\steam\hero.jpg", g.Artwork.Hero);
    }

    [Fact]
    public void A_game_no_longer_listed_is_marked_not_installed_but_kept()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Steam, Steam("10", "A"), Steam("20", "B"))], Now);
        lib.RecordPlay("steam:20", Now, TimeSpan.FromMinutes(5));
        var summary = lib.Merge([Scan(GameStore.Steam, Steam("10", "A"))], Now);
        Assert.Equal(1, summary.NoLongerInstalled);
        Assert.Equal(1, summary.Unchanged);
        var b = lib.Find("steam:20")!;
        Assert.False(b.Installed);
        Assert.Equal(TimeSpan.FromMinutes(5), b.PlayTime);
    }

    [Fact]
    public void A_store_that_was_not_found_changes_nothing()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Steam, Steam("10", "A"))], Now);
        lib.Merge([ImportResult.NotInstalled(GameStore.Steam, "steam: not installed")], Now);
        Assert.True(lib.Find("steam:10")!.Installed);
    }

    [Fact]
    public void Play_sessions_add_up_and_last_played_only_moves_forward()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Steam, Steam("10", "A"))], Now);
        lib.RecordPlay("steam:10", Now.AddHours(5), TimeSpan.FromMinutes(30));
        lib.RecordPlay("steam:10", Now.AddHours(1), TimeSpan.FromMinutes(15)); // recorded late
        var g = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromMinutes(45), g.PlayTime);
        Assert.Equal(Now.AddHours(5), g.LastPlayedUtc);
        Assert.Equal([Now.AddHours(5), Now.AddHours(1)], lib.Sessions("steam:10").Select(s => s.StartedUtc));
    }

    [Fact]
    public void Recording_play_for_an_unknown_game_is_logged_not_thrown()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.RecordPlay("steam:404", Now, TimeSpan.FromMinutes(1));
        Assert.True(_log.Any("no such game"));
        Assert.Empty(lib.Sessions("steam:404"));
    }
}
