using System.Globalization;
using System.Net;
using System.Text.Json;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Plex;

/// <summary>plex.tv did not accept the sign-in (signed out elsewhere, or the token was revoked).</summary>
public sealed class PlexSignedOutException(string message) : Exception(message);

/// <summary>Shared request plumbing: identity headers, JSON, and status codes as exceptions without the token.</summary>
public abstract class PlexHttp(HttpClient http, PlexIdentity identity)
{
    protected HttpClient Http { get; } = http;
    protected PlexIdentity Identity { get; } = identity;

    protected async Task<JsonDocument> SendAsync(HttpMethod method, Uri uri, string? token, CancellationToken ct, IEnumerable<KeyValuePair<string, string>>? extra = null)
    {
        using var request = new HttpRequestMessage(method, uri);
        foreach (var (k, v) in Identity.Headers(token)) request.Headers.TryAddWithoutValidation(k, v);
        if (extra is not null) foreach (var (k, v) in extra) request.Headers.TryAddWithoutValidation(k, v);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        // The address is written without its query: nothing secret is ever in one, but an item's key may be long.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new PlexSignedOutException($"{uri.Host} answered 401 (not signed in) for {uri.AbsolutePath}");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{uri.Host} answered {(int)response.StatusCode} for {uri.AbsolutePath}", null, response.StatusCode);
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength == 0) return JsonDocument.Parse("{}");
        return await JsonDocument.ParseAsync(body, cancellationToken: ct).ConfigureAwait(false);
    }

    protected async Task SendNoBodyAsync(HttpMethod method, Uri uri, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        foreach (var (k, v) in Identity.Headers(token)) request.Headers.TryAddWithoutValidation(k, v);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new PlexSignedOutException($"{uri.Host} answered 401 (not signed in) for {uri.AbsolutePath}");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{uri.Host} answered {(int)response.StatusCode} for {uri.AbsolutePath}", null, response.StatusCode);
    }

    protected static string Q(string value) => Uri.EscapeDataString(value);
}

/// <summary>
/// plex.tv: the sign-in by code (Plex's PIN flow: plex.tv/link, so no password ever passes
/// through Maru), the account's name, and the servers it can use.
/// </summary>
public sealed class PlexAccountClient(HttpClient http, PlexIdentity identity) : PlexHttp(http, identity)
{
    public static readonly Uri PlexTv = new("https://plex.tv/");

    /// <summary>A new four-letter code for plex.tv/link (not the "strong" kind, which is for a browser that opens Plex's own page).</summary>
    public async Task<PlexPin> CreatePinAsync(CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Post, new Uri(PlexTv, "api/v2/pins"), null, ct).ConfigureAwait(false);
        return PlexJson.Pin(doc.RootElement);
    }

    /// <summary>The account's token once the code was entered at plex.tv/link; null while it is not.</summary>
    public async Task<string?> CheckPinAsync(PlexPin pin, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, new Uri(PlexTv, $"api/v2/pins/{pin.Id.ToString(CultureInfo.InvariantCulture)}"), null, ct).ConfigureAwait(false);
        return PlexJson.PinToken(doc.RootElement);
    }

    /// <summary>The account's name; <see cref="PlexSignedOutException"/> when the token is no longer good.</summary>
    public async Task<string?> UserNameAsync(string token, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, new Uri(PlexTv, "api/v2/user"), token, ct).ConfigureAwait(false);
        return PlexJson.UserName(doc.RootElement);
    }

    /// <summary>Every server the account can use, its own and those shared with it, each with its own token and addresses.</summary>
    public async Task<IReadOnlyList<PlexServer>> ServersAsync(string token, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, new Uri(PlexTv, "api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1"), token, ct).ConfigureAwait(false);
        return PlexJson.Servers(doc.RootElement);
    }
}

/// <summary>
/// One server, at the address <see cref="Connect"/> found: its libraries, their films, shows,
/// seasons and episodes, the picture for an item, and where playback stands (its timeline,
/// watched and unwatched). Every request carries the server's own token in a header.
/// </summary>
public sealed class PlexServerClient(HttpClient http, PlexIdentity identity, PlexServer server, Uri address) : PlexHttp(http, identity)
{
    public PlexServer Server { get; } = server;
    public Uri Address { get; } = address;

    /// <summary>Items asked for per request: a big library is read in pages.</summary>
    public const int PageSize = 500;

    private Uri At(string pathAndQuery) => new(Address.ToString().TrimEnd('/') + pathAndQuery);

    /// <summary>
    /// The address to use: every connection is tried at once (GET /identity, a few seconds each),
    /// and the best-ranked one that answered wins (<see cref="PlexConnection.Rank"/>). Null when none answered.
    /// </summary>
    public static async Task<PlexConnection?> Connect(HttpClient http, PlexIdentity identity, PlexServer server, ILogger log, TimeSpan? timeout = null, CancellationToken ct = default, Uri? lastUsed = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        async Task<PlexConnection?> Try(PlexConnection c)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(c.Uri.ToString().TrimEnd('/') + "/identity"));
                foreach (var (k, v) in identity.Headers(server.AccessToken)) request.Headers.TryAddWithoutValidation(k, v);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                return response.IsSuccessStatusCode ? c : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return null; }
        }
        // Every address at once; done as soon as one answers that no address still waiting would
        // beat (a dead local or relay address no longer holds the start for its whole timeout).
        // The address used last time counts as the best kind: it is what worked.
        int Rank(PlexConnection c) => lastUsed is not null && c.Uri == lastUsed ? -1 : c.Rank;
        var pending = server.Connections.ToDictionary(c => Try(c), c => c);
        PlexConnection? best = null;
        int answered = 0;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending.Keys).ConfigureAwait(false);
            pending.Remove(done);
            if (await done.ConfigureAwait(false) is { } c)
            {
                answered++;
                if (best is null || Rank(c) < Rank(best)) best = c;
            }
            if (best is not null && pending.Values.All(w => Rank(w) >= Rank(best))) break;
        }
        log.Line($"plex: {server.Name}: {answered} of {server.Connections.Count} address(es) answered" +
                 (pending.Count > 0 ? $" ({pending.Count} not waited for)" : "") +
                 (best is not null ? $"; using a {Describe(best)} one" : ""));
        return best;
    }

    /// <summary>"local", "internet" or "relay", for the log and the screens.</summary>
    public static string Describe(PlexConnection c) => c.Relay ? "relay" : c.Local ? "local" : "internet";

    public async Task<IReadOnlyList<PlexSection>> SectionsAsync(CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, At("/library/sections"), Server.AccessToken, ct).ConfigureAwait(false);
        return PlexJson.Sections(doc.RootElement);
    }

    /// <summary>Plex's numbers for the kinds of item in a library's list.</summary>
    public const int Film = 1, Show = 2, Season = 3, Episode = 4;

    /// <summary>Every item of one kind in a library, page by page.</summary>
    public async Task<IReadOnlyList<PlexItem>> AllAsync(string sectionKey, int type, CancellationToken ct = default)
    {
        var all = new List<PlexItem>();
        int read = 0;
        for (int start = 0; ; start += PageSize)
        {
            var paging = new[]
            {
                new KeyValuePair<string, string>("X-Plex-Container-Start", start.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("X-Plex-Container-Size", PageSize.ToString(CultureInfo.InvariantCulture)),
            };
            using var doc = await SendAsync(HttpMethod.Get, At($"/library/sections/{Q(sectionKey)}/all?type={type}&includeGuids=1"), Server.AccessToken, ct, paging).ConfigureAwait(false);
            var (items, total) = PlexJson.Items(doc.RootElement);
            all.AddRange(items);
            read += PageSize;
            // By the total when the server gives one: an item it lists without a key is not counted here.
            if (items.Count == 0 || (total is { } t ? read >= t : items.Count < PageSize)) break;
        }
        return all;
    }

    /// <summary>Where the server was told playback stands: a resume point (Plex's timeline, state stopped).</summary>
    public Task TimelineAsync(string ratingKey, TimeSpan position, TimeSpan? duration, string state = "stopped", CancellationToken ct = default) =>
        SendNoBodyAsync(HttpMethod.Get, At(
            $"/:/timeline?ratingKey={Q(ratingKey)}&key={Q("/library/metadata/" + ratingKey)}&state={Q(state)}" +
            $"&time={(long)position.TotalMilliseconds}" + (duration is { } d ? $"&duration={(long)d.TotalMilliseconds}" : "")),
            Server.AccessToken, ct);

    /// <summary>Marks an item watched (Plex's scrobble), which also clears its resume point.</summary>
    public Task WatchedAsync(string ratingKey, CancellationToken ct = default) =>
        SendNoBodyAsync(HttpMethod.Get, At($"/:/scrobble?identifier=com.plexapp.plugins.library&key={Q(ratingKey)}"), Server.AccessToken, ct);

    /// <summary>Marks an item not watched (Plex's unscrobble).</summary>
    public Task UnwatchedAsync(string ratingKey, CancellationToken ct = default) =>
        SendNoBodyAsync(HttpMethod.Get, At($"/:/unscrobble?identifier=com.plexapp.plugins.library&key={Q(ratingKey)}"), Server.AccessToken, ct);

    /// <summary>
    /// A picture of the server's (a poster, a backdrop, a still) scaled by the server to about
    /// <paramref name="width"/> pixels wide; its bytes, or null when the server has none.
    /// </summary>
    public async Task<byte[]?> PictureAsync(string path, int width, CancellationToken ct = default)
    {
        // The picture fits inside the box: exactly as wide as asked for. With minSize=1 it covered the
        // box instead: a 960-wide still came 3413 x 1920, twelve times the pixels (the owner's cache, 2026-12-22).
        var uri = At($"/photo/:/transcode?width={width}&height={width * 2}&upscale=0&url={Q(path)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        foreach (var (k, v) in Identity.Headers(Server.AccessToken)) request.Headers.TryAddWithoutValidation(k, v);
        request.Headers.Remove("Accept");
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : null;
    }

    /// <summary>Where a part streams from, without the token (the player sends it as a header, PlexSource.PlayerHeaders).</summary>
    public string StreamAddress(PlexPart part) => Address.ToString().TrimEnd('/') + part.Key;

    /// <summary>
    /// The address of an item converted by the server to a lower quality (Plex's universal
    /// transcoder, HLS), from <paramref name="offset"/>. No token: the player sends it as a header.
    /// </summary>
    public string TranscodeAddress(string ratingKey, int mediaIndex, int partIndex, PlexQuality quality, string session, TimeSpan offset, bool local) =>
        At("/video/:/transcode/universal/start.m3u8?" + TranscodeQuery(ratingKey, mediaIndex, partIndex, quality, session, offset, local)).ToString();

    // The server picks what to convert to from the platform's own profile: Chrome's plays HLS with
    // H.264 and AAC, which mpv reads too. A "Generic" platform with a profile extra was refused
    // with 400 by a real server (Plex 2026), so the request is kept to what Plex's own web app sends.
    private string TranscodeQuery(string ratingKey, int mediaIndex, int partIndex, PlexQuality quality, string session, TimeSpan offset, bool local) =>
        string.Join("&", new List<string>
        {
            "path=" + Q("/library/metadata/" + ratingKey),
            $"mediaIndex={mediaIndex}", $"partIndex={partIndex}",
            "protocol=hls", "fastSeek=1", "copyts=1",
            "directPlay=0", "directStream=1",
            $"maxVideoBitrate={quality.Kbps}", $"videoResolution={quality.Width}x{quality.Height}", "videoQuality=100",
            "location=" + (local ? "lan" : "wan"),
            $"offset={(long)offset.TotalSeconds}",
            "session=" + Q(session),
            "X-Plex-Session-Identifier=" + Q(session),
            "X-Plex-Client-Identifier=" + Q(Identity.ClientId), "X-Plex-Product=" + Q(PlexIdentity.Product),
            "X-Plex-Platform=Chrome",
        });

    /// <summary>
    /// The server's own words on a converted copy it would not make: its decision for the same
    /// request (code and text), for the log when the player could not open it.
    /// </summary>
    public async Task<string> TranscodeDecisionAsync(string ratingKey, int mediaIndex, int partIndex, PlexQuality quality, TimeSpan offset, bool local, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get,
            At("/video/:/transcode/universal/decision?" + TranscodeQuery(ratingKey, mediaIndex, partIndex, quality, Guid.NewGuid().ToString("N"), offset, local)),
            Server.AccessToken, ct).ConfigureAwait(false);
        var c = doc.RootElement.TryGetProperty("MediaContainer", out var m) ? m : doc.RootElement;
        string Part(string name) => c.TryGetProperty(name, out var v) ? v.ToString() : "?";
        return $"general {Part("generalDecisionCode")} {Part("generalDecisionText")}; transcode {Part("transcodeDecisionCode")} {Part("transcodeDecisionText")}";
    }

    /// <summary>The subtitle files beside one part of an item (its full details hold them; the library lists do not).</summary>
    public async Task<IReadOnlyList<PlexSubtitle>> SubtitlesAsync(string ratingKey, long partId, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, At("/library/metadata/" + Q(ratingKey)), Server.AccessToken, ct).ConfigureAwait(false);
        return PlexJson.Subtitles(doc.RootElement, partId);
    }

    /// <summary>Where an item's end credits start, when the server has found them; null when it has not.</summary>
    public async Task<TimeSpan?> CreditsStartAsync(string ratingKey, CancellationToken ct = default)
    {
        using var doc = await SendAsync(HttpMethod.Get, At("/library/metadata/" + Q(ratingKey) + "?includeMarkers=1"), Server.AccessToken, ct).ConfigureAwait(false);
        return PlexJson.CreditsStart(doc.RootElement);
    }

    /// <summary>The address the player reads a server's subtitle file from (no token: it is sent as a header).</summary>
    public string SubtitleAddress(PlexSubtitle subtitle) => Address.ToString().TrimEnd('/') + subtitle.Key;

    /// <summary>Ends a transcode the player no longer reads, so the server stops converting it.</summary>
    public Task StopTranscodeAsync(string session, CancellationToken ct = default) =>
        SendNoBodyAsync(HttpMethod.Get, At("/video/:/transcode/universal/stop?session=" + Q(session)), Server.AccessToken, ct);
}
