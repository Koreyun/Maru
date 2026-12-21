using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Launching;
using Couch.Tests.Fakes;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>
/// Fix it by hand for games: the person's edits live in
/// library.db's game_overrides side table and win over every scan and online look, Reset to
/// automatic gives the stores back their say, games added by hand can be removed (and only
/// those), and a file from an older Maru opens as before.
/// </summary>
public sealed class GameEditsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Folder(string name, string exe) => new()
    {
        Id = Game.MakeId(GameStore.Folder, @"d:\games\" + name.ToLowerInvariant()), Store = GameStore.Folder, StoreId = @"D:\Games\" + name, Name = name,
        InstallDirectory = @"D:\Games\" + name, Executable = exe,
        Launch = new LaunchTarget(Executable: exe, WorkingDirectory: Path.GetDirectoryName(exe)),
        Artwork = new GameArtwork(Cover: @"C:\art\scan-cover.jpg", Hero: @"C:\art\scan-hero.jpg"),
        AddedUtc = Now,
    };

    private static Game Steam(string id, string name) => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = @"D:\SteamLibrary\steamapps\common\" + name, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id), AddedUtc = Now,
    };

    private static ImportResult Scan(GameStore store, params Game[] games) => new(store, true, games, [], []);

    private const string Exe = @"D:\Games\Tidewater\Tidewater.exe";

    [Fact]
    public void A_scan_fills_from_the_automatic_games_so_Reset_to_automatic_still_resets()
    {
        // Bug hunt 2026-11-17: the scan's online look filled empty slots from All(), which has the
        // edits applied, so a cover picked by hand became the automatic cover on the next scan.
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var bare = Folder("Tidewater", Exe) with { Artwork = new GameArtwork() };
        lib.Merge([Scan(GameStore.Folder, bare)], Now);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Cover = @"C:\art\chosen-cover.jpg" }, Now);

        IGameLibrary asShell = lib;
        var saved = asShell.AllAutomatic().Single(g => g.Id == id);
        Assert.Null(saved.Artwork.Cover);

        // What GameScanFactory and LibraryCommand do: fill the new scan from the saved games, then merge.
        var filled = bare with { Artwork = bare.Artwork.FillFrom(saved.Artwork) };
        lib.Merge([Scan(GameStore.Folder, filled)], Now.AddDays(1));
        lib.ResetEdits(id);
        Assert.Null(lib.Find(id)!.Artwork.Cover);
    }

    [Fact]
    public void Edits_win_over_the_scan_and_survive_the_next_one()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Folder, Folder("Tidewater", Exe))], Now);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Name = "Tidewater: Definitive", Cover = @"C:\art\my-cover.png", Executable = @"D:\Games\Tidewater\bin\Tidewater-DX12.exe", Arguments = "-windowed" }, Now);

        var edited = lib.Find(id)!;
        Assert.Equal("Tidewater: Definitive", edited.Name);
        Assert.Equal(@"C:\art\my-cover.png", edited.Artwork.Cover);
        Assert.Equal(@"C:\art\scan-hero.jpg", edited.Artwork.Hero); // not edited: the scan's
        Assert.Equal(@"D:\Games\Tidewater\bin\Tidewater-DX12.exe", edited.Launch.Executable);
        Assert.Equal("-windowed", edited.Launch.Arguments);
        Assert.Equal(@"D:\Games\Tidewater", edited.InstallDirectory); // the new program is inside the game's folder
        Assert.NotNull(edited.Edits);

        // The next scan says something else; the edits still win, and the scan's own values are kept apart.
        var rescanned = Folder("Tidewater", Exe) with { Name = "TIDEWATER", Artwork = new GameArtwork(Cover: @"C:\art\new-scan-cover.jpg") };
        lib.Merge([Scan(GameStore.Folder, rescanned)], Now.AddDays(1));
        edited = lib.Find(id)!;
        Assert.Equal("Tidewater: Definitive", edited.Name);
        Assert.Equal(@"C:\art\my-cover.png", edited.Artwork.Cover);
        Assert.Equal("-windowed", edited.Launch.Arguments);
        var automatic = lib.FindAutomatic(id)!;
        Assert.Equal("TIDEWATER", automatic.Name);
        Assert.Equal(@"C:\art\new-scan-cover.jpg", automatic.Artwork.Cover);
        Assert.Null(automatic.Edits);
        Assert.Contains(_log.Lines, l => l.Contains("edited by hand", StringComparison.Ordinal));
    }

    [Fact]
    public void The_online_details_saving_an_edited_game_never_turn_an_edit_into_the_automatic_value()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Folder, Folder("Tidewater", Exe))], Now);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Name = "My name", Cover = @"C:\art\mine.png" }, Now);

        // As the enricher or an import does: read (edits applied), fill what is missing, save.
        var read = lib.Find(id)!;
        lib.Save(read with { Artwork = read.Artwork with { Logo = @"C:\art\found-logo.png" }, Info = new GameInfo { Description = "Found online" } });

        var automatic = lib.FindAutomatic(id)!;
        Assert.Equal("Tidewater", automatic.Name);
        Assert.Equal(@"C:\art\scan-cover.jpg", automatic.Artwork.Cover);
        Assert.Equal(@"C:\art\found-logo.png", automatic.Artwork.Logo); // what was not edited is saved
        var edited = lib.Find(id)!;
        Assert.Equal("My name", edited.Name);
        Assert.Equal(@"C:\art\mine.png", edited.Artwork.Cover);
        Assert.Equal("Found online", edited.Info.Description);
    }

    [Fact]
    public void The_enricher_leaves_an_edited_picture_alone()
    {
        // The scan's game has no cover; the saved library has the person's: nothing is asked for it.
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var game = Folder("Tidewater", Exe) with { Artwork = GameArtwork.None };
        lib.Merge([Scan(GameStore.Folder, game)], Now);
        lib.SaveEdits(game.Id, new GameOverride { Cover = @"C:\art\mine.png", Hero = @"C:\art\hero.png", Logo = @"C:\art\logo.png" }, Now);
        var saved = lib.Find(game.Id)!;
        var filled = game.Artwork.FillFrom(saved.Artwork);
        Assert.Equal(@"C:\art\mine.png", filled.Cover);
        Assert.True(filled.IsComplete);
    }

    [Fact]
    public void Reset_to_automatic_gives_the_stores_back_their_say()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Folder, Folder("Tidewater", Exe))], Now);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Name = "Mine", Logo = @"C:\art\logo.png" }, Now);
        Assert.NotNull(lib.EditsOf(id));

        lib.ResetEdits(id);

        var game = lib.Find(id)!;
        Assert.Equal("Tidewater", game.Name);
        Assert.Null(game.Artwork.Logo);
        Assert.Null(game.Edits);
        Assert.Null(lib.EditsOf(id));
        Assert.Contains(_log.Lines, l => l.Contains("reset to automatic", StringComparison.Ordinal));
    }

    [Fact]
    public void Blank_edits_mean_automatic()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        lib.Merge([Scan(GameStore.Folder, Folder("Tidewater", Exe))], Now);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Name = "Mine" }, Now);
        lib.SaveEdits(id, new GameOverride { Name = "   ", Arguments = null }, Now);
        Assert.Null(lib.EditsOf(id));
        Assert.Equal("Tidewater", lib.Find(id)!.Name);
    }

    [Fact]
    public void Arguments_alone_change_the_stores_own_program_but_never_a_store_link()
    {
        var folder = Folder("Tidewater", Exe);
        var withArgs = new GameOverride { Arguments = "-dx11" }.ApplyTo(folder);
        Assert.Equal(Exe, withArgs.Launch.Executable);
        Assert.Equal("-dx11", withArgs.Launch.Arguments);

        var steam = Steam("440", "Team Fortress 2");
        var same = new GameOverride { Arguments = "-dx11" }.ApplyTo(steam);
        Assert.Equal("steam://rungameid/440", same.Launch.Uri);
        Assert.Equal("", same.Launch.Arguments);

        // A program outside the game's folder: exit tracking follows the program's own folder.
        var moved = new GameOverride { Executable = @"E:\Mods\Launcher.exe" }.ApplyTo(steam);
        Assert.Null(moved.Launch.Uri);
        Assert.Equal(@"E:\Mods\Launcher.exe", moved.Launch.Executable);
        Assert.Equal(@"E:\Mods", moved.InstallDirectory);
        Assert.Equal(@"E:\Mods", moved.Launch.WorkingDirectory);
    }

    [Fact]
    public void The_edited_program_is_what_the_runner_starts()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var steam = Steam("10", "A");
        lib.Merge([Scan(GameStore.Steam, steam)], Now);
        lib.SaveEdits(steam.Id, new GameOverride { Executable = @"D:\SteamLibrary\steamapps\common\A\A-Vulkan.exe", Arguments = "-novid" }, Now);
        var launcher = new FakeLauncher();
        var runner = new GameRunner(launcher, new FakeProcesses(), lib, new FakeClock(), new GameExitOptions { StartTimeoutSeconds = 5 }, _log.Logger);

        runner.Run(lib.Find(steam.Id)!);

        var started = Assert.Single(launcher.Started);
        Assert.Null(started.Uri);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\A\A-Vulkan.exe", started.Executable);
        Assert.Equal("-novid", started.Arguments);
    }

    [Fact]
    public void A_game_added_by_hand_is_kept_by_scans_and_can_be_removed()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var manual = ManualGames.Make("Old Racer", @"E:\Old\Racer.exe", " -fullscreen ", Now);
        Assert.Equal(GameStore.Manual, manual.Store);
        Assert.Equal("-fullscreen", manual.Launch.Arguments);
        Assert.Equal(@"E:\Old", manual.Launch.WorkingDirectory);
        lib.Save(manual);
        lib.Merge([Scan(GameStore.Steam, Steam("10", "A"))], Now.AddDays(1));

        var kept = lib.Find(manual.Id)!;
        Assert.True(kept.Installed); // no store lists it, so no scan marks it gone
        Assert.Equal("Old Racer", kept.Name);
        // The same program again is the same game.
        Assert.Equal(manual.Id, ManualGames.Make("Racer", @"e:\old\RACER.exe", "", Now).Id);

        Assert.False(lib.RemoveManual("steam:10")); // a store's game is never removed by hand
        Assert.NotNull(lib.Find("steam:10"));
        Assert.True(lib.RemoveManual(manual.Id));
        Assert.Null(lib.Find(manual.Id));
        Assert.False(lib.RemoveManual(manual.Id));
    }

    [Fact]
    public void A_file_from_an_older_Maru_opens_and_the_older_reads_still_work()
    {
        // As the installed build left it: schema 2, the earlier side tables, one game.
        Directory.CreateDirectory(_dir);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString()))
        {
            c.Open();
            for (int v = 0; v < 2; v++)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = SqliteGameLibrary.Migrations[v] + $"\nPRAGMA user_version = {v + 1};";
                cmd.ExecuteNonQuery();
            }
            using var insert = c.CreateCommand();
            insert.CommandText = "INSERT INTO games (id, store, store_id, name, launch_uri, added) VALUES ('steam:440', 'Steam', '440', 'Team Fortress 2', 'steam://rungameid/440', '2026-01-02T00:00:00.0000000Z')";
            insert.ExecuteNonQuery();
        }
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        Assert.Equal(2, lib.SchemaVersion); // no version bump: the installed build still opens it
        lib.SaveEdits("steam:440", new GameOverride { Name = "TF2" }, Now);
        Assert.Equal("TF2", lib.Find("steam:440")!.Name);

        // What an older Maru reads (the games table alone) still says what the store said.
        using var old = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        old.Open();
        using var read = old.CreateCommand();
        read.CommandText = "SELECT name FROM games WHERE id = 'steam:440'";
        Assert.Equal("Team Fortress 2", read.ExecuteScalar());
    }

    [Fact]
    public void The_in_memory_library_keeps_edits_the_same_way()
    {
        var lib = new Couch.Shell.Pages.Games.InMemoryGameLibrary([Folder("Tidewater", Exe)]);
        string id = lib.All().Single().Id;
        lib.SaveEdits(id, new GameOverride { Name = "Mine" }, Now);
        Assert.Equal("Mine", lib.Find(id)!.Name);
        lib.Merge([Scan(GameStore.Folder, Folder("Tidewater", Exe) with { Name = "Other" })], Now);
        Assert.Equal("Mine", lib.Find(id)!.Name);
        lib.ResetEdits(id);
        Assert.Equal("Other", lib.Find(id)!.Name);
        Assert.False(lib.RemoveManual(id));
    }
}
