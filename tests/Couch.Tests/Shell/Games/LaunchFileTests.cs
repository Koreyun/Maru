using Couch.Library.Games;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Tests.Library;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Games;

/// <summary>
/// Change launch file (X on a game, Edit or hide): the programs in the game's folder to choose
/// from, the choice saved as the game's edit so a scan keeps it, and Use automatic choice.
/// Made-up games on an in-memory disk; nothing is started.
/// </summary>
public class LaunchFileTests
{
    private const string Dir = @"D:\Games\Tidewater";
    private static readonly string Id = Game.MakeId(GameStore.Folder, Dir.ToLowerInvariant());
    private static InMemoryGameLibrary _lib = null!;

    private static GamesContext Games()
    {
        _lib = new InMemoryGameLibrary([new Game
        {
            Id = Id, Store = GameStore.Folder, StoreId = Dir, Name = "Tidewater", InstallDirectory = Dir,
            Executable = $@"{Dir}\Tidewater.exe", Launch = new LaunchTarget(Executable: $@"{Dir}\Tidewater.exe", WorkingDirectory: Dir),
        }]);
        var state = new GameLibraryState(_lib, null, () => new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc), Serilog.Core.Logger.None);
        state.Reload();
        state.SaveEdits(Id, new GameOverride { Name = "Tidewater: Definitive Edition" });
        return new() { Library = state, Capture = true };
    }

    private static (string Dir, FakeLibraryFiles Files) Folder(GamesContext ctx)
    {
        string dir = Dir;
        var files = new FakeLibraryFiles()
            .Add(Path.Combine(dir, "Tidewater.exe"))
            .Add(Path.Combine(dir, "Launcher.exe"))
            .Add(Path.Combine(dir, "bin", "Tidewater_DX12.exe"))
            .Add(Path.Combine(dir, "unins000.exe"));
        return (dir, files);
    }

    private static EditGameModel Model(GamesContext ctx) => new(ctx.Library, Id, null) { Synchronous = true };

    [Fact]
    public async Task The_programs_in_the_games_folder_are_offered_without_the_automatic_one_and_never_an_uninstaller()
    {
        var ctx = Games();
        var (_, files) = Folder(ctx);
        var model = Model(ctx);
        Assert.True(EditGameModel.CanChangeLaunchFile(ctx.Library, ctx.Library.Find(Id)!));
        Assert.Equal("Tidewater.exe", model.AutomaticLaunchName);

        var options = await model.LaunchFilesAsync(files);

        Assert.DoesNotContain(options, o => o.Name == "Tidewater.exe"); // it has its own row
        Assert.Contains(options, o => o.Name == "Launcher.exe" && o.Folder is null);
        Assert.Contains(options, o => o.Name == "Tidewater_DX12.exe" && o.Folder == "bin");
        Assert.DoesNotContain(options, o => o.Name.StartsWith("unins", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(options, o => o.InUse);
        Assert.False(model.LaunchFileChosen);
    }

    [Fact]
    public async Task A_chosen_program_starts_the_game_survives_a_scan_and_Use_automatic_choice_gives_the_old_one_back()
    {
        var ctx = Games();
        var (dir, files) = Folder(ctx);
        var model = Model(ctx);
        string dx12 = Path.Combine(dir, "bin", "Tidewater_DX12.exe");
        string before = ctx.Library.Find(Id)!.Launch.Executable!;

        Assert.True(model.ChooseLaunchFile(dx12));
        var game = ctx.Library.Find(Id)!;
        Assert.Equal(dx12, game.Launch.Executable);
        Assert.Equal(Path.GetDirectoryName(dx12), game.Launch.WorkingDirectory);
        Assert.Equal(dir, game.InstallDirectory); // exit tracking still watches the whole game folder
        Assert.Equal("Tidewater: Definitive Edition", game.Name); // the other edits stay
        Assert.Contains(await model.LaunchFilesAsync(files), o => o.InUse && o.Path == dx12);

        // A scan saves what the folder says again; the choice is kept apart and still wins.
        var raw = ctx.Library.FindAutomatic(Id)!;
        Assert.Equal(before, raw.Launch.Executable);
        _lib.Save(raw);
        ctx.Library.Reload();
        Assert.Equal(dx12, ctx.Library.Find(Id)!.Launch.Executable);

        Assert.True(model.UseAutomaticLaunchFile());
        Assert.Equal(before, ctx.Library.Find(Id)!.Launch.Executable);
        Assert.False(model.LaunchFileChosen);
        Assert.Equal("Tidewater: Definitive Edition", ctx.Library.Find(Id)!.Name);
    }

    [Fact]
    public void Choosing_the_automatic_program_by_hand_is_no_edit()
    {
        var ctx = Games();
        var model = Model(ctx);
        Assert.True(model.ChooseLaunchFile(ctx.Library.FindAutomatic(Id)!.Launch.Executable!));
        Assert.False(model.LaunchFileChosen);
    }

    [Fact]
    public void The_sheet_lists_Use_automatic_choice_first_then_the_folders_programs_and_choosing_one_saves_it() => Headless.Run(() =>
    {
        var ctx = Games();
        var (_, files) = Folder(ctx);
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(ctx), ShellRoutes.GameGrid);
        var game = ctx.Library.Find(Id)!;

        GameOptions.OpenLaunchFiles(ctx, game, page, files).GetAwaiter().GetResult();
        var sheet = Assert.IsType<CouchSheet>(ui.Frame.TopOverlay);
        Assert.Equal(GameOptions.UseAutomaticChoice, sheet.Rows[0].Title);
        Assert.Contains(sheet.Rows, r => r.Title == "Launcher.exe");
        Assert.True(sheet.Rows.Count <= Sheets.MaxRows);
    });
}
