using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Library.Metadata;

/// <summary>One piece of a game's news: a patch note or an announcement, as plain words.</summary>
/// <param name="Excerpt">The first lines, without Steam's markup, links or pictures.</param>
/// <param name="PatchNotes">Steam tagged it as patch notes.</param>
/// <param name="Body">All of it Steam sent (it cuts posts at 600 characters), as plain words, for reading in full.</param>
public sealed record SteamNewsItem(string Title, string Excerpt, DateTime DateUtc, bool PatchNotes, string Body = "");

/// <summary>
/// "What's new" on a game's page: the latest news for a
/// Steam game from Steam's public news API (ISteamNews/GetNewsForApp, no key, no sign-in), with
/// its markup taken out. Only the game's own announcements are kept (Steam's community feed),
/// not press articles from other sites. Answers are kept on disk for <see cref="Fresh"/>, so a
/// page opened again asks nothing; a failure shows nothing and is logged once per game.
/// Behind the UseSteamStoreMetadata setting, like the store's other details.
/// </summary>
public sealed class SteamNewsClient(HttpClient http, SteamStoreCache cache, ILogger log)
{
    public const string ApiBase = "https://api.steampowered.com/";

    /// <summary>How long an answer is kept before it is asked for again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromHours(6);

    /// <summary>Items shown on a page.</summary>
    public const int Shown = 3;

    /// <summary>The longest excerpt, in characters (about two lines at the page's width).</summary>
    public const int ExcerptLength = 220;

    public static string DefaultDirectory(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "steamnews");

    public static string UrlFor(string appId) =>
        $"{ApiBase}ISteamNews/GetNewsForApp/v2/?appid={Uri.EscapeDataString(appId)}&count=10&maxlength=600&format=json";

    /// <summary>The newest <see cref="Shown"/> items for this Steam app; empty when there are none or Steam did not answer.</summary>
    public async Task<IReadOnlyList<SteamNewsItem>> LatestAsync(string appId, CancellationToken ct = default)
    {
        if (!IsAppId(appId)) return [];
        string key = "news:" + appId;
        string? body = cache.Get(key);
        bool fromCache = body is not null;
        if (body is null)
        {
            try
            {
                using var r = await http.GetAsync(UrlFor(appId), ct).ConfigureAwait(false);
                if (r.StatusCode != HttpStatusCode.OK)
                {
                    log.Line($"news: Steam answered {(int)r.StatusCode} for app {appId}; nothing shown");
                    return [];
                }
                body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!SteamStoreCache.IsAnswer(body)) { log.Line($"news: Steam's answer for app {appId} was not one it gives; nothing shown"); return []; }
                cache.Put(key, body);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                if (ct.IsCancellationRequested) return [];
                log.Line($"news: Steam could not be reached for app {appId} ({ex.GetType().Name}); nothing shown");
                return [];
            }
        }
        var items = Parse(appId, body);
        log.Line($"news: app {appId}: {items.Count} item(s){(fromCache ? " (kept on disk)" : "")}");
        return items;
    }

    private static bool IsAppId(string id) => id.Length is > 0 and < 12 && id.All(char.IsAsciiDigit);

    /// <summary>The game's own announcements in Steam's answer, newest first, at most <see cref="Shown"/>.</summary>
    public static IReadOnlyList<SteamNewsItem> Parse(string appId, string json)
    {
        var list = new List<SteamNewsItem>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("appnews", out var news) || !news.TryGetProperty("newsitems", out var items)
                || items.ValueKind != JsonValueKind.Array) return list;
            foreach (var it in items.EnumerateArray())
            {
                if (it.ValueKind != JsonValueKind.Object) continue;
                // feed_type 1 is the game's own Steam community announcements; 0 is press from other sites.
                if (it.TryGetProperty("feed_type", out var ft) && ft.TryGetInt32(out int feed) && feed != 1) continue;
                if (it.TryGetProperty("appid", out var a) && a.TryGetInt64(out long app) && app.ToString(System.Globalization.CultureInfo.InvariantCulture) != appId) continue;
                string title = Plain(Str(it, "title"));
                if (title.Length == 0) continue;
                long date = it.TryGetProperty("date", out var d) && d.TryGetInt64(out long t) ? t : 0;
                bool patch = it.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                    && tags.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && string.Equals(x.GetString(), "patchnotes", StringComparison.OrdinalIgnoreCase));
                string contents = Str(it, "contents");
                list.Add(new SteamNewsItem(title, Excerpt(contents), DateTimeOffset.FromUnixTimeSeconds(date).UtcDateTime, patch, Plain(contents)));
            }
        }
        catch (JsonException) { }
        return list.OrderByDescending(i => i.DateUtc).Take(Shown).ToList();
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>The first words of a news post as plain text, cut at a word near <see cref="ExcerptLength"/>.</summary>
    public static string Excerpt(string contents)
    {
        string s = Plain(contents);
        if (s.Length <= ExcerptLength) return s;
        int cut = s.LastIndexOf(' ', ExcerptLength);
        return s[..(cut > ExcerptLength / 2 ? cut : ExcerptLength)].TrimEnd(',', ';', ':', '.', ' ') + "…";
    }

    /// <summary>
    /// Steam's markup out: [img]…[/img] and [previewyoutube] blocks entirely, then every other
    /// [tag] and &lt;tag&gt;, bare links, Steam's {STEAM_CLAN_IMAGE} paths, HTML entities, and runs of space.
    /// </summary>
    public static string Plain(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = Regex.Replace(text, @"\[(img|previewyoutube|video)[^\]]*\].*?\[/\1\]", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, @"\[/?[a-z0-9*]+(=[^\]]*)?\]", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", " ");
        s = Regex.Replace(s, @"\{STEAM_CLAN_IMAGE\}\S*", " ");
        s = Regex.Replace(s, @"https?://\S+", " ");
        s = WebUtility.HtmlDecode(s);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        // The API's own cut ("...") reads as our ellipsis.
        if (s.EndsWith("...", StringComparison.Ordinal)) s = s[..^3].TrimEnd() + "…";
        return s;
    }
}
