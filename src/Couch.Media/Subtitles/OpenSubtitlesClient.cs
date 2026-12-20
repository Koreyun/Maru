using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Subtitles;

/// <summary>Where the client finds its key and the optional account, asked again for every request (a key saved in Settings works at once).</summary>
public sealed class OpenSubtitlesCredentials(Func<string?> apiKey, Func<string?>? username = null, Func<string?>? password = null)
{
    public static readonly OpenSubtitlesCredentials None = new(() => null);

    public string? ApiKey => Clean(apiKey());

    /// <summary>The account, when both halves are set (it only raises the daily download limit).</summary>
    public (string User, string Password)? Account =>
        Clean(username?.Invoke()) is { } u && Clean(password?.Invoke()) is { } p ? (u, p) : null;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// The OpenSubtitles REST API (api.opensubtitles.com/api/v1), as its documentation asks:
/// <list type="bullet">
/// <item>every request carries the <c>Api-Key</c> header and a <c>User-Agent</c> naming the app and
/// its version ("Maru v1.0.0"); an account token, when the person set an account, goes in
/// <c>Authorization: Bearer</c>, and later requests go to the <c>base_url</c> the sign-in returned;</item>
/// <item>query parameters are sent in alphabetical order, lowercase, with spaces as "+", the IMDb
/// style "tt" never used (TMDB ids only) and nothing sent at its default, so the service never
/// has to redirect;</item>
/// <item>requests are spaced (<see cref="MinSpacing"/>, under the documented 5 a second per address),
/// and a 429 waits for Retry-After (or a doubling second) up to <see cref="MaxRetries"/> times;</item>
/// <item>downloads count against a daily quota that every /download answer reports; a spent quota
/// is not asked again before its reset time (<see cref="SubtitleQuota"/>). The temporary link a
/// download returns is fetched without the key or the token.</item>
/// </list>
/// The key, the password and the token are never logged; the log names what was asked and how
/// it went.
/// </summary>
public sealed class OpenSubtitlesClient : ISubtitleSearch
{
    public static readonly Uri DefaultBase = new("https://api.opensubtitles.com/api/v1/");

    /// <summary>The least time between two requests.</summary>
    public static readonly TimeSpan MinSpacing = TimeSpan.FromMilliseconds(250);

    /// <summary>How many times a 429 is waited out before giving up.</summary>
    public const int MaxRetries = 2;

    /// <summary>The longest a single Retry-After is waited for; longer, and the screen says try later.</summary>
    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(10);

    /// <summary>How long a sign-in token is used (the service's tokens last a day).</summary>
    public static readonly TimeSpan TokenLife = TimeSpan.FromHours(23);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly OpenSubtitlesCredentials _credentials;
    private readonly string _userAgent;
    private readonly ILogger _log;
    private readonly Func<DateTime> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SubtitleQuotaStore? _quotaStore;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastRequest = DateTime.MinValue;
    private Uri _base = DefaultBase;
    private string? _token;
    private DateTime _tokenUntil;
    private bool _signInFailed;
    private string? _signInWho;

    public OpenSubtitlesClient(HttpClient http, OpenSubtitlesCredentials credentials, string userAgent, ILogger log,
        SubtitleQuotaStore? quotaStore = null, Func<DateTime>? utcNow = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _credentials = credentials;
        _userAgent = userAgent;
        _log = log;
        _now = utcNow ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
        _quotaStore = quotaStore;
        Quota = quotaStore?.Load();
    }

    /// <summary>"Maru v1.2.3": the app's name and version, as the API asks.</summary>
    public static string UserAgentFor(string appName, Version? version) =>
        $"{appName} v{(version ?? new Version(0, 0, 0)).ToString(3)}";

    public bool HasKey => _credentials.ApiKey is not null;

    /// <summary>The last figure, unless another key or account is set now: each has its own downloads.</summary>
    public SubtitleQuota? Quota
    {
        get => _quota is { For: { } whose } && whose != Who() ? null : _quota;
        private set => _quota = value;
    }

    private SubtitleQuota? _quota;

    // Who asks, as a mark: the start of a SHA-256, never the key or the name themselves.
    private string Who() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        Encoding.UTF8.GetBytes(_credentials.ApiKey + "\n" + _credentials.Account?.User)))[..12];

    /// <summary>How many requests have been sent (tests and the log).</summary>
    public int RequestCount { get; private set; }

    // ---- search ----

    public async Task<SubtitleSearchOutcome> SearchAsync(SubtitleQuery query, CancellationToken ct = default)
    {
        if (!HasKey)
        {
            _log.Line("subtitles: no OpenSubtitles key; nothing asked");
            return SubtitleSearchOutcome.Failed(SubtitleProblem.NoKey);
        }
        ResetIfChanged(); // searches go to the default address once the account is taken out
        var found = new List<SubtitleResult>();
        var ways = new List<string>();
        string languages = string.Join(',', query.Languages.Select(l => l.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));

        // 1. The file's hash: subtitles made for this exact release.
        if (query.MovieHash is { Length: 16 } hash)
        {
            var p = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["languages"] = languages, ["moviehash"] = hash.ToLowerInvariant() };
            var (problem, results) = await SearchOnceAsync(p, ct).ConfigureAwait(false);
            if (problem != SubtitleProblem.None) return SubtitleSearchOutcome.Failed(problem);
            Merge(found, results);
            ways.Add($"hash {results.Count(r => r.HashMatch)} match(es)");
        }
        if (query.HashOnly) return Done(found, ways);
        // 2. What TMDB says it is (the show's id with the season and episode for an episode).
        if (query.TmdbId is { } tmdb)
        {
            var p = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["languages"] = languages };
            if (query.IsEpisode)
            {
                p["episode_number"] = Num(query.Episode!.Value);
                p["parent_tmdb_id"] = Num(tmdb);
                p["season_number"] = Num(query.Season!.Value);
            }
            else p["tmdb_id"] = Num(tmdb);
            var (problem, results) = await SearchOnceAsync(p, ct).ConfigureAwait(false);
            if (problem != SubtitleProblem.None) return found.Count > 0 ? Done(found, ways) : SubtitleSearchOutcome.Failed(problem);
            Merge(found, results);
            ways.Add($"TMDB {results.Count}");
        }
        // 3. The name, only when neither found anything.
        if (found.Count == 0 && QueryText(query) is { Length: > 0 } text)
        {
            var p = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["languages"] = languages, ["query"] = text.ToLowerInvariant() };
            if (query.IsEpisode)
            {
                p["episode_number"] = Num(query.Episode!.Value);
                p["season_number"] = Num(query.Season!.Value);
                p["type"] = "episode";
            }
            else
            {
                p["type"] = "movie";
                if (query.Year is { } y) p["year"] = Num(y);
            }
            var (problem, results) = await SearchOnceAsync(p, ct).ConfigureAwait(false);
            if (problem != SubtitleProblem.None) return SubtitleSearchOutcome.Failed(problem);
            Merge(found, results);
            ways.Add($"name {results.Count}");
        }
        return Done(found, ways);
    }

    private SubtitleSearchOutcome Done(List<SubtitleResult> found, List<string> ways)
    {
        string how = string.Join(", ", ways);
        _log.Line($"subtitles: found {found.Count} ({how})");
        return new SubtitleSearchOutcome(SubtitleProblem.None, found, how);
    }

    /// <summary>The words searched for: the title (and year), else the file's name without its extension.</summary>
    internal static string? QueryText(SubtitleQuery q) =>
        q.Title is { Length: > 0 } t ? t.Trim() : Path.GetFileNameWithoutExtension(q.FilePath)?.Replace('.', ' ').Replace('_', ' ').Trim();

    // A file found both ways is kept once, as a hash match when either said so.
    private static void Merge(List<SubtitleResult> into, IEnumerable<SubtitleResult> more)
    {
        foreach (var r in more)
        {
            int i = into.FindIndex(x => x.FileId == r.FileId);
            if (i < 0) into.Add(r);
            else if (r.HashMatch && !into[i].HashMatch) into[i] = into[i] with { HashMatch = true };
        }
    }

    private async Task<(SubtitleProblem, IReadOnlyList<SubtitleResult>)> SearchOnceAsync(SortedDictionary<string, string> parameters, CancellationToken ct)
    {
        string path = "subtitles?" + QueryString(parameters);
        using var response = await SendAsync(() => Request(HttpMethod.Get, path, auth: false), path, ct).ConfigureAwait(false);
        if (response.Problem != SubtitleProblem.None) return (response.Problem, []);
        try
        {
            var page = JsonSerializer.Deserialize<SearchPage>(response.Body, Json);
            return (SubtitleProblem.None, (page?.Data ?? []).SelectMany(ToResults).ToList());
        }
        catch (JsonException ex)
        {
            _log.Warn($"subtitles: the search answer could not be read ({ex.Message})");
            return (SubtitleProblem.ServiceError, []);
        }
    }

    /// <summary>"a=1&amp;b=two+words": keys in ordinal (alphabetical) order, values escaped, spaces as "+".</summary>
    internal static string QueryString(SortedDictionary<string, string> parameters) =>
        string.Join('&', parameters.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value).Replace("%20", "+", StringComparison.Ordinal)
            // The API documents commas between languages as they are.
            .Replace("%2C", ",", StringComparison.Ordinal)));

    private static IEnumerable<SubtitleResult> ToResults(SearchItem item)
    {
        var a = item.Attributes;
        if (a is null) yield break;
        foreach (var f in a.Files ?? [])
        {
            if (f.FileId is not { } id) continue;
            yield return new SubtitleResult
            {
                FileId = id,
                Language = (a.Language ?? "").ToLowerInvariant(),
                Release = a.Release,
                FileName = f.FileName,
                HashMatch = a.MovieHashMatch ?? false,
                DownloadCount = a.DownloadCount ?? 0,
                HearingImpaired = a.HearingImpaired ?? false,
                MachineTranslated = a.MachineTranslated ?? false,
                AiTranslated = a.AiTranslated ?? false,
                ForeignPartsOnly = a.ForeignPartsOnly ?? false,
            };
        }
    }

    // ---- download ----

    public async Task<SubtitleDownload> DownloadAsync(SubtitleResult result, CancellationToken ct = default)
    {
        if (!HasKey) return SubtitleDownload.Failed(SubtitleProblem.NoKey);
        if (Quota is { } q && q.IsSpent(_now()))
        {
            _log.Line($"subtitles: no downloads left until {Stamp(q.ResetUtc)}; nothing asked");
            return SubtitleDownload.Failed(SubtitleProblem.QuotaReached, q);
        }
        await SignInAsync(ct).ConfigureAwait(false);
        string body = JsonSerializer.Serialize(new { file_id = result.FileId });
        using var response = await SendAsync(() =>
        {
            var r = Request(HttpMethod.Post, "download", auth: true);
            r.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return r;
        }, $"download {result.FileId}", ct).ConfigureAwait(false);

        DownloadAnswer? answer = null;
        if (response.Body.Length > 0)
        {
            try { answer = JsonSerializer.Deserialize<DownloadAnswer>(response.Body, Json); }
            catch (JsonException) { answer = null; }
        }
        if (answer?.Remaining is { } remaining) RecordQuota(remaining, answer.ResetTimeUtc);

        // 406 is the service's "download limit reached"; a 200 with nothing left to fetch is the same.
        if (response.Status == HttpStatusCode.NotAcceptable || (response.Problem == SubtitleProblem.None && answer?.Link is null && answer?.Remaining is <= 0))
        {
            if (Quota is null || !Quota.IsSpent(_now())) RecordQuota(0, answer?.ResetTimeUtc);
            _log.Line($"subtitles: the daily download limit is reached (until {Stamp(Quota?.ResetUtc)})");
            return SubtitleDownload.Failed(SubtitleProblem.QuotaReached, Quota);
        }
        if (response.Problem != SubtitleProblem.None) return SubtitleDownload.Failed(response.Problem, Quota);
        if (answer?.Link is not { Length: > 0 } link || !Uri.TryCreate(link, UriKind.Absolute, out var linkUri) || linkUri.Scheme != Uri.UriSchemeHttps)
        {
            _log.Warn("subtitles: the download answer had no usable link");
            return SubtitleDownload.Failed(SubtitleProblem.ServiceError, Quota);
        }

        // The link points at a file server, not the API: no key, no token.
        using var fetched = await SendAsync(() =>
        {
            var r = new HttpRequestMessage(HttpMethod.Get, linkUri);
            r.Headers.UserAgent.ParseAdd(_userAgent);
            return r;
        }, $"subtitle file {result.FileId}", ct, bytes: true).ConfigureAwait(false);
        if (fetched.Problem != SubtitleProblem.None) return SubtitleDownload.Failed(fetched.Problem, Quota);
        _log.Line($"subtitles: downloaded file {result.FileId} ({fetched.Bytes.Length} bytes); {Quota?.Left(_now())?.ToString(CultureInfo.InvariantCulture) ?? "?"} download(s) left today");
        return new SubtitleDownload(SubtitleProblem.None, fetched.Bytes, Quota);
    }

    private void RecordQuota(int remaining, string? resetUtc)
    {
        DateTime? reset = DateTime.TryParse(resetUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var r) ? r : null;
        Quota = new SubtitleQuota(remaining, reset, _now()) { For = Who() };
        _quotaStore?.Save(Quota);
    }

    private static string Stamp(DateTime? utc) => utc is { } u ? u.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : "a day after the last download";

    // ---- the optional account ----

    /// <summary>Signs in once a day when the person set an account (more downloads a day); without one, downloads are anonymous.</summary>
    /// <summary>
    /// Another key, account or password than the one last tried (or the account taken out): its
    /// sign-in starts over, and the old account's token and address are not used again. The account now.
    /// </summary>
    private (string User, string Password)? ResetIfChanged()
    {
        var account = _credentials.Account;
        string who = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Who() + "\n" + account?.Password)))[..12];
        if (who != _signInWho) { _signInWho = who; _signInFailed = false; _token = null; _base = DefaultBase; }
        return account;
    }

    private async Task SignInAsync(CancellationToken ct)
    {
        var account = ResetIfChanged();
        if (account is null) return;
        if (_signInFailed) return;
        if (_token is not null && _now() < _tokenUntil) return;
        string body = JsonSerializer.Serialize(new { username = account.Value.User, password = account.Value.Password });
        using var response = await SendAsync(() =>
        {
            var r = Request(HttpMethod.Post, "login", auth: false);
            r.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return r;
        }, "sign-in", ct).ConfigureAwait(false);
        if (response.Problem != SubtitleProblem.None)
        {
            // A refused account is not tried again until restart; downloads go on anonymously.
            if (response.Problem == SubtitleProblem.KeyRefused) _signInFailed = true;
            _log.Warn($"subtitles: the OpenSubtitles account could not sign in ({response.Problem}); downloading without it");
            return;
        }
        try
        {
            var login = JsonSerializer.Deserialize<LoginAnswer>(response.Body, Json);
            if (login?.Token is not { Length: > 0 } token) { _log.Warn("subtitles: the sign-in answer had no token; downloading without it"); return; }
            _token = token;
            _tokenUntil = _now() + TokenLife;
            if (login.BaseUrl is { Length: > 0 } host && Uri.TryCreate($"https://{host.Trim().TrimEnd('/')}/api/v1/", UriKind.Absolute, out var b)
                && b.Host.EndsWith("opensubtitles.com", StringComparison.OrdinalIgnoreCase))
                _base = b;
            _log.Line($"subtitles: signed in to OpenSubtitles (requests now go to {_base.Host})");
        }
        catch (JsonException) { _log.Warn("subtitles: the sign-in answer could not be read; downloading without it"); }
    }

    // ---- requests ----

    private HttpRequestMessage Request(HttpMethod method, string relative, bool auth)
    {
        var r = new HttpRequestMessage(method, new Uri(_base, relative));
        r.Headers.TryAddWithoutValidation("Api-Key", _credentials.ApiKey);
        r.Headers.UserAgent.ParseAdd(_userAgent);
        r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (auth && _token is { } token) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return r;
    }

    private sealed class Answer : IDisposable
    {
        public SubtitleProblem Problem { get; init; }
        public HttpStatusCode Status { get; init; }
        public string Body { get; init; } = "";
        public byte[] Bytes { get; init; } = [];
        public void Dispose() { }
    }

    /// <summary>One request, spaced from the last, with 429 waited out; never throws for the network.</summary>
    private async Task<Answer> SendAsync(Func<HttpRequestMessage> make, string what, CancellationToken ct, bool bytes = false)
    {
        var wait = TimeSpan.FromSeconds(1);
        for (int attempt = 0; ; attempt++)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            HttpResponseMessage? response = null;
            try
            {
                var since = _now() - _lastRequest;
                if (since < TimeSpan.Zero) since = TimeSpan.Zero; // the PC's clock was set back since
                if (since < MinSpacing) await _delay(MinSpacing - since, ct).ConfigureAwait(false);
                _lastRequest = _now();
                RequestCount++;
                using var request = make();
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _log.Warn($"subtitles: {what}: OpenSubtitles could not be reached ({ex.GetType().Name})");
                return new Answer { Problem = SubtitleProblem.Offline };
            }
            finally { _gate.Release(); }

            using (response!)
            {
                var status = response.StatusCode;
                if (status == HttpStatusCode.TooManyRequests)
                {
                    var retry = RetryAfter(response) ?? wait;
                    if (attempt >= MaxRetries || retry > MaxRetryWait)
                    {
                        _log.Warn($"subtitles: {what}: asked to slow down (429) {attempt + 1} time(s); giving up for now");
                        return new Answer { Problem = SubtitleProblem.RateLimited, Status = status };
                    }
                    _log.Line($"subtitles: {what}: asked to slow down (429); waiting {retry.TotalSeconds:0.#} s");
                    await _delay(retry, ct).ConfigureAwait(false);
                    wait += wait;
                    continue;
                }
                string body = "";
                byte[] data = [];
                if (bytes && response.IsSuccessStatusCode) data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                else body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var problem = status switch
                {
                    _ when response.IsSuccessStatusCode => SubtitleProblem.None,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => SubtitleProblem.KeyRefused,
                    HttpStatusCode.NotAcceptable => SubtitleProblem.QuotaReached,
                    _ => SubtitleProblem.ServiceError,
                };
                _log.Line($"subtitles: {what} -> {(int)status}");
                return new Answer { Problem = problem, Status = status, Body = body, Bytes = data };
            }
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var h = response.Headers.RetryAfter;
        if (h?.Delta is { } d) return d < TimeSpan.Zero ? TimeSpan.Zero : d;
        if (h?.Date is { } at) { var d2 = at.UtcDateTime - _now(); return d2 < TimeSpan.Zero ? TimeSpan.Zero : d2; }
        return null;
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    // ---- the API's JSON (only the fields used) ----

    private sealed class SearchPage
    {
        [JsonPropertyName("data")] public List<SearchItem>? Data { get; set; }
    }

    private sealed class SearchItem
    {
        [JsonPropertyName("attributes")] public SearchAttributes? Attributes { get; set; }
    }

    private sealed class SearchAttributes
    {
        [JsonPropertyName("language")] public string? Language { get; set; }
        [JsonPropertyName("download_count")] public long? DownloadCount { get; set; }
        [JsonPropertyName("hearing_impaired")] public bool? HearingImpaired { get; set; }
        [JsonPropertyName("machine_translated")] public bool? MachineTranslated { get; set; }
        [JsonPropertyName("ai_translated")] public bool? AiTranslated { get; set; }
        [JsonPropertyName("foreign_parts_only")] public bool? ForeignPartsOnly { get; set; }
        [JsonPropertyName("moviehash_match")] public bool? MovieHashMatch { get; set; }
        [JsonPropertyName("release")] public string? Release { get; set; }
        [JsonPropertyName("files")] public List<SearchFile>? Files { get; set; }
    }

    private sealed class SearchFile
    {
        [JsonPropertyName("file_id")] public long? FileId { get; set; }
        [JsonPropertyName("file_name")] public string? FileName { get; set; }
    }

    private sealed class DownloadAnswer
    {
        [JsonPropertyName("link")] public string? Link { get; set; }
        [JsonPropertyName("remaining")] public int? Remaining { get; set; }
        [JsonPropertyName("reset_time_utc")] public string? ResetTimeUtc { get; set; }
    }

    private sealed class LoginAnswer
    {
        [JsonPropertyName("token")] public string? Token { get; set; }
        [JsonPropertyName("base_url")] public string? BaseUrl { get; set; }
    }
}
