using System.Net;
using Couch.Core.Link;
using Couch.Core.Remote;
using Couch.Tests.Fakes;

namespace Couch.Tests.Remote;

internal sealed class FakeLinkTarget : ILinkTarget
{
    public List<LinkItem> Items { get; } = [];
    public List<(string Kind, string Id)> Played { get; } = [];
    public int Opened { get; private set; }
    public List<RemoteButton> Presses { get; } = [];
    public bool ShellUp { get; set; } = true;

    public IReadOnlyList<LinkItem> Shelf() => Items;
    public string? ArtPath(string kind, string id) => id == "g1" ? @"C:\art\g1.jpg" : null;
    public bool Play(string kind, string id) { Played.Add((kind, id)); return id != "nope"; }
    public void OpenMaru() => Opened++;
    public RemoteDelivery Press(RemoteButton b) { if (!ShellUp) return RemoteDelivery.NoShell; Presses.Add(b); return RemoteDelivery.Sent; }
    public LinkState State() => new(true, ShellUp);
    public string? Mac { get; set; }
    public string? WakeAddress() => Mac;
    public IReadOnlyList<LinkCapture> Captures() => [new("abc123", "On this day in 2025 · Celeste")];
    public string? CapturePath(string id) => id == "abc123" ? "abc123.jpg" : null;
    public List<string> Left { get; } = [];
    public void TvLeft(string to) => Left.Add(to);
}

/// <summary>
/// The link to Ondol, the TV's home screen (Core Link/OndolLink): nothing without the paired
/// token, the right host, the calls it knows and nothing else, and the shelf's order.
/// </summary>
public class OndolLinkTests
{
    private const int Port = 8766;
    private const string Host = "192.168.1.20:8766";
    private readonly FakeFileSystem _files = new();
    private readonly List<string> _log = [];
    private readonly FakeLinkTarget _target = new();
    private readonly LinkToken _token;
    private readonly LinkApi _api;
    private readonly string _secret;

    [Fact]
    public void The_tv_is_known_by_its_address_and_by_its_name()
    {
        IReadOnlyCollection<IPAddress> Named(string name) => name == "living-room-tv" ? [IPAddress.Parse("192.168.1.50")] : [];
        IReadOnlyCollection<IPAddress> Never(string name) => throw new InvalidOperationException("an address needs no lookup");
        Assert.True(LinkCaller.IsTv("192.168.1.50:5555", "192.168.1.50", Never));
        Assert.True(LinkCaller.IsTv("192.168.1.50", "::ffff:192.168.1.50", Never));
        Assert.False(LinkCaller.IsTv("192.168.1.50:5555", "192.168.1.51", Never));
        Assert.True(LinkCaller.IsTv("living-room-tv:5555", "192.168.1.50", Named));
        Assert.False(LinkCaller.IsTv("living-room-tv:5555", "192.168.1.51", Named));
        Assert.False(LinkCaller.IsTv(null, "192.168.1.50", Never));
        Assert.True(LinkCaller.NeedsLookup("living-room-tv:5555"));
        Assert.False(LinkCaller.NeedsLookup("192.168.1.50:5555"));
        Assert.False(LinkCaller.NeedsLookup(""));
    }

    public OndolLinkTests()
    {
        _token = new LinkToken(_files, @"C:\data\ondol-link.json");
        _secret = _token.Renew(new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc));
        _api = new LinkApi(_token, _target, Port, () => [IPAddress.Parse("192.168.1.20")], ListSink.Logger(_log));
    }

    private RemoteResponse Call(string method, string path, string body = "", string? bearer = "", string host = Host, string? query = null) =>
        _api.Handle(new RemoteRequest(method, path, host, body, "10.0.0.6") { Query = query, Bearer = bearer == "" ? _secret : bearer });

    [Fact]
    public void Without_the_token_nothing_answers()
    {
        Assert.Equal(401, Call("GET", "/link/shelf", bearer: null).Status);
        Assert.Equal(401, Call("GET", "/link/shelf", bearer: "wrong").Status);
        Assert.Equal(401, Call("POST", "/link/open", bearer: null).Status);
        Assert.Equal(0, _target.Opened);
    }

    [Fact]
    public void The_shelf_carries_the_pcs_card_address_for_waking_it()
    {
        _target.Mac = "02:00:5E:10:00:01";
        Assert.Contains("\"mac\":\"02:00:5E:10:00:01\"", Call("GET", "/link/shelf").Body);
        _target.Mac = null;
        Assert.Contains("\"mac\":null", Call("GET", "/link/shelf").Body);

        Assert.Equal("02:00:5E:10:00:01", LinkWake.Format([0x02, 0x00, 0x5E, 0x10, 0x00, 0x01]));
        Assert.Null(LinkWake.Format([0, 0, 0, 0, 0, 0]));          // a tunnel's empty address
        Assert.Null(LinkWake.Format([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]));
        Assert.Null(LinkWake.Format([0x01, 0x00, 0x5E, 0, 0, 1])); // multicast
        Assert.Null(LinkWake.Format(null));
    }

    [Fact]
    public void Your_captures_are_listed_and_each_served_at_tv_size_with_the_token()
    {
        var list = Call("GET", "/link/captures");
        Assert.Equal(200, list.Status);
        Assert.Contains("On this day in 2025 · Celeste", System.Text.RegularExpressions.Regex.Unescape(list.Body));
        var pic = Call("GET", "/link/capture", bearer: null, query: $"?id=abc123&t={_secret}"); // a picture's URL carries the token, as /link/art's
        Assert.Equal(200, pic.Status);
        Assert.EndsWith("abc123.jpg", pic.FilePath);
        Assert.Equal(401, Call("GET", "/link/capture", bearer: null, query: "?id=abc123").Status);
        Assert.Equal(404, Call("GET", "/link/capture", query: "?id=nope").Status);
    }

    [Fact]
    public void Pairing_again_ends_the_old_token_after_the_grace()
    {
        string old = _secret;
        _token.Renew(DateTime.UtcNow - LinkToken.PreviousGrace - TimeSpan.FromSeconds(1)); // paired again a while ago
        Assert.Equal(401, Call("GET", "/link/state", bearer: old).Status);
    }

    [Fact]
    public void Another_host_name_is_refused()
    {
        Assert.Equal(421, Call("GET", "/link/state", host: "evil.example:8766").Status);
    }

    [Fact]
    public void Play_takes_games_films_and_episodes_only()
    {
        Assert.Equal(200, Call("POST", "/link/play", """{"kind":"game","id":"steam:620"}""").Status);
        Assert.Equal(200, Call("POST", "/link/play", """{"kind":"episode","id":"42"}""").Status);
        Assert.Equal(400, Call("POST", "/link/play", """{"kind":"app","id":"x"}""").Status);
        Assert.Equal(404, Call("POST", "/link/play", """{"kind":"game","id":"nope"}""").Status);
        Assert.Equal([("game", "steam:620"), ("episode", "42"), ("game", "nope")], _target.Played);
    }

    [Fact]
    public void A_film_id_that_is_no_file_number_or_any_id_with_a_line_break_is_refused_before_couch_mode()
    {
        // The agent starts couch mode for any film or episode id and the shell then opens nothing.
        Assert.Equal(400, Call("POST", "/link/play", """{"kind":"film","id":"nope"}""").Status);
        Assert.Equal(400, Call("POST", "/link/play", """{"kind":"episode","id":"-3"}""").Status);
        Assert.Equal(400, Call("POST", "/link/play", "{\"kind\":\"game\",\"id\":\"steam:1\\nlink: forged line\"}").Status);
        Assert.Equal(400, Call("POST", "/link/play", $$"""{"kind":"game","id":"{{new string('x', LinkApi.MaxId + 1)}}"}""").Status);
        Assert.Empty(_target.Played);
        Assert.DoesNotContain(_log, l => l.Contains("forged"));

        Assert.Equal(200, Call("POST", "/link/away", body: "{\"to\":\"x\\r\\nlink: forged\"}").Status);
        Assert.Equal(["another app"], _target.Left);
    }

    [Fact]
    public void Keys_are_the_dpad_select_back_and_menu_only()
    {
        Assert.Equal(200, Call("POST", "/link/key", """{"key":"ok"}""").Status);
        Assert.Equal(200, Call("POST", "/link/key", """{"key":"back"}""").Status);
        Assert.Equal(400, Call("POST", "/link/key", """{"key":"power"}""").Status);
        Assert.Equal([RemoteButton.A, RemoteButton.B], _target.Presses);
        _target.ShellUp = false;
        Assert.Equal(409, Call("POST", "/link/key", """{"key":"up"}""").Status);
    }

    [Fact]
    public void Art_may_carry_the_token_in_the_query_for_an_image_loader()
    {
        var r = Call("GET", "/link/art", bearer: null, query: $"?kind=game&id=g1&t={_secret}");
        Assert.Equal(200, r.Status);
        Assert.Equal(@"C:\art\g1.jpg", r.FilePath);
        Assert.Equal("image/jpeg", r.ContentType);
        // Only the picture: other calls never take the token from the query.
        Assert.Equal(401, Call("GET", "/link/shelf", bearer: null, query: $"?t={_secret}").Status);
    }

    [Fact]
    public void The_TV_leaving_the_PC_is_passed_on_once_with_where_it_went()
    {
        Assert.Equal(200, Call("POST", "/link/away", body: "{\"to\":\"com.maru.home\"}").Status);
        Assert.Equal(200, Call("POST", "/link/away").Status);
        Assert.Equal(["com.maru.home", "another app"], _target.Left);
        Assert.Equal(401, Call("POST", "/link/away", bearer: null).Status);
        Assert.Equal(2, _target.Left.Count);
    }

    [Fact]
    public void The_token_is_never_logged()
    {
        Call("GET", "/link/shelf");
        Call("POST", "/link/open");
        Assert.DoesNotContain(_log, l => l.Contains(_secret));
        Assert.Contains(_log, l => l.Contains("link: the TV asks for Maru"));
    }

    [Fact]
    public void Shelf_is_newest_first_without_finished_or_unstarted_media()
    {
        var t0 = new DateTime(2026, 11, 18, 20, 0, 0, DateTimeKind.Utc);
        var shelf = LinkShelf.Order(
            [new LinkItem("game", "g", "Halo", null, 0, t0, true)],
            [new LinkItem("film", "1", "Started", null, 0.4, t0.AddHours(1), true),
             new LinkItem("film", "2", "Finished", null, 0.97, t0.AddHours(2), true),
             new LinkItem("film", "3", "Not started", null, 0, t0.AddHours(3), true)]);
        Assert.Equal(["Started", "Halo"], shelf.Select(i => i.Title));
    }

    [Fact]
    public void Shelf_keeps_eight_games_however_many_films_are_newer()
    {
        var t0 = new DateTime(2026, 11, 18, 20, 0, 0, DateTimeKind.Utc);
        var games = Enumerable.Range(0, 12).Select(i => new LinkItem("game", "g" + i, "Game " + i, null, 0, t0.AddMinutes(i), true));
        var films = Enumerable.Range(0, 15).Select(i => new LinkItem("film", "" + i, "Film " + i, null, 0.5, t0.AddHours(1 + i), true));
        var shelf = LinkShelf.Order(games, films);
        Assert.Equal(LinkShelf.MaxGames, shelf.Count(i => i.Kind == "game"));
        Assert.Equal(LinkShelf.MaxMedia, shelf.Count(i => i.Kind == "film"));
        Assert.Contains(shelf, i => i.Title == "Game 11");
        Assert.DoesNotContain(shelf, i => i.Title == "Game 3");
    }

    [Fact]
    public void The_token_before_a_renewal_works_for_two_minutes_then_stops()
    {
        var now = new DateTime(2026, 11, 19, 7, 0, 0, DateTimeKind.Utc);
        var files = new FakeFileSystem();
        var token = new LinkToken(files, @"C:\data\ondol-link.json") { UtcNow = () => now };
        string first = token.Renew(now);
        string second = token.Renew(now);
        Assert.True(token.Matches(second));
        Assert.True(token.Matches(first));
        now = now.AddMinutes(3);
        Assert.False(token.Matches(first));
        Assert.True(token.Matches(second));
        string third = token.Renew(now);
        Assert.False(token.Matches(first)); // only the one just before is kept
        Assert.True(token.Matches(second));
        Assert.True(token.Matches(third));
    }

    [Fact]
    public void A_refused_call_names_its_caller_so_the_agent_can_pair_the_tv_again()
    {
        var callers = new List<string>();
        var api = new LinkApi(_token, _target, Port, () => [IPAddress.Parse("192.168.1.20")], ListSink.Logger(_log)) { Refused = callers.Add };
        api.Handle(new RemoteRequest("GET", "/link/shelf", Host, "", "10.0.0.6") { Bearer = "old" });
        api.Handle(new RemoteRequest("GET", "/link/shelf", Host, "", "10.0.0.6") { Bearer = _secret });
        Assert.Equal(["10.0.0.6"], callers);
    }
}