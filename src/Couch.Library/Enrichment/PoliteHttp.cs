using System.Net;
using Couch.Core.Logging;
using Couch.Library.Metadata;
using Serilog;

namespace Couch.Library.Enrichment;

public enum OnlineOutcome
{
    /// <summary>The service answered (or the disk cache had the answer).</summary>
    Ok,

    /// <summary>The service has nothing for this (404); remembered like an answer.</summary>
    NotFound,

    /// <summary>The key was refused (401, 403), or there was no key to send.</summary>
    Refused,

    /// <summary>No answer at all: no network, a timeout, or a service that kept saying 429.</summary>
    Unreachable,

    /// <summary>Any other error status.</summary>
    Failed,

    /// <summary>Not sent: the request cap for this look or this hour is reached (<see cref="OnlineBudget"/>).</summary>
    Deferred,
}

public sealed record OnlineAnswer(OnlineOutcome Outcome, string? Body, bool FromCache)
{
    public bool Ok => Outcome == OnlineOutcome.Ok && Body is not null;
}

/// <summary>
/// One online service, asked politely: answers are kept on disk (a cache hit makes no request
/// and needs no key), at most one request per <see cref="MinInterval"/>, a 429 waits and tries
/// again with a doubling delay, and once the service could not be reached the rest of the run
/// asks nothing more (<see cref="Unreachable"/>, cleared by <see cref="StartRun"/>). Logs the
/// service, the outcome and the path only: never a header, a request body or a key.
/// </summary>
public sealed class PoliteHttp(HttpClient http, string service, ILogger log, SteamStoreCache? cache = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? utcNow = null)
{
    /// <summary>What the disk cache keeps for "nothing here" (a 404).</summary>
    private const string NotFoundMark = "";

    public string Service { get; } = service;
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(300);
    public TimeSpan FirstBackoff { get; init; } = TimeSpan.FromSeconds(2);
    public int MaxRetries { get; init; } = 3;

    /// <summary>The cap shared by every service (null: none, e.g. a test or a one-off check).</summary>
    public OnlineBudget? Budget { get; init; }

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;

    /// <summary>Requests that went to the network (cache hits are not counted).</summary>
    public int NetworkRequests { get; private set; }

    /// <summary>
    /// Answers that settled nothing so far (refused, unreachable, failed, or held back by the
    /// cap). The enricher writes a game down as asked only when this did not move while it asked.
    /// </summary>
    public int Inconclusive { get; private set; }

    /// <summary>The service could not be reached during this run; nothing more is asked until <see cref="StartRun"/>.</summary>
    public bool Unreachable { get; private set; }

    /// <summary>
    /// The service's last answer was that the key is no good (or its sign-in gave none): the rest
    /// of the run would only hear the same. Said here; the caller decides to ask no more.
    /// </summary>
    public bool KeyRefused { get; private set; }

    /// <summary>A new run (a library scan): try the network again.</summary>
    public void StartRun() => Unreachable = KeyRefused = false;

    /// <summary>
    /// Sends the request <paramref name="make"/> builds, or answers from the cache under
    /// <paramref name="cacheKey"/> (null = never cached, e.g. a sign-in). <paramref name="make"/>
    /// runs only when the network is really used, so a cached answer needs no sign-in; it
    /// returns null when it cannot build the request (no key, sign-in refused).
    /// <paramref name="what"/> names the request in the log (a path, never a key).
    /// </summary>
    public async Task<OnlineAnswer> SendAsync(Func<CancellationToken, Task<HttpRequestMessage?>> make, string? cacheKey, string what, CancellationToken ct)
    {
        var answer = await SendCoreAsync(make, cacheKey, what, ct).ConfigureAwait(false);
        if (answer.Outcome is not (OnlineOutcome.Ok or OnlineOutcome.NotFound)) Inconclusive++;
        if (!answer.FromCache) KeyRefused = answer.Outcome == OnlineOutcome.Refused;
        return answer;
    }

    private async Task<OnlineAnswer> SendCoreAsync(Func<CancellationToken, Task<HttpRequestMessage?>> make, string? cacheKey, string what, CancellationToken ct)
    {
        if (cacheKey is not null && cache?.Get(cacheKey) is { } hit) return FromCache(hit);
        if (Unreachable) return new(OnlineOutcome.Unreachable, null, false);
        // Past the cap nothing is built either (no sign-in).
        if (Budget is { Exhausted: true } spent) { spent.TryTake(Service); return new(OnlineOutcome.Deferred, null, false); }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (cacheKey is not null && cache?.Get(cacheKey) is { } again) return FromCache(again);
            var backoff = FirstBackoff;
            for (int attempt = 0; ; attempt++)
            {
                if (Unreachable) return new(OnlineOutcome.Unreachable, null, false);
                using var request = await make(ct).ConfigureAwait(false);
                if (request is null) return new(OnlineOutcome.Refused, null, false);
                if (Budget is not null && !Budget.TryTake(Service)) return new(OnlineOutcome.Deferred, null, false);
                var wait = _last + MinInterval - _now();
                if (wait > MinInterval) wait = MinInterval; // the PC's clock was set back since
                if (wait > TimeSpan.Zero) await _delay(wait, ct).ConfigureAwait(false);
                _last = _now();
                NetworkRequests++;
                HttpResponseMessage response;
                try { response = await http.SendAsync(request, ct).ConfigureAwait(false); }
                catch (HttpRequestException ex) { return GaveUp($"could not be reached ({ex.HttpRequestError})"); }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return GaveUp("gave no answer in time"); }
                using (response)
                {
                    var status = response.StatusCode;
                    if (status == HttpStatusCode.TooManyRequests)
                    {
                        if (attempt >= MaxRetries) return GaveUp("kept asking to slow down (429)");
                        log.Line($"{Service}: asked to slow down (429); waiting {backoff.TotalSeconds:0} s");
                        await _delay(backoff, ct).ConfigureAwait(false);
                        backoff *= 2;
                        continue;
                    }
                    if (status == HttpStatusCode.NotFound)
                    {
                        if (cacheKey is not null) cache?.Put(cacheKey, NotFoundMark);
                        return new(OnlineOutcome.NotFound, null, false);
                    }
                    if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        log.Warn($"{Service}: the key was refused ({(int)status}) for {what}; check it on the API keys page");
                        return new(OnlineOutcome.Refused, null, false);
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        log.Warn($"{Service}: answered {(int)status} for {what}");
                        return new(OnlineOutcome.Failed, null, false);
                    }
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (cacheKey is not null && !SteamStoreCache.IsAnswer(body))
                    {
                        log.Warn($"{Service}: the answer for {what} was not one it gives; not kept");
                        return new(OnlineOutcome.Failed, null, false);
                    }
                    if (cacheKey is not null) cache?.Put(cacheKey, body);
                    return new(OnlineOutcome.Ok, body, false);
                }
            }
        }
        finally { _gate.Release(); }
    }

    private static OnlineAnswer FromCache(string body) =>
        body.Length == 0 ? new(OnlineOutcome.NotFound, null, true) : new(OnlineOutcome.Ok, body, true);

    private OnlineAnswer GaveUp(string why)
    {
        if (!Unreachable) log.Line($"{Service}: {why}; nothing more is asked of it until the next scan");
        Unreachable = true;
        return new(OnlineOutcome.Unreachable, null, false);
    }
}
