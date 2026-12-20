using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Couch.Core.Browse;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Couch.Library.Enrichment;
using Couch.Library.Games;
using Couch.Library.Metadata;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace Couch.Library.Artwork;

/// <summary>What IGDB says about one game: its images by IGDB image id, and its details.</summary>
public sealed record IgdbGame(long Id, string Name)
{
    public string? Summary { get; init; }
    public string? CoverId { get; init; }
    public IReadOnlyList<string> ArtworkIds { get; init; } = [];
    public IReadOnlyList<string> ScreenshotIds { get; init; } = [];
    public DateOnly? Released { get; init; }
    public AgeRating? AgeRating { get; init; }
    public IReadOnlyList<string> Developers { get; init; } = [];
    public IReadOnlyList<string> Publishers { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>The details a game keeps, as <see cref="SteamStoreDetails.Info"/> gives them.</summary>
    public GameInfo Info => new()
    {
        Description = SteamStore.PlainText(Summary),
        Developer = SteamStore.Names(Developers),
        Publisher = SteamStore.Names(Publishers),
        Released = Released,
        ReleaseYear = Released?.Year,
        AgeRating = AgeRating,
        Screenshots = [.. ScreenshotIds.Take(SteamStoreClient.MaxScreenshots).Select(id => IgdbArtwork.ImageUrl(id, "1080p"))],
    };

    public GameArtwork Artwork => new(
        Cover: CoverId is null ? null : IgdbArtwork.ImageUrl(CoverId, "cover_big"),
        Hero: ArtworkIds.Count == 0 ? null : IgdbArtwork.ImageUrl(ArtworkIds[0], "1080p"));
}

/// <summary>
/// IGDB (https://api-docs.igdb.com): by a name search accepted only on a clear match, a cover,
/// artwork (used as the hero), and the details Steam's store may not have: a synopsis, who made
/// it, the release date and the age rating. IGDB signs in through Twitch with "IGDB:ClientId"
/// and "IGDB:ClientSecret" from <see cref="OnlineKeys"/>; without both the provider is
/// unavailable and makes no network call. A cached answer needs no sign-in. Returns image URLs.
/// </summary>
public sealed class IgdbArtwork : IArtworkProvider, IArtworkChoiceSource
{
    public const string ClientIdSetting = ApiKeyNames.IgdbClientId;
    public const string ClientSecretSetting = ApiKeyNames.IgdbClientSecret;
    public const string TokenUrl = "https://id.twitch.tv/oauth2/token";
    public const string GamesUrl = "https://api.igdb.com/v4/games";

    /// <summary>The fields asked for (IGDB's age ratings by organization and rating category, the 2025 model).</summary>
    public const string Fields = "name,summary,first_release_date,cover.image_id,artworks.image_id,screenshots.image_id,genres.name,"
        + "involved_companies.developer,involved_companies.publisher,involved_companies.company.name,"
        + "age_ratings.organization.name,age_ratings.rating_category.rating";

    private readonly PoliteHttp _igdb;
    private readonly PoliteHttp _twitch;
    private readonly OnlineKeys _keys;
    private readonly ILogger _log;
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<string, IgdbGame?> _found = new(StringComparer.OrdinalIgnoreCase);
    private string? _token;
    private string? _tokenFor;
    private DateTime _tokenExpires;

    /// <summary>Keys from configuration, no cache, no pause between requests (tests, simple callers).</summary>
    public IgdbArtwork(HttpClient http, IConfiguration config, Func<DateTime>? utcNow = null)
        : this(new PoliteHttp(http, "IGDB", Serilog.Core.Logger.None) { MinInterval = TimeSpan.Zero },
            new PoliteHttp(http, "Twitch sign-in", Serilog.Core.Logger.None) { MinInterval = TimeSpan.Zero },
            OnlineKeys.From(config), Serilog.Core.Logger.None, utcNow)
    {
    }

    /// <param name="igdb">IGDB's own requests (cached; IGDB allows 4 a second).</param>
    /// <param name="twitch">The Twitch sign-in: never cached, its body holds the secret and is never logged.</param>
    /// <param name="tokenStore">
    /// Where the Twitch app token is kept between starts (DPAPI-sealed like keys.dat, see
    /// <see cref="TokenName"/>); null keeps it in memory only. Never logged.
    /// </param>
    public IgdbArtwork(PoliteHttp igdb, PoliteHttp twitch, OnlineKeys keys, ILogger log, Func<DateTime>? utcNow = null, IApiKeys? tokenStore = null)
    {
        _igdb = igdb;
        _twitch = twitch;
        _keys = keys;
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _tokenStore = tokenStore;
    }

    /// <summary>The name the app token is kept under in the token store.</summary>
    public const string TokenName = "IGDB:AppToken";

    private readonly IApiKeys? _tokenStore;

    public string Name => "IGDB";
    public bool IsLocal => false;
    public bool IsAvailable => _keys.Get(ClientIdSetting) is not null && _keys.Get(ClientSecretSetting) is not null;
    public PoliteHttp Http => _igdb;

    /// <summary>The Twitch sign-in's requests (its <see cref="PoliteHttp.NetworkRequests"/> counts the sign-ins).</summary>
    public PoliteHttp SignIn => _twitch;
    public bool Unreachable => _igdb.Unreachable || _twitch.Unreachable;

    /// <summary>Answers from IGDB or the sign-in that settled nothing so far (see <see cref="PoliteHttp.Inconclusive"/>).</summary>
    public int Inconclusive => _igdb.Inconclusive + _twitch.Inconclusive;

    public void StartRun()
    {
        _igdb.StartRun();
        _twitch.StartRun();
    }

    public static string ImageUrl(string imageId, string size) => $"https://images.igdb.com/igdb/image/upload/t_{size}/{imageId}.jpg";

    public async Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default)
    {
        if (await FindGameAsync(game, cancel).ConfigureAwait(false) is not { } hit) return null;
        var found = hit.Artwork;
        var art = new GameArtwork(
            Cover: game.Artwork.Cover is null ? found.Cover : null,
            Hero: game.Artwork.Hero is null ? found.Hero : null);
        return art.IsEmpty ? null : art;
    }

    public async Task<IReadOnlyList<ArtworkChoice>> ChoicesAsync(Game game, ArtworkKind? kind, CancellationToken cancel)
    {
        if (await FindGameAsync(game, cancel).ConfigureAwait(false) is not { } hit) return [];
        var list = new List<ArtworkChoice>();
        if (kind is null or ArtworkKind.Cover && hit.CoverId is { } c) list.Add(new ArtworkChoice(ArtworkKind.Cover, ImageUrl(c, "cover_big"), Name, 264, 374));
        if (kind is null or ArtworkKind.Hero)
            foreach (var a in hit.ArtworkIds) list.Add(new ArtworkChoice(ArtworkKind.Hero, ImageUrl(a, "1080p"), Name, 1920, 1080));
        return list;
    }

    /// <summary>The IGDB game for <paramref name="game"/>'s name on a clear match, else null (also without keys or network).</summary>
    public async Task<IgdbGame?> FindGameAsync(Game game, CancellationToken cancel = default)
    {
        if (!IsAvailable) return null;
        if (_found.TryGetValue(game.Name, out var known)) return known;
        string name = game.Name.Replace("\\", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal);
        string query = $"search \"{name}\"; fields {Fields}; limit 10;";
        bool sent = false;
        Task<OnlineAnswer> Ask() => _igdb.SendAsync(async ct =>
        {
            if (await TokenAsync(ct).ConfigureAwait(false) is not { } token || _keys.Get(ClientIdSetting) is not { } clientId) return null;
            var request = new HttpRequestMessage(HttpMethod.Post, GamesUrl) { Content = new StringContent(query, Encoding.UTF8, "text/plain") };
            request.Headers.Add("Client-ID", clientId);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            sent = true;
            return request;
        }, GamesUrl + "\n" + query, "games search for " + game.Name, cancel);
        var answer = await Ask().ConfigureAwait(false);
        if (answer.Outcome == OnlineOutcome.Refused && sent)
        {
            // A kept token that Twitch has since withdrawn: sign in again, and ask again, once.
            _log.Line("igdb: the kept sign-in was refused; signing in again");
            ForgetToken();
            sent = false;
            answer = await Ask().ConfigureAwait(false);
        }
        if (answer.Outcome is OnlineOutcome.Unreachable or OnlineOutcome.Refused or OnlineOutcome.Deferred or OnlineOutcome.Failed) return null; // not remembered: a later look tries again
        var games = answer.Ok ? Parse(answer.Body!) : [];
        var match = SteamStoreMetadata.Choose(game.Name, [.. games.Select(g => new SteamStoreHit(g.Id.ToString(CultureInfo.InvariantCulture), g.Name))]);
        var chosen = match.Hit is { } h ? games.First(g => g.Id.ToString(CultureInfo.InvariantCulture) == h.AppId) : null;
        _log.Line($"igdb: {game.Name}: " + (chosen is null ? "not matched: " + match.Reason : $"matched game {chosen.Id} \"{chosen.Name}\": {match.Reason}"));
        _found[game.Name] = chosen;
        return chosen;
    }

    public static IReadOnlyList<IgdbGame> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            var list = new List<IgdbGame>();
            foreach (var g in doc.RootElement.EnumerateArray())
            {
                if (!g.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long id) || !g.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name) continue;
                var developers = new List<string>();
                var publishers = new List<string>();
                if (g.TryGetProperty("involved_companies", out var ic) && ic.ValueKind == JsonValueKind.Array)
                    foreach (var c in ic.EnumerateArray())
                    {
                        if (!c.TryGetProperty("company", out var co) || co.ValueKind != JsonValueKind.Object || Str(co, "name") is not { } companyName) continue;
                        if (Bool(c, "developer") && !developers.Contains(companyName)) developers.Add(companyName);
                        if (Bool(c, "publisher") && !publishers.Contains(companyName)) publishers.Add(companyName);
                    }
                DateOnly? released = g.TryGetProperty("first_release_date", out var rd) && rd.TryGetInt64(out long unix)
                    ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime) : null;
                list.Add(new IgdbGame(id, name)
                {
                    Summary = Str(g, "summary"),
                    CoverId = g.TryGetProperty("cover", out var cv) && cv.ValueKind == JsonValueKind.Object ? Str(cv, "image_id") : null,
                    ArtworkIds = Ids(g, "artworks"),
                    ScreenshotIds = Ids(g, "screenshots"),
                    Released = released,
                    AgeRating = Rating(g),
                    Developers = developers,
                    Publishers = publishers,
                    Genres = Names(g, "genres"),
                });
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    private static bool Bool(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;

    private static List<string> Ids(JsonElement g, string p) => Each(g, p, "image_id");
    private static List<string> Names(JsonElement g, string p) => Each(g, p, "name");

    private static List<string> Each(JsonElement g, string p, string field)
    {
        var list = new List<string>();
        if (g.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var x in a.EnumerateArray())
                if (x.ValueKind == JsonValueKind.Object && Str(x, field) is { } v && !list.Contains(v)) list.Add(v);
        return list;
    }

    /// <summary>
    /// The age ratings, each an organization ("PEGI", "ESRB", "USK", "ACB") and a rating as IGDB
    /// writes it ("Sixteen", "M", "USK 12", "E10+"), read into the boards' own values and
    /// picked in Maru's board order (Core AgeRatings).
    /// </summary>
    public static AgeRating? Rating(JsonElement game)
    {
        var boards = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!game.TryGetProperty("age_ratings", out var ratings) || ratings.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in ratings.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            string? org = r.TryGetProperty("organization", out var o) && o.ValueKind == JsonValueKind.Object ? Str(o, "name") : null;
            string? value = r.TryGetProperty("rating_category", out var rc) && rc.ValueKind == JsonValueKind.Object ? Str(rc, "rating") : null;
            if (org is null || value is null) continue;
            string board = org.Trim().ToLowerInvariant();
            if (board == "acb") board = "oflc";
            boards.TryAdd(board, BoardValue(org, value));
        }
        return AgeRatings.PickForGame(boards, null);
    }

    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Zero"] = "0", ["Three"] = "3", ["Six"] = "6", ["Seven"] = "7", ["Twelve"] = "12", ["Sixteen"] = "16", ["Eighteen"] = "18",
    };

    /// <summary>"PEGI 16", "Sixteen", "USK_16" or "16" all read as "16"; "E10+" stays.</summary>
    public static string BoardValue(string organization, string rating)
    {
        string v = rating.Trim().Replace('_', ' ');
        if (v.StartsWith(organization.Trim(), StringComparison.OrdinalIgnoreCase)) v = v[organization.Trim().Length..].Trim();
        return Words.TryGetValue(v, out var digits) ? digits : v;
    }

    private async Task<string?> TokenAsync(CancellationToken cancel)
    {
        string? id = _keys.Get(ClientIdSetting), secret = _keys.Get(ClientSecretSetting);
        if (id is null || secret is null) return null;
        // A key changed in Settings needs a new sign-in (compared by id only; the secret is not kept).
        string idMark = ClientMark(id);
        if (_token is not null && _tokenFor == idMark && _utcNow() < _tokenExpires) return _token;
        if (KeptToken(idMark) is { } kept)
        {
            (_token, _tokenFor, _tokenExpires) = (kept.Token, idMark, kept.Expires);
            _log.Line($"igdb: using the kept sign-in (valid until {kept.Expires:yyyy-MM-dd})");
            return _token;
        }
        var answer = await _twitch.SendAsync(_ => Task.FromResult<HttpRequestMessage?>(new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = id,
                ["client_secret"] = secret,
                ["grant_type"] = "client_credentials",
            }),
        }), cacheKey: null, "the sign-in", cancel).ConfigureAwait(false);
        if (!answer.Ok)
        {
            if (answer.Outcome != OnlineOutcome.Unreachable) _log.Warn("igdb: the Twitch sign-in did not work; check the IGDB keys on the API keys page");
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(answer.Body!);
            if (!doc.RootElement.TryGetProperty("access_token", out var t) || t.GetString() is not { Length: > 0 } token) return null;
            _token = token;
            _tokenFor = idMark;
            long seconds = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt64(out long s) ? s : 3600;
            _tokenExpires = _utcNow().AddSeconds(Math.Max(0, seconds - 60));
            KeepToken();
            _log.Line($"igdb: signed in through Twitch (valid until {_tokenExpires:yyyy-MM-dd}){(_tokenStore is null ? "" : "; kept for the next start")}");
            return _token;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The client id, folded so the kept token says which id it is for without holding it.</summary>
    private static string ClientMark(string clientId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(clientId)))[..16];

    private sealed record KeptAppToken(string Token, string Client, DateTime Expires);

    private KeptAppToken? KeptToken(string idMark)
    {
        if (_tokenStore is null) return null;
        try
        {
            if (_tokenStore.Get(TokenName) is not { } json || JsonSerializer.Deserialize<KeptAppToken>(json) is not { } kept) return null;
            return kept.Client == idMark && !string.IsNullOrEmpty(kept.Token) && _utcNow() < kept.Expires ? kept : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void KeepToken()
    {
        if (_tokenStore is null || _token is null || _tokenFor is null) return;
        try { _tokenStore.Set(TokenName, JsonSerializer.Serialize(new KeptAppToken(_token, _tokenFor, DateTime.SpecifyKind(_tokenExpires, DateTimeKind.Utc)))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _log.Warn($"igdb: the sign-in could not be kept for the next start ({ex.GetType().Name})");
        }
    }

    /// <summary>Drops the token in memory and on disk (refused by IGDB): the next request signs in again.</summary>
    private void ForgetToken()
    {
        _token = null;
        _tokenFor = null;
        try { _tokenStore?.Set(TokenName, null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { }
    }
}
