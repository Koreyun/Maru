using System.Net;
using Couch.Core.Secrets;
using Couch.Library;
using Couch.Library.Artwork;
using Couch.Library.Enrichment;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Metadata;
using Couch.Tests.Settings;
using Microsoft.Extensions.Configuration;

namespace Couch.Tests.Library;

/// <summary>
/// The online look after a scan (LibraryEnricher): provider order, only what is missing, keys
/// from the key store, rate limits and caching, offline, and never a key in the log. Every
/// provider talks to a fake HTTP handler; nothing here touches the network.
/// </summary>
public sealed class EnrichmentTests : IDisposable
{
    private const string SgdbKey = "sgdb-SECRET-4f1a9c";
    private const string IgdbId = "igdb-ID-77aa21";
    private const string IgdbSecret = "igdb-SECRET-9b3e55";
    private const string Lego = "LEGO Batman - Legacy of the Dark Knight";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();
    private readonly List<TimeSpan> _waits = [];
    private DateTime _now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
    private readonly MemoryKeys _keys = new();

    public EnrichmentTests()
    {
        _keys.Set(ApiKeyNames.SteamGridDb, SgdbKey);
        _keys.Set(ApiKeyNames.IgdbClientId, IgdbId);
        _keys.Set(ApiKeyNames.IgdbClientSecret, IgdbSecret);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private Task FakeDelay(TimeSpan t, CancellationToken _)
    {
        _waits.Add(t);
        _now += t;
        return Task.CompletedTask;
    }

    private sealed record Parts(LibraryEnricher Enricher, SteamStoreClient Steam, SteamGridDbArtwork Sgdb, IgdbArtwork Igdb, ArtworkChoices Choices);

    /// <summary>The production set-up (OnlineDetails.Create) with fake waits and a fake clock.</summary>
    private Parts Build(HttpMessageHandler handler, OnlineKeys? keys = null, bool online = true, bool images = true,
        EnrichOptions? options = null, Func<Func<TimeSpan>>? stopwatch = null)
    {
        keys ??= new OnlineKeys(_keys);
        var http = new HttpClient(handler);
        SteamStoreCache Cache(string name, TimeSpan age) => new(Path.Combine(_dir, "cache", name), () => _now) { MaxAge = age };
        var steamClient = new SteamStoreClient(http, Cache("steamstore", TimeSpan.FromDays(30)), _log.Logger, FakeDelay, () => _now);
        var steam = new SteamStoreMetadata(steamClient, _log.Logger);
        var sgdb = new SteamGridDbArtwork(new PoliteHttp(http, "steamgriddb", _log.Logger, Cache("steamgriddb", OnlineDetails.AnswerMaxAge), FakeDelay, () => _now)
            { MinInterval = OnlineDetails.SteamGridDbInterval }, keys, _log.Logger);
        var igdb = new IgdbArtwork(new PoliteHttp(http, "igdb", _log.Logger, Cache("igdb", OnlineDetails.AnswerMaxAge), FakeDelay, () => _now)
            { MinInterval = OnlineDetails.IgdbInterval }, new PoliteHttp(http, "twitch sign-in", _log.Logger, null, FakeDelay, () => _now), keys, _log.Logger, () => _now);
        var cache = images ? new ArtworkCache(http, Path.Combine(_dir, "artwork")) : null;
        var enricher = new LibraryEnricher(steam, steamClient, sgdb, igdb, cache, options ?? new EnrichOptions(), _log.Logger, () => online, stopwatch);
        return new Parts(enricher, steamClient, sgdb, igdb, new ArtworkChoices([new SteamStoreArtwork(steam), sgdb, igdb], _log.Logger));
    }

    private static Game Folder(string name, GameArtwork? art = null) =>
        new() { Id = "folder:" + name, Store = GameStore.Folder, StoreId = name, Name = name, Artwork = art ?? GameArtwork.None };

    private static LibraryScanResult Scan(params Game[] games) =>
        new([new ImportResult(GameStore.Folder, true, games, [], [])]);

    private static string Store(string file) => Samples.Text(@"SteamStore\" + file);

    private const string SgdbSearch = """{"success":true,"data":[{"id":77,"name":"LEGO Batman: Legacy of the Dark Knight"},{"id":78,"name":"LEGO Batman 2"}]}""";
    private const string SgdbLogos = """{"success":true,"data":[{"id":3,"url":"https://cdn2.steamgriddb.com/logo/lego.png","width":800,"height":300}]}""";
    private const string Token = """{"access_token":"tok-1","expires_in":5000000}""";

    private const string IgdbLego = """
        [{"id":5001,"name":"LEGO Batman: Legacy of the Dark Knight","summary":"IGDB's own summary.","first_release_date":1780012800,
          "cover":{"image_id":"colego"},"artworks":[{"image_id":"arlego"}],
          "genres":[{"name":"Adventure"}],
          "involved_companies":[{"developer":true,"publisher":false,"company":{"name":"TT Games"}},
                                {"developer":false,"publisher":true,"company":{"name":"Warner Bros. Games"}}],
          "age_ratings":[{"organization":{"name":"ESRB"},"rating_category":{"rating":"E10+"}},
                         {"organization":{"name":"PEGI"},"rating_category":{"rating":"Seven"}}]},
         {"id":5002,"name":"LEGO Batman 2: DC Super Heroes"}]
        """;

    /// <summary>The Steam store matches LEGO Batman; its logo cannot be fetched; SteamGridDB and IGDB answer.</summary>
    private static RecordedHttp LegoWorld() => new RecordedHttp()
        .On("storesearch/?term=LEGO Batman - Legacy", Store("storesearch_empty.json"))
        .On("storesearch/?term=lego batman legacy", Store("storesearch_lego.json"))
        .On("appdetails?appids=2215200", Store("appdetails_2215200.json"))
        .On("/2215200/logo.png", "", HttpStatusCode.NotFound)
        .On("steamstatic.com", "IMG")
        .On("search/autocomplete/", SgdbSearch)
        .On("logos/game/77", SgdbLogos)
        .On("cdn2.steamgriddb.com", "IMG")
        .On("id.twitch.tv", Token)
        .On("api.igdb.com/v4/games", IgdbLego)
        .On("images.igdb.com", "IMG");

    private static int First(RecordedHttp http, string host) => http.Requests.FindIndex(r => r.RequestUri!.ToString().Contains(host, StringComparison.Ordinal));

    [Fact]
    public async Task Steam_store_then_SteamGridDB_then_IGDB_each_only_for_what_is_missing()
    {
        var http = LegoWorld();
        var result = await Build(http).Enricher.EnrichAsync(Scan(Folder(Lego)), saved: null);
        var g = result.Scan.Games.Single();

        // The Steam store's cover and hero (downloaded), its synopsis and genres.
        Assert.Equal(Path.Combine(_dir, "artwork", "folder_" + Lego, "cover.jpg"), g.Artwork.Cover);
        Assert.Equal(Path.Combine(_dir, "artwork", "folder_" + Lego, "hero.jpg"), g.Artwork.Hero);
        Assert.Equal("A sample description.", g.Info.Description);
        Assert.Equal(["Action", "Adventure", "Party"], g.Genres);
        // Steam's logo could not be fetched, so SteamGridDB was asked for the logo only.
        Assert.Equal(Path.Combine(_dir, "artwork", "folder_" + Lego, "logo.png"), g.Artwork.Logo);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.AbsolutePath.Contains("/grids/") || r.RequestUri!.AbsolutePath.Contains("/heroes/"));
        // IGDB filled what was still missing (rating, developer) and never replaced Steam's synopsis.
        Assert.Equal("PEGI 7", g.Info.AgeRating?.Badge);
        Assert.Equal("TT Games", g.Info.Developer);
        Assert.Equal("Warner Bros. Games", g.Info.Publisher);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.Host == "images.igdb.com"); // cover and hero were there
        // In that order.
        Assert.True(First(http, "store.steampowered.com") < First(http, "steamgriddb.com/api"));
        Assert.True(First(http, "steamgriddb.com/api") < First(http, "api.igdb.com"));

        var report = result.Games.Single();
        Assert.Equal("Steam store", report.Found["cover"]);
        Assert.Equal("SteamGridDB", report.Found["logo"]);
        Assert.Equal("IGDB", report.Found["age rating"]);
        Assert.Equal("Steam store", report.Found["synopsis"]);
        Assert.True(_log.Any("library: online details: LEGO Batman - Legacy of the Dark Knight: cover (Steam store)"));
    }

    [Fact]
    public async Task A_game_that_lacks_nothing_makes_no_request()
    {
        var http = LegoWorld();
        var full = Folder(Lego, new GameArtwork(@"C:\a\c.jpg", @"C:\a\h.jpg", @"C:\a\l.png")) with
        {
            Genres = ["Action"],
            Info = new GameInfo { Description = "Mine.", AgeRating = new Couch.Core.Browse.AgeRating("PEGI", "7") },
        };
        var result = await Build(http).Enricher.EnrichAsync(Scan(full), saved: null);
        Assert.Empty(http.Requests);
        Assert.Equal(1, result.Complete);
        Assert.Equal(full, result.Scan.Games.Single());
    }

    [Fact]
    public async Task Art_the_person_chose_is_never_replaced_and_the_saved_library_comes_first()
    {
        var http = LegoWorld();
        var scanned = Folder(Lego);
        // Saved: the person's own cover and hero (P4's picker or an earlier download), and details.
        var saved = scanned with
        {
            Artwork = new GameArtwork(Cover: @"D:\Mine\lego-cover.png", Hero: @"D:\Mine\lego-hero.png"),
            Genres = ["Action"],
            Info = new GameInfo { Description = "My words.", AgeRating = new Couch.Core.Browse.AgeRating("PEGI", "12") },
        };
        var result = await Build(http).Enricher.EnrichAsync(Scan(scanned), id => id == saved.Id ? saved : null);
        var g = result.Scan.Games.Single();
        Assert.Equal(@"D:\Mine\lego-cover.png", g.Artwork.Cover);
        Assert.Equal(@"D:\Mine\lego-hero.png", g.Artwork.Hero);
        Assert.Equal("My words.", g.Info.Description);
        Assert.Equal("PEGI 12", g.Info.AgeRating?.Badge);
        Assert.NotNull(g.Artwork.Logo); // only the missing logo was filled
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.AbsolutePath.Contains("/grids/") || r.RequestUri!.AbsolutePath.Contains("/heroes/"));
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.Host == "api.igdb.com"); // nothing IGDB gives was missing
    }

    [Fact]
    public async Task A_second_run_is_answered_from_the_cache_without_a_request_or_a_sign_in()
    {
        var first = LegoWorld();
        await Build(first, images: false).Enricher.EnrichAsync(Scan(Folder(Lego)), saved: null);
        Assert.Contains(first.Requests, r => r.RequestUri!.Host == "id.twitch.tv");

        var second = LegoWorld();
        var parts = Build(second, images: false);
        var result = await parts.Enricher.EnrichAsync(Scan(Folder(Lego)), saved: null);
        Assert.Empty(second.Requests);
        Assert.Equal(0, parts.Steam.NetworkRequests + parts.Sgdb.Http.NetworkRequests + parts.Igdb.Http.NetworkRequests);
        Assert.Equal("PEGI 7", result.Scan.Games.Single().Info.AgeRating?.Badge);

        // A week later SteamGridDB's and IGDB's answers are asked again (new art appears there); the store's are kept a month.
        _now = _now.AddDays(8);
        var third = LegoWorld();
        await Build(third, images: false).Enricher.EnrichAsync(Scan(Folder(Lego)), saved: null);
        Assert.Contains(third.Requests, r => r.RequestUri!.Host == "api.igdb.com");
        Assert.DoesNotContain(third.Requests, r => r.RequestUri!.Host == "store.steampowered.com");
    }

    [Fact]
    public async Task Requests_are_spaced_and_429_waits_with_a_doubling_delay()
    {
        var http = new SequenceHttp(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var polite = new PoliteHttp(new HttpClient(http), "steamgriddb", _log.Logger, null, FakeDelay, () => _now) { MinInterval = TimeSpan.FromMilliseconds(250) };
        var answer = await polite.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Get, "https://x.test/a")), "a", "a", default);
        Assert.True(answer.Ok);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], _waits.Where(w => w >= TimeSpan.FromSeconds(1)));
        Assert.True(_log.Any("steamgriddb: asked to slow down (429); waiting 2 s"));

        _waits.Clear();
        await polite.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Get, "https://x.test/b")), "b", "b", default);
        Assert.Equal([TimeSpan.FromMilliseconds(250)], _waits); // no faster than one request per interval
    }

    [Fact]
    public async Task A_service_that_keeps_saying_429_is_left_alone_for_the_rest_of_the_run()
    {
        var http = new RecordedHttp().On("/", "{}", HttpStatusCode.TooManyRequests);
        var polite = new PoliteHttp(new HttpClient(http), "igdb", _log.Logger, null, FakeDelay, () => _now);
        var answer = await polite.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Get, "https://x.test/a")), "a", "a", default);
        Assert.Equal(OnlineOutcome.Unreachable, answer.Outcome);
        Assert.Equal(4, http.Requests.Count);
        await polite.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Get, "https://x.test/b")), "b", "b", default);
        Assert.Equal(4, http.Requests.Count);
        polite.StartRun();
        await polite.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Get, "https://x.test/b")), "b", "b", default);
        Assert.Equal(8, http.Requests.Count);
    }

    [Fact]
    public async Task Offline_nothing_is_asked_and_the_scan_is_kept_quietly()
    {
        var http = LegoWorld();
        var result = await Build(http, online: false).Enricher.EnrichAsync(Scan(Folder(Lego), Folder("Fortnite")), saved: null);
        Assert.Empty(http.Requests);
        Assert.True(result.Offline);
        Assert.Equal(2, result.Scan.Games.Count);
        Assert.Single(_log.Lines, l => l.Contains("offline; nothing asked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_network_mid_run_asks_each_service_once_and_nothing_after_it()
    {
        var http = new FailingHttp();
        var result = await Build(http).Enricher.EnrichAsync(Scan(Folder(Lego), Folder("Fortnite"), Folder("REANIMAL")), saved: null);
        Assert.True(result.Unreachable);
        // The first Steam store search, one to SteamGridDB, one Twitch sign-in: each service finds out for itself.
        Assert.Equal(3, http.Requests.Select(r => r.RequestUri!.Host).Distinct().Count());
        Assert.Equal(3, http.Requests.Count);
        Assert.Equal(3, result.Scan.Games.Count);
        Assert.Single(_log.Lines, l => l.Contains("could not be reached", StringComparison.Ordinal) && l.StartsWith("steam store:", StringComparison.Ordinal));
    }

    /// <summary>The Steam store knows every game by app id; SteamGridDB refuses the key, or is not there at all.</summary>
    private sealed class OneServiceOut(bool unreachable) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            Requests.Add(url);
            if (url.Contains("steamgriddb")) return unreachable ? throw new HttpRequestException("No such host is known.") : Answer(HttpStatusCode.Unauthorized, "{}");
            if (url.Contains("twitch.tv")) return Answer(HttpStatusCode.Forbidden, "{}");
            if (url.Contains("appdetails")) return Answer(HttpStatusCode.OK, Store("appdetails_2215200.json"));
            return Answer(HttpStatusCode.NotFound, "{}");
        }
        private static Task<HttpResponseMessage> Answer(HttpStatusCode s, string body) => Task.FromResult(new HttpResponseMessage(s) { Content = new StringContent(body) });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_service_that_refuses_its_key_or_is_down_does_not_keep_Steam_from_the_other_games(bool unreachable)
    {
        var http = new OneServiceOut(unreachable);
        var games = Enumerable.Range(1, 12).Select(i => new Game
        {
            Id = "steam:" + i, Store = GameStore.Steam, StoreId = i.ToString(), Name = "Game " + i,
        }).ToArray();
        await Build(http).Enricher.EnrichAsync(new([new ImportResult(GameStore.Steam, true, games, [], [])]), saved: null);
        Assert.Equal(12, http.Requests.Where(u => u.Contains("appdetails")).Select(u => u.Split("appids=")[1].Split('&')[0]).Distinct().Count());
        Assert.InRange(http.Requests.Count(u => u.Contains("steamgriddb")), 1, 3);
        Assert.InRange(http.Requests.Count(u => u.Contains("twitch.tv")), 1, 2);
    }

    [Fact]
    public void A_cached_answer_written_while_the_clock_was_ahead_is_not_fresh_for_good()
    {
        var at = _now;
        var cache = new SteamStoreCache(Path.Combine(_dir, "ahead"), () => at) { MaxAge = TimeSpan.FromHours(6) };
        at = _now.AddDays(30); // the clock a month ahead
        cache.Put("news:1", "[1]");
        at = _now;             // put right
        Assert.Null(cache.Get("news:1"));
    }

    [Fact]
    public async Task A_game_added_by_hand_after_a_refused_key_asks_that_service_again()
    {
        // The desk window's enricher never runs a whole look: each game added by hand is asked for.
        var http = new OneServiceOut(unreachable: false);
        var enricher = Build(http).Enricher;
        Game Hand(int i) => new() { Id = "steam:" + i, Store = GameStore.Steam, StoreId = i.ToString(), Name = "Game " + i };
        await enricher.EnrichGameAsync(Hand(1));
        int before = http.Requests.Count(u => u.Contains("steamgriddb"));
        Assert.True(before > 0);
        await enricher.EnrichGameAsync(Hand(2));
        Assert.True(http.Requests.Count(u => u.Contains("steamgriddb")) > before);
    }

    [Fact]
    public async Task A_clock_set_back_does_not_hold_the_next_request_for_hours()
    {
        var http = new PoliteHttp(new HttpClient(new RecordedHttp().On("x.test", "{}")), "x", _log.Logger, null, FakeDelay, () => _now);
        Task<OnlineAnswer> Ask() => http.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new(HttpMethod.Get, "https://x.test/a")), null, "a", CancellationToken.None);
        await Ask();
        _now -= TimeSpan.FromHours(3);
        await Ask();
        Assert.All(_waits, w => Assert.True(w <= http.MinInterval, w.ToString()));

        var budget = new OnlineBudget(10, 1, _log.Logger, () => _now);
        Assert.True(budget.TryTake("x"));
        _now -= TimeSpan.FromHours(5);
        Assert.True(budget.Exhausted);
        _now += TimeSpan.FromMinutes(61);
        Assert.False(budget.Exhausted);
    }

    [Fact]
    public async Task Time_up_leaves_the_rest_for_the_next_scan()
    {
        var http = LegoWorld();
        int calls = 0;
        var parts = Build(http, images: false, options: new EnrichOptions { Budget = TimeSpan.FromSeconds(10) },
            stopwatch: () => () => TimeSpan.FromSeconds(calls++ == 0 ? 0 : 11));
        var result = await parts.Enricher.EnrichAsync(Scan(Folder(Lego), Folder("Fortnite")), saved: null);
        Assert.Equal(1, result.LeftForLater);
        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.ToString().Contains("Fortnite", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Keys_come_from_the_key_store_first_then_user_secrets_then_none()
    {
        var secrets = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ApiKeyNames.SteamGridDb] = "from-user-secrets",
            [ApiKeyNames.IgdbClientId] = "id-from-user-secrets",
        }).Build();
        var store = new MemoryKeys();
        var keys = new OnlineKeys(store, secrets);
        Assert.Equal("from-user-secrets", keys.Get(ApiKeyNames.SteamGridDb));
        Assert.Equal("user-secrets", keys.Origin(ApiKeyNames.SteamGridDb));
        Assert.Null(keys.Get(ApiKeyNames.IgdbClientSecret));
        Assert.Equal("not set", keys.Origin(ApiKeyNames.IgdbClientSecret));

        store.Set(ApiKeyNames.SteamGridDb, "from-the-key-store");
        Assert.Equal("from-the-key-store", keys.Get(ApiKeyNames.SteamGridDb));
        Assert.Equal("the key store", keys.Origin(ApiKeyNames.SteamGridDb));

        // The provider reads the key on every request: a key saved in Settings works at once.
        var http = new RecordedHttp().On("/heroes/", Samples.Text(@"Artwork\steamgriddb-heroes.json"));
        var sgdb = new SteamGridDbArtwork(new PoliteHttp(new HttpClient(http), "steamgriddb", _log.Logger, null, FakeDelay, () => _now), keys, _log.Logger);
        await sgdb.FindAsync(new Game { Id = "steam:1", Store = GameStore.Steam, StoreId = "1", Name = "One", Artwork = new GameArtwork(@"C:\c.jpg", null, @"C:\l.png") });
        store.Set(ApiKeyNames.SteamGridDb, "changed-in-settings");
        await sgdb.FindAsync(new Game { Id = "steam:2", Store = GameStore.Steam, StoreId = "2", Name = "Two", Artwork = new GameArtwork(@"C:\c.jpg", null, @"C:\l.png") });
        Assert.Equal(["Bearer from-the-key-store", "Bearer changed-in-settings"], http.Requests.Select(r => r.Headers.Authorization!.ToString()));

        // No key anywhere: unavailable, and nothing is sent.
        var none = new SteamGridDbArtwork(new PoliteHttp(new HttpClient(http), "steamgriddb", _log.Logger), OnlineKeys.None, _log.Logger);
        Assert.False(none.IsAvailable);
        Assert.Null(await none.FindAsync(Folder("Fortnite")));
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task No_key_ever_reaches_a_log_line()
    {
        // A full run, a refused key, a failed sign-in and the key-origin line: none may log a key.
        await Build(LegoWorld()).Enricher.EnrichAsync(Scan(Folder(Lego)), saved: null);
        var refused = new RecordedHttp().On("/", "{}", HttpStatusCode.Unauthorized);
        await Build(refused, images: false).Enricher.EnrichAsync(Scan(Folder("Fortnite")), saved: null);
        OnlineDetails.Create(new HttpClient(new RecordedHttp()), new Couch.Core.IO.AppPaths(_dir), new OnlineKeys(_keys), new EnrichOptions(), _log.Logger, () => false);

        Assert.True(_log.Any("the key was refused (401)"));
        Assert.True(_log.Any("igdb: the Twitch sign-in did not work"));
        Assert.True(_log.Any("library: online keys: SteamGridDB from the key store, IGDB client id from the key store, IGDB secret from the key store"));
        Assert.True(_log.Lines.Count > 10);
        foreach (var secret in new[] { SgdbKey, IgdbId, IgdbSecret, "tok-1" })
            Assert.DoesNotContain(_log.Lines, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task IGDB_gives_the_synopsis_developer_release_and_age_rating()
    {
        var http = new RecordedHttp().On("id.twitch.tv", Token).On("api.igdb.com", IgdbLego);
        var igdb = Build(http).Igdb;
        var hit = await igdb.FindGameAsync(Folder(Lego));
        Assert.Equal(5001, hit!.Id);
        var info = hit.Info;
        Assert.Equal("IGDB's own summary.", info.Description);
        Assert.Equal("TT Games", info.Developer);
        Assert.Equal(new DateOnly(2026, 5, 29), info.Released);
        Assert.Equal("PEGI 7", info.AgeRating?.Badge); // PEGI before ESRB (Core AgeRatings)
        Assert.Contains(http.Bodies, b => b.Contains("age_ratings.organization.name,age_ratings.rating_category.rating", StringComparison.Ordinal));
        var search = http.Requests.Single(r => r.RequestUri!.Host == "api.igdb.com");
        Assert.Equal(IgdbId, search.Headers.GetValues("Client-ID").Single());
        Assert.Equal("Bearer tok-1", search.Headers.Authorization!.ToString());

        // A sequel's name is not the game: no match rather than the wrong one.
        Assert.Null(await igdb.FindGameAsync(Folder("LEGO Batman")));
    }

    [Theory]
    [InlineData("PEGI", "Sixteen", "16")]
    [InlineData("PEGI", "PEGI 18", "18")]
    [InlineData("USK", "USK_12", "12")]
    [InlineData("ESRB", "E10+", "E10+")]
    [InlineData("ESRB", "M", "M")]
    public void IGDB_ratings_read_as_the_boards_write_them(string org, string rating, string value)
    {
        Assert.Equal(value, IgdbArtwork.BoardValue(org, rating));
    }

    [Fact]
    public async Task Every_choice_is_listed_per_kind_for_the_edit_game_picker()
    {
        var http = new RecordedHttp()
            .On("storesearch/", Store("storesearch_empty.json"))
            .On("search/autocomplete/", Samples.Text(@"Artwork\steamgriddb-search.json"))
            .On("grids/game/5248403", Samples.Text(@"Artwork\steamgriddb-grids.json"))
            .On("heroes/game/5248403", Samples.Text(@"Artwork\steamgriddb-heroes.json"))
            .On("id.twitch.tv", Token)
            .On("api.igdb.com", Samples.Text(@"Artwork\igdb-games.json"));
        var choices = Build(http).Choices;
        var bg3 = new Game { Id = "gog:1", Store = GameStore.Gog, StoreId = "1", Name = "Baldur's Gate 3" };

        var all = await choices.FindAllAsync(bg3);
        Assert.Equal(
        [
            (ArtworkKind.Cover, "https://cdn2.steamgriddb.com/grid/sample-cover.png", "SteamGridDB"),
            (ArtworkKind.Cover, "https://cdn2.steamgriddb.com/grid/second.png", "SteamGridDB"),
            (ArtworkKind.Hero, "https://cdn2.steamgriddb.com/hero/sample-hero.png", "SteamGridDB"),
            (ArtworkKind.Cover, IgdbArtwork.ImageUrl("co1xyz", "cover_big"), "IGDB"),
            (ArtworkKind.Hero, IgdbArtwork.ImageUrl("ar1abc", "1080p"), "IGDB"),
            (ArtworkKind.Hero, IgdbArtwork.ImageUrl("ar2def", "1080p"), "IGDB"),
        ], all.Select(c => (c.Kind, c.Url, c.Source)));
        var first = all[0];
        Assert.Equal((600, 900, "alternate"), (first.Width, first.Height, first.Style));
        Assert.Contains(http.Requests, r => r.RequestUri!.ToString().Contains("dimensions=" + SteamGridDbArtwork.CoverDimensions, StringComparison.Ordinal));

        var heroes = await choices.FindAllAsync(bg3, ArtworkKind.Hero);
        Assert.All(heroes, h => Assert.Equal(ArtworkKind.Hero, h.Kind));
        Assert.Equal(3, heroes.Count);
    }

    [Fact]
    public async Task A_Steam_game_lists_the_stores_own_images_and_a_failing_source_is_skipped()
    {
        var http = new RecordedHttp().On("appdetails?appids=2215200", Store("appdetails_2215200.json"));
        var steam = new SteamStoreMetadata(new SteamStoreClient(new HttpClient(http), new SteamStoreCache(Path.Combine(_dir, "s")), _log.Logger, FakeDelay, () => _now), _log.Logger);
        var choices = new ArtworkChoices([new Broken(), new SteamStoreArtwork(steam)], _log.Logger);
        var game = new Game { Id = "steam:2215200", Store = GameStore.Steam, StoreId = "2215200", Name = "LEGO" };
        var all = await choices.FindAllAsync(game);
        Assert.Equal([ArtworkKind.Cover, ArtworkKind.Hero, ArtworkKind.Logo], all.Select(c => c.Kind));
        Assert.All(all, c => Assert.Equal("Steam store", c.Source));
        Assert.True(_log.Any("artwork: broken could not list choices for LEGO: down"));
    }

    private sealed class Broken : IArtworkChoiceSource
    {
        public string Name => "broken";
        public bool IsAvailable => true;
        public Task<IReadOnlyList<ArtworkChoice>> ChoicesAsync(Game game, ArtworkKind? kind, CancellationToken cancel) => throw new InvalidOperationException("down");
    }

    /// <summary>Answers with the given statuses in turn (the last one repeats).</summary>
    private sealed class SequenceHttp(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        private int _i;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statuses[Math.Min(_i++, statuses.Length - 1)]) { Content = new StringContent("{}") });
    }

    /// <summary>No network: every request fails the way HttpClient fails without one.</summary>
    private sealed class FailingHttp : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            throw new HttpRequestException("No such host is known.", null, HttpStatusCode.ServiceUnavailable);
        }
    }
}
