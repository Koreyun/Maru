using System.Runtime.Versioning;
using Couch.Core.IO;
using Couch.Library;
using Couch.Library.Data;
using Serilog;

namespace Couch.Agent;

/// <summary>
/// maru-agent library scan [--save]: reads every store's installed games (read only: no
/// game or store is started, no store file is changed) and prints what it found. With
/// --save the result is merged into %LOCALAPPDATA%\Maru\library.db; nothing else is written.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
internal static class LibraryCommand
{
    public static int Scan(IAppPaths paths, bool save, ILogger log, Couch.Core.Settings.CouchSettings? settings = null)
    {
        var scan = LibraryScan.RunOnThisPc(log, settings is null ? null : LibraryScanOptions.From(settings));
        Console.WriteLine("Installed games (read only, nothing was started or changed):");
        foreach (var store in scan.Stores)
        {
            string tag = store.Experimental ? " (experimental)" : "";
            Console.WriteLine();
            Console.WriteLine($"{store.Store}{tag}: {(store.StoreFound ? store.Games.Count + " games" : "not found")}");
            foreach (var n in store.Notes) Console.WriteLine("  note: " + n);
            foreach (var p in store.Problems) Console.WriteLine("  problem: " + p);
            foreach (var g in store.Games)
            {
                var a = g.Artwork;
                string art = string.Concat(a.Cover is null ? "-" : "C", a.Hero is null ? "-" : "H", a.Logo is null ? "-" : "L", a.Icon is null ? "-" : "I");
                Console.WriteLine($"  {g.Name,-40} {g.Id,-34} art:{art}  {g.InstallDirectory}");
                if (g.StorePlayTime > TimeSpan.Zero || g.LastPlayedUtc is not null || g.Genres.Count > 0)
                    Console.WriteLine($"  {"",-40} played {g.StorePlayTime.TotalHours:0.#} h, last {g.LastPlayedUtc:yyyy-MM-dd}, genres: {(g.Genres.Count == 0 ? "-" : string.Join(", ", g.Genres))}");
            }
        }
        Console.WriteLine();
        Console.WriteLine("Total: " + string.Join(", ", scan.Stores.Select(s => $"{s.Store} {s.Games.Count}")) + $" = {scan.Games.Count}");
        if (save)
        {
            var library = new SqliteGameLibrary(SqliteGameLibrary.DefaultPath(paths), log);
            var summary = library.Merge(scan.Stores, DateTime.UtcNow);
            Console.WriteLine($"Saved to {library.DatabasePath}: {summary}");
        }
        else Console.WriteLine("(not saved; add --save to merge this into " + SqliteGameLibrary.DefaultPath(paths) + ")");
        return 0;
    }

    /// <summary>
    /// maru-agent library online [--save]: the scan, then the same online look the shell runs
    /// after every scan (LibraryEnricher): the Steam store (no key), then SteamGridDB and IGDB
    /// with the keys saved on the API keys page (keys.dat; only where each comes from is
    /// shown). Only what a game lacks is asked for, at a polite pace, with answers cached
    /// under cache\. Prints what each game got and from where. --save starts from the saved
    /// library (so nothing it already has is asked again), downloads the images into the
    /// artwork cache and merges everything into library.db. Without --save the saved library
    /// is not opened and the images stay addresses.
    /// </summary>
    public static int Online(IAppPaths paths, bool save, ILogger log, Couch.Core.Settings.CouchSettings? settings = null)
    {
        var options = settings is null ? new Couch.Library.Enrichment.EnrichOptions() : Couch.Library.Enrichment.EnrichOptions.From(settings);
        if (!options.UseSteamStore && !options.UseOnlineArtwork)
        {
            Console.WriteLine("UseSteamStoreMetadata and UseOnlineGameArtwork are off in settings.json; nothing asked online.");
            return 0;
        }
        // A command waits for the whole library; the shell's scans keep the two-minute budget.
        options = options with { Budget = TimeSpan.FromMinutes(30) };
        var scan = LibraryScan.RunOnThisPc(log, settings is null ? null : LibraryScanOptions.From(settings));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName + "/" + (typeof(LibraryCommand).Assembly.GetName().Version?.ToString(3) ?? "0"));
        var keys = new Couch.Library.Enrichment.OnlineKeys(Couch.Platform.Windows.Secrets.DpapiProtector.OpenStore(paths));
        var online = Couch.Library.Enrichment.OnlineDetails.Create(http, paths, keys, options, log,
            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable, downloadImages: save,
            tokenStore: Couch.Platform.Windows.Secrets.DpapiProtector.OpenTokenStore(Couch.Library.Enrichment.OnlineDetails.TokenPath(paths)));
        SqliteGameLibrary? library = save ? new SqliteGameLibrary(SqliteGameLibrary.DefaultPath(paths), log) : null;
        var saved = library?.AllAutomatic().ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        Console.WriteLine("Asking the Steam store, then SteamGridDB and IGDB (with the keys saved on this PC), for what each game lacks:");
        var result = online.Enricher.EnrichAsync(scan, saved is null ? null : id => saved.GetValueOrDefault(id)).GetAwaiter().GetResult();
        var found = result.Games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
        foreach (var g in result.Scan.Games)
        {
            var a = g.Artwork;
            string art = string.Concat(a.Cover is null ? "-" : "C", a.Hero is null ? "-" : "H", a.Logo is null ? "-" : "L");
            string details = string.Concat(g.Info.Description is null ? "-" : "S", g.Info.AgeRating is null ? "-" : "R");
            string got = found.TryGetValue(g.Id, out var e) ? e.ToString() : "nothing asked (it lacks nothing)";
            Console.WriteLine($"  {g.Name,-42} art:{art} details:{details} {g.Info.AgeRating?.Badge,-8} <- {got}");
        }
        if (result.Offline) Console.WriteLine("Offline: nothing was asked. The next run tries again.");
        else if (result.Unreachable) Console.WriteLine("A service could not be reached; the games after it wait for the next run.");
        Console.WriteLine($"({online.SteamClient.NetworkRequests} Steam store, {online.SteamGridDb.Http.NetworkRequests} SteamGridDB and "
                          + $"{online.Igdb.Http.NetworkRequests} IGDB requests went to the network; the rest came from the cache)");
        if (library is null)
        {
            Console.WriteLine("(not saved; add --save to download the artwork and merge into " + SqliteGameLibrary.DefaultPath(paths) + ")");
            return 0;
        }
        Console.WriteLine($"Saved to {library.DatabasePath}: {library.Merge(result.Scan.Stores, DateTime.UtcNow)}");
        return 0;
    }
}
