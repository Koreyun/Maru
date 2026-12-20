using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Windows;
using Serilog;

namespace Couch.Library;

/// <summary>Which stores to read. Each importer can be switched off.</summary>
public sealed record LibraryScanOptions
{
    public bool ImportSteam { get; init; } = true;
    public bool ImportEpic { get; init; } = true;
    public bool ImportGog { get; init; } = true;

    /// <summary>Read GOG Galaxy's database (play time, last played, genres) when Galaxy is installed.</summary>
    public bool ReadGogGalaxy { get; init; } = true;

    /// <summary>Experimental (see XboxImporter): on, but its games are flagged.</summary>
    public bool ImportXbox { get; init; } = true;

    public SteamImportOptions Steam { get; init; } = new();

    /// <summary>Folders whose sub folders are games installed outside any store (the GameFolders setting).</summary>
    public IReadOnlyList<string> GameFolders { get; init; } = [];

    /// <summary>
    /// <see cref="GameFolders"/> came from the settings, so an empty list means there are none any more
    /// and the games found in one before are no longer installed. False: the settings were not read.
    /// </summary>
    public bool GameFoldersKnown { get; init; }

    /// <summary>Genres and artwork from the Steam store's public pages (no key); see SteamStoreMetadata.</summary>
    public bool UseSteamStoreMetadata { get; init; } = true;

    /// <summary>
    /// The play time the saved library already has for a game id (Maru's own sessions and the
    /// store's figure), for the duplicate step: the copy someone has played is the one kept.
    /// Null: only what the scan itself read counts.
    /// </summary>
    public Func<string, TimeSpan>? PlayedBefore { get; init; }

    /// <summary>From a load of the settings: folders it could not read are not known, and their games stay.</summary>
    public static LibraryScanOptions From(Couch.Core.Settings.SettingsLoadResult load) =>
        From(load.Settings, !load.FileUnreadable && !load.NotValid.Contains(nameof(Couch.Core.Settings.CouchSettings.GameFolders)));

    public static LibraryScanOptions From(Couch.Core.Settings.CouchSettings s, bool foldersKnown = true) => new() { GameFolders = s.GameFolders, GameFoldersKnown = foldersKnown, UseSteamStoreMetadata = s.UseSteamStoreMetadata };
}

public sealed record LibraryScanResult(IReadOnlyList<ImportResult> Stores)
{
    public IReadOnlyList<Game> Games => [.. Stores.SelectMany(s => s.Games)];
}

/// <summary>
/// Reads every enabled store's installed games, read only: nothing is launched, written or
/// changed. One store failing never stops the others; its failure is a problem line.
/// </summary>
public static class LibraryScan
{
    public static IReadOnlyList<IGameImporter> Importers(ILibraryFiles files, IRegistryReader registry, LibraryScanOptions options, Func<GalaxyData?>? galaxy = null)
    {
        var list = new List<IGameImporter>();
        if (options.ImportSteam) list.Add(new SteamImporter(files, registry, options.Steam));
        if (options.ImportEpic) list.Add(new EpicImporter(files, registry));
        if (options.ImportGog) list.Add(new GogImporter(files, registry, options.ReadGogGalaxy ? galaxy : null));
        if (options.ImportXbox) list.Add(new XboxImporter(files, registry));
        // Last, so a store's own entry wins over the same folder found by name.
        if (options.GameFolders.Count > 0 || options.GameFoldersKnown) list.Add(new FolderImporter(files, options.GameFolders));
        return list;
    }

    /// <param name="playedBefore">The saved play time per game id, for the duplicate step (<see cref="LibraryScanOptions.PlayedBefore"/>).</param>
    public static LibraryScanResult Run(IEnumerable<IGameImporter> importers, ILogger log, Func<string, TimeSpan>? playedBefore = null)
    {
        var results = RunEach(importers, log);
        return new LibraryScanResult(KeepOneOfEachGame(DropFolderGamesKnownToAStore(results, log), playedBefore, log));
    }

    /// <summary>
    /// The same game from two sources (a Steam copy and a copy in a game folder, say), by its name
    /// with case, spaces, punctuation and ™ ® © left out: only one stays in the scan, so the
    /// library shows one tile. The rule: the copy with the most play time (the store's figure or
    /// the saved library's, see <paramref name="playedBefore"/>) is kept; with none, or the same,
    /// the first source (Steam, Epic, GOG, Xbox, then game folders). The other is left out of
    /// this scan, so a copy already saved is marked not installed and kept for its history, never
    /// deleted. Each decision is logged. Copies within one store are left alone (they are
    /// different apps). Public for tests.
    /// </summary>
    public static List<ImportResult> KeepOneOfEachGame(List<ImportResult> results, Func<string, TimeSpan>? playedBefore, ILogger log)
    {
        var copies = results.SelectMany((r, order) => r.Games.Select(g => (Game: g, Order: order)))
            .GroupBy(c => SameGameKey(c.Game.Name))
            .Where(g => g.Key.Length > 0 && g.Select(c => c.Game.Store).Distinct().Count() > 1);
        var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in copies)
        {
            TimeSpan Played(Game g)
            {
                var saved = playedBefore?.Invoke(g.Id) ?? TimeSpan.Zero;
                return g.StorePlayTime > saved ? g.StorePlayTime : saved;
            }
            var ranked = group.OrderByDescending(c => Played(c.Game)).ThenBy(c => c.Order).ToList();
            var keep = ranked[0].Game;
            foreach (var (other, _) in ranked.Skip(1).Where(c => c.Game.Store != keep.Store))
            {
                dropped.Add(other.Id);
                string why = Played(keep) > Played(other)
                    ? $"it has the play time ({Hours(Played(keep))} against {Hours(Played(other))})"
                    : "neither has more play time, and it comes first (Steam, Epic, GOG, Xbox, then game folders)";
                log.Line($"library: duplicate: {keep.Name} is in {keep.Store} and {other.Store}; kept the {keep.Store} copy ({keep.Id}) because {why}; the {other.Store} copy ({other.Id}) is left out and kept only for its history");
            }
        }
        if (dropped.Count == 0) return results;
        return [.. results.Select(r => r with { Games = [.. r.Games.Where(g => !dropped.Contains(g.Id))] })];
    }

    private static string Hours(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0.#} h" : $"{t.TotalMinutes:0} min";

    /// <summary>A game's name for the duplicate step: lower case letters and digits only ("The Witcher 3: Wild Hunt" = "the witcher 3 wild hunt").</summary>
    public static string SameGameKey(string name) =>
        new([.. name.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>
    /// A folder game that is also a store's install (a Steam library inside a game folder,
    /// say) is left to the store, which knows how to launch and update it.
    /// </summary>
    private static List<ImportResult> DropFolderGamesKnownToAStore(List<ImportResult> results, ILogger log)
    {
        var storeDirs = results.Where(r => r.Store != GameStore.Folder)
            .SelectMany(r => r.Games).Select(g => g.InstallDirectory).OfType<string>()
            .Select(d => d.TrimEnd('\\') + "\\").ToList();
        for (int i = 0; i < results.Count; i++)
        {
            var r = results[i];
            if (r.Store != GameStore.Folder) continue;
            var kept = new List<Game>();
            foreach (var g in r.Games)
            {
                string dir = (g.InstallDirectory ?? "").TrimEnd('\\') + "\\";
                bool known = storeDirs.Any(s => dir.StartsWith(s, StringComparison.OrdinalIgnoreCase) || s.StartsWith(dir, StringComparison.OrdinalIgnoreCase));
                if (known) log.Line($"library: folder: {g.Name} is already known to a store; left to the store");
                else kept.Add(g);
            }
            results[i] = r with { Games = kept };
        }
        return results;
    }

    private static List<ImportResult> RunEach(IEnumerable<IGameImporter> importers, ILogger log)
    {
        var results = new List<ImportResult>();
        foreach (var importer in importers)
        {
            ImportResult r;
            try { r = importer.Import(); }
            catch (Exception ex)
            {
                r = new ImportResult(importer.Store, false, [], [], [$"{importer.Store.ToString().ToLowerInvariant()}: import failed: {ex.Message}"], importer.Experimental);
            }
            foreach (var n in r.Notes) log.Line("library: " + n);
            foreach (var p in r.Problems) log.Warn("library: " + p);
            log.Line($"library: {r.Store}: {r.Games.Count} games{(r.StoreFound ? "" : " (store not found)")}{(r.Experimental ? " (experimental importer)" : "")}");
            results.Add(r);
        }
        return results;
    }

    /// <summary>
    /// Fills in images from local sources only (Steam's library cache, the Xbox package's
    /// own logos); never goes online.
    /// </summary>
    public static async Task<LibraryScanResult> AddLocalArtworkAsync(LibraryScanResult scan, IEnumerable<IArtworkProvider> localProviders, ILogger log)
    {
        var resolver = new ArtworkResolver(localProviders.Where(p => p.IsLocal), new ArtworkOptions { UseOnlineArtwork = false }, log);
        var stores = new List<ImportResult>();
        foreach (var store in scan.Stores)
        {
            var games = new List<Game>();
            foreach (var g in store.Games) games.Add(g with { Artwork = await resolver.ResolveAsync(g).ConfigureAwait(false) });
            stores.Add(store with { Games = games });
        }
        return new LibraryScanResult(stores);
    }

    /// <summary>The real stores on this PC (files and registry, read only), with local artwork.</summary>
    [SupportedOSPlatform("windows")]
    public static LibraryScanResult RunOnThisPc(ILogger log, LibraryScanOptions? options = null)
    {
        options ??= new LibraryScanOptions();
        var files = new PhysicalLibraryFiles();
        var registry = new WindowsRegistryReader();
        var scan = Run(Importers(files, registry, options, GogImporter.RealGalaxy()), log, options.PlayedBefore);
        string? steam = new SteamImporter(files, registry, options.Steam).FindSteam();
        return AddLocalArtworkAsync(scan, [new SteamLocalArtwork(files, steam)], log).GetAwaiter().GetResult();
    }
}
