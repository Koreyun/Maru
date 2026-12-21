using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couch.Core.Secrets;
using Couch.Media.Spotify;

namespace Couch.Tests.Media;

/// <summary>Spotify's answers as Maru reads them, its retries and its sign-in. No network but this PC's own loopback.</summary>
public class SpotifyJsonTests
{
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void A_song_playing_gives_its_artists_picture_place_and_device()
    {
        var now = SpotifyJson.Playback(J("""
            {"is_playing":true,"shuffle_state":true,"repeat_state":"context","progress_ms":61000,
             "context":{"uri":"spotify:playlist:p1"},
             "device":{"id":"d1","name":"DESK","type":"Computer","is_active":true,"volume_percent":40},
             "item":{"uri":"spotify:track:a","name":"Song","duration_ms":180000,"artists":[{"name":"One"},{"name":"Two"}],
                     "album":{"images":[{"url":"big","width":1000},{"url":"mid","width":640},{"url":"small","width":64}]}}}
            """))!;
        Assert.Equal(("Song", "One, Two", "mid"), (now.Title, now.Artist, now.Art));
        Assert.Equal((TimeSpan.FromSeconds(61), TimeSpan.FromMinutes(3)), (now.Progress, now.Duration));
        Assert.True(now is { Playing: true, Shuffle: true, Repeat: SpotifyRepeat.Context, ContextUri: "spotify:playlist:p1" });
        Assert.True(now.Device is { IsComputer: true, Volume: 40, Id: "d1" });
    }

    [Fact]
    public void An_episode_has_its_show_for_an_artist_and_nothing_playing_is_null()
    {
        var now = SpotifyJson.Playback(J("""{"is_playing":true,"item":{"uri":"spotify:episode:e","name":"Ep 1","show":{"name":"The Show","images":[{"url":"show","width":300}]}}}"""))!;
        Assert.Equal(("The Show", "show"), (now.Artist, now.Art));
        Assert.Null(SpotifyJson.Playback(J("""{"is_playing":true,"item":null}""")));
    }

    [Fact]
    public void A_playlists_songs_are_read_by_the_new_and_the_old_name_and_gone_or_local_songs_left_out()
    {
        var songs = SpotifyJson.Songs(J("""
            {"items":[{"item":{"uri":"spotify:track:a","name":"A"}},{"track":{"uri":"spotify:track:b","name":"B"}},
                      {"item":null},null,{"item":{"uri":"spotify:local:x","name":"Mine"}},{"uri":"spotify:track:c","name":"C"}]}
            """), "album-art");
        Assert.Equal(["A", "B", "C"], songs.Select(s => s.Title));
        Assert.All(songs, s => Assert.Equal("album-art", s.Art));
    }

    [Fact]
    public void Recently_played_shows_each_album_once()
    {
        const string one = """{"track":{"uri":"spotify:track:a","name":"A","artists":[{"name":"X"}],"album":{"uri":"spotify:album:1","name":"First"}}}""";
        var recent = SpotifyJson.Recent(J($$$"""{"items":[{{{one}}},{{{one}}},{"track":{"uri":"spotify:track:z","name":"Lone"}}]}"""), 20);
        Assert.Equal([("First", SpotifyKind.Album), ("Lone", SpotifyKind.Track)], recent.Select(r => (r.Title, r.Kind)));
    }

    [Fact]
    public void A_search_gives_each_kind_and_skips_null_entries()
    {
        var found = SpotifyJson.Found(J("""
            {"tracks":{"items":[{"uri":"spotify:track:a","name":"A"}]},"artists":{"items":[{"uri":"spotify:artist:b","name":"B"}]},
             "playlists":{"items":[null,{"uri":"spotify:playlist:c","name":"C","owner":{"display_name":"Sam"}}]}}
            """));
        Assert.Equal(("A", "B", "C", "Sam"), (found.Tracks[0].Title, found.Artists[0].Title, found.Playlists[0].Title, found.Playlists[0].Subtitle));
        Assert.Empty(found.Albums);
    }
}

/// <summary>The wait for a press to show; the cases of tools/tv-home/checks/PressWaitCheck.java.</summary>
public class PressWaitTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Until = T0 + PressWait.Limit;

    private static SpotifyPlayback Now(string uri, bool playing = true, int ms = 0) =>
        new(uri, uri, "", null, null, TimeSpan.FromMilliseconds(ms), TimeSpan.FromMinutes(3), playing, false, SpotifyRepeat.Off, null);

    private static PressWait Wait(bool? playing = null, string? from = null, bool previous = false, int before = 0) =>
        new(playing, from, previous, TimeSpan.FromMilliseconds(before), Until);

    [Fact]
    public void Pause_waits_over_an_older_playing_and_is_seen_once_paused()
    {
        Assert.Equal(PressSeen.Wait, Wait(playing: false).Judge(Now("a"), T0.AddMilliseconds(900)));
        Assert.Equal(PressSeen.Seen, Wait(playing: false).Judge(Now("a", playing: false), T0.AddMilliseconds(1400)));
    }

    [Fact]
    public void Next_waits_over_the_old_song_is_seen_on_a_new_one_and_times_out()
    {
        Assert.Equal(PressSeen.Wait, Wait(from: "a").Judge(Now("a"), T0.AddMilliseconds(900)));
        Assert.Equal(PressSeen.Seen, Wait(from: "a").Judge(Now("b"), T0.AddMilliseconds(1200)));
        Assert.Equal(PressSeen.TimedOut, Wait(from: "a").Judge(Now("a"), Until.AddMilliseconds(1)));
    }

    [Fact]
    public void Play_with_nothing_reported_waits_then_times_out()
    {
        Assert.Equal(PressSeen.Wait, Wait(playing: true).Judge(null, T0.AddMilliseconds(500)));
        Assert.Equal(PressSeen.TimedOut, Wait(playing: true).Judge(null, Until));
        Assert.Equal(PressSeen.Seen, Wait().Judge(null, T0)); // nothing waited for
    }

    [Fact]
    public void Previous_far_into_a_song_starts_it_again_and_early_goes_to_the_one_before()
    {
        Assert.Equal(PressSeen.Seen, Wait(from: "a", previous: true, before: 60_000).Judge(Now("a", ms: 400), T0.AddMilliseconds(1200)));
        Assert.Equal(PressSeen.Wait, Wait(from: "a", previous: true, before: 60_000).Judge(Now("a", ms: 61_000), T0.AddMilliseconds(600)));
        Assert.Equal(PressSeen.Wait, Wait(from: "a", previous: true, before: 1000).Judge(Now("a", ms: 1600), T0.AddMilliseconds(600)));
    }
}

public class SpotifyClientTests
{
    /// <summary>Answers in order; the last one again after that.</summary>
    private sealed class Script(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body)> Asked { get; } = [];
        public List<(HttpStatusCode Status, string Body)> Tokens { get; } = [(HttpStatusCode.OK, """{"access_token":"acc","expires_in":3600}""")];
        private int _next, _token;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request.Method.Method, request.RequestUri!.ToString(), body));
            var (status, text) = request.RequestUri == SpotifyClient.TokenAddress
                ? Tokens[Math.Min(_token++, Tokens.Count - 1)] : answers[Math.Min(_next++, answers.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(text) };
        }

        public int Count(string part) => Asked.Count(a => a.Url.Contains(part, StringComparison.Ordinal));
    }

    private sealed class Keys : IApiKeys
    {
        public Dictionary<string, string> Saved { get; } = new() { [ApiKeyNames.SpotifyClientId] = "client", [ApiKeyNames.SpotifyRefreshToken] = "old" };
        public bool Held { get; set; }
        public string? Get(string name) => Saved.GetValueOrDefault(name);
        public void Set(string name, string? value)
        {
            if (Held) throw new IOException("held");
            if (value is null) Saved.Remove(name); else Saved[name] = value;
        }
    }

    private static readonly (HttpStatusCode, string) Fine = (HttpStatusCode.NoContent, "");
    private readonly List<TimeSpan> _waits = [];
    private readonly Keys _keys = new();

    private SpotifyClient Client(Script script) => new(new HttpClient(script), _keys, Serilog.Core.Logger.None,
        delay: (t, _) => { _waits.Add(t); return Task.CompletedTask; });

    [Fact]
    public async Task A_renewed_refresh_token_is_kept_and_the_access_token_used_again()
    {
        var script = new Script(Fine);
        script.Tokens[0] = (HttpStatusCode.OK, """{"access_token":"acc","expires_in":3600,"refresh_token":"new"}""");
        var client = Client(script);
        Assert.Null(await client.NowAsync());
        await client.PauseAsync();
        Assert.Equal("new", _keys.Saved[ApiKeyNames.SpotifyRefreshToken]);
        Assert.Equal(1, script.Count("/api/token"));
        Assert.DoesNotContain("secret", script.Asked[0].Body);
    }

    [Fact]
    public async Task A_renewed_token_the_key_store_would_not_take_is_saved_at_the_next_request()
    {
        var script = new Script(Fine);
        script.Tokens[0] = (HttpStatusCode.OK, """{"access_token":"acc","expires_in":3600,"refresh_token":"new"}""");
        var client = Client(script);
        _keys.Held = true;
        await client.PauseAsync();
        Assert.Equal("old", _keys.Saved[ApiKeyNames.SpotifyRefreshToken]);
        _keys.Held = false;
        await client.PauseAsync();
        Assert.Equal("new", _keys.Saved[ApiKeyNames.SpotifyRefreshToken]);
    }

    [Fact]
    public async Task A_refused_refresh_token_signs_out_but_an_outage_does_not()
    {
        var script = new Script(Fine);
        script.Tokens[0] = (HttpStatusCode.ServiceUnavailable, "");
        script.Tokens.Add((HttpStatusCode.ServiceUnavailable, ""));
        script.Tokens.Add((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        var client = Client(script);
        await Assert.ThrowsAsync<SpotifyHttpException>(() => client.NowAsync());
        Assert.True(client.SignedIn);
        await Assert.ThrowsAsync<SpotifySignedOutException>(() => client.NowAsync());
        Assert.False(client.SignedIn);
    }

    [Fact]
    public async Task A_401_asks_for_a_fresh_token_once_and_a_502_waits_and_tries_once_more()
    {
        var script = new Script((HttpStatusCode.Unauthorized, ""), Fine, (HttpStatusCode.BadGateway, ""), (HttpStatusCode.BadGateway, ""));
        var client = Client(script);
        await client.NextAsync();
        Assert.Equal(2, script.Count("/api/token"));
        Assert.Empty(_waits);
        var ex = await Assert.ThrowsAsync<SpotifyHttpException>(() => client.NextAsync());
        Assert.Equal(HttpStatusCode.BadGateway, ex.Status);
        Assert.Equal([TimeSpan.FromMilliseconds(700)], _waits);
    }

    [Fact]
    public async Task A_sleeping_player_is_handed_the_playback_and_asked_again()
    {
        var script = new Script((HttpStatusCode.NotFound, """{"error":{"status":404,"reason":"NO_ACTIVE_DEVICE"}}"""), Fine);
        await Client(script).PlayAsync("dev", "spotify:playlist:p", null, "spotify:track:t");
        Assert.Equal(["/v1/me/player/play?device_id=dev", "/v1/me/player", "/v1/me/player/play?device_id=dev"],
            script.Asked.Skip(1).Select(a => new Uri(a.Url).PathAndQuery));
        Assert.Contains("\"offset\":{\"uri\":\"spotify:track:t\"}", script.Asked[^1].Body);
    }

    [Fact]
    public async Task Another_persons_playlist_has_no_list_of_songs_and_a_search_asks_for_ten()
    {
        var script = new Script((HttpStatusCode.Forbidden, ""), (HttpStatusCode.OK, "{}"));
        var client = Client(script);
        Assert.Null(await client.SongsAsync(new SpotifyTile("spotify:playlist:p", "P", "Sam", null, SpotifyKind.Playlist)));
        Assert.Contains("/playlists/p/items", script.Asked[^1].Url);
        Assert.True((await client.SearchAsync("a & b")).IsEmpty);
        Assert.Contains("limit=10&q=a%20%26%20b", new Uri(script.Asked[^1].Url).AbsoluteUri);
    }

    [Fact]
    public void The_sign_in_never_shows_on_a_key_page_and_is_redacted_like_every_key()
    {
        Assert.Contains(ApiKeyNames.SpotifyRefreshToken, ApiKeyNames.OwnerOnly);
        Assert.Contains(ApiKeyNames.SpotifyRefreshToken, ApiKeyNames.All);
        Assert.DoesNotContain(ApiKeyNames.SpotifyClientId, ApiKeyNames.Entered);
    }
}

public class SpotifySignInTests
{
    [Fact]
    public void The_address_carries_the_challenge_never_the_verifier()
    {
        var s = new SpotifySignIn("client");
        Assert.Equal(SpotifySignIn.RegisteredRedirect, s.Redirect);
        string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(s.Verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Contains("code_challenge=" + challenge, s.Address);
        Assert.DoesNotContain(s.Verifier, s.Address);
        Assert.InRange(s.Verifier.Length, 43, 128);
    }

    [Fact]
    public void Only_this_sign_ins_own_answer_counts()
    {
        var s = new SpotifySignIn("client");
        Assert.Equal(("abc", false), s.Read($"/callback?code=abc&state={s.State}"));
        Assert.Equal((null, false), s.Read("/callback?code=abc&state=other"));
        Assert.Equal((null, true), s.Read($"/callback?error=access_denied&state={s.State}"));
        Assert.Equal((null, false), s.Read("/favicon.ico"));
    }

    [Fact]
    public async Task The_browsers_answer_is_caught_past_other_requests()
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var callback = new SpotifyCallback(Serilog.Core.Logger.None, 0);
        var s = new SpotifySignIn("client", callback.Port);
        var waiting = callback.WaitAsync(s, ct.Token);
        using var browser = new HttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"http://127.0.0.1:{callback.Port}/favicon.ico", ct.Token)).StatusCode);
        string page = await browser.GetStringAsync($"{s.Redirect}?code=abc&state={s.State}", ct.Token);
        Assert.Contains("Signed in", page);
        Assert.DoesNotContain("abc", page);
        Assert.Equal("abc", await waiting);
    }

    [Fact]
    public void A_persons_own_client_ID_wins_over_the_builds()
    {
        Assert.Null(SpotifyClientId.Resolve(NoApiKeys.Instance, ""));
        Assert.Equal("built", SpotifyClientId.Resolve(NoApiKeys.Instance, "built"));
        Assert.True(SpotifyClientId.LooksRight(new string('a', 32)));
        Assert.False(SpotifyClientId.LooksRight("short"));
    }
}
