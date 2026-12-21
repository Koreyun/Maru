using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Tests.Library;

public class KeyValuesTests
{
    [Fact]
    public void Reads_nested_blocks_escapes_and_comments()
    {
        var doc = KeyValues.Parse("""
            // comment
            "Root"
            {
                "path"   "C:\\Games\\Steam"
                "quote"  "say \"hi\""
                bare     value
                "child" { "a" "1" }
                "cond"   "x" [$WIN32]
            }
            """);
        Assert.True(doc.Ok, doc.Error);
        var root = doc.Root["root"]!; // keys ignore case
        Assert.Equal(@"C:\Games\Steam", root.Get("PATH"));
        Assert.Equal("say \"hi\"", root.Get("quote"));
        Assert.Equal("value", root.Get("bare"));
        Assert.Equal(1, root["child"]!.GetLong("a"));
        Assert.Equal("x", root.Get("cond"));
    }

    [Theory]
    [InlineData("\"a\" { \"b\" \"c\"", "ended inside")]
    [InlineData("\"a\" \"unclosed", "not closed")]
    [InlineData("}", "closing brace")]
    [InlineData("\"lonely\"", "no value")]
    public void Never_throws_on_broken_text(string text, string expected)
    {
        var doc = KeyValues.Parse(text);
        Assert.False(doc.Ok);
        Assert.Contains(expected, doc.Error);
    }

    [Fact]
    public void Keeps_what_was_read_before_a_problem()
    {
        var doc = KeyValues.Parse("\"AppState\" { \"appid\" \"10\" \"name\" ");
        Assert.False(doc.Ok);
        Assert.Equal("10", doc.Root["AppState"]!.Get("appid"));
    }
}

public class SteamImportTests
{
    private const string SteamRoot = @"C:\Program Files (x86)\Steam";

    private static (FakeLibraryFiles Files, FakeRegistry Registry) PcLikeTheTestPc()
    {
        var files = new FakeLibraryFiles()
            .Add(SteamRoot + @"\steamapps\libraryfolders.vdf", Samples.Text(@"Steam\libraryfolders.vdf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_228980.acf", Samples.Text(@"Steam\appmanifest_228980.acf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_431960.acf", Samples.Text(@"Steam\appmanifest_431960.acf"))
            // The same app left behind in two libraries, as on the test PC.
            .Add(@"G:\SteamLibrary\steamapps\appmanifest_244210.acf", Samples.Text(@"Steam\appmanifest_244210.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_244210.acf", Samples.Text(@"Steam\appmanifest_244210.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_1091500.acf", Samples.Text(@"Steam\appmanifest_1091500.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_1903340.acf", Samples.Text(@"Steam\appmanifest_1903340.acf"))
            .Add(@"D:\SteamLibrary\steamapps\broken.txt");
        // Steam writes SteamPath with forward slashes, in lower case.
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", "c:/program files (x86)/steam");
        return (files, registry);
    }

    [Fact]
    public void A_damaged_last_played_number_leaves_the_game_and_the_library_in()
    {
        var (files, registry) = PcLikeTheTestPc();
        files.Add(@"D:\SteamLibrary\steamapps\appmanifest_70.acf", """
            "AppState" { "appid" "70" "name" "Half-Life" "StateFlags" "4" "installdir" "Half-Life" "LastPlayed" "99999999999999" }
            """);
        var result = new SteamImporter(files, registry).Import();
        var halfLife = result.Games.Single(g => g.StoreId == "70");
        Assert.Null(halfLife.LastPlayedUtc);
        Assert.Contains(result.Games, g => g.StoreId == "1091500");
    }

    [Fact]
    public void Finds_installed_games_in_every_library()
    {
        var (files, registry) = PcLikeTheTestPc();
        var result = new SteamImporter(files, registry).Import();

        Assert.True(result.StoreFound);
        Assert.Equal(["Assetto Corsa", "Cyberpunk 2077 \"Ultimate\"", "Wallpaper Engine"], result.Games.Select(g => g.Name));
        var cyberpunk = result.Games.Single(g => g.StoreId == "1091500");
        Assert.Equal("steam:1091500", cyberpunk.Id);
        Assert.Equal(GameStore.Steam, cyberpunk.Store);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Cyberpunk 2077", cyberpunk.InstallDirectory);
        Assert.Equal("steam://rungameid/1091500", cyberpunk.Launch.Uri);
        Assert.Null(cyberpunk.LastPlayedUtc);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1794000000).UtcDateTime, result.Games.Single(g => g.StoreId == "431960").LastPlayedUtc);
    }

    [Fact]
    public void Leaves_out_redistributables_and_games_still_downloading()
    {
        var (files, registry) = PcLikeTheTestPc();
        var ids = new SteamImporter(files, registry).Import().Games.Select(g => g.StoreId).ToList();
        Assert.DoesNotContain("228980", ids);  // Steamworks Common Redistributables
        Assert.DoesNotContain("1903340", ids); // StateFlags 1026: first download, not installed yet
    }

    [Fact]
    public void An_app_in_two_libraries_uses_the_one_Steam_lists_it_under()
    {
        var (files, registry) = PcLikeTheTestPc();
        var result = new SteamImporter(files, registry).Import();
        var ac = Assert.Single(result.Games, g => g.StoreId == "244210");
        Assert.Equal(@"G:\SteamLibrary\steamapps\common\assettocorsa", ac.InstallDirectory);
        Assert.Contains(result.Problems, p => p.Contains("two libraries"));
    }

    [Fact]
    public void A_missing_library_drive_is_a_problem_not_a_failure()
    {
        var (files, registry) = PcLikeTheTestPc();
        var result = new SteamImporter(files, registry).Import();
        Assert.Contains(result.Problems, p => p.Contains(@"E:\Unplugged"));
        Assert.NotEmpty(result.Games);
    }

    [Fact]
    public void Without_Steam_it_reports_not_installed()
    {
        var result = new SteamImporter(new FakeLibraryFiles(), new FakeRegistry()).Import();
        Assert.False(result.StoreFound);
        Assert.Empty(result.Games);
    }

    [Fact]
    public void Reads_the_old_library_list_format()
    {
        var folders = SteamImporter.ParseLibraryFolders(Samples.Text(@"Steam\libraryfolders-old.vdf"), out var error);
        Assert.Null(error);
        Assert.Equal([@"D:\SteamLibrary", @"G:\SteamLibrary"], folders.Select(f => f.Path));
    }

    [Fact]
    public void Reads_the_current_library_list_with_its_apps()
    {
        var folders = SteamImporter.ParseLibraryFolders(Samples.Text(@"Steam\libraryfolders.vdf"), out var error);
        Assert.Null(error);
        Assert.Equal(4, folders.Count);
        Assert.Equal(["228980", "431960"], folders[0].Apps);
    }

    [Fact]
    public void Ignored_app_ids_are_a_setting()
    {
        var (files, registry) = PcLikeTheTestPc();
        var options = new SteamImportOptions { IgnoredAppIds = ["431960"] };
        var ids = new SteamImporter(files, registry, options).Import().Games.Select(g => g.StoreId).ToList();
        Assert.Contains("228980", ids);
        Assert.DoesNotContain("431960", ids);
    }
}
