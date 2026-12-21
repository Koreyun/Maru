using System.Net;
using Couch.Core.Audio;
using Couch.Core.Secrets;
using Couch.Media.Spotify;
using Couch.Shell.Pages.Music;

namespace Couch.Tests.Media;

/// <summary>The Music page's buttons against a Spotify made up here: what shows at once, what is sent, where it plays.</summary>
public class MusicSessionTests
{
    /// <summary>A Spotify with one player: it answers as the Web API does and remembers what it was told.</summary>
    private sealed class FakeSpotify : HttpMessageHandler
    {
        public string Player = """{"is_playing":true,"progress_ms":60000,"device":{"id":"pc","name":"DESK","type":"Computer","volume_percent":50},"item":{"uri":"spotify:track:a","name":"A","duration_ms":180000}}""";
        public string Devices = """{"devices":[{"id":"phone","name":"Phone","type":"Smartphone"},{"id":"pc","name":"DESK","type":"Computer"}]}""";
        public HttpStatusCode Commands = HttpStatusCode.NoContent;
        public string CommandBody = "";
        public List<string> Told { get; } = [];
        public Func<int, string>? DevicesAt { get; set; }
        private int _devicesAsked;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string path = r.RequestUri!.AbsolutePath;
            if (path == "/api/token") return Json("""{"access_token":"t","expires_in":3600}""");
            if (r.Method != HttpMethod.Get)
            {
                Told.Add($"{r.Method} {r.RequestUri.PathAndQuery[3..]} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".TrimEnd());
                return new HttpResponseMessage(Commands) { Content = new StringContent(CommandBody) };
            }
            return path switch
            {
                "/v1/me/player" => Player.Length == 0 ? new HttpResponseMessage(HttpStatusCode.NoContent) : Json(Player),
                "/v1/me/player/devices" => Json(DevicesAt?.Invoke(_devicesAsked++) ?? Devices),
                "/v1/me/playlists" => Json("""{"items":[{"uri":"spotify:playlist:p","name":"P"}]}"""),
                "/v1/me/tracks" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                _ => Json("{}"),
            };
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private sealed class App : ISpotifyApp
    {
        public bool Installed { get; set; } = true;
        public bool Running { get; set; } = true;
        public int Starts { get; private set; }
        public bool Start() { Starts++; return Running = true; }
    }

    private sealed class Keys : IApiKeys
    {
        private readonly Dictionary<string, string?> _all = new() { [ApiKeyNames.SpotifyClientId] = "c", [ApiKeyNames.SpotifyRefreshToken] = "r" };
        public string? Get(string name) => _all.GetValueOrDefault(name);
        public void Set(string name, string? value) => _all[name] = value;
    }

    private readonly FakeSpotify _spotify = new();
    private readonly App _app = new();
    private DateTime _now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
    private readonly List<string> _said = [];

    private MusicSession Session(string? file = null)
    {
        Task Delay(TimeSpan t, CancellationToken ct) { _now += t; return Task.CompletedTask; }
        var client = new SpotifyClient(new HttpClient(_spotify), new Keys(), Serilog.Core.Logger.None, () => _now, Delay);
        var s = new MusicSession(client, _app, "desk", a => a(), Serilog.Core.Logger.None, file, () => _now, Delay);
        s.Said += _said.Add;
        return s;
    }

    [Fact]
    public async Task Pause_shows_at_once_and_an_older_answer_does_not_undo_it()
    {
        var s = Session();
        await s.RefreshAsync();
        Assert.True(s.Now!.Playing);
        s.PlayPause();
        Assert.False(s.Now!.Playing);
        Assert.Equal(["PUT /me/player/pause"], _spotify.Told);
        await s.RefreshAsync(); // Spotify still says playing
        Assert.False(s.Now!.Playing);
        _now += PressWait.Limit;
        await s.RefreshAsync(); // still, after the limit: it is shown
        Assert.True(s.Now!.Playing);
    }

    [Fact]
    public async Task The_place_moves_on_between_answers_and_stops_at_the_end()
    {
        var s = Session();
        await s.RefreshAsync();
        _now += TimeSpan.FromSeconds(5);
        Assert.Equal(TimeSpan.FromSeconds(65), s.Position);
        _now += TimeSpan.FromMinutes(10);
        Assert.Equal(TimeSpan.FromMinutes(3), s.Position);
    }

    [Fact]
    public async Task Seeking_shows_at_once_stays_over_an_older_answer_and_bumps_at_the_ends()
    {
        var s = Session();
        await s.RefreshAsync();
        Assert.True(s.Seek(1));
        Assert.InRange(s.Position.TotalSeconds, 70, 71);
        await s.RefreshAsync();
        Assert.InRange(s.Position.TotalSeconds, 70, 72);
        Assert.StartsWith("PUT /me/player/seek?position_ms=70", Assert.Single(_spotify.Told));
        _spotify.Player = _spotify.Player.Replace("60000", "175000");
        _now += TimeSpan.FromMinutes(1);
        await s.RefreshAsync();
        Assert.False(s.Seek(1)); // next has its own button
    }

    [Fact]
    public async Task A_playlist_plays_on_this_PC_not_on_the_phone()
    {
        var s = Session();
        await s.PlayAsync(new SpotifyTile("spotify:playlist:p", "P", null, null, SpotifyKind.Playlist));
        Assert.Equal("""PUT /me/player/play?device_id=pc {"context_uri":"spotify:playlist:p"}""", Assert.Single(_spotify.Told));
        Assert.Equal(0, _app.Starts);
        Assert.False(s.Starting);
    }

    [Fact]
    public async Task A_closed_app_is_opened_and_waited_for()
    {
        _app.Running = false;
        string here = _spotify.Devices;
        _spotify.DevicesAt = n => n < 3 ? """{"devices":[]}""" : here;
        await Session().PlayAsync(new SpotifyTile("spotify:album:p", "P", null, null, SpotifyKind.Album));
        Assert.Equal(1, _app.Starts);
        Assert.Single(_spotify.Told);
        Assert.Empty(_said);
    }

    [Fact]
    public async Task Without_the_app_or_its_sign_in_the_page_says_so_calmly()
    {
        _spotify.Devices = """{"devices":[{"id":"laptop","name":"LAPTOP","type":"Computer"}]}""";
        _app.Installed = false;
        await Session().PlayAsync(new SpotifyTile("spotify:album:p", "P", null, null, SpotifyKind.Album));
        Assert.Contains("not on this PC", Assert.Single(_said));
        _said.Clear();
        _app.Installed = true;
        await Session().PlayAsync(new SpotifyTile("spotify:album:p", "P", null, null, SpotifyKind.Album));
        Assert.Contains("did not answer", Assert.Single(_said));
        Assert.Empty(_spotify.Told); // never on the laptop
    }

    [Fact]
    public async Task Liked_songs_go_on_after_the_one_pressed()
    {
        SpotifyTile Song(string id) => new("spotify:track:" + id, id, null, null, SpotifyKind.Track);
        SpotifyTile[] songs = [Song("a"), Song("b"), Song("c")];
        await Session().PlaySongsAsync(songs, songs[1]);
        Assert.Contains("""{"uris":["spotify:track:b","spotify:track:c"]}""", Assert.Single(_spotify.Told));
    }

    [Fact]
    public async Task A_refused_press_is_said_and_not_kept_on_screen()
    {
        _spotify.Commands = HttpStatusCode.Forbidden;
        _spotify.CommandBody = """{"error":{"status":403,"reason":"PREMIUM_REQUIRED"}}""";
        var s = Session();
        await s.RefreshAsync();
        s.PlayPause();
        Assert.Contains("Premium", Assert.Single(_said));
        await s.RefreshAsync();
        Assert.True(s.Now!.Playing);
    }

    [Fact]
    public async Task The_shelves_are_kept_for_next_time_and_gone_after_signing_out()
    {
        string file = Path.Combine(Path.GetTempPath(), "maru-test-" + Guid.NewGuid().ToString("N"), "shelves.json");
        try
        {
            var s = Session(file);
            await s.LoadShelvesAsync(); // liked songs fail: the others still show
            Assert.Equal("P", Assert.Single(s.Shelves.Playlists).Title);
            var again = Session(file);
            Assert.Equal("P", Assert.Single(again.Shelves.Playlists).Title);
            again.SignOut();
            Assert.True(again.Shelves.IsEmpty);
            Assert.False(File.Exists(file));
            Assert.False(again.SignedIn);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
    }
}
