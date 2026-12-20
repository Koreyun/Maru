using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Metadata;

/// <summary>What the Steam store says about one app.</summary>
public sealed record SteamStoreDetails(
    string AppId,
    string Name,
    string? Type,
    IReadOnlyList<string> Genres,
    string? ShortDescription,
    string? HeaderImage,
    string? CapsuleImage,
    string? ReleaseDate)
{
    public IReadOnlyList<string> Developers { get; init; } = [];
    public IReadOnlyList<string> Publishers { get; init; } = [];

    /// <summary>The preferred board's rating (Core AgeRatings.GameBoardOrder), else Steam's required age, else null.</summary>
    public Couch.Core.Browse.AgeRating? AgeRating { get; init; }

    /// <summary>Full-size screenshot URLs, in the store's order (at most <see cref="SteamStoreClient.MaxScreenshots"/>).</summary>
    public IReadOnlyList<string> Screenshots { get; init; } = [];

    /// <summary>The store's categories, in Steam's English names (<see cref="SteamStore.CategoryName"/>); empty when it lists none.</summary>
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Steam's CDN images by the store's naming: the 600x900 library cover, the library hero and the logo.</summary>
    public GameArtwork Artwork => new(
        Cover: SteamStore.CdnImage(AppId, "library_600x900_2x.jpg"),
        Hero: SteamStore.CdnImage(AppId, "library_hero.jpg"),
        Logo: SteamStore.CdnImage(AppId, "logo.png"),
        Header: HeaderImage);

    /// <summary>The details a game keeps (Game.Info): synopsis, who made it, when, its rating, screenshots.</summary>
    public GameInfo Info
    {
        get
        {
            var (date, year) = SteamStore.ParseReleaseDate(ReleaseDate);
            return new GameInfo
            {
                Description = SteamStore.PlainText(ShortDescription),
                Developer = SteamStore.Names(Developers),
                Publisher = SteamStore.Names(Publishers),
                Released = date,
                ReleaseYear = year,
                AgeRating = AgeRating,
                Screenshots = Screenshots,
                Categories = Categories,
            };
        }
    }
}

public sealed record SteamStoreHit(string AppId, string Name);

/// <summary>
/// Answers kept on disk under %LOCALAPPDATA%\Maru\cache\steamstore, one file per request,
/// fresh for <see cref="MaxAge"/>. Store answers change rarely; a scan should not ask again.
/// </summary>
public sealed class SteamStoreCache(string directory, Func<DateTime>? utcNow = null)
{
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(30);

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);

    public string Directory { get; } = directory;

    public static string DefaultDirectory(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "steamstore");

    private string PathFor(string key) =>
        Path.Combine(Directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant() + ".json");

    public string? Get(string key)
    {
        string p = PathFor(key);
        // An answer "from the future" (written while the clock was ahead) is stale, not fresh for good.
        try { return File.Exists(p) && _now() - File.GetLastWriteTimeUtc(p) is var age && age >= TimeSpan.Zero && age < MaxAge ? File.ReadAllText(p) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// Whether a body is worth keeping: a JSON object or list. The store now and then says "null" with
    /// 200, and a hotel's sign-in page answers for it in HTML; kept, either one stood in for the real
    /// answer until it was a month old.
    /// </summary>
    public static bool IsAnswer(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    public void Put(string key, string body)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(PathFor(key), body);
            File.SetLastWriteTimeUtc(PathFor(key), _now());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The Steam store's public endpoints, which need no key (as Playnite's Steam metadata uses):
/// api/appdetails for one app and api/storesearch for a name. Gentle: at most one request per
/// <see cref="MinInterval"/>, and on 429 (too many requests) it waits and tries again with a
/// doubling delay. Every answer is cached on disk.
/// </summary>
public sealed class SteamStoreClient(HttpClient http, SteamStoreCache cache, ILogger log,
    Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? utcNow = null)
{
    public const string StoreBase = "https://store.steampowered.com/api/";

    /// <summary>Screenshots kept per game: enough for a details page's row, few enough to cache.</summary>
    public const int MaxScreenshots = 6;

    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan FirstBackoff { get; init; } = TimeSpan.FromSeconds(5);
    public int MaxRetries { get; init; } = 3;

    /// <summary>The cap shared by every online service (null: none).</summary>
    public Couch.Library.Enrichment.OnlineBudget? Budget { get; init; }

    /// <summary>Requests that settled nothing so far (unreachable, an error status, or held back by the cap).</summary>
    public int Inconclusive { get; private set; }

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;

    /// <summary>Requests that actually went to the network (cached answers are not counted).</summary>
    public int NetworkRequests { get; private set; }

    /// <summary>
    /// The store could not be reached during this run (no network, no answer in time): nothing
    /// more is asked until <see cref="StartRun"/>, so an offline scan stays quiet and quick.
    /// </summary>
    public bool Unreachable { get; private set; }

    /// <summary>A new run (a library scan): try the network again.</summary>
    public void StartRun() => Unreachable = false;

    public async Task<SteamStoreDetails?> DetailsAsync(string appId, CancellationToken ct = default)
    {
        string url = $"{StoreBase}appdetails?appids={Uri.EscapeDataString(appId)}&l=english";
        string? body = await GetAsync(url, ct).ConfigureAwait(false);
        return body is null ? null : ParseDetails(appId, body);
    }

    public async Task<IReadOnlyList<SteamStoreHit>> SearchAsync(string term, CancellationToken ct = default)
    {
        string url = $"{StoreBase}storesearch/?term={Uri.EscapeDataString(term)}&cc=us&l=english";
        string? body = await GetAsync(url, ct).ConfigureAwait(false);
        return body is null ? [] : ParseSearch(body);
    }

    private async Task<string?> GetAsync(string url, CancellationToken ct)
    {
        if (cache.Get(url) is { } cached && SteamStoreCache.IsAnswer(cached)) return cached;
        string? body = await FetchAsync(url, ct).ConfigureAwait(false);
        if (body is null) Inconclusive++;
        return body;
    }

    private async Task<string?> FetchAsync(string url, CancellationToken ct)
    {
        if (Unreachable) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (cache.Get(url) is { } again && SteamStoreCache.IsAnswer(again)) return again;
            if (Unreachable) return null;
            var backoff = FirstBackoff;
            for (int attempt = 0; ; attempt++)
            {
                if (Budget is not null && !Budget.TryTake("the Steam store")) return null;
                var wait = _last + MinInterval - _now();
                if (wait > MinInterval) wait = MinInterval; // the PC's clock was set back since
                if (wait > TimeSpan.Zero) await _delay(wait, ct).ConfigureAwait(false);
                _last = _now();
                NetworkRequests++;
                HttpResponseMessage response;
                try { response = await http.GetAsync(url, ct).ConfigureAwait(false); }
                catch (HttpRequestException ex) { return GaveUp($"could not be reached ({ex.HttpRequestError})"); }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return GaveUp("gave no answer in time"); }
                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRetries)
                    {
                        log.Line($"steam store: asked to slow down (429); waiting {backoff.TotalSeconds:0} s");
                        await _delay(backoff, ct).ConfigureAwait(false);
                        backoff *= 2;
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) { log.Warn($"steam store: answered {(int)response.StatusCode}"); return null; }
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (!SteamStoreCache.IsAnswer(body)) { log.Warn("steam store: the answer was not one it gives; not kept"); return null; }
                    cache.Put(url, body);
                    return body;
                }
            }
        }
        finally { _gate.Release(); }
    }

    private string? GaveUp(string why)
    {
        if (!Unreachable) log.Line($"steam store: {why}; nothing more is asked of it until the next scan");
        Unreachable = true;
        return null;
    }

    public static SteamStoreDetails? ParseDetails(string appId, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty(appId, out var entry) || !entry.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True
                || !entry.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object) return null;
            var genres = new List<string>();
            if (d.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in g.EnumerateArray())
                {
                    // Prefer the id (Steam's fixed genre list, the same names as appinfo.vdf); else the store's English text.
                    string? id = x.TryGetProperty("id", out var i) ? (i.ValueKind == JsonValueKind.String ? i.GetString() : i.GetRawText()) : null;
                    string? name = id is not null && Couch.Library.Import.SteamGenres.Name(id) is { } known ? known
                        : id is "37" or "70" ? null
                        : x.TryGetProperty("description", out var desc) ? desc.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && !genres.Contains(name)) genres.Add(name);
                }
            }
            string? Str(string p) => d.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            string? date = d.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dt) ? dt.GetString() : null;
            List<string> Strings(string p)
            {
                var list = new List<string>();
                if (d.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array)
                    foreach (var x in a.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.String && x.GetString()?.Trim() is { Length: > 0 } v && !list.Contains(v)) list.Add(v);
                return list;
            }
            var shots = new List<string>();
            if (d.TryGetProperty("screenshots", out var sc) && sc.ValueKind == JsonValueKind.Array)
                foreach (var x in sc.EnumerateArray())
                    if (shots.Count < SteamStoreClient.MaxScreenshots && x.ValueKind == JsonValueKind.Object && x.TryGetProperty("path_full", out var full)
                        && full.GetString() is { Length: > 0 } url) shots.Add(url);
            var categories = new List<string>();
            if (d.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                foreach (var x in cats.EnumerateArray())
                {
                    string? id = x.TryGetProperty("id", out var i) ? (i.ValueKind == JsonValueKind.String ? i.GetString() : i.GetRawText()) : null;
                    string? name = SteamStore.CategoryName(id, x.TryGetProperty("description", out var desc) ? desc.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(name) && !categories.Contains(name)) categories.Add(name);
                }
            return new SteamStoreDetails(appId, Str("name") ?? appId, Str("type"), genres, Str("short_description"),
                Str("header_image"), Str("capsule_imagev5") ?? Str("capsule_image"), string.IsNullOrWhiteSpace(date) ? null : date)
            {
                Developers = Strings("developers"),
                Publishers = Strings("publishers"),
                AgeRating = ParseRating(d),
                Screenshots = shots,
                Categories = categories,
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The age rating in an appdetails "data" object: "ratings" holds a block per board
    /// ({"pegi": {"rating": "16"}, "esrb": {"rating": "m"}}), "required_age" a plain minimum age
    /// (a number or a string). The preferred board wins (Core AgeRatings).
    /// </summary>
    public static Couch.Core.Browse.AgeRating? ParseRating(JsonElement data)
    {
        var boards = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (data.TryGetProperty("ratings", out var ratings) && ratings.ValueKind == JsonValueKind.Object)
            foreach (var board in ratings.EnumerateObject())
                if (board.Value.ValueKind == JsonValueKind.Object && board.Value.TryGetProperty("rating", out var r))
                    boards[board.Name] = r.ValueKind == JsonValueKind.String ? r.GetString() : r.GetRawText();
        string? required = data.TryGetProperty("required_age", out var age)
            ? age.ValueKind == JsonValueKind.String ? age.GetString() : age.ValueKind == JsonValueKind.Number ? age.GetRawText() : null
            : null;
        return Couch.Core.Browse.AgeRatings.PickForGame(boards, required);
    }

    public static IReadOnlyList<SteamStoreHit> ParseSearch(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return [];
            var list = new List<SteamStoreHit>();
            foreach (var it in items.EnumerateArray())
            {
                if (it.TryGetProperty("type", out var t) && t.GetString() is { } type && type != "app") continue;
                if (!it.TryGetProperty("id", out var id) || !it.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name) continue;
                list.Add(new SteamStoreHit(id.ValueKind == JsonValueKind.Number ? id.GetInt64().ToString(CultureInfo.InvariantCulture) : id.GetString() ?? "", name));
            }
            return list;
        }
        catch (JsonException) { return []; }
    }
}

/// <summary>Store helpers: titles compared the same way everywhere, and CDN image addresses.</summary>
public static class SteamStore
{
    public const string Cdn = "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/";

    public static string CdnImage(string appId, string file) => Cdn + Uri.EscapeDataString(appId) + "/" + file;

    /// <summary>
    /// Steam's own English names for the store categories that play on one screen, by their
    /// fixed ids (the store answers in the asking PC's language, so the id is what counts):
    /// 24 Shared/Split Screen, 37 Shared/Split Screen PvP, 39 Shared/Split Screen Co-op (once
    /// "Local Multi-Player", "Local PvP", "Local Co-op"), and the rest Maru keeps by the store's words.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KnownCategories = new Dictionary<string, string>
    {
        ["1"] = "Multi-player",
        ["2"] = "Single-player",
        ["9"] = "Co-op",
        ["24"] = "Shared/Split Screen",
        ["37"] = "Shared/Split Screen PvP",
        ["38"] = "Online Co-op",
        ["39"] = "Shared/Split Screen Co-op",
        ["44"] = "Remote Play Together",
        ["49"] = "PvP",
    };

    /// <summary>A category's name to keep: Steam's English name for a known id, else the store's own words (trimmed), else null.</summary>
    public static string? CategoryName(string? id, string? description) =>
        id is not null && KnownCategories.TryGetValue(id, out var known) ? known
        : string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    /// <summary>
    /// A title folded for comparison: trademark signs and punctuation gone, accents removed,
    /// "&amp;" as "and", lower case, single spaces. "LEGO® Batman™: Legacy of the Dark Knight"
    /// and the folder name "LEGO Batman - Legacy of the Dark Knight" fold to the same text.
    /// </summary>
    public static string Normalize(string title)
    {
        var sb = new StringBuilder(title.Length);
        foreach (char c in title.Normalize(NormalizationForm.FormD))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (c == '&') sb.Append(" and ");
            else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The store's release date ("10 Dec, 2020", "Dec 10, 2020", "December 2020", "2020", or
    /// "Coming soon"): the whole date when it has one, and the year whenever one can be read.
    /// </summary>
    public static (DateOnly? Date, int? Year) ParseReleaseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        string t = text.Trim();
        string[] whole = ["d MMM, yyyy", "d MMM yyyy", "MMM d, yyyy", "d MMMM, yyyy", "d MMMM yyyy", "MMMM d, yyyy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(t, whole, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d))
            return (DateOnly.FromDateTime(d), d.Year);
        var year = System.Text.RegularExpressions.Regex.Match(t, @"\b(19[5-9]\d|20\d\d)\b");
        return year.Success ? (null, int.Parse(year.Value, CultureInfo.InvariantCulture)) : (null, null);
    }

    /// <summary>Store text without its HTML (the short description may carry tags and entities), or null when blank.</summary>
    public static string? PlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        string text = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>"CD PROJEKT RED", "Ubisoft Montreal and Ubisoft Kyiv", or null: at most two names, the rest left out.</summary>
    public static string? Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => null,
        1 => names[0],
        _ => names[0] + " and " + names[1],
    };

    /// <summary>How alike two folded titles are, 0 to 1 (1 - edit distance / longer length).</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return 1 - (double)prev[b.Length] / Math.Max(a.Length, b.Length);
    }
}

public sealed record StoreMatch(SteamStoreHit? Hit, string Reason);

/// <summary>
/// Game details from the Steam store, no key needed: Steam games by their app id; other games
/// (folders, Epic, GOG, Xbox) by a name search, accepted only on a clear match, with every
/// decision logged. Gives genres and image URLs (cover, hero, logo, header); the caller
/// downloads the images into the artwork cache.
/// </summary>
public sealed class SteamStoreMetadata(SteamStoreClient client, ILogger log)
{
    /// <summary>A fuzzy match needs at least this similarity, and must stand clear of the next best.</summary>
    public const double FuzzyThreshold = 0.92;
    public const double FuzzyMargin = 0.05;

    /// <summary>Chooses the search result for a title, or none, and says why.</summary>
    public static StoreMatch Choose(string title, IReadOnlyList<SteamStoreHit> hits)
    {
        string want = SteamStore.Normalize(title);
        if (want.Length == 0) return new(null, "the title is empty once folded");
        var exact = hits.Where(h => SteamStore.Normalize(h.Name) == want).ToList();
        if (exact.Count >= 1) return new(exact[0], exact.Count == 1 ? "same title" : $"same title ({exact.Count} results; the store's first)");
        var scored = hits.Select(h => (Hit: h, Score: SteamStore.Similarity(want, SteamStore.Normalize(h.Name))))
            .OrderByDescending(x => x.Score).ToList();
        if (scored.Count == 0) return new(null, "the store found nothing");
        var best = scored[0];
        double next = scored.Count > 1 ? scored[1].Score : 0;
        if (best.Score >= FuzzyThreshold && best.Score - next >= FuzzyMargin)
            return new(best.Hit, $"close title ({best.Score:0.00})");
        return new(null, $"no clear match (best \"{best.Hit.Name}\" at {best.Score:0.00})");
    }

    /// <summary>The store's app for a game: its own id for Steam games, else a careful name match.</summary>
    public async Task<(SteamStoreDetails? Details, string Reason)> FindAsync(Game game, CancellationToken ct = default)
    {
        if (game.Store == GameStore.Steam)
        {
            var own = await client.DetailsAsync(game.StoreId, ct).ConfigureAwait(false);
            log.Line($"steam store: {game.Name}: app {game.StoreId} {(own is null ? "has no store page" : "found")}");
            return (own, own is null ? "no store page" : "Steam app id");
        }
        var hits = await client.SearchAsync(game.Name, ct).ConfigureAwait(false);
        // The store's search finds nothing for some punctuation ("LEGO Batman - Legacy ..."): ask again with the plain words.
        string plain = SteamStore.Normalize(game.Name);
        if (hits.Count == 0 && plain.Length > 0 && !string.Equals(plain, game.Name, StringComparison.OrdinalIgnoreCase))
            hits = await client.SearchAsync(plain, ct).ConfigureAwait(false);
        var match = Choose(game.Name, hits);
        log.Line($"steam store: {game.Name}: " + (match.Hit is { } h ? $"matched app {h.AppId} \"{h.Name}\": {match.Reason}" : "not matched: " + match.Reason));
        if (match.Hit is null) return (null, match.Reason);
        var details = await client.DetailsAsync(match.Hit.AppId, ct).ConfigureAwait(false);
        return (details, match.Reason);
    }

    /// <summary>
    /// The game with the store's genres (when it had none), its image URLs filling missing
    /// images, and its details (synopsis, developer, release, age rating, screenshots) filling
    /// what the game does not have yet.
    /// </summary>
    public async Task<Game> EnrichAsync(Game game, CancellationToken ct = default)
    {
        var (details, _) = await FindAsync(game, ct).ConfigureAwait(false);
        if (details is null) return game;
        var info = game.Info.FillFrom(details.Info);
        log.Line($"steam store: {game.Name}: details: {(info.Description is null ? "no synopsis" : "synopsis")}, "
                 + $"rating {info.AgeRating?.Badge ?? "none"}, released {info.ReleaseYear?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, "
                 + $"{info.Screenshots.Count} screenshot(s)");
        return game with
        {
            Genres = game.Genres.Count > 0 ? game.Genres : details.Genres,
            Artwork = game.Artwork.FillFrom(details.Artwork),
            Info = info,
        };
    }
}

/// <summary>The Steam store as an artwork source: no key, so always available; online.</summary>
public sealed class SteamStoreArtwork(SteamStoreMetadata metadata) : IArtworkProvider, IArtworkChoiceSource
{
    public string Name => "Steam store";
    public bool IsLocal => false;
    public bool IsAvailable => true;

    public async Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default)
    {
        var (details, _) = await metadata.FindAsync(game, cancel).ConfigureAwait(false);
        return details?.Artwork;
    }

    /// <summary>The store's own cover, hero and logo (one of each) for a Steam game or a clear name match.</summary>
    public async Task<IReadOnlyList<ArtworkChoice>> ChoicesAsync(Game game, ArtworkKind? kind, CancellationToken cancel)
    {
        var (details, _) = await metadata.FindAsync(game, cancel).ConfigureAwait(false);
        if (details is null) return [];
        var art = details.Artwork;
        var list = new List<ArtworkChoice>();
        if (art.Cover is { } c) list.Add(new ArtworkChoice(ArtworkKind.Cover, c, Name, 600, 900));
        if (art.Hero is { } h) list.Add(new ArtworkChoice(ArtworkKind.Hero, h, Name, 1920, 620));
        if (art.Logo is { } l) list.Add(new ArtworkChoice(ArtworkKind.Logo, l, Name));
        return [.. list.Where(x => kind is null || x.Kind == kind)];
    }
}
