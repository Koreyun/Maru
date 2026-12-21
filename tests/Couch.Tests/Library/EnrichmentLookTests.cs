using System.Net;
using Couch.Core.Secrets;
using Couch.Library;
using Couch.Library.Artwork;
using Couch.Library.Enrichment;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Metadata;
using Couch.Tests.Settings;

namespace Couch.Tests.Library;

/// <summary>
/// The online look as the library's automatic looks run it, over and over: answers found or
/// not are remembered per game and provider (AskedLedger), the Twitch sign-in is kept, and the
/// request cap holds (OnlineBudget). Fake HTTP only; nothing touches the network.
/// </summary>
public sealed class EnrichmentLookTests : IDisposable
{
    private const string SgdbKey = "sgdb-SECRET-1b2c3d";
    private const string IgdbId = "igdb-ID-4e5f6a";
    private const string IgdbSecret = "igdb-SECRET-7b8c9d";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();
    private readonly MemoryKeys _keys = new();
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    private DateTime _now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    public EnrichmentLookTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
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
        _now += t;
        return Task.CompletedTask;
    }

    /// <summary>Seals like DPAPI would, so a test can see the token is not written in the clear.</summary>
    private sealed class FlipProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => [.. plain.Select(b => (byte)~b)];
        public byte[] Unprotect(byte[] p) => [.. p.Select(b => (byte)~b)];
    }

    private string TokenFile => Path.Combine(_dir, "cache", "twitch-token.dat");

    /// <summary>
    /// What OnlineDetails.Create builds (one per start of the shell), with a fake clock and fake
    /// waits: the same caches, ledger, request times and token file in <see cref="_dir"/>.
    /// </summary>
    private (LibraryEnricher Enricher, IgdbArtwork Igdb) Start(HttpMessageHandler handler, int perLook = 30, int perHour = 120)
    {
        var http = new HttpClient(handler);
        var options = new EnrichOptions { RequestsPerLook = perLook, RequestsPerHour = perHour };
        var budget = new OnlineBudget(perLook, perHour, _log.Logger, () => _now, Path.Combine(_dir, "cache", "online-requests.json"));
        SteamStoreCache Cache(string name, TimeSpan age) => new(Path.Combine(_dir, "cache", name), () => _now) { MaxAge = age };
        var keys = new OnlineKeys(_keys);
        var steamClient = new SteamStoreClient(http, Cache("steamstore", options.SteamStoreLifetime), _log.Logger, FakeDelay, () => _now) { Budget = budget };
        var sgdb = new SteamGridDbArtwork(new PoliteHttp(http, "steamgriddb", _log.Logger, Cache("steamgriddb", options.OnlineArtworkLifetime), FakeDelay, () => _now)
            { MinInterval = OnlineDetails.SteamGridDbInterval, Budget = budget }, keys, _log.Logger);
        var igdb = new IgdbArtwork(
            new PoliteHttp(http, "igdb", _log.Logger, Cache("igdb", options.OnlineArtworkLifetime), FakeDelay, () => _now) { MinInterval = OnlineDetails.IgdbInterval, Budget = budget },
            new PoliteHttp(http, "twitch sign-in", _log.Logger, null, FakeDelay, () => _now) { Budget = budget },
            keys, _log.Logger, () => _now, new ApiKeyStore(TokenFile, new FlipProtector()));
        var enricher = new LibraryEnricher(new SteamStoreMetadata(steamClient, _log.Logger), steamClient, sgdb, igdb,
            new ArtworkCache(http, Path.Combine(_dir, "artwork")), options, _log.Logger, () => true, null,
            new AskedLedger(Path.Combine(_dir, "cache", "asked.json"), _log.Logger, () => _now), budget);
        return (enricher, igdb);
    }

    /// <summary>A look: the stores' scan, filled from the saved library and online, then saved (as GameLibraryState does).</summary>
    private static async Task<EnrichResult> Look(LibraryEnricher e, LibraryScanResult scan, Dictionary<string, Game> saved)
    {
        var result = await e.EnrichAsync(scan, id => saved.GetValueOrDefault(id));
        foreach (var g in result.Scan.Games) saved[g.Id] = g;
        return result;
    }

    private static int ApiRequests(OwnerLibraryWorld w) => w.Asked.Count(a => !a.StartsWith("image|", StringComparison.Ordinal));

    [Fact]
    public async Task A_hundred_looks_over_the_owners_library_ask_each_provider_once_per_game_and_sign_in_once()
    {
        var world = new OwnerLibraryWorld();
        var saved = new Dictionary<string, Game>();
        var e = Start(world).Enricher;
        var perLook = new List<int>();
        var results = new List<EnrichResult>();
        var looksPerAsk = new Dictionary<string, int>(); // "service|game" -> the looks it was asked in
        for (int look = 0; look < 100; look++)
        {
            // The shell starts again every ten looks: only what is on disk carries over.
            if (look > 0 && look % 10 == 0) e = Start(world).Enricher;
            int before = world.Asked.Count;
            results.Add(await Look(e, OwnerLibraryWorld.Scan(), saved));
            perLook.Add(world.Asked.Count - before);
            foreach (var ask in world.Asked.Skip(before).Where(a => !a.EndsWith('|')).Distinct())
                looksPerAsk[ask] = looksPerAsk.GetValueOrDefault(ask) + 1;
            _now = _now.AddMinutes(30); // 100 looks in about two days: well within every answer's lifetime
        }

        _output.WriteLine($"100 looks: Steam store {world.Count("steamstore")}, SteamGridDB {world.Count("steamgriddb")}, IGDB {world.Count("igdb")}, "
                          + $"Twitch sign-in {world.Count("twitch")}, images {world.Count("image")}; per look: {string.Join(" ", perLook)}");
        // The first look asks what it needs; every look after it asks nothing at all, images included.
        Assert.True(perLook[0] > 0);
        Assert.All(perLook.Skip(1), n => Assert.Equal(0, n));
        // Each provider was asked about each game in one look only, and no request was ever sent twice
        // (Fortnite's two store searches are one ask: its title, then its plain words).
        Assert.All(looksPerAsk, a => Assert.Equal(1, a.Value));
        Assert.Contains("igdb|Deadlock", looksPerAsk.Keys);
        Assert.Contains("steamstore|Fortnite", looksPerAsk.Keys);
        Assert.Equal(world.Requests.Count, world.Requests.Distinct().Count());
        Assert.Equal(1, world.Count("twitch"));
        // The games no service can finish are written down as asked, not asked again.
        var last = results[^1];
        Assert.Equal(0, last.Requests);
        Assert.Equal(16, last.Scan.Games.Count);
        Assert.All(OwnerLibraryWorld.NoRating, n => Assert.Null(last.Scan.Games.Single(g => g.Name == n).Info.AgeRating));
        Assert.True(last.AlreadyAsked >= 3);
        Assert.Equal(16, last.Complete + last.AlreadyAsked);
        Assert.True(_log.Any("0 request(s) this look"));
    }

    [Fact]
    public async Task A_week_later_the_unfinished_games_are_asked_again_once()
    {
        var world = new OwnerLibraryWorld();
        var saved = new Dictionary<string, Game>();
        var e = Start(world).Enricher;
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        int igdbFirst = world.Count("igdb"), steamFirst = world.Count("steamstore");
        _now = _now.AddDays(8);
        e = Start(world).Enricher; // a new start: nothing in memory
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        // IGDB's answers are a week old: only the games that still lack something are asked again, once.
        Assert.Equal(OwnerLibraryWorld.NoRating.Length, world.Count("igdb") - igdbFirst);
        // The Steam store's hold a month.
        Assert.Equal(steamFirst, world.Count("steamstore"));
    }

    [Fact]
    public async Task A_game_that_lacks_something_new_is_asked_again()
    {
        var world = new OwnerLibraryWorld();
        var saved = new Dictionary<string, Game>();
        var e = Start(world).Enricher;
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        int before = world.Asked.Count;
        // Deadlock's cover went (a library started over, say): the Steam store is asked again (from its cache) and the cover downloaded again.
        var scan = OwnerLibraryWorld.Scan();
        scan = new LibraryScanResult([.. scan.Stores.Select(s => s with
        {
            Games = [.. s.Games.Select(g => g.Name == "Deadlock" ? g with { Artwork = g.Artwork with { Cover = null } } : g)],
        })]);
        saved["steam:1422450"] = saved["steam:1422450"] with { Artwork = saved["steam:1422450"].Artwork with { Cover = null } };
        await Look(e, scan, saved);
        Assert.Equal(["image|"], world.Asked.Skip(before));
        Assert.Equal(Path.Combine(_dir, "artwork", "steam_1422450", "cover.jpg"), saved["steam:1422450"].Artwork.Cover);
    }

    [Fact]
    public async Task An_answer_that_settled_nothing_is_not_written_down()
    {
        // IGDB fails (500) for everything: nothing is remembered, so a later look asks again (within the cap).
        var world = new FailingIgdb();
        var saved = new Dictionary<string, Game>();
        var scan = new LibraryScanResult([new ImportResult(GameStore.Folder, true,
            [new Game { Id = "folder:X", Store = GameStore.Folder, StoreId = "X", Name = "Fortnite" }], [], [])]);
        await Look(Start(world).Enricher, scan, saved);
        int first = world.Igdb;
        Assert.Equal(1, first);
        await Look(Start(world).Enricher, scan, saved);
        Assert.Equal(2, world.Igdb);
        Assert.Equal(1, world.Twitch); // the kept sign-in is used by the second start
    }

    private sealed class FailingIgdb : HttpMessageHandler
    {
        public int Igdb, Twitch;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            if (host == "api.igdb.com") { Igdb++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }); }
            if (host == "id.twitch.tv") { Twitch++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(OwnerLibraryWorld.TokenJson) }); }
            if (host == "www.steamgriddb.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"success":true,"data":[]}""") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"total":0,"items":[]}""") });
        }
    }

    [Fact]
    public async Task The_twitch_token_is_fetched_once_kept_sealed_and_signed_in_again_only_when_refused()
    {
        var world = new OwnerLibraryWorld();
        var saved = new Dictionary<string, Game>();
        var (e, _) = Start(world);
        await Look(e, OwnerLibraryWorld.Scan(), saved);
        Assert.Equal(1, world.Count("twitch"));
        // Kept on disk, sealed: never in the clear.
        Assert.True(File.Exists(TokenFile));
        Assert.DoesNotContain(OwnerLibraryWorld.Token, File.ReadAllText(TokenFile), StringComparison.Ordinal);

        // A new start with new games to ask about: the kept token is used, no sign-in.
        var (_, igdb) = Start(world);
        Assert.NotNull(await igdb.FindGameAsync(new Game { Id = "folder:A", Store = GameStore.Folder, StoreId = "A", Name = "Hades" }));
        Assert.Equal(1, world.Count("twitch"));
        Assert.Contains(world.Headers, h => h.Contains("Bearer " + OwnerLibraryWorld.Token, StringComparison.Ordinal));

        // Past its expiry (60 days) it is not used: one new sign-in.
        _now = _now.AddDays(61);
        var (_, later) = Start(world);
        await later.FindGameAsync(new Game { Id = "folder:B", Store = GameStore.Folder, StoreId = "B", Name = "Celeste Classic" });
        Assert.Equal(2, world.Count("twitch"));

        // Twitch withdrew the kept token: IGDB refuses it once, one new sign-in, the question asked again.
        var refusing = new RefusesTokenOnce();
        var (_, again) = Start(refusing);
        Assert.NotNull(await again.FindGameAsync(new Game { Id = "folder:C", Store = GameStore.Folder, StoreId = "C", Name = "Tunic" }));
        Assert.Equal(1, refusing.SignIns);
        Assert.Equal(2, refusing.Searches);
        Assert.True(_log.Any("igdb: the kept sign-in was refused; signing in again"));
    }

    private sealed class RefusesTokenOnce : HttpMessageHandler
    {
        public int SignIns, Searches;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "id.twitch.tv")
            {
                SignIns++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"tok-NEW-0a0b0c","expires_in":5184000}""") });
            }
            Searches++;
            bool fresh = request.Headers.Authorization?.Parameter == "tok-NEW-0a0b0c";
            return Task.FromResult(fresh
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""[{"id":9,"name":"Tunic"}]""") }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });
        }
    }

    [Fact]
    public async Task The_caps_hold_per_look_and_per_hour_across_restarts()
    {
        // 200 games nobody has asked about yet, looks every ten minutes for three hours.
        var world = new OwnerLibraryWorld();
        var games = Enumerable.Range(1, 200).Select(i => new Game { Id = "folder:g" + i, Store = GameStore.Folder, StoreId = "g" + i, Name = "Game " + i }).ToList();
        var scan = new LibraryScanResult([new ImportResult(GameStore.Folder, true, games, [], [])]);
        var saved = new Dictionary<string, Game>();
        var e = Start(world).Enricher;
        var looks = new List<(DateTime At, int Requests)>();
        var start = _now;
        for (int look = 0; look < 18; look++)
        {
            if (look == 3) e = Start(world).Enricher; // a restart within the first hour keeps its count
            var at = start.AddMinutes(10 * look);
            _now = at;
            int before = ApiRequests(world);
            var result = await Look(e, scan, saved);
            int sent = ApiRequests(world) - before;
            looks.Add((at, sent));
            Assert.InRange(sent, 0, 30);
            Assert.Equal(sent, result.Requests);
        }
        foreach (var (at, _) in looks)
            Assert.InRange(looks.Where(l => l.At > at.AddHours(-1) && l.At <= at).Sum(l => l.Requests), 0, 120);
        Assert.Equal(120, looks.Take(6).Sum(l => l.Requests)); // the first hour uses its whole allowance, no more
        Assert.True(_log.Any("the cap of 30 request(s) a look is reached (setting OnlineRequestsPerLook)"));
        Assert.True(_log.Any("the cap of 120 request(s) an hour is reached (setting OnlineRequestsPerHour)"));
        Assert.True(looks.Skip(6).Sum(l => l.Requests) > 0); // the next hour carries on where it stopped
    }

    [Fact]
    public void Between_looks_only_the_hours_cap_holds_and_the_hour_outlives_a_restart()
    {
        string path = Path.Combine(_dir, "cache", "online-requests.json");
        var budget = new OnlineBudget(2, 5, _log.Logger, () => _now, path);
        budget.StartLook();
        Assert.True(budget.TryTake("igdb"));
        Assert.True(budget.TryTake("igdb"));
        Assert.False(budget.TryTake("igdb")); // the look's cap
        budget.EndLook();
        // The Edit game picker, between looks: only the hour's cap.
        Assert.True(budget.TryTake("steamgriddb"));
        budget.Save();
        _now = _now.AddMinutes(30);
        var restarted = new OnlineBudget(2, 5, _log.Logger, () => _now, path);
        Assert.Equal(3, restarted.LastHour);
        Assert.True(restarted.TryTake("igdb"));
        Assert.True(restarted.TryTake("igdb"));
        Assert.False(restarted.TryTake("igdb")); // five in the hour
        Assert.True(restarted.Exhausted);
        _now = _now.AddMinutes(31); // the first three are now more than an hour old
        Assert.True(restarted.TryTake("igdb"));
        Assert.Single(_log.Lines, l => l.Contains("a look is reached", StringComparison.Ordinal));
        Assert.Single(_log.Lines, l => l.Contains("an hour is reached", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_key_or_token_reaches_a_log_line()
    {
        var world = new OwnerLibraryWorld();
        var saved = new Dictionary<string, Game>();
        var e = Start(world).Enricher;
        for (int i = 0; i < 3; i++) await Look(e, OwnerLibraryWorld.Scan(), saved);
        var refusing = new RefusesTokenOnce();
        await Start(refusing).Igdb.FindGameAsync(new Game { Id = "folder:C", Store = GameStore.Folder, StoreId = "C", Name = "Tunic" });
        await Look(Start(world, perLook: 5).Enricher, new LibraryScanResult([new ImportResult(GameStore.Folder, true,
            [.. Enumerable.Range(1, 20).Select(i => new Game { Id = "folder:n" + i, Store = GameStore.Folder, StoreId = "n" + i, Name = "New " + i })], [], [])]), saved);

        Assert.True(_log.Lines.Count > 20);
        Assert.True(_log.Any("igdb: signed in through Twitch"));
        foreach (var secret in new[] { SgdbKey, IgdbId, IgdbSecret, OwnerLibraryWorld.Token, "tok-NEW-0a0b0c" })
            Assert.DoesNotContain(_log.Lines, l => l.Contains(secret, StringComparison.Ordinal));
        // Neither the record of what was asked nor the request times hold a key or token.
        foreach (var file in new[] { "asked.json", "online-requests.json" })
        {
            string text = File.ReadAllText(Path.Combine(_dir, "cache", file));
            foreach (var secret in new[] { SgdbKey, IgdbId, IgdbSecret, OwnerLibraryWorld.Token })
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }
}
