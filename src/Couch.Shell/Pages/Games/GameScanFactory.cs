using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Threading;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Library;
using Couch.Library.Artwork;
using Couch.Library.Data;
using Couch.Library.Enrichment;
using Couch.Shell.Pages.Settings;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Builds the library's scan for the shell: the stores (read only), then the online details
/// for what a game still lacks (<see cref="LibraryEnricher"/>: the Steam store, SteamGridDB,
/// IGDB), with the keys from the API keys page. It runs where <see cref="GameLibraryState"/>
/// runs every scan, off the interface thread; offline it asks nothing and the scan is as before.
/// </summary>
public static class GameScanFactory
{
    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName + "/" + (typeof(GameScanFactory).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return http;
    });

    /// <summary>What the last scan's online look did (null before the first).</summary>
    public static EnrichResult? LastEnrichment { get; private set; }

    /// <summary>A service could not be reached during the last look: for Home's "Online details could not be reached" note.</summary>
    public static bool DetailsUnreachable => LastEnrichment?.Unreachable == true;

    /// <summary>Every image the online sources have for a game, for the "Edit game" picker (P4); null until a scan was built.</summary>
    public static IArtworkChoices? Choices { get; private set; }

    [SupportedOSPlatform("windows10.0.17763")]
    public static Func<CancellationToken, LibraryScanResult> Create(IAppPaths paths, CouchSettings settings, LibraryScanOptions options, Func<IGameLibrary> library, ILogger log)
    {
        // The saved play time decides which copy of a game found in two places is kept (P1, LibraryScan.KeepOneOfEachGame).
        var scanOptions = options with { PlayedBefore = id => library().Find(id)?.TotalPlayTime ?? TimeSpan.Zero };
        var keys = new OnlineKeys(ApiKeyAccess.Store(), ApiKeyAccess.UserSecrets());
        var online = OnlineDetails.Create(Http.Value, paths, keys, EnrichOptions.From(settings), log,
            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,
            tokenStore: Couch.Platform.Windows.Secrets.DpapiProtector.OpenTokenStore(OnlineDetails.TokenPath(paths)));
        Choices = online.Choices;
        return cancel =>
        {
            var scan = LibraryScan.RunOnThisPc(log, scanOptions);
            try
            {
                // The saved library's images and details first, so a scan only asks for what is still
                // missing; without the person's edits, which would otherwise become the automatic ones.
                var saved = library().AllAutomatic().ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
                var result = online.Enricher.EnrichAsync(scan, id => saved.GetValueOrDefault(id), cancel).GetAwaiter().GetResult();
                LastEnrichment = result;
                return result.Scan;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // The scan itself worked: keep it, without the online details.
                log.Warn($"library: online details failed: {ex.GetType().Name}: {ex.Message}");
                return scan;
            }
        };
    }
}
