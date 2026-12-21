using Couch.Library.Games;
using Couch.Library.Import;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>A small galaxy-2.0.db with the tables Couch reads, laid out as GOG Galaxy 2.0 writes them.</summary>
internal static class GalaxySample
{
    public static string Create(string dir, bool withInstallPath = true, bool wal = false)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "galaxy-2.0.db");
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = (wal ? "PRAGMA journal_mode = WAL;" : "") + $$"""
            CREATE TABLE Users (id INTEGER PRIMARY KEY);
            CREATE TABLE GameTimes (userId INTEGER NOT NULL, releaseKey TEXT NOT NULL, minutesInGame INTEGER NOT NULL, PRIMARY KEY (userId, releaseKey));
            CREATE TABLE LastPlayedDates (userId INTEGER NOT NULL, gameReleaseKey TEXT NOT NULL, lastPlayedDate TEXT, PRIMARY KEY (userId, gameReleaseKey));
            CREATE TABLE GamePieceTypes (id INTEGER PRIMARY KEY, type TEXT NOT NULL);
            CREATE TABLE GamePieces (releaseKey TEXT NOT NULL, gamePieceTypeId INTEGER NOT NULL, userId INTEGER NOT NULL, value TEXT);
            CREATE TABLE InstalledBaseProducts (productId INTEGER PRIMARY KEY{{(withInstallPath ? ", installationPath TEXT" : "")}}, installationDate TEXT);
            INSERT INTO Users VALUES (48000000001);
            INSERT INTO GamePieceTypes VALUES (1, 'originalTitle'), (2, 'title'), (3, 'originalMeta'), (4, 'meta'), (5, 'allGameReleases');
            -- Baldur's Gate 3: played, with genres; a second user played it less.
            INSERT INTO GameTimes VALUES (48000000001, 'gog_1456460669', 2715), (48000000002, 'gog_1456460669', 30);
            INSERT INTO LastPlayedDates VALUES (48000000001, 'gog_1456460669', '2026-11-10 21:04:33');
            INSERT INTO GamePieces VALUES ('gog_1456460669', 1, 48000000001, '{"title":"Baldur''s Gate 3"}');
            INSERT INTO GamePieces VALUES ('gog_1456460669', 3, 48000000001, '{"genres":["Role-playing","Strategy","Adventure"],"themes":["Fantasy"],"releaseDate":1691539200}');
            -- The user renamed it in Galaxy; their own title wins.
            INSERT INTO GamePieces VALUES ('gog_1456460669', 2, 48000000001, '{"title":"BG3"}');
            -- Genres given as objects are read too.
            INSERT INTO GamePieces VALUES ('gog_1207658924', 3, 48000000001, '{"genres":[{"name":"Shooter","slug":"shooter"}]}');
            -- A Steam game Galaxy imported through its Steam integration: not GOG's.
            INSERT INTO GameTimes VALUES (48000000001, 'steam_244210', 600);
            -- Installed in Galaxy but missing from the registry.
            INSERT INTO GamePieces VALUES ('gog_2000000001', 1, 48000000001, '{"title":"Only In Galaxy"}');
            INSERT INTO InstalledBaseProducts VALUES (1456460669{{(withInstallPath ? @", 'D:\Baldurs Gate 3'" : "")}}, '2025-12-15 16:13:22');
            INSERT INTO InstalledBaseProducts VALUES (2000000001{{(withInstallPath ? @", 'D:\GOG Games\Only In Galaxy'" : "")}}, '2026-01-01 10:00:00');
            """;
        cmd.ExecuteNonQuery();
        return path;
    }
}

public sealed class GogGalaxyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Reads_play_time_last_played_titles_genres_and_installs()
    {
        var data = GogGalaxyDatabase.Read(GalaxySample.Create(_dir));
        var bg3 = data.Games["1456460669"];
        Assert.Equal(TimeSpan.FromMinutes(2715), bg3.PlayTime); // the user who played most
        Assert.Equal(new DateTime(2026, 11, 10, 21, 4, 33, DateTimeKind.Utc), bg3.LastPlayedUtc);
        Assert.Equal(DateTimeKind.Utc, bg3.LastPlayedUtc!.Value.Kind);
        Assert.Equal("BG3", bg3.Title);
        Assert.Equal(["Role-playing", "Strategy", "Adventure"], bg3.Genres);
        Assert.True(bg3.Installed);
        Assert.Equal(@"D:\Baldurs Gate 3", bg3.InstallPath);
        Assert.Equal(["Shooter"], data.Games["1207658924"].Genres);
        Assert.DoesNotContain(data.Games.Keys, k => k.Contains("244210"));
    }

    [Fact]
    public void A_database_without_some_tables_is_read_as_far_as_it_goes()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "galaxy-2.0.db");
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE GameTimes (userId INTEGER, releaseKey TEXT, minutesInGame INTEGER); INSERT INTO GameTimes VALUES (1, 'gog_5', 61);";
            cmd.ExecuteNonQuery();
        }
        var data = GogGalaxyDatabase.Read(path);
        Assert.Equal(TimeSpan.FromMinutes(61), data.Games["5"].PlayTime);
        Assert.Contains(data.Notes, n => n.Contains("no LastPlayedDates table"));
        Assert.Contains(data.Notes, n => n.Contains("no InstalledBaseProducts table"));
    }

    [Fact]
    public void Install_paths_are_optional()
    {
        var data = GogGalaxyDatabase.Read(GalaxySample.Create(_dir, withInstallPath: false));
        Assert.True(data.Games["1456460669"].Installed);
        Assert.Null(data.Games["1456460669"].InstallPath);
    }

    [Fact]
    public void The_live_file_is_copied_aside_while_Galaxy_holds_it_open_and_left_untouched()
    {
        string path = GalaxySample.Create(_dir, wal: true);
        // Galaxy keeps the database open for writing, with its write-ahead log.
        using var galaxy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        galaxy.Open();
        using (var cmd = galaxy.CreateCommand())
        {
            cmd.CommandText = "PRAGMA wal_autocheckpoint = 0; UPDATE GameTimes SET minutesInGame = 2800 WHERE releaseKey = 'gog_1456460669' AND userId = 48000000001;";
            cmd.ExecuteNonQuery();
        }
        var before = File.GetLastWriteTimeUtc(path);
        long size = new FileInfo(path).Length;

        var data = GogGalaxyDatabase.ReadCopy(path);

        Assert.NotNull(data);
        Assert.Equal(TimeSpan.FromMinutes(2800), data.Games["1456460669"].PlayTime); // the change still in the -wal
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
        Assert.Equal(size, new FileInfo(path).Length);
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath(), "couch-galaxy-*"), d => Directory.GetFiles(d).Any(f => f.EndsWith(".db")));
    }

    [Fact]
    public void No_database_means_null()
    {
        Assert.Null(GogGalaxyDatabase.ReadCopy(Path.Combine(_dir, "missing.db")));
    }

    [Theory]
    [InlineData("2026-11-10 21:04:33")]
    [InlineData("2026-11-10T21:04:33Z")]
    [InlineData("1794344673")]
    public void Dates_in_any_of_Galaxys_forms_are_UTC(string text)
    {
        Assert.Equal(new DateTime(2026, 11, 10, 21, 4, 33, DateTimeKind.Utc), GogGalaxyDatabase.ParseDate(text));
    }

    private GogImporter Importer(Func<GalaxyData?>? galaxy)
    {
        var files = new FakeLibraryFiles().Add(@"D:\Baldurs Gate 3\Launcher\LariLauncher.exe");
        var registry = new FakeRegistry().LoadJson(RegistryHive.LocalMachine, GogImporter.GamesKey, Samples.Text(@"Gog\registry.json"));
        return new GogImporter(files, registry, galaxy);
    }

    [Fact]
    public void The_importer_adds_Galaxys_details_to_registry_games()
    {
        string path = GalaxySample.Create(_dir);
        var result = Importer(() => GogGalaxyDatabase.Read(path)).Import();
        var bg3 = Assert.Single(result.Games);
        Assert.Equal("Baldur's Gate 3", bg3.Name); // the registry's name, not the user's Galaxy rename
        Assert.Equal(TimeSpan.FromMinutes(2715), bg3.StorePlayTime);
        Assert.Equal(TimeSpan.Zero, bg3.PlayTime);
        Assert.Equal(["Role-playing", "Strategy", "Adventure"], bg3.Genres);
        Assert.Equal(new DateTime(2026, 11, 10, 21, 4, 33, DateTimeKind.Utc), bg3.LastPlayedUtc);
        Assert.Contains(result.Notes, n => n.Contains("Only In Galaxy") && n.Contains("left out"));
        Assert.Contains(result.Notes, n => n.Contains("details for 1 of 1"));
    }

    [Fact]
    public void Without_Galaxy_the_registry_games_are_found_as_before()
    {
        var result = Importer(null).Import();
        Assert.Equal(TimeSpan.Zero, Assert.Single(result.Games).StorePlayTime);
        Assert.Contains(result.Notes, n => n.Contains("no GOG Galaxy database"));
    }

    [Fact]
    public void A_broken_Galaxy_database_is_a_problem_not_a_failure()
    {
        var result = Importer(() => throw new SqliteException("file is not a database", 26)).Import();
        Assert.Single(result.Games);
        Assert.Contains(result.Problems, p => p.Contains("Galaxy"));
    }
}

public class XboxHardeningTests
{
    private const string Root = @"C:\XboxGames\Some Game\Content";

    private static string Config(string body = """
        <ExecutableList>
          <Executable Name="Launcher.exe" TargetDeviceFamily="PC" Id="Launcher" />
          <Executable Name="Game\Binaries\Win64\Game-WinGDK-Shipping.exe" TargetDeviceFamily="PC" Id="Game" />
        </ExecutableList>
        <ShellVisuals DefaultDisplayName="Some Game" />
        """) => $"""<?xml version="1.0"?><Game configVersion="1"><Identity Name="Studio.SomeGame" Publisher="CN=S" Version="1.0.0.0" />{body}</Game>""";

    private static string Manifest(string applications = """
        <Application Id="Game" Executable="gamelaunchhelper.exe"><uap:VisualElements DisplayName="Some Game" /></Application>
        """, string extra = "") => $"""
        <?xml version="1.0"?>
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3">
          <Identity Name="Studio.SomeGame" Publisher="CN=S" Version="1.0.0.0" />
          <Properties><DisplayName>Some Game</DisplayName>{extra}</Properties>
          <Applications>{applications}</Applications>
        </Package>
        """;

    private static Game? Parse(string config, string manifest, out bool isDlc) =>
        XboxImporter.Parse("Studio.SomeGame_abc123", Root, config, manifest, out _, out isDlc);

    [Fact]
    public void The_executable_is_the_one_the_started_application_names()
    {
        var game = Parse(Config(), Manifest(), out bool dlc);
        Assert.False(dlc);
        Assert.Equal(Root + @"\Game\Binaries\Win64\Game-WinGDK-Shipping.exe", game!.Executable);
        Assert.Equal(@"shell:AppsFolder\Studio.SomeGame_abc123!Game", game.Launch.Uri);
    }

    [Fact]
    public void Helper_applications_hidden_from_Start_are_not_launched()
    {
        var game = Parse(Config(), Manifest("""
            <Application Id="Crash" Executable="crashreporter.exe"><uap:VisualElements DisplayName="x" AppListEntry="none" /></Application>
            <Application Id="Launcher" Executable="gamelaunchhelper.exe"><uap:VisualElements DisplayName="Some Game" /></Application>
            """), out _);
        Assert.Equal(@"shell:AppsFolder\Studio.SomeGame_abc123!Launcher", game!.Launch.Uri);
        Assert.Equal(Root + @"\Launcher.exe", game.Executable);
    }

    [Fact]
    public void An_optional_package_that_names_its_main_game_is_DLC_even_with_an_application()
    {
        // Shaped like the nine "BO6 ... Cross-Gen Pack" and pre-order tracker packages on the test PC.
        var manifest = Manifest().Replace("</Properties>", "</Properties><Dependencies><uap3:MainPackageDependency Name=\"Studio.SomeGameBase\" /></Dependencies>");
        Assert.Null(Parse(Config(), manifest, out bool dlc));
        Assert.True(dlc);
    }

    [Fact]
    public void A_config_with_nothing_to_run_is_a_stub()
    {
        Assert.Null(Parse(Config("""<ShellVisuals DefaultDisplayName="Some Game Pre-Order" />"""), Manifest(), out bool dlc));
        Assert.True(dlc);
    }

    [Theory]
    [InlineData("<Framework>true</Framework>")]
    [InlineData("<ResourcePackage>true</ResourcePackage>")]
    public void Framework_and_resource_packages_are_not_games(string property)
    {
        Assert.Null(Parse(Config(), Manifest(extra: property), out bool dlc));
        Assert.True(dlc);
    }

    [Fact]
    public void Windows_gaming_components_are_left_out()
    {
        const string full = "Microsoft.GamingServices_31.106.13001.0_x64__8wekyb3d8bbwe";
        const string root = @"C:\Program Files\WindowsApps\" + full;
        var files = new FakeLibraryFiles()
            .Add(root + @"\MicrosoftGame.config", Config())
            .Add(root + @"\AppxManifest.xml", Manifest());
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, XboxImporter.PackagesKey + "\\" + full, "PackageRootFolder", root);
        var result = new XboxImporter(files, registry).Import();
        Assert.Empty(result.Games);
        Assert.Contains(result.Notes, n => n.Contains("1 Windows gaming components"));
    }

    [Fact]
    public void A_package_folder_that_cannot_be_read_is_a_problem()
    {
        const string full = "Studio.SomeGame_1.0.0.0_x64__abc123";
        var files = new ThrowingFiles(new FakeLibraryFiles().Add(Root + @"\MicrosoftGame.config", Config()).Add(Root + @"\AppxManifest.xml", Manifest()));
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, XboxImporter.PackagesKey + "\\" + full, "PackageRootFolder", Root);
        var result = new XboxImporter(files, registry).Import();
        Assert.Empty(result.Games);
        Assert.Contains(result.Problems, p => p.Contains("could not read"));
    }

    /// <summary>A WindowsApps folder: listed, but reading is denied.</summary>
    private sealed class ThrowingFiles(FakeLibraryFiles inner) : ILibraryFiles
    {
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public string ReadAllText(string path) => throw new UnauthorizedAccessException("Access to the path is denied.");
        public byte[] ReadAllBytes(string path) => throw new UnauthorizedAccessException("Access to the path is denied.");
        public IReadOnlyList<string> Files(string directory, string pattern) => inner.Files(directory, pattern);
        public IReadOnlyList<string> Directories(string directory) => inner.Directories(directory);
    }
}
