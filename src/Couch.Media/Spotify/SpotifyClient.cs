using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Serilog;

namespace Couch.Media.Spotify;

/// <summary>
/// Spotify through its Web API, with a developer client ID and the person's own sign-in (PKCE, so
/// no client secret). Maru browses and controls; Spotify's own app is the player (a Spotify
/// Connect device). Neither token is ever logged.
/// </summary>
public sealed class SpotifyClient(HttpClient http, IApiKeys keys, ILogger log, Func<DateTime>? utcNow = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly Uri TokenAddress = new("https://accounts.spotify.com/api/token");
    private const string Api = "https://api.spotify.com/v1";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3); // what a press waits for a second try

    /// <summary>Where nearly all of Spotify's covers are: a cover's address never changes its picture, so each is kept on disk.</summary>
    public const string ImageBase = "https://i.scdn.co/";

    /// <summary>The most a search may ask for (Spotify, February 2026).</summary>
    public const int SearchLimit = 10;

    private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _access;
    private DateTime _accessUntil;
    // A renewed refresh token the key store would not take yet (the old one is already dead).
    private string? _unsavedRefresh;
    // Counts the sign-outs: an answer to what was asked before one does not sign in again.
    private volatile int _signOuts;
    // Spotify asked for a pause longer than a press can wait (Retry-After): nothing is asked until then.
    private DateTime _quietUntil;
    private SpotifyHttpException? _quietWhy;

    public string? ClientId => SpotifyClientId.Resolve(keys);

    public bool SignedIn => ClientId is not null && RefreshToken is not null;

    private string? RefreshToken => _unsavedRefresh ?? keys.Get(ApiKeyNames.SpotifyRefreshToken);

    // ---- the sign-in ----

    /// <summary>Trades the code Spotify's page sent back for the tokens, and keeps the refresh token.</summary>
    public async Task SignInAsync(SpotifySignIn signIn, string code, CancellationToken ct = default)
    {
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await TokenAsync(new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = signIn.Redirect,
                ["client_id"] = signIn.ClientId,
                ["code_verifier"] = signIn.Verifier,
            }, ct).ConfigureAwait(false);
        }
        finally { _tokenGate.Release(); }
        log.Line("spotify: signed in (the sign-in is kept encrypted for this Windows account)");
    }

    /// <summary>Forgets the sign-in on this PC. The music goes on: that is Spotify's own app.</summary>
    public void SignOut()
    {
        _signOuts++;
        _access = null;
        _unsavedRefresh = null;
        try { keys.Set(ApiKeyNames.SpotifyRefreshToken, null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"spotify: the sign-in could not be removed ({ex.Message})"); }
    }

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_unsavedRefresh is { } waiting) KeepRefresh(waiting);
            if (_access is { } access && _utcNow() < _accessUntil - TimeSpan.FromMinutes(1)) return access;
            if (ClientId is not { } id || RefreshToken is not { } refresh) throw new SpotifySignedOutException("spotify: not signed in");
            // Not cancelled once sent: the answer may carry a new refresh token, and the old one is dead from then on.
            return await TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = id }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _tokenGate.Release(); }
    }

    private async Task<string> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        int before = _signOuts;
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenAddress) { Content = new FormUrlEncodedContent(form) };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (form["grant_type"] == "refresh_token" && before != _signOuts) throw new SpotifySignedOutException("spotify: signed out meanwhile");
        if (!response.IsSuccessStatusCode)
        {
            string? reason = SpotifyJson.ErrorReason(body);
            if (response.StatusCode == HttpStatusCode.BadRequest && reason == "invalid_grant")
            {
                // A spent code says the same, but it must not forget a sign-in that still works.
                if (form["grant_type"] == "refresh_token") SignOut();
                throw new SpotifySignedOutException("spotify: the sign-in is no longer accepted (invalid_grant)");
            }
            throw new SpotifyHttpException($"spotify: the token page answered {(int)response.StatusCode} ({reason ?? "no reason"})", response.StatusCode, reason, TimeSpan.Zero);
        }
        using var doc = JsonDocument.Parse(body);
        string access = doc.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException("no access token");
        double seconds = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetDouble(out double s) ? s : 3600;
        // The refresh token is replaced now and then, and the old one stops working at once: kept before anything else.
        if (doc.RootElement.TryGetProperty("refresh_token", out var r) && r.GetString() is { Length: > 0 } renewed) KeepRefresh(renewed);
        _access = access;
        _accessUntil = _utcNow().AddSeconds(seconds);
        return access;
    }

    private void KeepRefresh(string token)
    {
        try
        {
            keys.Set(ApiKeyNames.SpotifyRefreshToken, token);
            _unsavedRefresh = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unsavedRefresh = token;
            log.Warn($"spotify: the renewed sign-in could not be saved yet ({ex.Message}); trying again at the next request");
        }
    }

    // ---- one call ----

    /// <summary>
    /// One call, tried again where a second try helps: 401 once with a fresh access token, 429 after
    /// what Spotify asks (at most 3 s, twice), and 500, 502 and 503 once after a short wait (the
    /// player answers 502 now and then while it comes up). Null: Spotify had nothing to say (204).
    /// </summary>
    private async Task<JsonDocument?> CallAsync(HttpMethod method, string path, object? json, CancellationToken ct)
    {
        if (_quietWhy is { } asked && _utcNow() < _quietUntil) throw asked;
        for (int attempt = 0; ; attempt++)
        {
            try { return await OnceAsync(method, path, json, ct).ConfigureAwait(false); }
            catch (SpotifyHttpException ex)
            {
                if (ex.Status == HttpStatusCode.TooManyRequests && ex.RetryAfter > LongestWait)
                {
                    (_quietUntil, _quietWhy) = (_utcNow() + ex.RetryAfter, ex);
                    log.Line($"spotify: too many requests; nothing is asked for {ex.RetryAfter.TotalSeconds:0} s, as Spotify wants");
                    throw;
                }
                TimeSpan? wait = ex.Status switch
                {
                    HttpStatusCode.Unauthorized when attempt == 0 => TimeSpan.Zero,
                    HttpStatusCode.TooManyRequests when attempt < 2 => TimeSpan.FromMilliseconds(Math.Clamp(ex.RetryAfter.TotalMilliseconds, 500, LongestWait.TotalMilliseconds)),
                    HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable when attempt == 0 => TimeSpan.FromMilliseconds(700),
                    _ => null,
                };
                if (wait is not { } w) throw;
                if (ex.Status == HttpStatusCode.Unauthorized) _access = null;
                log.Line($"spotify: {method} {Short(path)} answered {(int)ex.Status}; trying again in {w.TotalMilliseconds:0} ms");
                if (w > TimeSpan.Zero) await _delay(w, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<JsonDocument?> OnceAsync(HttpMethod method, string path, object? json, CancellationToken ct)
    {
        string access = await AccessAsync(ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + access);
        if (method != HttpMethod.Get)
            request.Content = new StringContent(json is null ? "" : JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? reason = SpotifyJson.ErrorReason(body);
            throw new SpotifyHttpException($"spotify: {method} {Short(path)} answered {(int)response.StatusCode}{(reason is null ? "" : $" ({reason})")}",
                response.StatusCode, reason, response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero);
        }
        if (method != HttpMethod.Get || string.IsNullOrWhiteSpace(body)) return null;
        return JsonDocument.Parse(body);
    }

    // What a log line says of an address: no search words.
    private static string Short(string path) => path.Split('?')[0];

    private async Task<T> GetAsync<T>(string path, Func<JsonElement, T> read, T none, CancellationToken ct)
    {
        using var doc = await CallAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        return doc is null ? none : read(doc.RootElement);
    }

    private async Task SendAsync(HttpMethod method, string path, object? json, CancellationToken ct) =>
        (await CallAsync(method, path, json, ct).ConfigureAwait(false))?.Dispose();

    private static string Q(string value) => Uri.EscapeDataString(value);

    // ---- what there is ----

    /// <summary>What plays now or is paused; null for nothing. Without additional_types a podcast playing has no item.</summary>
    public Task<SpotifyPlayback?> NowAsync(CancellationToken ct = default) => GetAsync("/me/player?additional_types=episode", SpotifyJson.Playback, null, ct);

    public Task<IReadOnlyList<SpotifyDevice>> DevicesAsync(CancellationToken ct = default) => GetAsync("/me/player/devices", SpotifyJson.Devices, [], ct);

    public Task<string?> UpNextAsync(CancellationToken ct = default) => GetAsync("/me/player/queue", SpotifyJson.UpNext, null, ct);

    public Task<IReadOnlyList<SpotifyTile>> PlaylistsAsync(CancellationToken ct = default) => GetAsync("/me/playlists?limit=50", SpotifyJson.Playlists, [], ct);

    public Task<IReadOnlyList<SpotifyTile>> RecentAsync(CancellationToken ct = default) =>
        GetAsync("/me/player/recently-played?limit=50", r => SpotifyJson.Recent(r, 20), [], ct);

    public Task<IReadOnlyList<SpotifyTile>> LikedAsync(CancellationToken ct = default) => GetAsync("/me/tracks?limit=50", r => SpotifyJson.Songs(r), [], ct);

    /// <summary>
    /// The songs of a playlist or an album (the first page). Null: Spotify lists the songs of the
    /// person's own playlists only, so another's can be played but not looked into.
    /// </summary>
    public async Task<IReadOnlyList<SpotifyTile>?> SongsAsync(SpotifyTile of, CancellationToken ct = default)
    {
        if (of.Kind == SpotifyKind.Album)
            return await GetAsync($"/albums/{Q(of.Id)}/tracks?limit=50", r => SpotifyJson.Songs(r, of.Art), [], ct).ConfigureAwait(false);
        if (of.Kind != SpotifyKind.Playlist) return null;
        try { return await GetAsync($"/playlists/{Q(of.Id)}/items?limit=50", r => SpotifyJson.Songs(r), [], ct).ConfigureAwait(false); }
        catch (SpotifyHttpException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) { return null; }
    }

    public Task<SpotifyFound> SearchAsync(string words, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(words) ? Task.FromResult(SpotifyFound.Nothing)
            : GetAsync($"/search?type=track,album,artist,playlist&limit={SearchLimit}&q={Q(words.Trim())}", SpotifyJson.Found, SpotifyFound.Nothing, ct);

    // ---- the player ----

    /// <summary>
    /// Plays a playlist, an album or an artist on a device, from <paramref name="from"/> in it when
    /// given; or songs one after another. A device Spotify lists but whose player sleeps answers
    /// 404: handing it the playback wakes it, then the same request again.
    /// </summary>
    public async Task PlayAsync(string device, string? context, IReadOnlyList<string>? songs, string? from = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>();
        if (context is not null) body["context_uri"] = context;
        else body["uris"] = songs ?? [];
        if (from is not null) body["offset"] = new Dictionary<string, string> { ["uri"] = from };
        string path = "/me/player/play?device_id=" + Q(device);
        try { await SendAsync(HttpMethod.Put, path, body, ct).ConfigureAwait(false); }
        catch (SpotifyHttpException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            log.Line("spotify: the player was asleep; handing it the playback and trying again");
            await TransferAsync(device, play: false, ct).ConfigureAwait(false);
            await _delay(TimeSpan.FromMilliseconds(800), ct).ConfigureAwait(false);
            await SendAsync(HttpMethod.Put, path, body, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Moves the playback to a device, playing or as it was.</summary>
    public Task TransferAsync(string device, bool play, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "/me/player", new Dictionary<string, object> { ["device_ids"] = new[] { device }, ["play"] = play }, ct);

    public Task ResumeAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Put, "/me/player/play", null, ct);
    public Task PauseAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Put, "/me/player/pause", null, ct);
    public Task NextAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, "/me/player/next", null, ct);
    public Task PreviousAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, "/me/player/previous", null, ct);

    public Task SeekAsync(TimeSpan to, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "/me/player/seek?position_ms=" + ((long)Math.Max(0, to.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture), null, ct);

    public Task VolumeAsync(int percent, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "/me/player/volume?volume_percent=" + Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture), null, ct);

    public Task ShuffleAsync(bool on, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "/me/player/shuffle?state=" + (on ? "true" : "false"), null, ct);

    public Task RepeatAsync(SpotifyRepeat mode, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "/me/player/repeat?state=" + mode.ToString().ToLowerInvariant(), null, ct);
}
