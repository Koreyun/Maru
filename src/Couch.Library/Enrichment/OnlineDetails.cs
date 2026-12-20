using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Library.Artwork;
using Couch.Library.Metadata;
using Serilog;

namespace Couch.Library.Enrichment;

/// <summary>
/// The online sources for games, built once and shared by the shell's scan and the agent's
/// "library online" command, so both ask the same services in the same order with the same
/// caches: answers under &lt;data&gt;\cache\steamstore, \steamgriddb and \igdb, images under
/// &lt;data&gt;\artwork. Keys are read through <see cref="OnlineKeys"/> on every use; only
/// where each comes from is logged.
/// </summary>
public sealed class OnlineDetails
{
    /// <summary>SteamGridDB publishes no limit; four requests a second is gentle.</summary>
    public static readonly TimeSpan SteamGridDbInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>IGDB allows four requests a second.</summary>
    public static readonly TimeSpan IgdbInterval = TimeSpan.FromMilliseconds(260);

    /// <summary>How long a SteamGridDB or IGDB answer is kept (new artwork appears there over time).</summary>
    public static readonly TimeSpan AnswerMaxAge = TimeSpan.FromDays(7);

    public required SteamStoreClient SteamClient { get; init; }
    public required SteamStoreMetadata Steam { get; init; }
    public required SteamGridDbArtwork SteamGridDb { get; init; }
    public required IgdbArtwork Igdb { get; init; }
    public required ArtworkCache Images { get; init; }
    public required LibraryEnricher Enricher { get; init; }

    /// <summary>Every cover, hero, logo and icon the sources have, for the "Edit game" picker (P4).</summary>
    public required IArtworkChoices Choices { get; init; }

    public static string CacheDirectory(IAppPaths paths, string service) => Path.Combine(paths.DataDirectory, "cache", service);

    /// <summary>Where the last hour's online request times are kept, for the hourly cap across restarts.</summary>
    public static string RequestTimesPath(IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "online-requests.json");

    /// <summary>The DPAPI-sealed file the Twitch app token is kept in (<see cref="IgdbArtwork.TokenName"/>), next to keys.dat's kind.</summary>
    public static string TokenPath(IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "twitch-token.dat");

    public required OnlineBudget Budget { get; init; }

    /// <param name="online">Whether the PC has a network now (System.Net's answer in the shell and agent).</param>
    /// <param name="downloadImages">Download found images into the artwork cache (false: a dry run keeps them as URLs).</param>
    /// <param name="tokenStore">Keeps IGDB's Twitch app token between starts (DPAPI-sealed, <see cref="TokenPath"/>); null: memory only.</param>
    public static OnlineDetails Create(HttpClient http, IAppPaths paths, OnlineKeys keys, EnrichOptions options, ILogger log,
        Func<bool>? online = null, bool downloadImages = true, IApiKeys? tokenStore = null)
    {
        var budget = new OnlineBudget(options.RequestsPerLook, options.RequestsPerHour, log, path: RequestTimesPath(paths));
        var steamClient = new SteamStoreClient(http, new SteamStoreCache(SteamStoreCache.DefaultDirectory(paths)) { MaxAge = options.SteamStoreLifetime }, log)
            { Budget = budget };
        var steam = new SteamStoreMetadata(steamClient, log);
        var sgdb = new SteamGridDbArtwork(
            new PoliteHttp(http, "steamgriddb", log, new SteamStoreCache(CacheDirectory(paths, "steamgriddb")) { MaxAge = options.OnlineArtworkLifetime })
                { MinInterval = SteamGridDbInterval, Budget = budget },
            keys, log);
        var igdb = new IgdbArtwork(
            new PoliteHttp(http, "igdb", log, new SteamStoreCache(CacheDirectory(paths, "igdb")) { MaxAge = options.OnlineArtworkLifetime })
                { MinInterval = IgdbInterval, Budget = budget },
            new PoliteHttp(http, "twitch sign-in", log) { Budget = budget },
            keys, log, tokenStore: tokenStore);
        var images = new ArtworkCache(http, ArtworkCache.DefaultDirectory(paths));
        log.Line($"library: online keys: SteamGridDB from {keys.Origin(ApiKeyNames.SteamGridDb)}, "
                 + $"IGDB client id from {keys.Origin(ApiKeyNames.IgdbClientId)}, IGDB secret from {keys.Origin(ApiKeyNames.IgdbClientSecret)}");
        log.Line($"library: online requests capped at {budget.PerLook} a look (setting OnlineRequestsPerLook) and {budget.PerHour} an hour "
                 + $"(OnlineRequestsPerHour, {budget.LastHour} sent in the last hour); answers, found or not, kept {options.SteamStoreLifetime.TotalDays:0} days "
                 + $"(Steam store) and {options.OnlineArtworkLifetime.TotalDays:0} days (SteamGridDB, IGDB)");
        return new OnlineDetails
        {
            SteamClient = steamClient,
            Steam = steam,
            SteamGridDb = sgdb,
            Igdb = igdb,
            Images = images,
            Budget = budget,
            Enricher = new LibraryEnricher(steam, steamClient, sgdb, igdb, downloadImages ? images : null, options, log, online,
                // A dry run keeps images as addresses, so what it found is not what a game keeps: not written down.
                asked: new AskedLedger(downloadImages ? AskedLedger.DefaultPath(paths) : null, log), budget: budget),
            Choices = new ArtworkChoices([new SteamStoreArtwork(steam), sgdb, igdb], log),
        };
    }
}
