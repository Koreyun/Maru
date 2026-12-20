using System.Diagnostics;
using Couch.Core.Logging;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Serilog;

namespace Couch.Library.Enrichment;

public sealed record EnrichOptions
{
    /// <summary>Ask the Steam store (no key) for details and artwork (the UseSteamStoreMetadata setting).</summary>
    public bool UseSteamStore { get; init; } = true;

    /// <summary>Ask SteamGridDB and IGDB, when their keys are set (the UseOnlineGameArtwork setting).</summary>
    public bool UseOnlineArtwork { get; init; } = true;

    /// <summary>
    /// How long one run may spend online. Games not reached keep what they have and are asked
    /// on the next scan, so a large first library never holds a refresh for long.
    /// </summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>At most this many online requests in one look (the OnlineRequestsPerLook setting).</summary>
    public int RequestsPerLook { get; init; } = 30;

    /// <summary>At most this many online requests in any hour, across looks (the OnlineRequestsPerHour setting).</summary>
    public int RequestsPerHour { get; init; } = 120;

    /// <summary>A Steam store answer, found or not, holds this long: its disk cache's lifetime.</summary>
    public TimeSpan SteamStoreLifetime { get; init; } = TimeSpan.FromDays(30);

    /// <summary>A SteamGridDB or IGDB answer, found or not, holds this long (new art appears there over time).</summary>
    public TimeSpan OnlineArtworkLifetime { get; init; } = TimeSpan.FromDays(7);

    public static EnrichOptions From(Couch.Core.Settings.CouchSettings s) => new()
    {
        UseSteamStore = s.UseSteamStoreMetadata,
        UseOnlineArtwork = s.UseOnlineGameArtwork,
        RequestsPerLook = s.OnlineRequestsPerLook,
        RequestsPerHour = s.OnlineRequestsPerHour,
    };
}

/// <summary>What one game got, field by field ("cover" from "SteamGridDB").</summary>
public sealed record GameEnrichment(string GameId, string Name, IReadOnlyDictionary<string, string> Found)
{
    public override string ToString() => Found.Count == 0 ? "nothing new" : string.Join(", ", Found.Select(f => $"{f.Key} ({f.Value})"));
}

public sealed record EnrichResult(LibraryScanResult Scan, IReadOnlyList<GameEnrichment> Games)
{
    /// <summary>There was no network at the start: nothing was asked.</summary>
    public bool Offline { get; init; }

    /// <summary>A service could not be reached during the run (Home's "Online details could not be reached").</summary>
    public bool Unreachable { get; init; }

    /// <summary>Games that still lacked something when the run's time was up; the next scan asks for them.</summary>
    public int LeftForLater { get; init; }

    /// <summary>Games that lacked nothing (or had everything from the saved library) and caused no request.</summary>
    public int Complete { get; init; }

    /// <summary>Games that still lack something no provider had when last asked, within its lifetime: not asked again.</summary>
    public int AlreadyAsked { get; init; }

    /// <summary>The request cap was reached: games not reached wait for a later look.</summary>
    public bool CapReached { get; init; }

    /// <summary>Requests this look sent to the Steam store, SteamGridDB, IGDB and the Twitch sign-in together.</summary>
    public int Requests { get; init; }
}

/// <summary>
/// Fills what a scanned game still lacks, after the scan and off the interface thread: first
/// what the saved library already has (so a scan never asks again for art it downloaded
/// before), then the Steam store (no key; Steam games by app id, others by a clear name match),
/// then SteamGridDB (covers, heroes, logos), then IGDB (cover and hero, then synopsis,
/// developer, release and age rating). Each step only asks while something is missing, and an
/// image or detail a game already has, from its store, the saved library or the person, is
/// never replaced. Images are downloaded into the artwork cache after each step, so one that
/// cannot be fetched is asked of the next provider. Offline it asks nothing; a service that
/// cannot be reached, or refuses its key, is not asked again in the same run, and the others go on. A provider that already answered
/// about a game within its lifetime, and could not give what the game still lacks, is not
/// asked again (<see cref="AskedLedger"/>), and every look stays under the request cap
/// (<see cref="OnlineBudget"/>): an unchanged library that was asked about everything sends
/// nothing.
/// </summary>
public sealed class LibraryEnricher
{
    private const string SteamName = "steam store", SgdbName = "steamgriddb", IgdbName = "igdb";

    private readonly SteamStoreMetadata? _steam;
    private readonly SteamStoreClient? _steamClient;
    private readonly SteamGridDbArtwork? _sgdb;
    private readonly IgdbArtwork? _igdb;
    private readonly ArtworkCache? _cache;
    private readonly EnrichOptions _o;
    private readonly ILogger _log;
    private readonly Func<bool> _online;
    private readonly Func<Func<TimeSpan>> _stopwatch;
    private readonly AskedLedger _asked;
    private readonly OnlineBudget? _budget;

    /// <param name="steamClient">The store's client, to know when it could not be reached (optional).</param>
    /// <param name="cache">Downloads images (and screenshots) so the Shell shows local files; null keeps URLs.</param>
    /// <param name="online">Whether the PC has a network now; false = nothing is asked.</param>
    /// <param name="stopwatch">Starts a run's clock and returns the time spent so far (a Stopwatch; a fake in tests).</param>
    /// <param name="asked">Which provider was asked about which game (null: kept in memory for this enricher only).</param>
    /// <param name="budget">The request cap the providers share (null: none); a new look starts its count.</param>
    public LibraryEnricher(SteamStoreMetadata? steam, SteamStoreClient? steamClient, SteamGridDbArtwork? sgdb, IgdbArtwork? igdb,
        ArtworkCache? cache, EnrichOptions options, ILogger log, Func<bool>? online = null, Func<Func<TimeSpan>>? stopwatch = null,
        AskedLedger? asked = null, OnlineBudget? budget = null)
    {
        _steam = steam;
        _steamClient = steamClient;
        _sgdb = sgdb;
        _igdb = igdb;
        _cache = cache;
        _o = options;
        _log = log;
        _online = online ?? (() => true);
        _stopwatch = stopwatch ?? (() => { var sw = Stopwatch.StartNew(); return () => sw.Elapsed; });
        _asked = asked ?? new AskedLedger(null, log);
        _budget = budget;
    }

    private int NetworkRequests =>
        (_steamClient?.NetworkRequests ?? 0) + (_sgdb?.Http.NetworkRequests ?? 0) + (_igdb?.Http.NetworkRequests ?? 0) + (_igdb?.SignIn.NetworkRequests ?? 0);

    /// <summary>Lacks a cover, hero or logo, a synopsis, an age rating or genres.</summary>
    public static bool NeedsWork(Game g) => NeedsDetails(g) || NeedsCategories(g);

    /// <summary>Art, synopsis, rating or genres missing: what every details service can give.</summary>
    public static bool NeedsDetails(Game g) =>
        !g.Artwork.IsComplete || g.Info.Description is null || g.Info.AgeRating is null || g.Genres.Count == 0;

    /// <summary>
    /// A Steam game whose store categories were never asked for (Couch co-op reads them). Only
    /// the Steam store gives them, so this asks nothing of IGDB; asked once (an empty answer is kept).
    /// </summary>
    public static bool NeedsCategories(Game g) => g.Store == GameStore.Steam && g.Info.Categories is null;

    private bool SteamOn => _o.UseSteamStore && _steam is not null;
    private bool SgdbOn => _o.UseOnlineArtwork && _sgdb is { IsAvailable: true };
    private bool IgdbOn => _o.UseOnlineArtwork && _igdb is { IsAvailable: true };

    private bool Unreachable =>
        _steamClient?.Unreachable == true || _sgdb?.Http.Unreachable == true || _igdb?.Unreachable == true;

    // Out for the rest of this look: not reached, or its key refused. One service being out says
    // nothing about the others (the Steam store needs no key at all).
    private bool SteamOut => _steamClient?.Unreachable == true;
    private bool SgdbOut => _sgdb is { } s && (s.Http.Unreachable || s.Http.KeyRefused);
    private bool IgdbOut => _igdb is { } i && (i.Unreachable || i.Http.KeyRefused);

    /// <summary>
    /// The scan with every game filled as far as the providers can. <paramref name="saved"/>
    /// finds a game in the saved library (null when there is none), whose images and details
    /// are taken first.
    /// </summary>
    public async Task<EnrichResult> EnrichAsync(LibraryScanResult scan, Func<string, Game?>? saved, CancellationToken ct = default)
    {
        var elapsed = _stopwatch();
        _steamClient?.StartRun();
        _sgdb?.Http.StartRun();
        _igdb?.StartRun();
        _budget?.StartLook();
        int requestsBefore = NetworkRequests;
        bool online = _online();
        bool anyProvider = SteamOn || SgdbOn || IgdbOn;
        _log.Line($"library: online details: Steam store {(SteamOn ? "on" : "off")}, "
                  + $"SteamGridDB {(SgdbOn ? "on" : _o.UseOnlineArtwork ? "no key" : "off")}, "
                  + $"IGDB {(IgdbOn ? "on" : _o.UseOnlineArtwork ? "no key" : "off")}");
        if (!online && anyProvider) _log.Line("library: online details: offline; nothing asked, the next scan tries again");

        var reports = new List<GameEnrichment>();
        var stores = new List<Import.ImportResult>();
        int complete = 0, later = 0, asked = 0, capped = 0;
        bool reportedUnreachable = false;
        int heldUp = _cache?.ScreenshotsHeldUp ?? 0; // held up once in this look: the rest wait for the next
        try
        {
            foreach (var r in scan.Stores)
            {
                var games = new List<Game>();
                foreach (var scanned in r.Games)
                {
                    var g = scanned;
                    if (saved is not null && Saved(saved, g.Id) is { } old)
                        g = g with { Artwork = g.Artwork.FillFrom(old.Artwork), Info = g.Info.FillFrom(old.Info), Genres = g.Genres.Count > 0 ? g.Genres : old.Genres };
                    // Screenshots a look could not fetch: only the pictures, the store has answered already.
                    if (online && _cache is { } pictures && g.Info.Screenshots.Any(IsUrl) && pictures.ScreenshotsHeldUp == heldUp && elapsed() <= _o.Budget)
                        g = g with { Info = g.Info with { Screenshots = await pictures.StoreScreenshotsAsync(g, g.Info.Screenshots, ct).ConfigureAwait(false) } };
                    if (!NeedsWork(g)) { complete++; games.Add(g); continue; }
                    if (!online || !anyProvider) { games.Add(g); continue; }
                    if (!AnyToAsk(g)) { asked++; games.Add(g); continue; }
                    if (!AnyToAskNow(g))
                    {
                        if (!reportedUnreachable) _log.Line("library: online details: a service could not be reached or refused its key; games that still need it wait for the next scan");
                        reportedUnreachable = true;
                        games.Add(g);
                        continue;
                    }
                    if (_budget?.Exhausted == true) { capped++; games.Add(g); continue; }
                    if (elapsed() > _o.Budget) { later++; games.Add(g); continue; }
                    var (enriched, report) = await EnrichGameCoreAsync(g, useLedger: true, ct).ConfigureAwait(false);
                    if (report.Found.Count > 0) _log.Line($"library: online details: {g.Name}: {report}");
                    reports.Add(report);
                    games.Add(enriched);
                }
                stores.Add(r with { Games = games });
            }
        }
        finally
        {
            _budget?.EndLook();
            _asked.Save();
            _budget?.Save();
        }
        if (later > 0) _log.Line($"library: online details: time is up for this scan; {later} game(s) wait for the next one");
        if (capped > 0) _log.Line($"library: online details: the request cap held back {capped} game(s); a later look asks for them");
        int requests = NetworkRequests - requestsBefore;
        _log.Line($"library: online details: {reports.Count(x => x.Found.Count > 0)} game(s) got something, {complete} had everything, "
                  + $"{asked} already asked (nothing new there within the answers' lifetime); {requests} request(s) this look"
                  + $" (in all since start: Steam store {_steamClient?.NetworkRequests ?? 0}, SteamGridDB {_sgdb?.Http.NetworkRequests ?? 0}, "
                  + $"IGDB {_igdb?.Http.NetworkRequests ?? 0}, Twitch sign-in {_igdb?.SignIn.NetworkRequests ?? 0})");
        return new EnrichResult(new LibraryScanResult(stores), reports)
        {
            Offline = !online && anyProvider,
            Unreachable = Unreachable,
            LeftForLater = later + capped,
            Complete = complete,
            AlreadyAsked = asked,
            CapReached = _budget?.CapReached == true,
            Requests = requests,
        };
    }

    private Game? Saved(Func<string, Game?> saved, string id)
    {
        try { return saved(id); }
        catch (Exception ex)
        {
            _log.Warn($"library: online details: the saved library could not be read for {id}: {ex.Message}");
            return null;
        }
    }

    private bool SteamDue(Game g) => SteamOn && NeedsWork(g) && !_asked.AlreadyAsked(SteamName, g, AskedLedger.Lacking(g), _o.SteamStoreLifetime);
    private bool SgdbDue(Game g) => SgdbOn && !g.Artwork.IsComplete && !_asked.AlreadyAsked(SgdbName, g, AskedLedger.LackingArt(g), _o.OnlineArtworkLifetime);
    private bool IgdbDue(Game g) => IgdbOn && NeedsDetails(g) && !_asked.AlreadyAsked(IgdbName, g, AskedLedger.Lacking(g), _o.OnlineArtworkLifetime);

    /// <summary>Some provider has not yet been asked about what this game lacks (within its lifetime).</summary>
    private bool AnyToAsk(Game g) => SteamDue(g) || SgdbDue(g) || IgdbDue(g);

    /// <summary>The same, of a provider that is not out in this look.</summary>
    private bool AnyToAskNow(Game g) => !SteamOut && SteamDue(g) || !SgdbOut && SgdbDue(g) || !IgdbOut && IgdbDue(g);

    /// <summary>
    /// One game through every provider, in order, each only for what is still missing. Asked
    /// for by the person (a game added by hand on the desk's Your games), so every provider is
    /// asked, even one that answered recently; what it answered is still written down.
    /// </summary>
    public async Task<(Game Game, GameEnrichment Report)> EnrichGameAsync(Game game, CancellationToken ct = default)
    {
        // Asked by the person: a key put right since a refusal is tried again.
        _steamClient?.StartRun();
        _sgdb?.Http.StartRun();
        _igdb?.StartRun();
        try { return await EnrichGameCoreAsync(game, useLedger: false, ct).ConfigureAwait(false); }
        finally
        {
            _asked.Save();
            _budget?.Save();
        }
    }

    private async Task<(Game Game, GameEnrichment Report)> EnrichGameCoreAsync(Game game, bool useLedger, CancellationToken ct)
    {
        var found = new Dictionary<string, string>();
        var g = game;

        if ((useLedger ? SteamDue(g) : SteamOn && NeedsWork(g)) && !SteamOut)
        {
            var before = g;
            int unsettled = _steamClient?.Inconclusive ?? 0, pictures = _cache?.Unsettled ?? 0;
            bool failed = false;
            try { g = await _steam!.EnrichAsync(g, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { failed = true; _log.Warn($"library: Steam store details for {g.Name} failed: {ex.Message}"); }
            g = await StoreImagesAsync(g, ct).ConfigureAwait(false);
            Note(before, g, "Steam store", found);
            if (!failed && (_cache?.Unsettled ?? 0) == pictures && (_steamClient?.Inconclusive ?? 0) == unsettled && _steamClient?.Unreachable != true)
                _asked.Record(SteamName, game, AskedLedger.Lacking(g));
        }

        if ((useLedger ? SgdbDue(g) : SgdbOn && !g.Artwork.IsComplete) && !SgdbOut)
        {
            var before = g;
            int unsettled = _sgdb!.Http.Inconclusive, pictures = _cache?.Unsettled ?? 0;
            bool failed = false;
            try
            {
                if (await _sgdb.FindAsync(g, ct).ConfigureAwait(false) is { } art)
                    g = g with { Artwork = g.Artwork.FillFrom(art) };
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { failed = true; _log.Warn($"artwork: SteamGridDB failed for {g.Name}: {ex.Message}"); }
            g = await StoreImagesAsync(g, ct).ConfigureAwait(false);
            Note(before, g, "SteamGridDB", found);
            if (!failed && (_cache?.Unsettled ?? 0) == pictures && _sgdb.Http.Inconclusive == unsettled && !_sgdb.Http.Unreachable)
                _asked.Record(SgdbName, game, AskedLedger.LackingArt(g));
        }

        if ((useLedger ? IgdbDue(g) : IgdbOn && NeedsDetails(g)) && !IgdbOut)
        {
            var before = g;
            int unsettled = _igdb!.Inconclusive, pictures = _cache?.Unsettled ?? 0;
            bool failed = false;
            try
            {
                if (await _igdb.FindGameAsync(g, ct).ConfigureAwait(false) is { } hit)
                {
                    var info = g.Info.FillFrom(hit.Info);
                    g = g with
                    {
                        Artwork = g.Artwork.FillFrom(new GameArtwork(Cover: hit.Artwork.Cover, Hero: hit.Artwork.Hero)),
                        Info = info,
                        Genres = g.Genres.Count > 0 ? g.Genres : hit.Genres,
                    };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { failed = true; _log.Warn($"artwork: IGDB failed for {g.Name}: {ex.Message}"); }
            g = await StoreImagesAsync(g, ct).ConfigureAwait(false);
            Note(before, g, "IGDB", found);
            if (!failed && (_cache?.Unsettled ?? 0) == pictures && _igdb.Inconclusive == unsettled && !_igdb.Unreachable)
                _asked.Record(IgdbName, game, AskedLedger.Lacking(g));
        }

        return (g, new GameEnrichment(game.Id, game.Name, found));
    }

    /// <summary>Downloads the URLs among the game's images and screenshots; a failed download leaves that image empty.</summary>
    private async Task<Game> StoreImagesAsync(Game g, CancellationToken ct)
    {
        if (_cache is null) return g;
        var art = await _cache.StoreAsync(g, g.Artwork, ct).ConfigureAwait(false);
        g = g with { Artwork = art };
        if (g.Info.Screenshots.Any(IsUrl))
            g = g with { Info = g.Info with { Screenshots = await _cache.StoreScreenshotsAsync(g, g.Info.Screenshots, ct).ConfigureAwait(false) } };
        return g;
    }

    private static bool IsUrl(string s) => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static void Note(Game before, Game after, string source, Dictionary<string, string> found)
    {
        void One(string field, object? was, object? now)
        {
            if (was is null && now is not null) found.TryAdd(field, source);
        }
        One("cover", before.Artwork.Cover, after.Artwork.Cover);
        One("hero", before.Artwork.Hero, after.Artwork.Hero);
        One("logo", before.Artwork.Logo, after.Artwork.Logo);
        One("icon", before.Artwork.Icon, after.Artwork.Icon);
        One("synopsis", before.Info.Description, after.Info.Description);
        One("age rating", before.Info.AgeRating, after.Info.AgeRating);
        One("developer", before.Info.Developer, after.Info.Developer);
        One("release", before.Info.ReleaseYear, after.Info.ReleaseYear);
        if (before.Info.Screenshots.Count == 0 && after.Info.Screenshots.Count > 0) found.TryAdd("screenshots", source);
        if (before.Genres.Count == 0 && after.Genres.Count > 0) found.TryAdd("genres", source);
    }
}
