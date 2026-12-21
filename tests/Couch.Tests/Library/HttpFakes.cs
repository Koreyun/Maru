using System.Net;

namespace Couch.Tests.Library;

/// <summary>Answers HTTP requests from recorded sample JSON; never touches the network.</summary>
public sealed class RecordedHttp : HttpMessageHandler
{
    private readonly List<(Func<HttpRequestMessage, bool> Match, HttpStatusCode Status, string Body)> _routes = [];

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> Bodies { get; } = [];

    public RecordedHttp On(string urlContains, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes.Add((r => r.RequestUri!.ToString().Contains(urlContains, StringComparison.Ordinal), status, body));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
        foreach (var (match, status, body) in _routes)
            if (match(request)) return new HttpResponseMessage(status) { Content = new StringContent(body) };
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"success\":false}") };
    }
}
