using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Library.Enrichment;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace Couch.Library.Artwork;

/// <summary>
/// SteamGridDB (https://www.steamgriddb.com/api/v2): covers (600x900 grids), heroes, logos
/// and icons. Steam games are looked up by app id, everything else by a name search accepted
/// only on a clear match (the Steam store's rule, <see cref="SteamStoreMetadata.Choose"/>).
/// The key comes from <see cref="OnlineKeys"/> (the key store, then user-secrets) as
/// "SteamGridDB:ApiKey"; without one the provider is unavailable and makes no network call.
/// Answers are cached on disk and rate-limited by <see cref="PoliteHttp"/>. Returns image URLs.
/// </summary>
public sealed class SteamGridDbArtwork : IArtworkProvider, IArtworkChoiceSource
{
    public const string KeySetting = ApiKeyNames.SteamGridDb;
    public const string BaseUrl = "https://www.steamgriddb.com/api/v2/";

    /// <summary>Portrait covers the grid can show (600x900 and the same shape at other sizes).</summary>
    public const string CoverDimensions = "600x900,342x482,660x930";

    private readonly PoliteHttp _http;
    private readonly OnlineKeys _keys;
    private readonly ILogger _log;
    private readonly Dictionary<string, string?> _scopes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keys from configuration, no cache, no pause between requests (tests, simple callers).</summary>
    public SteamGridDbArtwork(HttpClient http, IConfiguration config)
        : this(new PoliteHttp(http, "SteamGridDB", Serilog.Core.Logger.None) { MinInterval = TimeSpan.Zero }, OnlineKeys.From(config), Serilog.Core.Logger.None)
    {
    }

    public SteamGridDbArtwork(PoliteHttp http, OnlineKeys keys, ILogger log)
    {
        _http = http;
        _keys = keys;
        _log = log;
    }

    public string Name => "SteamGridDB";
    public bool IsLocal => false;
    public bool IsAvailable => _keys.Get(KeySetting) is not null;
    public PoliteHttp Http => _http;

    public async Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default)
    {
        if (!IsAvailable) return null;
        if (await ScopeAsync(game, cancel).ConfigureAwait(false) is not { } scope) return null;
        string? cover = game.Artwork.Cover is null ? await FirstUrl(Path(ArtworkKind.Cover, scope, CoverDimensions.Split(',')[0]), cancel).ConfigureAwait(false) : null;
        string? hero = game.Artwork.Hero is null ? await FirstUrl(Path(ArtworkKind.Hero, scope), cancel).ConfigureAwait(false) : null;
        string? logo = game.Artwork.Logo is null ? await FirstUrl(Path(ArtworkKind.Logo, scope), cancel).ConfigureAwait(false) : null;
        var art = new GameArtwork(Cover: cover, Hero: hero, Logo: logo);
        return art.IsEmpty ? null : art;
    }

    public async Task<IReadOnlyList<ArtworkChoice>> ChoicesAsync(Game game, ArtworkKind? kind, CancellationToken cancel)
    {
        if (!IsAvailable || await ScopeAsync(game, cancel).ConfigureAwait(false) is not { } scope) return [];
        var list = new List<ArtworkChoice>();
        ArtworkKind[] kinds = kind is { } only ? [only] : Enum.GetValues<ArtworkKind>();
        foreach (var k in kinds)
        {
            using var doc = await GetAsync(Path(k, scope, k == ArtworkKind.Cover ? CoverDimensions : null), cancel).ConfigureAwait(false);
            if (doc is null || Data(doc.RootElement) is not { } data) continue;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("url", out var u) || u.GetString() is not { Length: > 0 } url) continue;
                list.Add(new ArtworkChoice(k, url, Name, Int(item, "width"), Int(item, "height"),
                    item.TryGetProperty("style", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null));
            }
        }
        return list;
    }

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : null;

    private static string Path(ArtworkKind kind, string scope, string? dimensions = null) => kind switch
    {
        ArtworkKind.Cover => "grids/",
        ArtworkKind.Hero => "heroes/",
        ArtworkKind.Logo => "logos/",
        _ => "icons/",
    } + scope + (dimensions is null ? "" : "?dimensions=" + dimensions);

    /// <summary>"steam/440" for a Steam game, "game/1234" for a clear name match, else null.</summary>
    private async Task<string?> ScopeAsync(Game game, CancellationToken cancel)
    {
        if (game.Store == GameStore.Steam) return "steam/" + Uri.EscapeDataString(game.StoreId);
        if (_scopes.TryGetValue(game.Name, out var known)) return known;
        using var search = await GetAsync("search/autocomplete/" + Uri.EscapeDataString(game.Name), cancel).ConfigureAwait(false);
        var hits = new List<SteamStoreHit>();
        if (search is not null && Data(search.RootElement) is { } data)
            foreach (var x in data.EnumerateArray())
                if (x.TryGetProperty("id", out var id) && id.TryGetInt64(out long n) && x.TryGetProperty("name", out var nm) && nm.GetString() is { Length: > 0 } name)
                    hits.Add(new SteamStoreHit(n.ToString(CultureInfo.InvariantCulture), name));
        string? scope = null;
        if (search is not null)
        {
            var match = SteamStoreMetadata.Choose(game.Name, hits);
            _log.Line($"steamgriddb: {game.Name}: " + (match.Hit is { } h ? $"matched game {h.AppId} \"{h.Name}\": {match.Reason}" : "not matched: " + match.Reason));
            scope = match.Hit is { } hit ? "game/" + hit.AppId : null;
            _scopes[game.Name] = scope;
        }
        return scope;
    }

    private async Task<string?> FirstUrl(string path, CancellationToken cancel)
    {
        using var doc = await GetAsync(path, cancel).ConfigureAwait(false);
        return doc is not null && Data(doc.RootElement) is { } data && data.GetArrayLength() > 0
            && data[0].TryGetProperty("url", out var url) ? url.GetString() : null;
    }

    private static JsonElement? Data(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True &&
        root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data : null;

    /// <summary>The answer as JSON, or null (nothing there, the key refused, offline). The key goes in the header only.</summary>
    private async Task<JsonDocument?> GetAsync(string path, CancellationToken cancel)
    {
        var answer = await _http.SendAsync(_ =>
        {
            if (_keys.Get(KeySetting) is not { } key) return Task.FromResult<HttpRequestMessage?>(null);
            var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return Task.FromResult<HttpRequestMessage?>(request);
        }, BaseUrl + path, path, cancel).ConfigureAwait(false);
        if (!answer.Ok) return null;
        try { return JsonDocument.Parse(answer.Body!); }
        catch (JsonException) { return null; }
    }
}
