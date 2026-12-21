using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Couch.Core.Link;
using Couch.Core.Remote;
using Couch.Platform.Windows.Remote;
using Couch.Tests.Fakes;

namespace Couch.Tests.Remote;

/// <summary>
/// The Ondol link through the real server (HttpListener) on 127.0.0.1 and a free port: the
/// bearer token, the picture's token in the query, a picture file's bytes on the wire.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
public sealed class OndolLinkServerTests : IDisposable
{
    private readonly FakeFileSystem _files = new();
    private readonly List<string> _log = [];
    private readonly ArtTarget _target;
    private readonly RemoteHttpServer _server;
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly string _picture;

    private sealed class ArtTarget(string picture) : ILinkTarget
    {
        public IReadOnlyList<LinkItem> Shelf() => [new LinkItem("game", "g1", "Halo", null, 0, DateTime.UtcNow, true)];
        public string? ArtPath(string kind, string id) => id == "g1" ? picture : null;
        public bool Play(string kind, string id) => true;
        public void OpenMaru() { }
        public RemoteDelivery Press(RemoteButton button) => RemoteDelivery.Sent;
        public LinkState State() => new(false, false);
    }

    public OndolLinkServerTests()
    {
        int port = FreePort();
        _picture = Path.Combine(Path.GetTempPath(), $"ondol-link-test-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(_picture, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        _target = new ArtTarget(_picture);
        var token = new LinkToken(_files, @"C:\data\ondol-link.json");
        _token = token.Renew(DateTime.UtcNow);
        var api = new LinkApi(token, _target, port, () => [], ListSink.Logger(_log));
        _server = new RemoteHttpServer(RemoteHttpServer.LoopbackPrefix(port), api.Handle, ListSink.Logger(_log), "link");
        _server.Start();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        File.Delete(_picture);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void The_log_names_the_link_not_the_phone_remote()
    {
        // 2026-12-08 21:20:04: "remote: off (setting PhoneRemote)", then "remote: listening on http://+:8766/" (the link).
        Assert.Contains(_log, l => l == $"link: listening on {_server.Prefix}");
        Assert.DoesNotContain(_log, l => l.StartsWith("remote:"));
    }

    [Fact]
    public async Task The_bearer_token_opens_the_shelf()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("link/shelf")).StatusCode);
        var m = new HttpRequestMessage(HttpMethod.Get, "link/shelf");
        m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        var r = await _http.SendAsync(m);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"title\":\"Halo\"", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_picture_comes_as_its_file_bytes()
    {
        var r = await _http.GetAsync($"link/art?kind=game&id=g1&t={_token}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType?.MediaType);
        Assert.Equal(File.ReadAllBytes(_picture), await r.Content.ReadAsByteArrayAsync());
    }
}
