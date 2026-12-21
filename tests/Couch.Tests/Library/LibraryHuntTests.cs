using System.Collections;
using System.Net;
using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Launching;
using Couch.Library.Metadata;

namespace Couch.Tests.Library;

/// <summary>Regressions from the 2026-12-17 bug hunt: the library and launching.</summary>
public sealed class LibraryHuntTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private const string Manifest = """
        "AppState" { "appid" "10" "name" "Some Game" "StateFlags" "4" "installdir" "Some Game" }
        """;

    [Fact]
    public void A_Steam_library_at_the_root_of_a_drive_gives_folders_Windows_agrees_with()
    {
        var files = new FakeLibraryFiles()
            .AddDir(@"C:\Steam")
            .Add(@"C:\Steam\steamapps\libraryfolders.vdf", """ "libraryfolders" { "0" { "path" "E:\\" "apps" { "10" "1" } } } """)
            .Add(@"E:\steamapps\appmanifest_10.acf", Manifest);
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", "c:/steam");
        var game = Assert.Single(new SteamImporter(files, registry).Import().Games);
        Assert.Equal(@"E:\steamapps\common\Some Game", game.InstallDirectory);

        var processes = new FakeProcesses();
        processes.Start("SomeGame", @"E:\steamapps\common\Some Game\SomeGame.exe", window: true);
        var tracker = new GameExitTracker(game, processes, new GameExitOptions(), _log.Logger);
        Assert.Equal(GameRunState.Running, tracker.Step(1));
    }

    [Fact]
    public void A_damaged_last_played_number_in_Steams_play_history_leaves_the_other_games_in()
    {
        var apps = SteamLocalConfig.ParseApps("""
            "UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" {
              "10" { "Playtime" "90" "LastPlayed" "99999999999999" }
              "20" { "Playtime" "9223372036854775807" "LastPlayed" "1700000000" }
              "30" { "Playtime" "60" "LastPlayed" "1700000000" }
            } } } } }
            """, out _);
        Assert.Null(apps["10"].LastPlayedUtc);
        Assert.Equal(TimeSpan.FromMinutes(90), apps["10"].PlayTime);
        Assert.Equal(TimeSpan.FromHours(1), apps["30"].PlayTime);
    }

    /// <summary>A scan's list that runs something while the merge reads it: a press on the TV in the middle of a background look.</summary>
    private sealed class While(IReadOnlyList<Game> games, Action meanwhile) : IReadOnlyList<Game>
    {
        public Game this[int index] => games[index];
        public int Count => games.Count;
        public IEnumerator<Game> GetEnumerator() { meanwhile(); return games.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Game Steam(string id, string name) => new()
    {
        Id = "steam:" + id, Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Games", "X"), Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    [Fact]
    public void What_the_person_does_while_a_scan_is_merged_is_kept()
    {
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        lib.Merge([new ImportResult(GameStore.Steam, true, [Steam("10", "A"), Steam("20", "Gone soon"), Steam("30", "C") with { LastPlayedUtc = Now }], [], [])], Now);
        var scan = new While([Steam("10", "A, renamed"), Steam("30", "C") with { LastPlayedUtc = Now.AddDays(1) }], () =>
        {
            lib.SetFavourite("steam:10", true);
            lib.SetHidden("steam:20", true);
            lib.RecordPlay("steam:10", Now.AddHours(1), TimeSpan.FromMinutes(40));
        });
        lib.Merge([new ImportResult(GameStore.Steam, true, scan, [], [])], Now.AddHours(2));

        var a = lib.Find("steam:10")!;
        Assert.Equal("A, renamed", a.Name);
        Assert.True(a.Favourite);
        Assert.Equal(TimeSpan.FromMinutes(40), a.PlayTime);
        Assert.Equal(Now.AddHours(1), a.LastPlayedUtc);
        var gone = lib.Find("steam:20")!;
        Assert.False(gone.Installed);
        Assert.True(gone.Hidden);
        Assert.Equal(Now.AddDays(1), lib.Find("steam:30")!.LastPlayedUtc); // the store's later time still counts
    }

    [Fact]
    public void Uninstalling_the_last_GOG_game_takes_it_off_the_library()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        var game = new Game { Id = "gog:1", Store = GameStore.Gog, StoreId = "1", Name = "Old One", InstallDirectory = Path.Combine(root, "Games", "Old One") };
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        lib.Save(game);
        var scan = LibraryScan.Run([new GogImporter(new FakeLibraryFiles(), new FakeRegistry())], _log.Logger);
        Assert.Equal(1, lib.Merge(scan.Stores, Now).NoLongerInstalled);
        Assert.False(lib.Find("gog:1")!.Installed);
    }

    [Fact]
    public void Taking_the_last_game_folder_out_of_the_settings_takes_its_games_off_the_library()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        var game = new Game { Id = "folder:x", Store = GameStore.Folder, StoreId = "x", Name = "X", InstallDirectory = Path.Combine(root, "Games", "X") };
        var lib = new SqliteGameLibrary(Path.Combine(_dir, "library.db"), _log.Logger);
        lib.Save(game);

        // A scan that never read the settings (maru-agent library scan without them) knows nothing about folders.
        var blind = LibraryScan.Run(LibraryScan.Importers(new FakeLibraryFiles(), new FakeRegistry(), new LibraryScanOptions()), _log.Logger);
        lib.Merge(blind.Stores, Now);
        Assert.True(lib.Find("folder:x")!.Installed);

        // Nor does a shell that started while settings.json was held: folders are fixed until it starts again.
        var held = new Couch.Core.Settings.SettingsLoadResult(new(), new Dictionary<string, Couch.Core.Settings.SettingSource>(), [], []) { FileUnreadable = true };
        lib.Merge(LibraryScan.Run(LibraryScan.Importers(new FakeLibraryFiles(), new FakeRegistry(), LibraryScanOptions.From(held)), _log.Logger).Stores, Now);
        Assert.True(lib.Find("folder:x")!.Installed);

        var options = LibraryScanOptions.From(new Couch.Core.Settings.CouchSettings());
        lib.Merge(LibraryScan.Run(LibraryScan.Importers(new FakeLibraryFiles(), new FakeRegistry(), options), _log.Logger).Stores, Now);
        Assert.False(lib.Find("folder:x")!.Installed);
    }

    [Fact]
    public void A_listed_game_still_starting_behind_its_launcher_is_not_ended_when_the_launcher_closes()
    {
        const string folder = @"D:\Games\Some Game";
        var game = new Game { Id = "folder:1", Store = GameStore.Folder, StoreId = "1", Name = "Some Game", InstallDirectory = folder };
        var processes = new FakeProcesses();
        var t = new GameExitTracker(game, processes, new GameExitOptions { EndLingeringGames = ["SomeGame"], EndLingeringAfterSeconds = 4 }, _log.Logger);
        int launcher = processes.Start("Launcher", folder + @"\Launcher.exe", window: true);
        t.Step(0);
        int started = processes.Start("SomeGame", folder + @"\SomeGame.exe");
        processes.Stop(launcher);
        for (double now = 2; now <= 40; now += 2) t.Step(now);
        Assert.Empty(processes.Killed);

        processes.Window(started, true);
        t.Step(42);
        processes.Window(started, false);
        for (double now = 44; now <= 60; now += 2) t.Step(now);
        Assert.Equal([started], processes.Killed); // once its own window has closed the setting applies
    }

    [Theory]
    [InlineData("null")]
    [InlineData("<html>Sign in to the hotel Wi-Fi</html>")]
    public async Task An_answer_that_is_not_one_is_not_kept_for_a_month(string nonsense)
    {
        var bad = new RecordedHttp().On("appdetails", nonsense);
        var cache = new SteamStoreCache(_dir);
        var client = new SteamStoreClient(new HttpClient(bad), cache, _log.Logger) { MinInterval = TimeSpan.Zero };
        Assert.Null(await client.DetailsAsync("2215200"));
        Assert.Equal(1, client.Inconclusive);

        var good = new RecordedHttp().On("appdetails", Samples.Text(@"SteamStore\appdetails_2215200.json"));
        var later = new SteamStoreClient(new HttpClient(good), cache, _log.Logger) { MinInterval = TimeSpan.Zero };
        Assert.NotNull(await later.DetailsAsync("2215200"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"response":{"games":[{"appid":"10"}]}}""")]
    [InlineData("""{"response":{"games":[{"appid":10,"name":5,"rtime_last_played":99999999999999}]}}""")]
    public async Task An_odd_answer_about_owned_games_is_a_note_not_a_crash(string body)
    {
        var http = new RecordedHttp().On("GetOwnedGames", body);
        var result = await new SteamOwnedGames(new HttpClient(http), "key", "76561197960265729", _log.Logger).GetAsync();
        Assert.True(result.Asked);
    }
}
