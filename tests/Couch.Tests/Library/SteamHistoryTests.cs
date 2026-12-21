using System.Text;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// Writes appinfo.vdf the way Steam does (versions 27 to 29), so the reader is tested against
/// bytes laid out exactly as in the real file without shipping a copy of it.
/// </summary>
internal sealed class AppInfoWriter(uint version)
{
    private readonly List<string> _strings = [];
    private readonly MemoryStream _apps = new();

    /// <summary>One app: (key, value) pairs, where a value is a string, an int or a nested list.</summary>
    public AppInfoWriter App(uint appId, params (string Key, object Value)[] appinfo)
    {
        var kv = new MemoryStream();
        Block(kv, [("appinfo", appinfo)]);
        kv.WriteByte(0x08); // end of the app's root block
        int header = version == SteamAppInfo.Version27 ? 4 + 4 + 8 + 20 + 4 : 4 + 4 + 8 + 20 + 4 + 20;
        var w = new BinaryWriter(_apps);
        w.Write(appId);
        w.Write(header + (int)kv.Length);
        w.Write(2u);                 // info state
        w.Write(1794000000u);        // last updated
        w.Write(0UL);                // access token
        w.Write(new byte[20]);       // SHA-1 of the text form
        w.Write(40982326u);          // change number
        if (version != SteamAppInfo.Version27) w.Write(new byte[20]); // SHA-1 of the binary form
        w.Write(kv.ToArray());
        return this;
    }

    private void Block(Stream s, (string Key, object Value)[] entries)
    {
        foreach (var (key, value) in entries)
        {
            switch (value)
            {
                case (string, object)[] children:
                    s.WriteByte(0x00); Key(s, key); Block(s, children); s.WriteByte(0x08);
                    break;
                case string text:
                    s.WriteByte(0x01); Key(s, key); CString(s, text);
                    break;
                case int n:
                    s.WriteByte(0x02); Key(s, key); s.Write(BitConverter.GetBytes(n));
                    break;
                case ulong u:
                    s.WriteByte(0x07); Key(s, key); s.Write(BitConverter.GetBytes(u));
                    break;
                default:
                    throw new ArgumentException(value.GetType().Name);
            }
        }
    }

    private void Key(Stream s, string key)
    {
        if (version != SteamAppInfo.Version29) { CString(s, key); return; }
        int i = _strings.IndexOf(key);
        if (i < 0) { i = _strings.Count; _strings.Add(key); }
        s.Write(BitConverter.GetBytes(i));
    }

    private static void CString(Stream s, string text)
    {
        s.Write(Encoding.UTF8.GetBytes(text));
        s.WriteByte(0);
    }

    public byte[] Build()
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write(version);
        w.Write(1u); // universe: public
        long tableOffsetAt = file.Position;
        if (version == SteamAppInfo.Version29) w.Write(0L);
        w.Write(_apps.ToArray());
        w.Write(0u); // end of the app list
        if (version == SteamAppInfo.Version29)
        {
            long table = file.Position;
            w.Write(_strings.Count);
            foreach (var s in _strings) { w.Write(Encoding.UTF8.GetBytes(s)); w.Write((byte)0); }
            file.Position = tableOffsetAt;
            w.Write(table);
        }
        return file.ToArray();
    }

    /// <summary>Three of the test PC's apps as Steam described them in November 2026.</summary>
    public static byte[] Sample(uint version) => new AppInfoWriter(version)
        .App(244210, ("appid", 244210), ("common", new (string, object)[]
        {
            ("name", "Assetto Corsa"), ("type", "Game"), ("primary_genre", 9),
            ("genres", new (string, object)[] { ("0", 23), ("1", 9), ("2", 28), ("3", 18) }),
            ("store_tags", new (string, object)[] { ("0", 699), ("1", 1100687) }),
            ("gameid", 244210UL),
        }))
        .App(2767030, ("appid", 2767030), ("common", new (string, object)[]
        {
            ("name", "Marvel Rivals"), ("type", "Game"),
            // Free to Play (37) is pricing, not a genre; an unknown id is skipped too.
            ("genres", new (string, object)[] { ("0", 1), ("1", 37), ("2", 25), ("3", 9999) }),
        }))
        .App(1091500, ("appid", 1091500), ("common", new (string, object)[]
        {
            ("name", "Cyberpunk 2077"), ("type", "Game"),
            // Older entries store the ids as text.
            ("genres", new (string, object)[] { ("0", "3") }),
        }))
        .Build();
}

public class SteamAppInfoTests
{
    [Theory]
    [InlineData(SteamAppInfo.Version27)]
    [InlineData(SteamAppInfo.Version28)]
    [InlineData(SteamAppInfo.Version29)]
    public void Reads_genres_from_every_known_version(uint version)
    {
        var apps = SteamAppInfo.Read(AppInfoWriter.Sample(version), null, out var problem);
        Assert.Null(problem);
        Assert.Equal(["Indie", "Racing", "Simulation", "Sports"], apps["244210"].Genres);
        Assert.Equal(["Action", "Adventure"], apps["2767030"].Genres);
        Assert.Equal(["RPG"], apps["1091500"].Genres);
        Assert.Equal("Game", apps["244210"].Type);
    }

    [Fact]
    public void Only_the_wanted_apps_are_parsed()
    {
        var apps = SteamAppInfo.Read(AppInfoWriter.Sample(SteamAppInfo.Version29), new HashSet<string> { "1091500" }, out _);
        Assert.Equal(["1091500"], apps.Keys);
    }

    [Fact]
    public void An_unknown_format_is_a_problem_not_an_exception()
    {
        var bytes = AppInfoWriter.Sample(SteamAppInfo.Version29);
        bytes[0] = 0x30; // a future version
        var apps = SteamAppInfo.Read(bytes, null, out var problem);
        Assert.Empty(apps);
        Assert.Contains("format", problem);
    }

    [Fact]
    public void A_file_cut_short_keeps_what_was_read()
    {
        var bytes = AppInfoWriter.Sample(SteamAppInfo.Version28);
        var cut = bytes[..(bytes.Length - 40)]; // inside the last app
        var apps = SteamAppInfo.Read(cut, null, out var problem);
        Assert.NotNull(problem);
        Assert.Contains("244210", apps.Keys);
    }

    [Fact]
    public void Random_bytes_never_throw()
    {
        var rng = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            var bytes = AppInfoWriter.Sample(SteamAppInfo.Version29);
            for (int j = 0; j < 8; j++) bytes[rng.Next(16, bytes.Length)] = (byte)rng.Next(256);
            _ = SteamAppInfo.Read(bytes, null, out _);
        }
    }
}

public class SteamPlayHistoryTests
{
    private const string SteamRoot = @"C:\Program Files (x86)\Steam";
    private const string Account = "39734273"; // 76561198000000001 - 76561197960265728

    private static (FakeLibraryFiles Files, FakeRegistry Registry) Pc(bool loginUsers = true)
    {
        var files = new FakeLibraryFiles()
            .Add(SteamRoot + @"\steamapps\libraryfolders.vdf", Samples.Text(@"Steam\libraryfolders.vdf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_431960.acf", Samples.Text(@"Steam\appmanifest_431960.acf"))
            .Add(@"G:\SteamLibrary\steamapps\appmanifest_244210.acf", Samples.Text(@"Steam\appmanifest_244210.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_1091500.acf", Samples.Text(@"Steam\appmanifest_1091500.acf"))
            .Add(SteamRoot + $@"\userdata\{Account}\config\localconfig.vdf", Samples.Text(@"Steam\localconfig.vdf"))
            .AddDir(SteamRoot + @"\userdata\0")
            .AddBytes(SteamRoot + @"\appcache\appinfo.vdf", AppInfoWriter.Sample(SteamAppInfo.Version29));
        if (loginUsers) files.Add(SteamRoot + @"\config\loginusers.vdf", Samples.Text(@"Steam\loginusers.vdf"));
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", "c:/program files (x86)/steam");
        return (files, registry);
    }

    [Fact]
    public void Play_time_and_last_played_come_from_the_signed_in_accounts_localconfig()
    {
        var (files, registry) = Pc();
        var result = new SteamImporter(files, registry).Import();
        var ac = result.Games.Single(g => g.StoreId == "244210");
        Assert.Equal(TimeSpan.FromMinutes(744), ac.StorePlayTime);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1794700000).UtcDateTime, ac.LastPlayedUtc);
        Assert.Equal(TimeSpan.Zero, ac.PlayTime); // Couch's own sessions are not the importer's business
        Assert.Contains(result.Notes, n => n.Contains("play time for 3 of 3"));
    }

    [Fact]
    public void Last_played_is_the_later_of_the_manifest_and_localconfig()
    {
        var (files, registry) = Pc();
        var we = new SteamImporter(files, registry).Import().Games.Single(g => g.StoreId == "431960");
        // The manifest says 1794000000, localconfig 1780000000.
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1794000000).UtcDateTime, we.LastPlayedUtc);
        Assert.Equal(TimeSpan.FromMinutes(49392), we.StorePlayTime);
    }

    [Fact]
    public void Genres_come_from_the_app_cache()
    {
        var (files, registry) = Pc();
        var result = new SteamImporter(files, registry).Import();
        Assert.Equal(["Indie", "Racing", "Simulation", "Sports"], result.Games.Single(g => g.StoreId == "244210").Genres);
        Assert.Equal(["RPG"], result.Games.Single(g => g.StoreId == "1091500").Genres);
        Assert.Empty(result.Games.Single(g => g.StoreId == "431960").Genres); // not in the cache
    }

    [Fact]
    public void Play_time_and_genres_can_be_switched_off()
    {
        var (files, registry) = Pc();
        var games = new SteamImporter(files, registry, new SteamImportOptions { ReadPlayTime = false, ReadGenres = false }).Import().Games;
        Assert.All(games, g => Assert.Equal(TimeSpan.Zero, g.StorePlayTime));
        Assert.All(games, g => Assert.Empty(g.Genres));
        Assert.DoesNotContain(files.Reads, r => r.EndsWith("appinfo.vdf", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Without_loginusers_the_only_account_folder_is_used()
    {
        var (files, registry) = Pc(loginUsers: false);
        var ac = new SteamImporter(files, registry).Import().Games.Single(g => g.StoreId == "244210");
        Assert.Equal(TimeSpan.FromMinutes(744), ac.StorePlayTime);
    }

    [Fact]
    public void Two_account_folders_and_no_loginusers_means_no_guess()
    {
        var (files, registry) = Pc(loginUsers: false);
        files.AddDir(SteamRoot + @"\userdata\39734274");
        var result = new SteamImporter(files, registry).Import();
        Assert.All(result.Games, g => Assert.Equal(TimeSpan.Zero, g.StorePlayTime));
        Assert.Contains(result.Notes, n => n.Contains("cannot tell which of 2 accounts"));
    }

    [Fact]
    public void The_account_can_be_set_by_its_64_bit_id()
    {
        var (files, registry) = Pc();
        files.Add(SteamRoot + @"\userdata\39734274\config\localconfig.vdf", """
            "UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" { "244210" { "Playtime" "5" } } } } } }
            """);
        var options = new SteamImportOptions { SteamUserId = "76561198000000002" };
        var ac = new SteamImporter(files, registry, options).Import().Games.Single(g => g.StoreId == "244210");
        Assert.Equal(TimeSpan.FromMinutes(5), ac.StorePlayTime);
    }

    [Fact]
    public void MostRecent_wins_over_a_later_timestamp()
    {
        var users = SteamLocalConfig.ParseLoginUsers("""
            "users"
            {
                "76561198000000001" { "MostRecent" "0" "Timestamp" "200" }
                "76561198000000002" { "MostRecent" "1" "Timestamp" "100" }
            }
            """);
        Assert.Equal("39734274", SteamLocalConfig.PickUser(users)!.AccountId);
    }

    [Fact]
    public void Without_MostRecent_the_latest_sign_in_wins()
    {
        var users = SteamLocalConfig.ParseLoginUsers(Samples.Text(@"Steam\loginusers.vdf"));
        Assert.Equal(2, users.Count);
        Assert.Equal(Account, SteamLocalConfig.PickUser(users)!.AccountId);
    }

    [Fact]
    public void Apps_with_nothing_recorded_are_left_out()
    {
        var apps = SteamLocalConfig.ParseApps(Samples.Text(@"Steam\localconfig.vdf"), out var error);
        Assert.Null(error);
        Assert.Equal(["244210", "1091500", "431960"], apps.Keys);
    }
}

public sealed class StorePlayTimeMergeTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Steam(TimeSpan store, DateTime? last = null, params string[] genres) => new()
    {
        Id = "steam:10", Store = GameStore.Steam, StoreId = "10", Name = "A", Launch = new LaunchTarget(Uri: "steam://rungameid/10"),
        StorePlayTime = store, LastPlayedUtc = last, Genres = genres,
    };

    private static ImportResult Scan(Game g) => new(GameStore.Steam, true, [g], [], []);

    [Fact]
    public void The_store_figure_never_overwrites_Couchs_sessions_and_the_larger_one_is_shown()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        lib.Merge([Scan(Steam(TimeSpan.FromHours(10)))], Now);
        lib.RecordPlay("steam:10", Now.AddHours(1), TimeSpan.FromHours(2));
        var g = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromHours(2), g.PlayTime);
        Assert.Equal(TimeSpan.FromHours(10), g.StorePlayTime);
        Assert.Equal(TimeSpan.FromHours(10), g.TotalPlayTime); // max, not 12: Steam already counted Couch's 2 h

        // Steam has caught up with the session Couch recorded.
        lib.Merge([Scan(Steam(TimeSpan.FromHours(12), Now.AddHours(1)))], Now.AddDays(1));
        g = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromHours(2), g.PlayTime);
        Assert.Equal(TimeSpan.FromHours(12), g.TotalPlayTime);
    }

    [Fact]
    public void Couchs_own_time_counts_when_the_store_knows_less()
    {
        var g = Steam(TimeSpan.FromMinutes(30)) with { PlayTime = TimeSpan.FromHours(3) };
        Assert.Equal(TimeSpan.FromHours(3), g.TotalPlayTime);
    }

    [Fact]
    public void A_scan_without_store_data_keeps_what_was_saved()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        lib.Merge([Scan(Steam(TimeSpan.FromHours(10), Now, "Action", "RPG"))], Now);
        var summary = lib.Merge([Scan(Steam(TimeSpan.Zero))], Now.AddDays(1));
        var g = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromHours(10), g.StorePlayTime);
        Assert.Equal(["Action", "RPG"], g.Genres);
        Assert.Equal(Now, g.LastPlayedUtc);
        Assert.Equal(1, summary.Unchanged);
    }

    [Fact]
    public void Store_play_time_and_genres_survive_a_round_trip()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        var game = Steam(TimeSpan.FromMinutes(744), Now, "Indie", "Racing") with { AddedUtc = Now };
        lib.Save(game);
        Assert.Equal(game, lib.Find("steam:10"));
    }

    [Fact]
    public void A_version_1_library_is_migrated_and_keeps_its_games()
    {
        string path = Path.Combine(_dir, "library.db");
        Directory.CreateDirectory(_dir);
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = SqliteGameLibrary.Migrations[0] + """
                INSERT INTO games (id, store, store_id, name, play_seconds, added) VALUES ('steam:10', 'Steam', '10', 'A', 600, '2026-01-01T00:00:00.0000000Z');
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
        var lib = new SqliteGameLibrary(path, _log.Logger);
        Assert.Equal(SqliteGameLibrary.CurrentVersion, lib.SchemaVersion);
        Assert.True(_log.Any("schema 1 -> 2"));
        var g = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromMinutes(10), g.PlayTime);
        Assert.Equal(TimeSpan.Zero, g.StorePlayTime);
        Assert.Empty(g.Genres);
    }
}
