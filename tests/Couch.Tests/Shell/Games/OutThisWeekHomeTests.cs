using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Browse;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Tests.Shell.Ui;
using Couch.Core.Profiles;
using Couch.Library.Import;
using Couch.Shell.Pages.Home;
using Couch.Tests.Fakes;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>
/// Home's "Out this week" row from the Steam wishlist (FEATURE-GAPS-2026-11-19, item 10): where it
/// sits, when it is left out, and the reader behind it (the kept copy, Steam at most every six
/// hours, pictures only for the row, Home told only of a change). Steam is always a fake here.
/// </summary>
public sealed class OutThisWeekHomeTests : IDisposable
{
    private const string Id = "76561198000000001";
    private static readonly DateTime Friday = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc); // morning: six hours on is still Friday
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "maru-wishlist-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static OutThisWeekPick Pick(string id, string name, string when = "Out today") =>
        new(new WishlistGame(id, name, Friday.Date, true, true), DateOnly.FromDateTime(Friday), when);

    [Fact]
    public void The_row_sits_after_recently_added_before_the_apps_and_is_left_out_when_nothing_is_due()
    {
        var state = State(Steam("1", "A"));
        IReadOnlyList<OutThisWeekPick> due = [];
        Couch.Core.WebApps.WebApp[] apps = [new() { Id = "yt", Name = "YouTube", Url = "https://www.youtube.com/tv" }];
        var vm = new HomeViewModel(state, TimeZoneInfo.Utc, apps: () => apps, outThisWeek: () => due);
        Assert.DoesNotContain(HomeViewModel.OutThisWeekRow, vm.Rows.Select(r => r.Title)); // tonight: nothing within a week

        due = [Pick("10", "Hela"), Pick("20", "ILL", "Out Tuesday")];
        var titles = vm.Rows.Select(r => r.Title).ToList();
        Assert.Equal([HomeViewModel.NewInGames, HomeViewModel.OutThisWeekRow, HomeViewModel.AppsRow], titles);
        var row = vm.Rows.Single(r => r.IsWishlist);
        Assert.Equal(["Hela", "ILL"], row.Wishlist.Select(p => p.Game.Name));
        Assert.Empty(row.Games);
    }

    [Fact]
    public void A_kids_profile_never_sees_the_store()
    {
        var kids = new ProfileScope(new UserProfile { Id = "k", Name = "Sam", Kids = true }, new ProfileData(), allowUnrated: false);
        var vm = new HomeViewModel(State(Steam("1", "A")), TimeZoneInfo.Utc, profile: () => kids, outThisWeek: () => [Pick("10", "Hela")]);
        Assert.DoesNotContain(HomeViewModel.OutThisWeekRow, vm.Rows.Select(r => r.Title));
    }

    // ---- the reader ----

    private sealed class FakeSteam
    {
        public int Reads;
        public List<string> Downloads = [];
        public SteamWishlistResult Answer = new([], true, "none", Answered: true);

        public Task<SteamWishlistResult> Read(string id, CancellationToken ct) { Reads++; return Task.FromResult(Answer); }

        public Task<bool> Download(string url, string file, CancellationToken ct)
        {
            Downloads.Add(url);
            File.WriteAllBytes(file, [1, 2, 3]);
            return Task.FromResult(true);
        }
    }

    private HomeWishlist Make(FakeSteam steam, FakeFileSystem files, Func<DateTime> now, string? id = Id, List<string>? opened = null) =>
        new(() => id, steam.Read, new SteamWishlistCache(files, @"C:\data\wishlist.json"), steam.Download, _dir, now, t => t,
            a => a(), uri => opened?.Add(uri), Serilog.Core.Logger.None);

    private static WishlistGame Game(string id, string name, DateTime release, string? wide = null) =>
        new(id, name, release, true, true, null, wide);

    [Fact]
    public async Task A_picture_that_came_on_a_later_look_is_shown()
    {
        var steam = new FakeSteam { Answer = new([Game("10", "Hela", Friday.Date, "https://shared.akamai.steamstatic.com/a.jpg")], true, "1 read", Answered: true) };
        bool down = true;
        var wishlist = new HomeWishlist(() => Id, steam.Read, new SteamWishlistCache(new FakeFileSystem(), @"C:\data\wishlist.json"),
            (u, f, ct) => down ? Task.FromResult(false) : steam.Download(u, f, ct), _dir, () => Friday, t => t, a => a(), _ => { }, Serilog.Core.Logger.None);
        int changed = 0;
        wishlist.Changed += () => changed++;
        await wishlist.RefreshAsync();
        Assert.Equal(1, changed);
        down = false;
        await wishlist.RefreshAsync();
        Assert.Equal(2, changed); // Home builds the row again, now with its picture
        await wishlist.RefreshAsync();
        Assert.Equal(2, changed);
    }

    [Fact]
    public async Task Steam_is_asked_once_in_six_hours_and_pictures_only_for_the_row()
    {
        var steam = new FakeSteam
        {
            Answer = new([Game("10", "Hela", Friday.Date, "https://shared.akamai.steamstatic.com/a.jpg"),
                          Game("20", "ILL", Friday.Date.AddYears(1), "https://shared.akamai.steamstatic.com/b.jpg")], true, "2 read", Answered: true),
        };
        var files = new FakeFileSystem();
        var now = Friday;
        var wishlist = Make(steam, files, () => now);
        int changed = 0;
        wishlist.Changed += () => changed++;

        await wishlist.RefreshAsync();
        Assert.Equal(1, steam.Reads);
        Assert.Equal(["Hela"], wishlist.Picks.Select(p => p.Game.Name));
        Assert.Equal(["https://shared.akamai.steamstatic.com/a.jpg"], steam.Downloads); // ILL is a year off: no picture fetched
        Assert.NotNull(wishlist.ArtFor("10"));
        Assert.Equal(1, changed);

        now = Friday.AddHours(5);
        await wishlist.RefreshAsync();
        Assert.Equal(1, steam.Reads);                  // the kept copy is fresh
        Assert.Single(steam.Downloads);                // the picture is already here
        Assert.Equal(1, changed);                      // nothing changed: Home is not built again

        now = Friday.AddHours(6);
        await wishlist.RefreshAsync();
        Assert.Equal(2, steam.Reads);
    }

    [Fact]
    public async Task A_failed_read_keeps_the_last_answer()
    {
        var files = new FakeFileSystem();
        new SteamWishlistCache(files, @"C:\data\wishlist.json").Save(Id, [Game("10", "Hela", Friday.Date)], Friday.AddDays(-1));
        var steam = new FakeSteam { Answer = new([], true, "Steam could not be reached") }; // not Answered
        var wishlist = Make(steam, files, () => Friday);
        await wishlist.RefreshAsync();
        Assert.Equal(1, steam.Reads);
        Assert.Equal(["Hela"], wishlist.Picks.Select(p => p.Game.Name));
    }

    [Fact]
    public async Task No_steam_account_means_no_row_and_no_call()
    {
        var steam = new FakeSteam();
        var wishlist = Make(steam, new FakeFileSystem(), () => Friday, id: null);
        await wishlist.RefreshAsync();
        Assert.Equal(0, steam.Reads);
        Assert.Empty(wishlist.Picks);
        Assert.Equal(0, wishlist.Version);
    }

    [Fact]
    public void A_tile_says_where_to_find_the_game_and_opens_nothing_on_the_tv()
    {
        var notices = new List<string>();
        Make(new FakeSteam(), new FakeFileSystem(), () => Friday, opened: notices).Open(Pick("3161310", "Hela"));
        Assert.Equal(["Hela is on your Steam wishlist. Open it in Steam on the desk."], notices);
        Assert.Equal("Out today · On your Steam wishlist", HomePage.WishlistDetails(Pick("1", "Hela")));
    }

    [Fact]
    public void The_row_is_looked_at_hourly_and_just_after_local_midnight()
    {
        Assert.Equal(TimeSpan.FromHours(1), HomeWishlist.NextLook(new DateTime(2026, 11, 20, 21, 0, 0)));
        Assert.Equal(TimeSpan.FromMinutes(20) + TimeSpan.FromSeconds(5), HomeWishlist.NextLook(new DateTime(2026, 11, 20, 23, 40, 0)));
        Assert.Equal(TimeSpan.FromHours(1), HomeWishlist.NextLook(new DateTime(2026, 11, 21, 0, 0, 5))); // just after: an hour again
    }

    [Fact]
    public async Task Only_steams_own_picture_host_is_downloaded_from()
    {
        using var http = new HttpClient(new Couch.Tests.Library.RecordedHttp());
        string file = Path.Combine(_dir, "x.jpg");
        Assert.False(await HomeWishlist.DownloadAsync(http, "http://shared.akamai.steamstatic.com/a.jpg", file, default)); // not https
        Assert.False(await HomeWishlist.DownloadAsync(http, "https://example.com/a.jpg", file, default));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_new_day_changes_the_words_and_tells_home()
    {
        // Out already (a game Steam still calls "coming soon" after its day counts as delayed, not this week's).
        var steam = new FakeSteam { Answer = new([new WishlistGame("10", "Hela", Friday.Date, false, true)], true, "1 read", Answered: true) };
        var now = Friday;
        var wishlist = Make(steam, new FakeFileSystem(), () => now);
        await wishlist.RefreshAsync();
        Assert.Equal("Out today", wishlist.Picks.Single().When);
        int changed = 0;
        wishlist.Changed += () => changed++;
        now = Friday.AddDays(1);
        await wishlist.RefreshAsync();
        Assert.Equal("Out since yesterday", wishlist.Picks.Single().When);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Home_shows_the_row_with_its_words_and_drops_it_when_nothing_is_due() => Headless.Run(() =>
    {
        var steam = new FakeSteam { Answer = new([Game("10", "Hela", Friday.Date)], true, "1 read", Answered: true) };
        var now = Friday;
        var wishlist = new HomeWishlist(() => Id, steam.Read, null, steam.Download, _dir, () => now, t => t,
            a => Dispatcher.UIThread.Post(a), _ => { }, Serilog.Core.Logger.None);
        var ctx = new GamesContext { Library = State(Steam("1", "A")), Wishlist = wishlist };
        using var ui = new ShellUi();
        var page = ui.Show(new HomePage(ctx), ShellRoutes.Home);
        CouchMediaTile? Tile() => page.GetVisualDescendants().OfType<CouchMediaTile>().FirstOrDefault(t => t.Tag as string == "wish|10");
        Assert.Null(Tile()); // nothing read yet: no row, and Home was built without waiting for it

        Await(wishlist.RefreshAsync());
        var tile = Tile();
        Assert.NotNull(tile);
        Assert.Equal("Hela", tile.Title);
        Assert.Equal("Out today", tile.Subtitle);

        now = Friday.AddDays(8); // a week on: nothing due
        Await(wishlist.RefreshAsync());
        Assert.Null(Tile());
    });

    private static void Await(Task t)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!t.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(2);
        }
        Assert.True(t.IsCompleted);
        Dispatcher.UIThread.RunJobs();
        Headless.Settle();
    }
}
