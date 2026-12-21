using System.Net;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Tests.Fakes;

namespace Couch.Tests.Library;

/// <summary>
/// Install and update Steam games from Maru (FEATURE-RESEARCH item 19): the download state in
/// Steam's appmanifests, the games owned and not installed, and the hand-off to steam://install,
/// which is always a fake or a dry run here.
/// </summary>
public sealed class SteamInstallsTests
{
    private const string SteamRoot = @"C:\Program Files (x86)\Steam";

    private static SteamAppStatus Manifest(string id) =>
        SteamAppState.Parse(Samples.Text($@"Steam\appmanifest_{id}.acf"), out _)!;

    [Fact]
    public void A_first_install_in_progress_shows_its_progress()
    {
        var hades = Manifest("1145360");
        Assert.Equal(SteamAppActivity.Downloading, hades.Activity);
        Assert.Equal(1026, hades.Flags);
        Assert.Equal(3541123072d / 8482058240d, hades.Progress!.Value, 6);
        Assert.True(hades.InDownloads);
        Assert.Equal("3.3 of 7.9 GB", SteamAppState.Amount(hades.BytesDownloaded, hades.BytesToDownload));
    }

    [Fact]
    public void An_update_waiting_is_a_badge_not_a_download()
    {
        var bg3 = Manifest("1086940");
        Assert.Equal(SteamAppActivity.UpdatePending, bg3.Activity);
        Assert.False(bg3.InDownloads);
        Assert.Null(bg3.Progress);
    }

    [Fact]
    public void An_update_in_progress_and_a_paused_download_are_in_downloads()
    {
        var hk = Manifest("367520");
        Assert.Equal(SteamAppActivity.Updating, hk.Activity);
        Assert.Equal(0.25, hk.Progress!.Value, 6);
        Assert.Equal("125 of 500 MB", SteamAppState.Amount(hk.BytesDownloaded, hk.BytesToDownload));
        var stardew = Manifest("413150");
        Assert.Equal(SteamAppActivity.Paused, stardew.Activity);
        Assert.True(stardew.InDownloads);
    }

    [Fact]
    public void A_fully_installed_game_is_just_installed()
    {
        var we = Manifest("431960");
        Assert.Equal(SteamAppActivity.Installed, we.Activity);
        Assert.False(we.InDownloads);
    }

    [Theory]
    [InlineData(4, SteamAppActivity.Installed)]
    [InlineData(6, SteamAppActivity.UpdatePending)]
    [InlineData(1026, SteamAppActivity.Downloading)]
    [InlineData(1030, SteamAppActivity.Updating)]
    [InlineData(2, SteamAppActivity.Queued)]
    [InlineData(1048578, SteamAppActivity.Downloading)]
    [InlineData(1542, SteamAppActivity.Paused)]
    public void State_flags_read_as_steam_means_them(long flags, SteamAppActivity expected) =>
        Assert.Equal(expected, SteamAppState.ActivityOf(flags));

    [Fact]
    public void A_broken_manifest_is_reported_not_thrown()
    {
        Assert.Null(SteamAppState.Parse("\"AppState\" { \"name\" \"x\" }", out var problem));
        Assert.Equal("missing appid", problem);
        Assert.Null(SteamAppState.Parse("nothing", out problem));
        Assert.NotNull(problem);
    }

    private static (FakeLibraryFiles, FakeRegistry) Pc()
    {
        var files = new FakeLibraryFiles()
            .Add(SteamRoot + @"\steamapps\libraryfolders.vdf", Samples.Text(@"Steam\libraryfolders.vdf"))
            .Add(SteamRoot + @"\config\loginusers.vdf", Samples.Text(@"Steam\loginusers.vdf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_431960.acf", Samples.Text(@"Steam\appmanifest_431960.acf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_228980.acf", Samples.Text(@"Steam\appmanifest_228980.acf"))
            .Add(SteamRoot + @"\steamapps\appmanifest_1145360.acf", Samples.Text(@"Steam\appmanifest_1145360.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_1086940.acf", Samples.Text(@"Steam\appmanifest_1086940.acf"))
            .Add(@"D:\SteamLibrary\steamapps\appmanifest_367520.acf", Samples.Text(@"Steam\appmanifest_367520.acf"))
            .AddDir(@"G:\SteamLibrary\steamapps");
        var registry = new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", "c:/program files (x86)/steam");
        return (files, registry);
    }

    [Fact]
    public void The_reader_finds_downloads_and_waiting_updates_in_every_library()
    {
        var (files, registry) = Pc();
        var snap = new SteamActivityReader(files, registry).Read();
        Assert.Equal(["Hades", "Hollow Knight"], snap.Downloads.Select(d => d.Name).Order());
        Assert.Equal(["1086940"], snap.UpdatesPending);
        Assert.Contains("431960", snap.Installed);
        Assert.Contains("1086940", snap.Installed);
        Assert.DoesNotContain("1145360", snap.Installed);
        Assert.DoesNotContain("228980", snap.Known); // a redistributable is never shown
        Assert.True(snap.Busy);
    }

    [Fact]
    public void The_game_joins_the_library_once_its_download_is_done()
    {
        var (files, registry) = Pc();
        Assert.DoesNotContain(new SteamImporter(files, registry, new SteamImportOptions { ReadGenres = false, ReadPlayTime = false }).Import().Games, g => g.StoreId == "1145360");
        // Steam finishes: the manifest is fully installed.
        files.Add(SteamRoot + @"\steamapps\appmanifest_1145360.acf", Samples.Text(@"Steam\appmanifest_1145360.acf").Replace("\"1026\"", "\"4\"", StringComparison.Ordinal));
        Assert.Contains(new SteamImporter(files, registry, new SteamImportOptions { ReadGenres = false, ReadPlayTime = false }).Import().Games, g => g.StoreId == "1145360");
        Assert.DoesNotContain(new SteamActivityReader(files, registry).Read().Downloads, d => d.AppId == "1145360");
    }

    [Fact]
    public void Owned_but_not_installed_comes_from_the_web_api_less_what_steam_has_here()
    {
        var (files, registry) = Pc();
        var snap = new SteamActivityReader(files, registry).Read();
        var owned = SteamOwnedGames.Parse(Samples.Text(@"Steam\owned-games.json"));
        // The library still has a game uninstalled since; and one the person hid.
        var library = new[]
        {
            new Game { Id = "steam:440", Store = GameStore.Steam, StoreId = "440", Name = "Team Fortress 2", Installed = false, Launch = new LaunchTarget("steam://rungameid/440") },
            new Game { Id = "steam:105600", Store = GameStore.Steam, StoreId = "105600", Name = "Terraria", Installed = false, Hidden = true },
        };

        var list = SteamOwnedGames.NotInstalled(owned.Games, library, snap.Known);

        // Wallpaper Engine is installed and Hades is downloading (both have manifests); the
        // redistributable and SteamVR are never games; Terraria is hidden.
        Assert.Equal(["Portal 2", "Team Fortress 2"], list.Select(g => g.Name));
        Assert.All(list, g => Assert.False(g.Installed));
        Assert.All(list, g => Assert.True(g.Launch.IsEmpty)); // nothing to start until Steam installs it
        Assert.Equal(TimeSpan.FromMinutes(812), list[0].StorePlayTime);
    }

    [Fact]
    public void A_private_profile_says_so()
    {
        var r = SteamOwnedGames.Parse(Samples.Text(@"Steam\owned-games-private.json"));
        Assert.Empty(r.Games);
        Assert.Equal("Steam listed no games. The profile's game details may be private.", r.Note);
    }

    [Fact]
    public async Task The_web_api_is_asked_with_the_key_and_the_key_is_never_logged()
    {
        var http = new RecordedHttp().On("IPlayerService/GetOwnedGames", Samples.Text(@"Steam\owned-games.json"));
        var lines = new List<string>();
        var r = await new SteamOwnedGames(new HttpClient(http), "KEY-abc123-SECRET", "76561198000000001", ListSink.Logger(lines)).GetAsync();
        Assert.Equal(6, r.Games.Count);
        var asked = http.Requests.Single().RequestUri!.ToString();
        Assert.Contains("steamid=76561198000000001", asked, StringComparison.Ordinal);
        Assert.Contains("key=KEY-abc123-SECRET", asked, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, l => l.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_steam_refuses_is_said_plainly()
    {
        var http = new RecordedHttp().On("GetOwnedGames", "", HttpStatusCode.Forbidden);
        var r = await new SteamOwnedGames(new HttpClient(http), "bad", "76561198000000001", Serilog.Core.Logger.None).GetAsync();
        Assert.Empty(r.Games);
        Assert.Equal("Steam did not accept the Web API key.", r.Note);
    }

    [Fact]
    public void The_steam_id_is_the_saved_one_else_the_account_signed_in_last()
    {
        var (files, _) = Pc();
        Assert.Equal("76561198000000009", SteamOwnedGames.SteamIdFor("76561198000000009", files, SteamRoot));
        Assert.Equal("76561198000000001", SteamOwnedGames.SteamIdFor(null, files, SteamRoot));
        Assert.Equal("76561198000000001", SteamOwnedGames.SteamIdFor("not-an-id", files, SteamRoot));
        Assert.Null(SteamOwnedGames.SteamIdFor(null, new FakeLibraryFiles(), SteamRoot));
    }

    [Fact]
    public void Install_hands_steam_install_to_the_client_and_logs_before_and_after()
    {
        var lines = new List<string>();
        var client = new DryRunSteamClient(ListSink.Logger(lines));
        var portal = new Game { Id = "steam:620", Store = GameStore.Steam, StoreId = "620", Name = "Portal 2", Installed = false };

        Assert.True(SteamInstall.Request(client, portal, ListSink.Logger(lines)));

        Assert.Equal(["steam://install/620"], client.Opened);
        Assert.Contains(lines, l => l == "dry-run: would open steam://install/620");
        Assert.Contains(lines, l => l.Contains("install Portal 2 (620): installed False; handing steam://install/620 to Steam", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("install Portal 2: Steam has it", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_a_steam_game_with_an_app_id_is_handed_over()
    {
        var client = new DryRunSteamClient(Serilog.Core.Logger.None);
        Assert.False(SteamInstall.Request(client, new Game { Id = "epic:x", Store = GameStore.Epic, StoreId = "x", Name = "X" }, Serilog.Core.Logger.None));
        Assert.False(SteamInstall.Request(client, new Game { Id = "steam:a;b", Store = GameStore.Steam, StoreId = "a;b", Name = "Y" }, Serilog.Core.Logger.None));
        Assert.Empty(client.Opened);
    }
}
