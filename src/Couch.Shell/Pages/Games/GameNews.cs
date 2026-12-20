using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// "What's new" for the game page: Steam's public news (SteamNewsClient, no key), Steam games only,
/// off with UseSteamStoreMetadata. Asked off the interface thread, once per page; kept on disk
/// for SteamNewsClient.Fresh.
/// </summary>
public static class GameNews
{
    private static readonly Lazy<SteamNewsClient?> Client = new(() =>
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName);
        var paths = Couch.Platform.Windows.WindowsAppPaths.Create();
        return new SteamNewsClient(http, new SteamStoreCache(SteamNewsClient.DefaultDirectory(paths)) { MaxAge = SteamNewsClient.Fresh },
            Couch.Shell.Host.ShellHost.Current?.Log ?? Serilog.Core.Logger.None);
    });

    private static readonly Lazy<Couch.Library.Games.SteamAchievementRarity?> Rarity = new(() =>
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return null;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName);
        var paths = Couch.Platform.Windows.WindowsAppPaths.Create();
        return new Couch.Library.Games.SteamAchievementRarity(http,
            new SteamStoreCache(Couch.Library.Games.SteamAchievementRarity.DefaultDirectory(paths)) { MaxAge = Couch.Library.Games.SteamAchievementRarity.Fresh },
            Couch.Shell.Host.ShellHost.Current?.Log ?? Serilog.Core.Logger.None);
    });

    /// <summary>How rare each achievement of a Steam game is (public, no key); empty without Steam's answer.</summary>
    public static Task<IReadOnlyDictionary<string, double>> RarityAsync(string appId, CancellationToken ct) =>
        Rarity.Value is { } r ? r.PercentagesAsync(appId, ct) : Task.FromResult<IReadOnlyDictionary<string, double>>(new Dictionary<string, double>());

    /// <summary>"Rarest you have: Name · 3.1% of players" (a whole number from 10% up).</summary>
    public static string RarestLine(Couch.Library.Games.Achievement a, double percent) =>
        $"{a.Name} · {(percent < 10 ? percent.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) : percent.ToString("0", System.Globalization.CultureInfo.CurrentCulture))}% of players have it";

    /// <summary>Whether the page asks at all: a Steam game, the setting on.</summary>
    public static bool Applies(Game game, bool storeDetailsOn) => storeDetailsOn && game.Store == GameStore.Steam && game.StoreId.Length > 0;

    public static Task<IReadOnlyList<SteamNewsItem>> LatestAsync(Game game, CancellationToken ct) =>
        Client.Value is { } c ? c.LatestAsync(game.StoreId, ct) : Task.FromResult<IReadOnlyList<SteamNewsItem>>([]);

    /// <summary>The small line over a news title: "3 days ago · Patch notes", and "New since you last played" when it is.</summary>
    public static string When(SteamNewsItem item, DateTime? lastPlayedUtc, DateTime nowUtc, TimeZoneInfo? zone = null)
    {
        string s = GameText.LastPlayed(item.DateUtc, nowUtc, zone);
        if (item.PatchNotes) s += " · Patch notes";
        if (lastPlayedUtc is { } played && item.DateUtc > played) s += " · New since you last played";
        return s;
    }
}

/// <summary>Where the game page looks for your own screenshots (GameCaptures): Steam's folder from the registry, and Videos.</summary>
public static class GameCaptureFolders
{
    private static readonly Lazy<Couch.Library.Games.CaptureFolders> Found = new(() =>
    {
        if (!OperatingSystem.IsWindows()) return Couch.Library.Games.CaptureFolders.None;
        string? steam = new Couch.Library.Windows.WindowsRegistryReader().GetValue(Couch.Library.Import.RegistryHive.CurrentUser, Couch.Library.Import.SteamImporter.RegistryKey, "SteamPath");
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return new(string.IsNullOrWhiteSpace(steam) ? null : steam.Replace('/', Path.DirectorySeparatorChar), videos.Length > 0 ? videos : null);
    });

    public static Couch.Library.Games.CaptureFolders Current => Found.Value;
}
