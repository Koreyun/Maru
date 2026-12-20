using System.Globalization;
using System.Text.Json;
using Couch.Core.Browse;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Library.Metadata;
using Serilog;

namespace Couch.Library.Import;

/// <summary>
/// What asking for the wishlist gave: the games, or why there are none (plain words), whether Steam
/// was asked at all, and whether it answered (only an answer is kept: a failed read keeps the last one).
/// </summary>
public sealed record SteamWishlistResult(IReadOnlyList<WishlistGame> Games, bool Asked, string Note, bool Answered = false)
{
    public static SteamWishlistResult NotAsked(string why) => new([], false, why);
}

/// <summary>
/// The person's Steam wishlist with each game's release (docs/FEATURE-GAPS-2026-11-19.md item 10,
/// "Out this week"). No key: IWishlistService/GetWishlist answers for a profile whose game
/// details are public, and IStoreBrowseService/GetItems gives the names, release dates and
/// pictures, up to <see cref="Batch"/> games a call. The Steam ID is the one saved on this PC
/// (keys.dat "Steam:Id"), else the account loginusers.vdf marks as signed in last
/// (<see cref="SteamOwnedGames.SteamIdFor"/>); it is never in the repository.
/// </summary>
public sealed class SteamWishlist(HttpClient http, string steamId64, ILogger log)
{
    public const string ApiBase = "https://api.steampowered.com/";
    public const int Batch = 50;

    public async Task<SteamWishlistResult> GetAsync(CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            string list = await GetText(ApiBase + "IWishlistService/GetWishlist/v1/?steamid=" + Uri.EscapeDataString(steamId64), timeout.Token).ConfigureAwait(false);
            var ids = ParseWishlist(list);
            if (ids.Count == 0)
                return Done(new([], true, "Steam listed no wishlist. It is empty, or the profile's game details are private.", Answered: true));
            var games = new List<WishlistGame>();
            foreach (var chunk in ids.Chunk(Batch))
                games.AddRange(ParseItems(await GetText(ItemsUrl(chunk), timeout.Token).ConfigureAwait(false)));
            return Done(new(games, true, $"{games.Count} of {ids.Count} wishlist games read", Answered: true));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            return Done(new([], true, $"Steam answered {(int)ex.StatusCode}; the wishlist is looked for again later."));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Done(new([], true, "Steam could not be reached; the wishlist is looked for again later."));
        }
        catch (Exception ex) when (SteamOwnedGames.OddAnswer(ex))
        {
            return Done(new([], true, "Steam's answer could not be read."));
        }
    }

    private async Task<string> GetText(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private SteamWishlistResult Done(SteamWishlistResult r)
    {
        log.Line($"steam: wishlist for the account ending {Masked(steamId64)}: {r.Games.Count} games ({r.Note})");
        return r;
    }

    /// <summary>A Steam ID for the log: its last four digits only ("…5471").</summary>
    public static string Masked(string steamId64) => steamId64.Length <= 4 ? steamId64 : "…" + steamId64[^4..];

    /// <summary>GetItems for these apps, asking for the release and the pictures; the store's English names, this PC's region.</summary>
    public static string ItemsUrl(IEnumerable<string> appIds)
    {
        string country = "US";
        try { country = RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch (ArgumentException) { }
        var input = new
        {
            ids = appIds.Select(id => new { appid = long.Parse(id, CultureInfo.InvariantCulture) }).ToArray(),
            context = new { language = "english", country_code = country },
            data_request = new { include_release = true, include_assets = true },
        };
        return ApiBase + "IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(JsonSerializer.Serialize(input));
    }

    /// <summary>GetWishlist's answer: {"response":{"items":[{"appid":10,"priority":0,"date_added":…}]}}; the app ids in Steam's order.</summary>
    public static IReadOnlyList<string> ParseWishlist(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return []; // an empty or private wishlist answers {"response":{}}
        var ids = new List<string>();
        foreach (var it in items.EnumerateArray())
            if (it.TryGetProperty("appid", out var a) && a.TryGetInt64(out long id) && id > 0)
                ids.Add(id.ToString(CultureInfo.InvariantCulture));
        return [.. ids.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// GetItems' answer: {"response":{"store_items":[{"appid":…,"success":1,"name":"…","release":
    /// {"steam_release_date":…,"is_coming_soon":true,"coming_soon_display":"date_full"},"assets":
    /// {"asset_url_format":"steam/apps/10/${FILENAME}?t=…","library_capsule":"…","main_capsule":"…","header":"…"}}]}}.
    /// A game not out yet has an exact day only when coming_soon_display is "date_full"
    /// ("date_year", "date_quarter", "date_month" and "text_comingsoon" are not a day).
    /// </summary>
    public static IReadOnlyList<WishlistGame> ParseItems(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("store_items", out var items) || items.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<WishlistGame>();
        foreach (var it in items.EnumerateArray())
        {
            if (it.TryGetProperty("success", out var ok) && ok.TryGetInt32(out int s) && s != 1) continue;
            if (!it.TryGetProperty("appid", out var a) || !a.TryGetInt64(out long id)) continue;
            string appId = id.ToString(CultureInfo.InvariantCulture);
            string name = it.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } nm ? nm.Trim() : "Steam app " + appId;
            DateTime? release = null;
            bool comingSoon = it.TryGetProperty("is_coming_soon", out var cs) && cs.ValueKind == JsonValueKind.True, exact = !comingSoon;
            if (it.TryGetProperty("release", out var r))
            {
                if (r.TryGetProperty("steam_release_date", out var d) && d.TryGetInt64(out long t) && t > 0)
                    release = DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime;
                if (r.TryGetProperty("is_coming_soon", out var rcs)) comingSoon = rcs.ValueKind == JsonValueKind.True;
                exact = !comingSoon || (r.TryGetProperty("coming_soon_display", out var cd) && cd.GetString() == "date_full");
            }
            string? poster = null, wide = null;
            if (it.TryGetProperty("assets", out var assets) && assets.TryGetProperty("asset_url_format", out var f) && f.GetString() is { Length: > 0 } format)
            {
                poster = Asset(format, assets, "library_capsule");
                wide = Asset(format, assets, "main_capsule") ?? Asset(format, assets, "header"); // 616x353: about 16:9, as Home's wide tiles
            }
            list.Add(new WishlistGame(appId, name, release, comingSoon, exact, poster, wide));
        }
        return list;
    }

    /// <summary>A picture's address from the store's format ("steam/apps/10/${FILENAME}?t=…") on Steam's image CDN, or null.</summary>
    private static string? Asset(string format, JsonElement assets, string key) =>
        assets.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } file && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '.' or '-')
            ? SteamStore.Cdn[..SteamStore.Cdn.IndexOf("steam/apps/", StringComparison.Ordinal)] + format.Replace("${FILENAME}", file, StringComparison.Ordinal)
            : null;
}

/// <summary>
/// The last wishlist read, kept on this PC (wishlist.json in Maru's data folder) so Home shows the
/// row at once and Steam is asked at most every <see cref="FreshFor"/>. A file that cannot be read
/// counts as none.
/// </summary>
public sealed class SteamWishlistCache(IFileSystem files, string path)
{
    public const string FileName = "wishlist.json";
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(6);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Saved(string SteamId, DateTime ReadUtc, List<WishlistGame> Games);

    /// <summary>The games kept for this Steam ID and when they were read, or null (none, another account's, or unreadable).</summary>
    public (IReadOnlyList<WishlistGame> Games, DateTime ReadUtc)? Load(string steamId64)
    {
        try
        {
            if (!files.FileExists(path)) return null;
            var s = JsonSerializer.Deserialize<Saved>(files.ReadAllText(path), Json);
            return s is null || s.SteamId != steamId64 ? null : (s.Games ?? [], s.ReadUtc);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return null; }
    }

    public void Save(string steamId64, IReadOnlyList<WishlistGame> games, DateTime readUtc)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) files.CreateDirectory(dir);
        files.WriteAllText(path, JsonSerializer.Serialize(new Saved(steamId64, readUtc, [.. games]), Json));
    }

    /// <summary>Whether Steam is due to be asked again: nothing kept, or kept longer than <see cref="FreshFor"/> ago (or in the future: the clock moved).</summary>
    public static bool Due(DateTime? readUtc, DateTime nowUtc) => readUtc is not { } r || nowUtc - r >= FreshFor || r > nowUtc;
}
