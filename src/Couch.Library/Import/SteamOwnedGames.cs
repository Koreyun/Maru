using System.Globalization;
using System.Net;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Import;

/// <summary>One game the account owns, as Steam's Web API lists it.</summary>
public sealed record SteamOwnedGame(string AppId, string Name, TimeSpan PlayTime, DateTime? LastPlayedUtc);

/// <summary>What asking for the owned games gave: the games, or why there are none (plain words), and whether it was asked at all.</summary>
public sealed record SteamOwnedResult(IReadOnlyList<SteamOwnedGame> Games, bool Asked, string Note)
{
    public static SteamOwnedResult NotAsked(string why) => new([], false, why);
}

/// <summary>
/// The Steam games you own that are not installed.
/// <para>
/// <b>Where the list comes from.</b> Steam keeps no reliable list of owned games on this PC:
/// appcache\licensecache is encrypted per account; appinfo.vdf holds every app the client has
/// seen (store pages included, not only owned ones; 961 KB on the test PC for 4 installed games);
/// localconfig.vdf lists only apps that were played or asked for a ticket; and
/// appcache\librarycache is undocumented art, also for apps that are not owned. So the list comes
/// from Steam's Web API, IPlayerService/GetOwnedGames, with the person's own key (keys.dat,
/// "Steam:ApiKey") and Steam ID (keys.dat "Steam:Id", else the account loginusers.vdf marks as
/// signed in last, as the play time is read). Without a key, the only owned games Maru knows are
/// the Steam games in its own library that are no longer installed.
/// </para>
/// The key goes in the address Steam asks for; that address is never logged.
/// </summary>
public sealed class SteamOwnedGames(HttpClient http, string apiKey, string steamId64, ILogger log)
{
    public const string ApiBase = "https://api.steampowered.com/";

    public async Task<SteamOwnedResult> GetAsync(CancellationToken ct = default)
    {
        string url = ApiBase + "IPlayerService/GetOwnedGames/v1/?include_appinfo=1&include_played_free_games=1&format=json"
            + "&steamid=" + Uri.EscapeDataString(steamId64) + "&key=" + Uri.EscapeDataString(apiKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Done(new([], true, "Steam did not accept the Web API key."));
            if (!response.IsSuccessStatusCode)
                return Done(new([], true, $"Steam answered {(int)response.StatusCode}; the games you own are looked for again later."));
            string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return Done(Parse(body));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Done(new([], true, "Steam could not be reached; the games you own are looked for again later."));
        }
        catch (Exception ex) when (OddAnswer(ex))
        {
            return Done(new([], true, "Steam's answer could not be read."));
        }
    }

    /// <summary>
    /// What reading an answer that is JSON but not the expected one throws: "null" or a list where an
    /// object should be, text where a number should be, a date past year 9999.
    /// </summary>
    internal static bool OddAnswer(Exception ex) =>
        ex is JsonException or InvalidOperationException or ArgumentOutOfRangeException or FormatException or OverflowException;

    private SteamOwnedResult Done(SteamOwnedResult r)
    {
        log.Line($"steam: owned games from the Web API for {steamId64}: {r.Games.Count} ({r.Note})");
        return r;
    }

    /// <summary>GetOwnedGames' answer: {"response":{"game_count":2,"games":[{"appid":10,"name":"…","playtime_forever":5,"rtime_last_played":…}]}}.</summary>
    public static SteamOwnedResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array)
            // A private profile's game details give an empty response, not an error.
            return new([], true, "Steam listed no games. The profile's game details may be private.");
        var list = new List<SteamOwnedGame>();
        foreach (var g in games.EnumerateArray())
        {
            if (!g.TryGetProperty("appid", out var idEl) || !idEl.TryGetInt64(out long id)) continue;
            string appId = id.ToString(CultureInfo.InvariantCulture);
            string name = g.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s.Trim() : "Steam app " + appId;
            long minutes = g.TryGetProperty("playtime_forever", out var p) && p.TryGetInt64(out long m) ? m : 0;
            long last = g.TryGetProperty("rtime_last_played", out var l) && l.TryGetInt64(out long t) ? t : 0;
            list.Add(new(appId, name, TimeSpan.FromMinutes(Math.Max(0, minutes)), last > 0 ? DateTimeOffset.FromUnixTimeSeconds(last).UtcDateTime : null));
        }
        return new(list, true, $"{list.Count} games listed");
    }

    /// <summary>
    /// The Steam games owned and not installed, as library games (Installed false, nothing to
    /// launch): the Web API's owned games and the library's own Steam games no longer installed,
    /// less every app Steam has a manifest for (installed or downloading), the apps Maru never
    /// shows (redistributables, Proton, SteamVR) and hidden games. A to Z.
    /// </summary>
    public static IReadOnlyList<Game> NotInstalled(IEnumerable<SteamOwnedGame> owned, IEnumerable<Game> library, IReadOnlySet<string> onThisPc, IEnumerable<string>? ignored = null)
    {
        var skip = new HashSet<string>(ignored ?? new SteamImportOptions().IgnoredAppIds, StringComparer.Ordinal);
        var byId = new Dictionary<string, Game>(StringComparer.Ordinal);
        var libraryGames = library.Where(g => g.Store == GameStore.Steam).ToList();
        var hidden = libraryGames.Where(g => g.IsHidden).Select(g => g.StoreId).ToHashSet(StringComparer.Ordinal);
        foreach (var g in libraryGames.Where(g => !g.Installed && !g.IsHidden)) byId[g.StoreId] = g with { Launch = new LaunchTarget() };
        foreach (var o in owned)
        {
            if (byId.ContainsKey(o.AppId) || hidden.Contains(o.AppId)) continue;
            if (libraryGames.Any(g => g.StoreId == o.AppId && g.Installed)) continue;
            byId[o.AppId] = new Game
            {
                Id = Game.MakeId(GameStore.Steam, o.AppId),
                Store = GameStore.Steam,
                StoreId = o.AppId,
                Name = o.Name,
                Installed = false,
                StorePlayTime = o.PlayTime,
                LastPlayedUtc = o.LastPlayedUtc,
            };
        }
        return [.. byId.Values
            .Where(g => !onThisPc.Contains(g.StoreId) && !skip.Contains(g.StoreId))
            .OrderBy(g => g.Name, GameBrowse.NameOrder)];
    }

    /// <summary>The 64-bit Steam ID to ask for: the one saved, else the account loginusers.vdf marks as signed in last; null when neither is known.</summary>
    public static string? SteamIdFor(string? saved, ILibraryFiles files, string? steamPath)
    {
        if (saved is { Length: > 0 } s && long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > SteamLocalConfig.SteamId64Base)
            return s.Trim();
        if (steamPath is null) return null;
        string file = PathText.Join(steamPath, @"config\loginusers.vdf");
        try { return files.FileExists(file) ? SteamLocalConfig.PickUser(SteamLocalConfig.ParseLoginUsers(files.ReadAllText(file)))?.SteamId64 : null; }
        catch (Exception) { return null; }
    }
}

/// <summary>Hands a steam:// address to Steam (the shell's opener in the app; a fake in tests).</summary>
public interface ISteamClient
{
    /// <summary>Opens the address; false (with the reason logged) when it could not be handed over.</summary>
    bool Open(string uri);
}

/// <summary>
/// Install with Steam: Maru never downloads anything itself; it hands
/// steam://install/&lt;appid&gt; to Steam, which asks where to install and then downloads, and the
/// game shows under Downloads and joins the library when it is done.
/// </summary>
public static class SteamInstall
{
    public static string Uri(string appId) => "steam://install/" + appId;

    /// <summary>Hands the install to Steam and logs before and after.</summary>
    public static bool Request(ISteamClient client, Game game, ILogger log)
    {
        if (game.Store != GameStore.Steam || game.StoreId.Length == 0 || !game.StoreId.All(char.IsAsciiDigit))
        {
            log.Warn($"steam: {game.Name} ({game.Id}) is not a Steam game; nothing to install");
            return false;
        }
        string uri = Uri(game.StoreId);
        log.Line($"steam: install {game.Name} ({game.StoreId}): installed {game.Installed}; handing {uri} to Steam");
        bool ok;
        try { ok = client.Open(uri); }
        catch (Exception ex) { log.Warn($"steam: {uri} could not be handed over: {ex.GetType().Name}: {ex.Message}"); ok = false; }
        log.Line($"steam: install {game.Name}: {(ok ? "Steam has it" : "not handed over")}");
        return ok;
    }
}

/// <summary>The real hand-off: the address to Windows' shell, which gives it to Steam.</summary>
public sealed class ShellSteamClient(ILogger log) : ISteamClient
{
    public bool Open(string uri)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Warn($"steam: Windows could not open {uri}: {ex.Message}");
            return false;
        }
    }
}

/// <summary>A dry run of the hand-off: logs "dry-run: would open steam://install/…" and opens nothing (tests, pictures, test instances).</summary>
public sealed class DryRunSteamClient(ILogger log) : ISteamClient
{
    public List<string> Opened { get; } = [];

    public bool Open(string uri)
    {
        Opened.Add(uri);
        log.Line(Couch.Core.Session.DryRun.Prefix + "open " + uri);
        return true;
    }
}
