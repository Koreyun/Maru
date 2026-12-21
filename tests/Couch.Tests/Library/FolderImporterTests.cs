using Couch.Library;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// Games installed outside a store. The fake tree is the owner's real D:\Games on
/// 2026-11-15, executable for executable (read only listing), so the main-exe rules are
/// tested against what they will actually meet.
/// </summary>
public class FolderImporterTests
{
    private static FakeLibraryFiles OwnersGames()
    {
        var f = new FakeLibraryFiles();
        void Game(string folder, params string[] exes)
        {
            foreach (var e in exes) f.Add($@"D:\Games\{folder}\{e}");
            foreach (var r in new[] { @"_Redist\dxwebsetup.exe", @"_Redist\QuickSFV.EXE", "unins000.exe" }) f.Add($@"D:\Games\{folder}\{r}");
        }
        Game("007 First Light", @"Retail\007FirstLight.exe");
        Game("LEGO Batman - Legacy of the Dark Knight", "LEGOBatmanLotDK.exe", @"Engine\Binaries\Win64\CrashReportClient.exe",
            @"Engine\Binaries\Win64\EpicWebHelper.exe", @"LEGOBatmanLotDK\Binaries\Win64\LEGOBatmanLotDK-Win64-Shipping.exe");
        Game("Onimusha - Way of the Sword", "CrashReport.exe", "OnimushaWotS.exe", @"Tool\InstallerMessage.exe");
        Game("Overcooked! All You Can Eat", "Overcooked All You Can Eat.exe", "UnityCrashHandler64.exe");
        Game("REANIMAL", @"Engine\Binaries\Win64\CrashReportClient.exe", @"Engine\Plugins\Tarsier\ImGui\NetImguiServer\netImguiServer.exe",
            @"Everholm\Binaries\Win64\REANIMAL.exe");
        Game("Resident Evil Requiem", "CrashReport.exe", "InstallerMessage.exe", "re9.exe");
        Game("Sackboy - A Big Adventure", "Sackboy.exe", @"GingerBread\Binaries\Win64\Launcher.exe",
            @"GingerBread\Binaries\Win64\Sackboy-Win64-Shipping.exe");
        return f;
    }

    [Theory]
    [InlineData("007 First Light", @"Retail\007FirstLight.exe")]
    [InlineData("LEGO Batman - Legacy of the Dark Knight", "LEGOBatmanLotDK.exe")]
    [InlineData("Onimusha - Way of the Sword", "OnimushaWotS.exe")]
    [InlineData("Overcooked! All You Can Eat", "Overcooked All You Can Eat.exe")]
    [InlineData("REANIMAL", @"Everholm\Binaries\Win64\REANIMAL.exe")]
    [InlineData("Resident Evil Requiem", "re9.exe")]
    [InlineData("Sackboy - A Big Adventure", "Sackboy.exe")]
    public void The_main_exe_of_each_real_game_is_found(string folder, string exe)
    {
        var pick = FolderImporter.PickMainExe(OwnersGames(), $@"D:\Games\{folder}");
        Assert.Equal($@"D:\Games\{folder}\{exe}", pick.Exe, ignoreCase: true);
        Assert.False(pick.Unsure);
    }

    [Fact]
    public void Each_sub_folder_is_one_game_named_after_its_folder()
    {
        var r = new FolderImporter(OwnersGames(), [@"D:\Games"]).Import();

        Assert.True(r.StoreFound);
        Assert.Equal(7, r.Games.Count);
        var re = Assert.Single(r.Games, g => g.Name == "Resident Evil Requiem");
        Assert.Equal(GameStore.Folder, re.Store);
        Assert.Equal(@"D:\Games\Resident Evil Requiem", re.InstallDirectory);
        Assert.Equal(@"D:\Games\Resident Evil Requiem\re9.exe", re.Launch.Executable);
        Assert.Equal(@"D:\Games\Resident Evil Requiem", re.Launch.WorkingDirectory);
        Assert.Equal(@"folder:d:\games\resident evil requiem", re.Id);
        Assert.Empty(r.Problems);
    }

    [Fact]
    public void Installers_uninstallers_redists_and_crash_reporters_are_never_picked()
    {
        var f = new FakeLibraryFiles()
            .Add(@"D:\Games\Tool Only\unins000.exe")
            .Add(@"D:\Games\Tool Only\setup.exe")
            .Add(@"D:\Games\Tool Only\UnityCrashHandler64.exe")
            .Add(@"D:\Games\Tool Only\_CommonRedist\vcredist_x64.exe");
        var r = new FolderImporter(f, [@"D:\Games"]).Import();
        Assert.Empty(r.Games);
        Assert.Contains("folder: skipped Tool Only: no game .exe found", r.Notes);
    }

    [Fact]
    public void Two_equally_likely_exes_are_reported_as_unsure()
    {
        var f = new FakeLibraryFiles().Add(@"D:\Games\Pair\alpha.exe").Add(@"D:\Games\Pair\beta.exe");
        var r = new FolderImporter(f, [@"D:\Games"]).Import();
        Assert.Single(r.Games);
        Assert.Contains(r.Notes, n => n.StartsWith("folder: Pair: not sure which .exe starts the game"));
    }

    [Fact]
    public void A_missing_folder_is_a_problem_not_a_failure()
    {
        var r = new FolderImporter(new FakeLibraryFiles(), [@"E:\Nowhere"]).Import();
        Assert.Contains(@"folder: E:\Nowhere not found", r.Problems);
        Assert.Empty(r.Games);
    }

    [Fact]
    public void No_game_folders_means_the_importer_is_not_used()
    {
        var importers = LibraryScan.Importers(new FakeLibraryFiles(), new NoRegistry(), new LibraryScanOptions());
        Assert.DoesNotContain(importers, i => i is FolderImporter);
    }

    [Fact]
    public void A_folder_game_that_a_store_already_knows_is_left_to_the_store()
    {
        var steam = new FakeImporter(GameStore.Steam, new Game
        {
            Id = "steam:1", Store = GameStore.Steam, StoreId = "1", Name = "Portal", InstallDirectory = @"D:\Games\Portal",
        });
        var f = new FakeLibraryFiles().Add(@"D:\Games\Portal\portal.exe").Add(@"D:\Games\Other\other.exe");
        var scan = LibraryScan.Run([steam, new FolderImporter(f, [@"D:\Games"])], new LoggerConfigurationStub().Log);

        Assert.Single(scan.Games, g => g.Name == "Portal");
        Assert.Contains(scan.Games, g => g.Store == GameStore.Folder && g.Name == "Other");
    }

    private sealed class FakeImporter(GameStore store, params Game[] games) : IGameImporter
    {
        public GameStore Store => store;
        public bool Experimental => false;
        public ImportResult Import() => new(store, true, games, [], []);
    }

    private sealed class LoggerConfigurationStub
    {
        public Serilog.ILogger Log { get; } = new Serilog.LoggerConfiguration().CreateLogger();
    }
}
