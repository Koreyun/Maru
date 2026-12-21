using System.Net;
using Couch.Library;
using Couch.Library.Artwork;
using Couch.Library.Enrichment;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Launching;

namespace Couch.Tests.Library;

/// <summary>Round 5 of the bug hunt (2026-12-17): game folders, captures, screenshots and quitting.</summary>
public sealed class LibraryHuntFiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ---- game folders ----

    [Theory]
    [InlineData("Crash Bandicoot 4", "CrashBandicoot4.exe")]
    [InlineData("Crash Bandicoot N. Sane Trilogy", "CrashBandicootNSaneTrilogy.exe")]
    [InlineData("Observer", "Observer.exe")]
    [InlineData("Observer", @"TheObserver\Binaries\Win64\Observer-Win64-Shipping.exe")]
    public void A_game_whose_own_name_holds_a_helpers_word_is_found(string folder, string exe)
    {
        var files = new FakeLibraryFiles().Add($@"D:\Games\{folder}\{exe}").Add($@"D:\Games\{folder}\crashpad_handler.exe")
            .Add($@"D:\Games\{folder}\CrashReportClient.exe").Add($@"D:\Games\{folder}\UnityCrashHandler64.exe");
        string game = $@"D:\Games\{folder}";
        Assert.Equal($@"{game}\{exe}", FolderImporter.PickMainExe(files, game).Exe, ignoreCase: true);
        Assert.Equal([$@"{game}\{exe}"], FolderImporter.LaunchCandidates(files, game), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_crash_reporter_alone_is_still_no_game()
    {
        var files = new FakeLibraryFiles().Add(@"D:\Games\Crash Bandicoot 4\crash.exe").Add(@"D:\Games\Crash Bandicoot 4\CrashHandler.exe");
        Assert.Null(FolderImporter.PickMainExe(files, @"D:\Games\Crash Bandicoot 4").Exe);
    }

    // ---- captures ----

    [Theory]
    [InlineData("Portal 2 2026-11-14 12_38_18 AM", "Portal", false)]
    [InlineData("Portal 2 2026-11-14 12_38_18 AM", "Portal 2", true)]
    [InlineData("Hades II 2026-11-14 12_38_18 AM", "Hades", false)]
    [InlineData("Dark Souls III Launcher 2026-11-14 12_38_18 AM", "Dark Souls", false)]
    [InlineData("Minecraft 1.21.1 2026-11-14 12_38_18 AM", "Minecraft", true)] // a version, not a sequel
    public void A_sequels_captures_are_not_the_first_games(string stem, string game, bool match) =>
        Assert.Equal(match, GameCaptures.GameBarFileIsFor(stem, game));

    // ---- quitting ----

    private sealed class HelperFollows(FakeProcesses inner, int main, int helper) : IProcessWatcher
    {
        public IReadOnlyList<RunningProcess> List() => inner.List();
        public bool HasVisibleWindow(int pid) => inner.HasVisibleWindow(pid);
        public DateTime? StartedUtc(int pid) => inner.StartedUtc(pid);
        public void Kill(int pid)
        {
            if (inner.List().All(p => p.Pid != pid)) throw new ArgumentException($"Process with an Id of {pid} is not running.");
            inner.Kill(pid);
            if (pid == main) inner.Stop(helper);
        }
    }

    [Fact]
    public void A_helper_that_ends_with_its_game_is_no_failed_quit()
    {
        const string folder = @"D:\Games\Ember";
        var ps = new FakeProcesses();
        int main = ps.Start("Ember", folder + @"\Ember.exe", window: true);
        int helper = ps.Start("EmberHelper", folder + @"\EmberHelper.exe");
        var t = new TrackedGame(new HelperFollows(ps, main, helper), _log.Logger);
        t.Track(new Game { Id = "folder:ember", Store = GameStore.Folder, StoreId = "ember", Name = "Ember", InstallDirectory = folder, Launch = new LaunchTarget(Executable: folder + @"\Ember.exe") });
        var result = t.Quit();
        Assert.True(result.Ok, result.Detail);
    }

    // ---- pictures ----

    /// <summary>Answers pictures; those whose address holds a word in <see cref="Down"/> get a 503, "gone" a 404.</summary>
    private sealed class Pictures : HttpMessageHandler
    {
        public List<string> Down { get; } = [];
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string url = r.RequestUri!.ToString();
            Asked.Add(url);
            var status = url.Contains("gone") ? HttpStatusCode.NotFound : Down.Any(url.Contains) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(url) });
        }
    }

    private static Game Shots(params string[] urls) => new()
    {
        Id = "steam:1", Store = GameStore.Steam, StoreId = "1", Name = "Ember", Genres = ["Action"], Launch = new LaunchTarget(Uri: "steam://rungameid/1"),
        Artwork = new GameArtwork(Cover: "c.jpg", Hero: "h.jpg", Logo: "l.png", Icon: "i.png", Header: "d.jpg"),
        Info = new GameInfo { Description = "x", AgeRating = new Couch.Core.Browse.AgeRating("ESRB", "T"), Categories = [], Screenshots = urls },
    };

    [Fact]
    public async Task A_screenshot_that_could_not_be_fetched_now_is_fetched_by_a_later_look()
    {
        var web = new Pictures { Down = { "/c.jpg" } };
        var cache = new ArtworkCache(new HttpClient(web), _dir);
        LibraryEnricher Look() => new(null, null, null, null, cache, new EnrichOptions(), _log.Logger, () => true);
        LibraryScanResult Scan() => new([new ImportResult(GameStore.Steam, true, [Shots() with { Info = new GameInfo() }], [], [])]);
        var saved = Shots("https://x/gone.jpg", "https://x/b.jpg", "https://x/c.jpg");

        saved = Assert.Single((await Look().EnrichAsync(Scan(), _ => saved)).Scan.Games);
        Assert.Equal(2, saved.Info.Screenshots.Count); // the one that is not there is let go, the other kept to ask again
        string b = saved.Info.Screenshots[0];
        Assert.Equal("https://x/b.jpg", File.ReadAllText(b));
        Assert.Equal("https://x/c.jpg", saved.Info.Screenshots[1]);

        web.Down.Clear();
        saved = Assert.Single((await Look().EnrichAsync(Scan(), _ => saved)).Scan.Games);
        Assert.Equal(b, saved.Info.Screenshots[0]);
        Assert.Equal("https://x/c.jpg", File.ReadAllText(saved.Info.Screenshots[1])); // not b again under its name
        int asked = web.Asked.Count;
        await Look().EnrichAsync(Scan(), _ => saved);
        Assert.Equal(asked, web.Asked.Count);
    }

    [Fact]
    public async Task With_the_server_down_one_look_asks_for_one_screenshot_not_every_games()
    {
        var web = new Pictures { Down = { "x" } };
        var cache = new ArtworkCache(new HttpClient(web), _dir);
        var games = Enumerable.Range(1, 5).Select(i => Shots($"https://x/{i}a.jpg", $"https://x/{i}b.jpg") with { Id = "steam:" + i, StoreId = i.ToString() }).ToList();
        var result = await new LibraryEnricher(null, null, null, null, cache, new EnrichOptions(), _log.Logger, () => true)
            .EnrichAsync(new LibraryScanResult([new ImportResult(GameStore.Steam, true, games, [], [])]), null);
        Assert.Single(web.Asked);
        Assert.All(result.Scan.Games, g => Assert.Equal(2, g.Info.Screenshots.Count));
    }

    // ---- Steam's own files, held or half written ----

    private const string SteamDir = @"C:\Steam";

    private static string Manifest(string id) => $$"""
        "AppState" { "appid" "{{id}}" "name" "Game {{id}}" "installdir" "G{{id}}" "StateFlags" "4" }
        """;

    private static FakeLibraryFiles TwoLibraries() => new FakeLibraryFiles()
        .Add(SteamDir + @"\steamapps\libraryfolders.vdf", """
            "libraryfolders" { "0" { "path" "C:\\Steam" "apps" { "10" "1" } } "1" { "path" "D:\\Lib" "apps" { "20" "1" } } }
            """)
        .Add(SteamDir + @"\steamapps\appmanifest_10.acf", Manifest("10"))
        .Add(@"D:\Lib\steamapps\appmanifest_20.acf", Manifest("20"));

    private static ImportResult ReadSteam(FakeLibraryFiles files) =>
        new SteamImporter(files, new FakeRegistry().Set(RegistryHive.CurrentUser, SteamImporter.RegistryKey, "SteamPath", SteamDir)).Import();

    private static IReadOnlyList<string> GoneAfter(Action<FakeLibraryFiles> then)
    {
        var files = TwoLibraries();
        var had = ReadSteam(files).Games;
        Assert.Equal(["10", "20"], had.Select(g => g.StoreId).Order());
        then(files);
        return [.. LibraryMerge.Apply([.. had.Select(g => g with { Installed = true })], [ReadSteam(files)], DateTime.UtcNow).Changed.Where(g => !g.Installed).Select(g => g.StoreId)];
    }

    [Fact]
    public void Steam_files_that_cannot_be_read_just_now_do_not_uninstall_games()
    {
        Assert.Empty(GoneAfter(f => f.Held.Add(SteamDir + @"\steamapps\libraryfolders.vdf")));
        Assert.Empty(GoneAfter(f => f.Add(SteamDir + @"\steamapps\libraryfolders.vdf", "")));
        Assert.Empty(GoneAfter(f => f.Held.Add(@"D:\Lib\steamapps\appmanifest_20.acf")));
        Assert.Empty(GoneAfter(f => f.Add(@"D:\Lib\steamapps\appmanifest_20.acf", "\"AppState\" {")));
        Assert.Empty(GoneAfter(f => f.Unlistable.Add(@"D:\Lib\steamapps")));
        // One really uninstalled still goes.
        Assert.Equal(["20"], GoneAfter(f => f.Add(@"D:\Lib\steamapps\appmanifest_20.acf", Manifest("20").Replace("\"4\"", "\"2\""))));
    }

    [Fact]
    public void Epic_and_Xbox_files_that_cannot_be_read_just_now_do_not_uninstall_games()
    {
        const string dir = @"C:\Epic\Manifests", root = @"C:\XboxGames\Sample Game\Content";
        string Epic(string app) => $$"""{ "AppName": "{{app}}", "DisplayName": "{{app}}", "InstallLocation": "D:\\{{app}}", "AppCategories": [ "games" ] }""";
        IReadOnlyList<string> Gone(Func<FakeLibraryFiles, IGameImporter> importer, Action<FakeLibraryFiles> then)
        {
            var files = new FakeLibraryFiles().Add(dir + @"\a.item", Epic("Aaa")).Add(dir + @"\b.item", Epic("Bbb"))
                .Add(root + @"\MicrosoftGame.config", Samples.Text(@"Xbox\MicrosoftGame.config")).Add(root + @"\AppxManifest.xml", Samples.Text(@"Xbox\AppxManifest.xml"));
            var had = importer(files).Import().Games;
            Assert.NotEmpty(had);
            then(files);
            return [.. LibraryMerge.Apply([.. had.Select(g => g with { Installed = true })], [importer(files).Import()], DateTime.UtcNow).Changed.Where(g => !g.Installed).Select(g => g.StoreId)];
        }
        IGameImporter EpicOf(FakeLibraryFiles f) => new EpicImporter(f, new FakeRegistry(), dir);
        Assert.Empty(Gone(EpicOf, f => f.Held.Add(dir + @"\b.item")));
        Assert.Empty(Gone(EpicOf, f => f.Add(dir + @"\b.item", "{ \"AppName\": \"Bb")));
        Assert.Empty(Gone(EpicOf, f => f.Unlistable.Add(dir)));
        Assert.Equal(["Bbb"], Gone(EpicOf, f => f.Add(dir + @"\b.item", Epic("Aaa"))));

        IGameImporter XboxOf(FakeLibraryFiles f) => new XboxImporter(f, new FakeRegistry().Set(RegistryHive.CurrentUser,
            XboxImporter.PackagesKey + @"\Microsoft.SampleGame_1.0.0.0_x64__8wekyb3d8bbwe", "PackageRootFolder", root));
        Assert.Empty(Gone(XboxOf, f => f.Held.Add(root + @"\MicrosoftGame.config")));
        Assert.Empty(Gone(XboxOf, f => f.Add(root + @"\AppxManifest.xml", "<Package")));
    }

    [Theory]
    [InlineData("Music")]
    [InlineData("Video")]
    public void A_soundtrack_or_a_film_from_Steam_is_not_a_game(string type) =>
        Assert.True(GameKind.IsSoftware(GameKind.WithType(type, ["Action", "Indie"])));

    [Fact]
    public async Task An_empty_picture_left_by_a_cut_off_write_is_fetched_again()
    {
        var web = new Pictures();
        var cache = new ArtworkCache(new HttpClient(web), _dir);
        string folder = Path.Combine(_dir, "steam_1");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "shot1.jpg"), []);
        string shot = Assert.Single(await cache.StoreScreenshotsAsync(Shots(), ["https://x/a.jpg"]));
        Assert.Equal("https://x/a.jpg", File.ReadAllText(shot));
        string? chosen = await new ChosenArtwork(new HttpClient(web), _dir).KeepAsync(Shots(), ArtworkKind.Cover, "https://x/n.jpg");
        File.WriteAllBytes(chosen!, []);
        Assert.Equal(chosen, await new ChosenArtwork(new HttpClient(web), _dir).KeepAsync(Shots(), ArtworkKind.Cover, "https://x/n.jpg"));
        Assert.Equal("https://x/n.jpg", File.ReadAllText(chosen!));
        Assert.DoesNotContain(Directory.GetFiles(folder), f => f.EndsWith(".part"));
    }
}
