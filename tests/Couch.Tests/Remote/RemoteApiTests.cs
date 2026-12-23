using System.Net;
using Couch.Core.Remote;
using Couch.Tests.Fakes;

namespace Couch.Tests.Remote;

/// <summary>A pretend shell on the far side of the pipe.</summary>
internal sealed class FakeRemoteTarget : IRemoteTarget
{
    public bool ShellConnected { get; set; } = true;
    public bool VolumeOnTv { get; set; } = true;
    public List<RemoteButton> Presses { get; } = [];
    public List<string> Typed { get; } = [];
    public List<PairedPhone> PairedPhones { get; } = [];

    public RemoteDelivery Press(RemoteButton button)
    {
        if (!ShellConnected) return RemoteDelivery.NoShell;
        lock (Presses) Presses.Add(button);
        return RemoteDelivery.Sent;
    }

    public RemoteDelivery Type(string text)
    {
        if (!ShellConnected) return RemoteDelivery.NoShell;
        lock (Typed) Typed.Add(text);
        return RemoteDelivery.Sent;
    }

    public void Paired(PairedPhone phone) => PairedPhones.Add(phone);
}

/// <summary>
/// The remote's HTTP surface without a network (Core RemoteApi): nothing but the pairing page
/// without a token, the pairing itself, the buttons on the page and nothing else, the cookie's
/// rules, and the refusals that stop other sites and other host names.
/// </summary>
public class RemoteApiTests
{
    private const int Port = 8765;
    private const string Host = "192.168.1.20:8765";
    private readonly FakeFileSystem _files = new();
    private readonly List<string> _log = [];
    private readonly FakeRemoteTarget _target = new();
    private readonly PairedPhones _phones;
    private readonly RemotePairing _pairing;
    private readonly RemoteApi _api;

    public RemoteApiTests()
    {
        _phones = new PairedPhones(_files, @"C:\data\phone-remote.json");
        _pairing = new RemotePairing(_phones);
        _api = new RemoteApi(_pairing, _phones, _target, Port, () => [IPAddress.Parse("192.168.1.20")], ListSink.Logger(_log));
    }

    private static RemoteRequest Get(string path, string? cookie = null, string host = Host) =>
        new("GET", path, host, "", "192.168.1.30") { Cookie = cookie, RemoteHeader = "1" };

    private static RemoteRequest Post(string path, string body, string? cookie = null, string host = Host) =>
        new("POST", path, host, body, "192.168.1.30") { Cookie = cookie, RemoteHeader = "1", Origin = "http://" + host, UserAgent = "Mozilla/5.0 (iPhone)" };

    private string PairAndGetCookie()
    {
        var code = _pairing.NewCode();
        var r = _api.Handle(Post("/api/pair", $$"""{"code":"{{code.Code}}"}"""));
        Assert.Equal(200, r.Status);
        return r.SetCookie!.Split(';')[0];
    }

    [Fact]
    public void Without_a_token_only_the_pairing_page_answers()
    {
        var page = _api.Handle(Get("/"));
        Assert.Equal(200, page.Status);
        Assert.Contains(RemotePage.PairTitle, page.Body);
        Assert.DoesNotContain("data-b=\"up\"", page.Body);
        Assert.Equal(401, _api.Handle(Post("/api/press", """{"button":"a"}""")).Status);
        Assert.Equal(401, _api.Handle(Post("/api/text", """{"text":"zelda"}""")).Status);
        Assert.Equal(401, _api.Handle(Get("/api/state")).Status);
        Assert.Equal(401, _api.Handle(Post("/api/press", """{"button":"a"}""", "maru_remote=made-up-token")).Status);
        Assert.Empty(_target.Presses);
        Assert.Empty(_target.Typed);
    }

    [Fact]
    public void Pairing_sets_a_strict_cookie_and_logs_the_phone_never_the_token()
    {
        var code = _pairing.NewCode();
        var r = _api.Handle(Post("/api/pair", $$"""{"code":"{{code.Code}}"}"""));
        Assert.Equal(200, r.Status);
        Assert.NotNull(r.SetCookie);
        Assert.StartsWith(RemoteApi.CookieName + "=", r.SetCookie);
        Assert.Contains("HttpOnly", r.SetCookie);
        Assert.Contains("SameSite=Strict", r.SetCookie);
        Assert.Contains("Path=/", r.SetCookie);
        string token = r.SetCookie!.Split(';')[0].Split('=')[1];
        Assert.Single(_target.PairedPhones);
        Assert.Equal("iPhone", _target.PairedPhones[0].Name);
        Assert.Contains(_log, l => l.StartsWith("remote: paired a phone (iPhone, id "));
        Assert.DoesNotContain(_log, l => l.Contains(token));
        Assert.DoesNotContain(_log, l => l.Contains(code.Code));
        // And the page now is the remote.
        Assert.Contains("data-b=\"up\"", _api.Handle(Get("/", "maru_remote=" + token)).Body);
    }

    [Fact]
    public void A_phone_that_cannot_be_saved_just_now_is_told_to_try_again_and_the_code_still_works()
    {
        var code = _pairing.NewCode();
        string body = $$"""{"code":"{{code.Code}}"}""";
        _files.Files[@"C:\data\phone-remote.json"] = "[]";
        _files.FailReads = true;
        var r = _api.Handle(Post("/api/pair", body));
        Assert.Equal(503, r.Status);
        Assert.Contains("Try again", r.Body);
        _files.FailReads = false;
        Assert.Equal(200, _api.Handle(Post("/api/pair", body)).Status);
    }

    [Fact]
    public void Wrong_codes_are_refused_and_logged_and_rate_limited()
    {
        var code = _pairing.NewCode();
        string wrong = code.Code == "000000" ? "111111" : "000000";
        var r = _api.Handle(Post("/api/pair", $$"""{"code":"{{wrong}}"}"""));
        Assert.Equal(403, r.Status);
        Assert.Null(r.SetCookie);
        Assert.Contains("isn't right", r.Body);
        for (int i = 1; i < RemotePairing.MaxTriesPerAddress; i++) _api.Handle(Post("/api/pair", $$"""{"code":"{{wrong}}"}"""));
        var limited = _api.Handle(Post("/api/pair", $$"""{"code":"{{code.Code}}"}"""));
        Assert.Equal(429, limited.Status);
        Assert.Contains(_log, l => l.Contains("pairing refused from 192.168.1.30: wrong code"));
        Assert.Contains(_log, l => l.Contains("too many tries"));
    }

    [Fact]
    public void A_paired_phone_presses_only_the_remotes_buttons()
    {
        string cookie = PairAndGetCookie();
        foreach (var b in Enum.GetValues<RemoteButton>())
            Assert.Equal(200, _api.Handle(Post("/api/press", $$"""{"button":"{{RemoteButtons.Name(b)}}"}""", cookie)).Status);
        Assert.Equal(Enum.GetValues<RemoteButton>(), _target.Presses);
        // Nothing else: no made-up names, no numbers, no NavAction names that are not on the page.
        foreach (var bad in new[] { "guide", "PreviousTab", "volume-max", "1", "", "UP", "shutdown", "settings" })
            Assert.Equal(400, _api.Handle(Post("/api/press", $$"""{"button":"{{bad}}"}""", cookie)).Status);
        Assert.Equal(400, _api.Handle(Post("/api/press", "not json", cookie)).Status);
        Assert.Equal(Enum.GetValues<RemoteButton>().Length, _target.Presses.Count);
    }

    [Fact]
    public void Text_is_cleaned_and_capped()
    {
        string cookie = PairAndGetCookie();
        _api.Handle(Post("/api/text", """{"text":"hollow\nknight\u0007"}""", cookie));
        _api.Handle(Post("/api/text", $$"""{"text":"{{new string('a', 200)}}"}""", cookie));
        Assert.Equal(["hollowknight", new string('a', RemoteButtons.MaxText)], _target.Typed);
        Assert.Equal(400, _api.Handle(Post("/api/text", """{"text":"\n"}""", cookie)).Status);
    }

    [Fact]
    public void With_no_shell_nothing_happens_and_the_page_is_told()
    {
        string cookie = PairAndGetCookie();
        _target.ShellConnected = false;
        var r = _api.Handle(Post("/api/press", """{"button":"a"}""", cookie));
        Assert.Equal(200, r.Status);
        Assert.Contains("\"ok\":false", r.Body);
        Assert.Contains("\"shell\":false", r.Body);
        Assert.Contains("isn't open on the TV", r.Body);
    }

    [Fact]
    public void A_removed_phone_is_unpaired_at_its_next_press()
    {
        string cookie = PairAndGetCookie();
        Assert.Equal(200, _api.Handle(Post("/api/press", """{"button":"a"}""", cookie)).Status);
        _phones.Revoke(_phones.All.Single().Id);
        Assert.Equal(401, _api.Handle(Post("/api/press", """{"button":"a"}""", cookie)).Status);
        Assert.Contains(RemotePage.PairTitle, _api.Handle(Get("/", cookie)).Body);
    }

    [Theory]
    [InlineData("evil.example:8765")]       // DNS rebinding: another name pointed at this PC
    [InlineData("192.168.1.20")]            // no port
    [InlineData("192.168.1.20:80")]         // another port
    [InlineData("192.168.1.99:8765")]       // an address this PC does not have
    [InlineData("0x7f.1:8765")]             // a number the parser would take, but no browser writes
    [InlineData("")]
    public void Requests_must_name_this_pc_by_its_address(string host)
    {
        string cookie = PairAndGetCookie();
        Assert.Equal(421, _api.Handle(Get("/", cookie, host)).Status);
        Assert.Equal(421, _api.Handle(Post("/api/press", """{"button":"a"}""", cookie, host)).Status);
        Assert.Empty(_target.Presses);
    }

    [Fact]
    public void Loopback_is_this_pc_too()
    {
        Assert.Equal(200, _api.Handle(Get("/", host: "127.0.0.1:8765")).Status);
    }

    [Fact]
    public void Posts_from_another_sites_page_are_refused()
    {
        string cookie = PairAndGetCookie();
        // A form on another site cannot send the header; a script there is stopped by the browser and by Origin.
        Assert.Equal(403, _api.Handle(Post("/api/press", """{"button":"a"}""", cookie) with { RemoteHeader = null }).Status);
        Assert.Equal(403, _api.Handle(Post("/api/press", """{"button":"a"}""", cookie) with { Origin = "http://evil.example" }).Status);
        Assert.Equal(403, _api.Handle(Post("/api/pair", """{"code":"123456"}""") with { RemoteHeader = null }).Status);
        Assert.Empty(_target.Presses);
    }

    [Fact]
    public void Nothing_else_is_served()
    {
        string cookie = PairAndGetCookie();
        foreach (var path in new[] { "/settings", "/api/settings", "/files", "/../settings.json", "/phone-remote.json", "/api/press/../../x", "/favicon.ico" })
            Assert.Equal(404, _api.Handle(Get(path, cookie)).Status);
        Assert.Equal(404, _api.Handle(Get("/api/press", cookie)).Status);   // GET is not a press
        Assert.Equal(404, _api.Handle(Post("/", "{}", cookie)).Status);
        Assert.Equal(404, _api.Handle(Get("/", cookie) with { Method = "PUT" }).Status);
    }

    [Fact]
    public void The_pages_load_nothing_from_elsewhere()
    {
        string cookie = PairAndGetCookie();
        foreach (var body in new[] { _api.Handle(Get("/")).Body, _api.Handle(Get("/", cookie)).Body })
        {
            Assert.DoesNotContain("http://", body);
            Assert.DoesNotContain("https://", body);
            Assert.DoesNotContain("<script src", body);
            Assert.DoesNotContain("<link", body);
        }
        var csp = RemoteResponse.SecurityHeaders.Single(h => h.Name == "Content-Security-Policy").Value;
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("connect-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public void The_page_offers_every_button_once_and_nothing_else()
    {
        string cookie = PairAndGetCookie();
        string page = _api.Handle(Get("/", cookie)).Body;
        // View opens the same menu as Menu, so the page has one button for it.
        Assert.Equal(Enum.GetValues<RemoteButton>().Where(b => b != RemoteButton.View).OrderBy(b => b), RemotePage.Offered.OrderBy(b => b));
        var named = System.Text.RegularExpressions.Regex.Matches(page, "data-b=\"([a-z0-9-]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(RemotePage.Offered.Select(RemoteButtons.Name).OrderBy(n => n), named.OrderBy(n => n));
        // The volume row is there but hidden until the shell says the TV's volume applies.
        Assert.Contains("<div id=\"volume\" class=\"row hidden\"", page);
    }

    [Fact]
    public void The_tvs_volume_only_when_it_applies_as_on_the_quick_menu()
    {
        string cookie = PairAndGetCookie();
        _target.VolumeOnTv = false;
        var state = _api.Handle(Get("/api/state", cookie));
        Assert.Contains("\"volume\":false", state.Body);
        foreach (var name in new[] { "volume-up", "volume-down", "mute" })
        {
            var r = _api.Handle(Post("/api/press", $$"""{"button":"{{name}}"}""", cookie));
            Assert.Contains("\"ok\":false", r.Body);
            Assert.Contains("\"volume\":false", r.Body);
        }
        Assert.Empty(_target.Presses);

        _target.VolumeOnTv = true;
        Assert.Contains("\"volume\":true", _api.Handle(Get("/api/state", cookie)).Body);
        _api.Handle(Post("/api/press", """{"button":"volume-up"}""", cookie));
        _api.Handle(Post("/api/press", """{"button":"mute"}""", cookie));
        Assert.Equal([RemoteButton.VolumeUp, RemoteButton.Mute], _target.Presses);
    }

    [Theory]
    [InlineData("a=1; maru_remote=abc; b=2", "abc")]
    [InlineData("maru_remote=xyz", "xyz")]
    [InlineData("other=1", null)]
    [InlineData(null, null)]
    public void The_token_is_read_from_the_cookie(string? header, string? token) => Assert.Equal(token, RemoteApi.TokenFrom(header));
}
