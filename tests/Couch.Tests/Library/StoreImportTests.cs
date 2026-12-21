using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

public class EpicImportTests
{
    private const string Manifests = EpicImporter.DefaultManifestDirectory;

    private static FakeLibraryFiles Files() => new FakeLibraryFiles()
        .Add(Manifests + @"\1EB49E8D.item", Samples.Text(@"Epic\Fortnite.item"))
        .Add(Manifests + @"\426A2468.item", Samples.Text(@"Epic\UnrealEngine.item"))
        .Add(Manifests + @"\9642F99C.item", Samples.Text(@"Epic\AddOn.item"))
        .Add(Manifests + @"\AAAAAAAA.item", Samples.Text(@"Epic\Incomplete.item"))
        .Add(Manifests + @"\BBBBBBBB.item", "{ not json");

    [Fact]
    public void Finds_games_and_leaves_out_engines_add_ons_and_unfinished_installs()
    {
        var result = new EpicImporter(Files(), new FakeRegistry()).Import();
        Assert.True(result.StoreFound);
        var game = Assert.Single(result.Games);
        Assert.Equal("epic:Fortnite", game.Id);
        Assert.Equal("Fortnite", game.Name);
        Assert.Equal(@"C:\Program Files\Epic Games\Fortnite", game.InstallDirectory);
        Assert.Equal(@"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteLauncher.exe", game.Executable);
        Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true", game.Launch.Uri);
        Assert.Contains(result.Notes, n => n.Contains("UE_5.3 is not a game"));
        Assert.Contains(result.Notes, n => n.Contains("add-on of SomeGame"));
        Assert.Contains(result.Notes, n => n.Contains("not fully installed"));
        Assert.Contains(result.Problems, p => p.Contains("not valid JSON"));
    }

    [Fact]
    public void A_category_that_is_not_text_leaves_the_other_games_in()
    {
        var files = Files().Add(Manifests + @"\CCCCCCCC.item", """
            { "AppName": "Odd", "DisplayName": "Odd", "InstallLocation": "D:\\Odd", "AppCategories": [ 7, "games" ] }
            """);
        var result = new EpicImporter(files, new FakeRegistry()).Import();
        Assert.Equal(["Fortnite", "Odd"], result.Games.Select(g => g.Name).Order());
    }

    [Fact]
    public void Uses_the_data_folder_the_launcher_recorded()
    {
        var files = new FakeLibraryFiles().Add(@"E:\EpicData\Manifests\1.item", Samples.Text(@"Epic\Fortnite.item"));
        var registry = new FakeRegistry().Set(RegistryHive.LocalMachine, EpicImporter.RegistryKey, "AppDataPath", @"E:\EpicData\");
        Assert.Single(new EpicImporter(files, registry).Import().Games);
    }

    [Fact]
    public void Without_catalog_ids_the_launch_uri_uses_the_app_name()
    {
        Assert.Equal("com.epicgames.launcher://apps/Sugar?action=launch&silent=true", EpicImporter.LaunchUri("Sugar", null, null));
    }

    [Fact]
    public void Without_the_launcher_it_reports_not_installed()
    {
        Assert.False(new EpicImporter(new FakeLibraryFiles(), new FakeRegistry()).Import().StoreFound);
    }
}

public class GogImportTests
{
    private static GogImporter Importer(out FakeLibraryFiles files)
    {
        files = new FakeLibraryFiles().Add(@"D:\Baldurs Gate 3\Launcher\LariLauncher.exe");
        var registry = new FakeRegistry().LoadJson(RegistryHive.LocalMachine, GogImporter.GamesKey, Samples.Text(@"Gog\registry.json"));
        return new GogImporter(files, registry);
    }

    [Fact]
    public void Finds_installed_games_and_leaves_out_DLC_and_leftovers()
    {
        var result = Importer(out _).Import();
        var game = Assert.Single(result.Games);
        Assert.Equal("gog:1456460669", game.Id);
        Assert.Equal("Baldur's Gate 3", game.Name);
        Assert.Equal(@"D:\Baldurs Gate 3", game.InstallDirectory);
        Assert.Equal(@"D:\Baldurs Gate 3\Launcher\LariLauncher.exe", game.Launch.Executable);
        Assert.Equal(@"D:\Baldurs Gate 3\Launcher", game.Launch.WorkingDirectory);
        Assert.Null(game.Launch.Uri);
        Assert.Contains(result.Notes, n => n.Contains("1 DLC"));
        Assert.Contains(result.Problems, p => p.Contains("Leftover") && p.Contains("missing"));
    }

    [Fact]
    public void Without_GOG_it_reports_not_installed()
    {
        Assert.False(new GogImporter(new FakeLibraryFiles(), new FakeRegistry()).Import().StoreFound);
    }
}

public class XboxImportTests
{
    private const string GameFull = "Microsoft.SampleGame_1.0.0.0_x64__8wekyb3d8bbwe";
    private const string DlcFull = "Sample.GameStub01_0.0.9.0_x64__5bkah9njm3e9g";
    private const string GameRoot = @"C:\XboxGames\Sample Game\Content";
    private const string DlcRoot = @"C:\Program Files\WindowsApps\" + DlcFull;

    private static XboxImporter Importer()
    {
        var files = new FakeLibraryFiles()
            .Add(GameRoot + @"\MicrosoftGame.config", Samples.Text(@"Xbox\MicrosoftGame.config"))
            .Add(GameRoot + @"\appxmanifest.xml", Samples.Text(@"Xbox\AppxManifest.xml"))
            .Add(GameRoot + @"\Assets\LargeLogo.png")
            .Add(GameRoot + @"\Assets\Logo.scale-100.png")
            .Add(GameRoot + @"\Assets\Logo.scale-200.png")
            .Add(DlcRoot + @"\MicrosoftGame.config", Samples.Text(@"Xbox\Dlc-MicrosoftGame.config"))
            .Add(DlcRoot + @"\AppxManifest.xml", Samples.Text(@"Xbox\Dlc-AppxManifest.xml"))
            .AddDir(@"C:\Windows\SystemApps\Microsoft.Windows.FilePicker_cw5n1h2txyewy");
        var registry = new FakeRegistry()
            .Set(RegistryHive.CurrentUser, XboxImporter.PackagesKey + "\\" + GameFull, "PackageRootFolder", GameRoot)
            .Set(RegistryHive.CurrentUser, XboxImporter.PackagesKey + "\\" + DlcFull, "PackageRootFolder", DlcRoot)
            .Set(RegistryHive.CurrentUser, XboxImporter.PackagesKey + @"\FilePicker_10.0.1.0_neutral_neutral_cw5n1h2txyewy", "PackageRootFolder",
                @"C:\Windows\SystemApps\Microsoft.Windows.FilePicker_cw5n1h2txyewy");
        return new XboxImporter(files, registry);
    }

    [Fact]
    public void Finds_games_with_a_game_config_and_leaves_out_DLC_and_ordinary_apps()
    {
        var result = Importer().Import();
        Assert.True(result.Experimental);
        var game = Assert.Single(result.Games);
        Assert.Equal("xbox:Microsoft.SampleGame_8wekyb3d8bbwe", game.Id);
        Assert.Equal("Sample Game: Deluxe", game.Name);
        Assert.Equal(GameRoot, game.InstallDirectory);
        Assert.Equal(GameRoot + @"\SampleGame-Win64-Shipping.exe", game.Executable);
        Assert.Equal(@"shell:AppsFolder\Microsoft.SampleGame_8wekyb3d8bbwe!Game", game.Launch.Uri);
        Assert.True(game.Experimental);
        Assert.Contains(result.Notes, n => n.Contains("1 of them DLC"));
    }

    [Fact]
    public void Uses_the_package_logos_that_exist_and_the_largest_scaled_variant()
    {
        var art = Assert.Single(Importer().Import().Games).Artwork;
        Assert.Equal(GameRoot + @"\Assets\LargeLogo.png", art.Cover);
        Assert.Null(art.Hero); // SplashScreen.png is not there
        Assert.Equal(GameRoot + @"\Assets\Logo.scale-200.png", art.Icon);
    }

    [Theory]
    [InlineData("Microsoft.SampleGame_1.0.0.0_x64__8wekyb3d8bbwe", "Microsoft.SampleGame_8wekyb3d8bbwe")]
    [InlineData("38985CA0.COREBase_1.2.3.0_x64__5bkah9njm3e9g", "38985CA0.COREBase_5bkah9njm3e9g")]
    [InlineData("not-a-package", null)]
    public void Works_out_the_family_name(string fullName, string? family)
    {
        Assert.Equal(family, XboxImporter.FamilyName(fullName));
    }
}
