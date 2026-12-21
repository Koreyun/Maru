using System.Net;
using System.Net.Sockets;
using System.Text;
using Couch.Core.Remote;
using Couch.Platform.Windows.Remote;
using Couch.Tests.Fakes;

namespace Couch.Tests.Remote;

/// <summary>
/// The real server (HttpListener) in this process, on 127.0.0.1 only and a free port: a test
/// never listens on the home network. Pairs, presses, and checks what the wire carries.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
public sealed class RemoteServerTests : IDisposable
{
    private readonly FakeFileSystem _files = new();
    private readonly FakeRemoteTarget _target = new();
    private readonly List<string> _log = [];
    private readonly RemotePairing _pairing;
    private readonly RemoteHttpServer _server;
    private readonly int _port;
    private readonly HttpClient _http;

    public RemoteServerTests()
    {
        _port = FreePort();
        var phones = new PairedPhones(_files, @"C:\data\phone-remote.json");
        _pairing = new RemotePairing(phones);
        var api = new RemoteApi(_pairing, phones, _target, _port, () => [], ListSink.Logger(_log));
        _server = new RemoteHttpServer(RemoteHttpServer.LoopbackPrefix(_port), api.Handle, ListSink.Logger(_log));
        _server.Start();
        _http = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}/") };
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private HttpRequestMessage Post(string path, string json, string? cookie = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        m.Headers.Add("X-Maru-Remote", "1");
        if (cookie is not null) m.Headers.Add("Cookie", cookie);
        return m;
    }

    [Fact]
    public void Tests_bind_to_this_pc_only()
    {
        Assert.Equal($"http://127.0.0.1:{_port}/", _server.Prefix);
        Assert.True(_server.Listening);
        Assert.Contains(_log, l => l == $"remote: listening on http://127.0.0.1:{_port}/");
        Assert.StartsWith("http://+:", RemoteHttpServer.LanPrefix(8765)); // only ever used by the agent with the setting on
    }

    [Fact]
    public async Task Unpaired_it_serves_only_the_pairing_page_with_its_safety_headers()
    {
        var page = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(RemotePage.PairTitle, await page.Content.ReadAsStringAsync());
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.Contains("default-src 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", page.Headers.GetValues("X-Frame-Options").Single());

        var press = await _http.SendAsync(Post("/api/press", """{"button":"a"}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, press.StatusCode);
        Assert.Empty(_target.Presses);
    }

    [Fact]
    public async Task A_phone_pairs_then_presses_and_types()
    {
        var code = _pairing.NewCode();
        var pair = await _http.SendAsync(Post("/api/pair", $$"""{"code":"{{code.Code}}"}"""));
        Assert.Equal(HttpStatusCode.OK, pair.StatusCode);
        string setCookie = pair.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("HttpOnly", setCookie);
        Assert.Contains("SameSite=Strict", setCookie);
        string cookie = setCookie.Split(';')[0];

        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Post("/api/press", """{"button":"down"}""", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Post("/api/press", """{"button":"play-pause"}""", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Post("/api/text", """{"text":"celeste"}""", cookie))).StatusCode);
        Assert.Equal([RemoteButton.Down, RemoteButton.PlayPause], _target.Presses);
        Assert.Equal(["celeste"], _target.Typed);

        var remote = new HttpRequestMessage(HttpMethod.Get, "/");
        remote.Headers.Add("Cookie", cookie);
        Assert.Contains("data-b=\"up\"", await (await _http.SendAsync(remote)).Content.ReadAsStringAsync());
        string token = cookie.Split('=')[1];
        Assert.DoesNotContain(_log, l => l.Contains(token));
    }

    [Fact]
    public async Task Too_large_a_body_is_refused_unread()
    {
        var big = await _http.SendAsync(Post("/api/pair", "{\"code\":\"" + new string('1', 5000) + "\"}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
    }

    [Fact]
    public async Task Another_host_name_never_reaches_the_remote()
    {
        var m = new HttpRequestMessage(HttpMethod.Get, "/");
        m.Headers.Host = $"evil.example:{_port}";
        var r = await _http.SendAsync(m);
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
    }
}
