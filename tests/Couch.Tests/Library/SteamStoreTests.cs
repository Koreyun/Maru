using System.Net;
using Couch.Library.Games;
using Couch.Library.Metadata;

namespace Couch.Tests.Library;

public sealed class SteamStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();
    private readonly List<TimeSpan> _waits = [];
    private DateTime _now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string Sample(string file) => Samples.Text(@"SteamStore\" + file);

    private SteamStoreClient Client(RecordedHttp http) => new(new HttpClient(http), new SteamStoreCache(_dir, () => _now), _log.Logger,
        delay: (t, _) => { _waits.Add(t); _now += t; return Task.CompletedTask; }, utcNow: () => _now);

    private static Game Folder(string name) => new() { Id = "folder:" + name, Store = GameStore.Folder, StoreId = name, Name = name };

    [Fact]
    public void Details_give_genres_images_and_the_release_date()
    {
        var d = SteamStoreClient.ParseDetails("2215200", Sample("appdetails_2215200.json"))!;
        Assert.Equal("LEGO® Batman™: Legacy of the Dark Knight", d.Name);
        Assert.Equal(["Action", "Adventure", "Party"], d.Genres); // Free To Play is pricing, not a genre
        Assert.Equal("29 May, 2026", d.ReleaseDate);
        Assert.EndsWith("/2215200/header.jpg?t=1", d.HeaderImage);
        Assert.Equal(SteamStore.Cdn + "2215200/library_600x900_2x.jpg", d.Artwork.Cover);
        Assert.Equal(SteamStore.Cdn + "2215200/library_hero.jpg", d.Artwork.Hero);
        Assert.Null(SteamStoreClient.ParseDetails("12345", Sample("appdetails_missing.json")));
        Assert.Null(SteamStoreClient.ParseDetails("1", "not json"));
    }

    [Theory]
    [InlineData("LEGO Batman - Legacy of the Dark Knight", "LEGO® Batman™: Legacy of the Dark Knight")]
    [InlineData("Sackboy - A Big Adventure", "Sackboy™: A Big Adventure")]
    [InlineData("Overcooked! All You Can Eat", "Overcooked! All You Can Eat")]
    [InlineData("Pokemon & Friends", "Pokémon and Friends")]
    public void Folder_names_and_store_titles_fold_alike(string folder, string store)
    {
        Assert.Equal(SteamStore.Normalize(store), SteamStore.Normalize(folder));
    }

    [Fact]
    public void Only_a_clear_match_is_accepted()
    {
        var hits = SteamStoreClient.ParseSearch(Sample("storesearch_lego.json"));
        Assert.Equal(2, hits.Count); // the bundle ("sub") is not an app
        Assert.Equal("2215200", SteamStoreMetadata.Choose("LEGO Batman - Legacy of the Dark Knight", hits).Hit?.AppId);
        // A sequel's name is close but not the same game.
        var none = SteamStoreMetadata.Choose("LEGO Batman", hits);
        Assert.Null(none.Hit);
        Assert.Contains("no clear match", none.Reason);
        // A typo is close enough when nothing else is near.
        Assert.Equal("2215200", SteamStoreMetadata.Choose("LEGO Batman Legacy of the Dark Knigth", hits).Hit?.AppId);
        Assert.Null(SteamStoreMetadata.Choose("Anything", []).Hit);
    }

    [Fact]
    public async Task A_folder_game_is_matched_by_name_and_gets_genres_and_artwork()
    {
        var http = new RecordedHttp()
            .On("storesearch/?term=LEGO Batman - Legacy", Sample("storesearch_empty.json"))
            .On("storesearch/?term=lego batman legacy", Sample("storesearch_lego.json"))
            .On("appdetails?appids=2215200", Sample("appdetails_2215200.json"));
        var meta = new SteamStoreMetadata(Client(http), _log.Logger);
        var game = await meta.EnrichAsync(Folder("LEGO Batman - Legacy of the Dark Knight"));
        Assert.Equal(["Action", "Adventure", "Party"], game.Genres);
        Assert.Equal(SteamStore.Cdn + "2215200/library_600x900_2x.jpg", game.Artwork.Cover);
        Assert.True(_log.Any("matched app 2215200"));
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Steam_games_use_their_own_app_id_without_a_search()
    {
        var http = new RecordedHttp().On("appdetails?appids=2215200", Sample("appdetails_2215200.json"));
        var steam = new Game { Id = "steam:2215200", Store = GameStore.Steam, StoreId = "2215200", Name = "Whatever", Genres = ["RPG"] };
        var game = await new SteamStoreMetadata(Client(http), _log.Logger).EnrichAsync(steam);
        Assert.Equal(["RPG"], game.Genres); // the library's own genres are kept
        Assert.NotNull(game.Artwork.Hero);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.ToString().Contains("storesearch"));
    }

    [Fact]
    public async Task Answers_are_cached_on_disk_and_requests_are_a_second_apart()
    {
        var http = new RecordedHttp().On("appdetails", Sample("appdetails_missing.json"));
        var client = Client(http);
        await client.DetailsAsync("1");
        await client.DetailsAsync("2");
        await client.DetailsAsync("1");
        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(2, client.NetworkRequests);
        Assert.Contains(TimeSpan.FromSeconds(1), _waits);
        Assert.Equal(2, Directory.GetFiles(_dir, "*.json").Length);

        // A month later the cached answers are stale and asked again.
        _now = _now.AddDays(31);
        await Client(http).DetailsAsync("1");
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Too_many_requests_backs_off_with_a_doubling_wait_then_gives_up()
    {
        var http = new RecordedHttp().On("appdetails", "{}", HttpStatusCode.TooManyRequests);
        var client = Client(http);
        Assert.Null(await client.DetailsAsync("1"));
        Assert.Equal(4, http.Requests.Count); // the first try and three more
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)], _waits.Where(w => w >= TimeSpan.FromSeconds(5)));
        Assert.Empty(Directory.Exists(_dir) ? Directory.GetFiles(_dir) : []);
    }

    [Fact]
    public void The_setting_is_on_by_default_and_reaches_the_scan_options()
    {
        Assert.True(new Couch.Core.Settings.CouchSettings().UseSteamStoreMetadata);
        Assert.False(Couch.Library.LibraryScanOptions.From(new Couch.Core.Settings.CouchSettings { UseSteamStoreMetadata = false }).UseSteamStoreMetadata);
    }
}
