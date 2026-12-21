using System.Net;
using System.Net.Http.Headers;

namespace Couch.Tests.Media;

/// <summary>
/// The OpenSubtitles answers the P6 tests use: TestData/OpenSubtitles holds hand-written answers
/// in the shape the REST API documents (GET /subtitles, POST /download, POST /login). No request
/// was ever made to the service for them; ids, names and links are made up.
/// </summary>
public static class SubtitleFixtures
{
    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "OpenSubtitles", name));

    public static byte[] Srt => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "OpenSubtitles", "sample.srt"));

    /// <summary>A key and an account that exist only in these tests (never logged: the tests check).</summary>
    public const string Key = "TESTKEY-p6-0000-aaaa-bbbb-cccc";
    public const string User = "p6-test-user";
    public const string Password = "p6-test-password-zzzz";
    public const string Token = "SAMPLE-SESSION-TOKEN-0000";
}

/// <summary>One request as the fake saw it (the message is disposed after sending, so it is copied).</summary>
public sealed record SeenRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string Body);

/// <summary>
/// A fake HTTP handler for the OpenSubtitles client: each route answers a request whose method and
/// address match, in order; a route can answer once (then the next matching route answers) or
/// throw (the network gone). Never touches the network.
/// </summary>
public sealed class ScriptedHttp : HttpMessageHandler
{
    private sealed class Route
    {
        public required Func<HttpRequestMessage, bool> Match { get; init; }
        public required Func<HttpRequestMessage, HttpResponseMessage> Answer { get; init; }
        public int Times { get; set; } = int.MaxValue;
    }

    private readonly List<Route> _routes = [];

    public List<SeenRequest> Seen { get; } = [];

    public ScriptedHttp On(HttpMethod method, string urlContains, Func<HttpRequestMessage, HttpResponseMessage> answer, int times = int.MaxValue)
    {
        _routes.Add(new Route { Match = r => r.Method == method && r.RequestUri!.ToString().Contains(urlContains, StringComparison.Ordinal), Answer = answer, Times = times });
        return this;
    }

    public ScriptedHttp Json(HttpMethod method, string urlContains, string body, HttpStatusCode status = HttpStatusCode.OK, int times = int.MaxValue) =>
        On(method, urlContains, _ => new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") }, times);

    public ScriptedHttp Fixture(HttpMethod method, string urlContains, string fixture, HttpStatusCode status = HttpStatusCode.OK, int times = int.MaxValue) =>
        Json(method, urlContains, SubtitleFixtures.Read(fixture), status, times);

    public ScriptedHttp TooMany(string urlContains, TimeSpan? retryAfter, int times)
    {
        return On(HttpMethod.Get, urlContains, _ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"message\":\"Throttle limit reached. Retry later.\"}") };
            if (retryAfter is { } a) r.Headers.RetryAfter = new RetryConditionHeaderValue(a);
            return r;
        }, times);
    }

    public ScriptedHttp Offline(string urlContains) =>
        On(HttpMethod.Get, urlContains, _ => throw new HttpRequestException("No such host is known."));

    public ScriptedHttp File(string urlContains, byte[] content) =>
        On(HttpMethod.Get, urlContains, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(" ", h.Value), StringComparer.OrdinalIgnoreCase);
        lock (Seen) Seen.Add(new SeenRequest(request.Method, request.RequestUri!, headers, body));
        foreach (var route in _routes)
        {
            if (route.Times <= 0 || !route.Match(request)) continue;
            route.Times--;
            return route.Answer(request);
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"message\":\"not found\"}") };
    }
}
