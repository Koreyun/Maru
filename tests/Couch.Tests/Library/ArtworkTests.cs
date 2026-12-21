using Couch.Library.Artwork;
using Couch.Library.Games;
using Microsoft.Extensions.Configuration;

namespace Couch.Tests.Library;

public class ArtworkTests
{
    private const string Steam = @"C:\Program Files (x86)\Steam";
    private const string Cache = Steam + @"\appcache\librarycache";
    private readonly LogLines _log = new();

    private static Game SteamGame(string id = "431960") => new()
    {
        Id = "steam:" + id, Store = GameStore.Steam, StoreId = id, Name = "Wallpaper Engine",
    };

    private static Game GogGame() => new() { Id = "gog:1", Store = GameStore.Gog, StoreId = "1", Name = "Baldur's Gate 3" };

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void Reads_the_current_per_app_library_cache_layout()
    {
        var files = new FakeLibraryFiles()
            .Add(Cache + @"\431960\72edaed9d748c6cf7397ffb1c83f0b837b9ebd9d.jpg")
            .Add(Cache + @"\431960\header.jpg")
            .Add(Cache + @"\431960\library_600x900.jpg")
            .Add(Cache + @"\431960\library_hero.jpg")
            .Add(Cache + @"\431960\library_hero_blur.jpg")
            .Add(Cache + @"\431960\logo.png");
        var art = new SteamLocalArtwork(files, Steam).Find("431960")!;
        Assert.Equal(Cache + @"\431960\library_600x900.jpg", art.Cover);
        Assert.Equal(Cache + @"\431960\library_hero.jpg", art.Hero);
        Assert.Equal(Cache + @"\431960\logo.png", art.Logo);
        Assert.Equal(Cache + @"\431960\header.jpg", art.Header);
        Assert.Equal(Cache + @"\431960\72edaed9d748c6cf7397ffb1c83f0b837b9ebd9d.jpg", art.Icon);
    }

    [Fact]
    public void Reads_images_kept_in_a_hash_sub_folder_and_the_old_flat_layout()
    {
        var files = new FakeLibraryFiles()
            .Add(Cache + @"\10\3a7b0c\library_600x900.jpg")
            .Add(Cache + @"\20_library_600x900.jpg")
            .Add(Cache + @"\20_library_hero.jpg")
            .Add(Cache + @"\20_logo.png");
        Assert.Equal(Cache + @"\10\3a7b0c\library_600x900.jpg", new SteamLocalArtwork(files, Steam).Find("10")!.Cover);
        var old = new SteamLocalArtwork(files, Steam).Find("20")!;
        Assert.True(old.IsComplete);
        Assert.Null(new SteamLocalArtwork(files, Steam).Find("30"));
    }

    [Fact]
    public async Task Local_images_come_first_and_online_ones_only_fill_the_gaps()
    {
        var files = new FakeLibraryFiles().Add(Cache + @"\431960\library_600x900.jpg");
        var http = new RecordedHttp()
            .On("/grids/", Samples.Text(@"Artwork\steamgriddb-grids.json"))
            .On("/heroes/", Samples.Text(@"Artwork\steamgriddb-heroes.json"))
            .On("/logos/", Samples.Text(@"Artwork\steamgriddb-empty.json"));
        var online = new SteamGridDbArtwork(new HttpClient(http), Config((SteamGridDbArtwork.KeySetting, "sample-key")));
        // Given online first: the resolver still asks the local one first.
        var resolver = new ArtworkResolver([online, new SteamLocalArtwork(files, Steam)], new ArtworkOptions(), _log.Logger);

        var art = await resolver.ResolveAsync(SteamGame());

        Assert.Equal(Cache + @"\431960\library_600x900.jpg", art.Cover);
        Assert.Equal("https://cdn2.steamgriddb.com/hero/sample-hero.png", art.Hero);
        Assert.Null(art.Logo);
        // The cover was already there, so no grid request was made.
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.AbsolutePath.Contains("/grids/"));
        Assert.Contains(http.Requests, r => r.RequestUri!.ToString() == "https://www.steamgriddb.com/api/v2/heroes/steam/431960");
        Assert.All(http.Requests, r => Assert.Equal("Bearer sample-key", r.Headers.Authorization!.ToString()));
    }

    [Fact]
    public async Task Without_keys_the_online_providers_make_no_network_call()
    {
        var http = new RecordedHttp();
        var providers = new IArtworkProvider[]
        {
            new SteamGridDbArtwork(new HttpClient(http), Config()),
            new IgdbArtwork(new HttpClient(http), Config((IgdbArtwork.ClientIdSetting, "only-half"))),
        };
        Assert.All(providers, p => Assert.False(p.IsAvailable));
        var art = await new ArtworkResolver(providers, new ArtworkOptions(), _log.Logger).ResolveAsync(GogGame());
        Assert.True(art.IsEmpty);
        Assert.Empty(http.Requests);
        Assert.True(_log.Any("SteamGridDB is not available"));
    }

    [Fact]
    public async Task Online_artwork_can_be_switched_off()
    {
        var http = new RecordedHttp().On("/", Samples.Text(@"Artwork\steamgriddb-grids.json"));
        var online = new SteamGridDbArtwork(new HttpClient(http), Config((SteamGridDbArtwork.KeySetting, "k")));
        var art = await new ArtworkResolver([online], new ArtworkOptions { UseOnlineArtwork = false }, _log.Logger).ResolveAsync(SteamGame());
        Assert.True(art.IsEmpty);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SteamGridDB_finds_other_stores_games_by_name()
    {
        var http = new RecordedHttp()
            .On("/search/autocomplete/", Samples.Text(@"Artwork\steamgriddb-search.json"))
            .On("/grids/game/5248403", Samples.Text(@"Artwork\steamgriddb-grids.json"));
        var art = await new SteamGridDbArtwork(new HttpClient(http), Config((SteamGridDbArtwork.KeySetting, "k"))).FindAsync(GogGame());
        Assert.Equal("https://cdn2.steamgriddb.com/grid/sample-cover.png", art!.Cover);
        Assert.Null(art.Hero); // 404 from the recorded handler
        Assert.Contains("/search/autocomplete/Baldur", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Contains("Gate%203", http.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task A_failing_provider_is_logged_and_skipped()
    {
        var resolver = new ArtworkResolver([new Throwing()], new ArtworkOptions(), _log.Logger);
        Assert.True((await resolver.ResolveAsync(GogGame())).IsEmpty);
        Assert.True(_log.Any("artwork: broken failed for Baldur's Gate 3: no network"));
    }

    [Fact]
    public async Task IGDB_signs_in_once_and_returns_cover_and_artwork()
    {
        var http = new RecordedHttp()
            .On("id.twitch.tv", Samples.Text(@"Artwork\igdb-token.json"))
            .On("api.igdb.com/v4/games", Samples.Text(@"Artwork\igdb-games.json"));
        var igdb = new IgdbArtwork(new HttpClient(http), Config((IgdbArtwork.ClientIdSetting, "id"), (IgdbArtwork.ClientSecretSetting, "secret")));
        Assert.True(igdb.IsAvailable);

        var art = await igdb.FindAsync(GogGame());
        await igdb.FindAsync(GogGame());

        Assert.Equal("https://images.igdb.com/igdb/image/upload/t_cover_big/co1xyz.jpg", art!.Cover);
        Assert.Equal("https://images.igdb.com/igdb/image/upload/t_1080p/ar1abc.jpg", art.Hero);
        Assert.Single(http.Requests, r => r.RequestUri!.Host == "id.twitch.tv");
        var search = http.Requests.First(r => r.RequestUri!.Host == "api.igdb.com");
        Assert.Equal("id", search.Headers.GetValues("Client-ID").Single());
        Assert.Contains(http.Bodies, b => b.StartsWith("search \"Baldur's Gate 3\";", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_cache_downloads_online_images_and_keeps_local_ones()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var http = new RecordedHttp().On("cdn2.steamgriddb.com/hero", "PNGDATA");
            var cache = new ArtworkCache(new HttpClient(http), dir);
            var art = await cache.StoreAsync(GogGame(), new GameArtwork(
                Cover: @"C:\local\cover.jpg",
                Hero: "https://cdn2.steamgriddb.com/hero/sample-hero.png",
                Logo: "https://cdn2.steamgriddb.com/logo/missing.png"));
            Assert.Equal(@"C:\local\cover.jpg", art.Cover);
            Assert.Equal(Path.Combine(dir, "gog_1", "hero.png"), art.Hero);
            Assert.Equal("PNGDATA", File.ReadAllText(art.Hero!));
            Assert.Null(art.Logo); // 404
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task A_picture_that_cannot_be_written_is_left_empty_and_the_rest_still_come()
    {
        // Bug hunt 2026-11-17: an IOException (the file in use, a full disk) escaped and ended the
        // whole online look.
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var http = new RecordedHttp().On("cdn2.steamgriddb.com/hero", "PNGDATA").On("cdn2.steamgriddb.com/logo", "LOGO");
            var cache = new ArtworkCache(new HttpClient(http), dir);
            string folder = Path.Combine(dir, "gog_1");
            Directory.CreateDirectory(folder);
            using (var locked = new FileStream(Path.Combine(folder, "hero.png"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                var art = await cache.StoreAsync(GogGame(), new GameArtwork(
                    Hero: "https://cdn2.steamgriddb.com/hero/sample-hero.png",
                    Logo: "https://cdn2.steamgriddb.com/logo/sample-logo.png"));
                Assert.Null(art.Hero);
                Assert.Equal(Path.Combine(folder, "logo.png"), art.Logo);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class Throwing : IArtworkProvider
    {
        public string Name => "broken";
        public bool IsLocal => false;
        public bool IsAvailable => true;
        public Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default) => throw new HttpRequestException("no network");
    }
}
