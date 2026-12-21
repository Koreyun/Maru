using System.Text.Json;
using Couch.Core.Secrets;
using Couch.Media.Data;
using Couch.Media.Plex;
using Couch.Shell.Pages.Plex;
using Couch.Shell.Pages.Media;
using Couch.Tests.Library;

namespace Couch.Tests.Media;

/// <summary>Plex's replies as Maru reads them, and what Maru tells a server back. No network.</summary>
public class PlexJsonTests
{
    [Fact]
    public void A_pin_gives_its_id_code_and_expiry_and_a_token_only_once_linked()
    {
        var pin = PlexJson.Pin(JsonDocument.Parse("""{"id":42,"code":"AB12","expiresAt":"2026-12-12T21:00:00Z","authToken":null}""").RootElement);
        Assert.Equal(42, pin.Id);
        Assert.Equal("AB12", pin.Code);
        Assert.Equal(new DateTime(2026, 12, 12, 21, 0, 0, DateTimeKind.Utc), pin.ExpiresUtc);
        Assert.Null(PlexJson.PinToken(JsonDocument.Parse("""{"id":42,"authToken":null}""").RootElement));
        Assert.Equal("tok", PlexJson.PinToken(JsonDocument.Parse("""{"id":42,"authToken":"tok"}""").RootElement));
    }

    [Fact]
    public void Servers_are_those_that_provide_server_each_with_its_own_token()
    {
        var servers = PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement);
        var shared = Assert.Single(servers);
        Assert.Equal("Sam's Plex", shared.Name);
        Assert.False(shared.Owned);
        Assert.Equal("sam", shared.OwnerName);
        Assert.Equal("server-token", shared.AccessToken);
        Assert.Equal(3, shared.Connections.Count);
        // The token never shows in what is logged.
        Assert.DoesNotContain("server-token", shared.ToString());
    }

    [Fact]
    public void Connections_rank_this_network_then_the_internet_then_the_relay()
    {
        var servers = PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement);
        var ranked = servers[0].Connections.OrderBy(c => c.Rank).ToList();
        Assert.True(ranked[0].Local);
        Assert.False(ranked[1].Local || ranked[1].Relay);
        Assert.True(ranked[2].Relay);
    }

    [Fact]
    public void Items_read_numbers_given_as_strings_and_lists_left_out()
    {
        var (items, total) = PlexJson.Items(JsonDocument.Parse(PlexSamples.Films).RootElement);
        Assert.Equal(1, total);
        var film = Assert.Single(items);
        Assert.Equal("101", film.RatingKey);
        Assert.Equal(1979, film.Year);
        Assert.Equal(600_000, film.ViewOffsetMs);
        Assert.Equal(["Horror", "Science Fiction"], film.Genres);
        var part = Assert.Single(Assert.Single(film.Versions));
        Assert.Equal("/library/parts/9001/1600000000/file.mkv", part.Key);
        Assert.Equal("Alien (1979) - 4K.mkv", Path.GetFileName(part.File));
    }

    [Fact]
    public void Only_films_and_shows_libraries_are_kept()
    {
        var sections = PlexJson.Sections(JsonDocument.Parse(PlexSamples.Sections).RootElement);
        Assert.Equal(["1", "2"], sections.Select(s => s.Key));
    }
}

public class PlexPlaybackTests
{
    private static PlayState S(double? resume, int count) => new(resume, 7200, count, null);

    [Fact]
    public void A_new_resume_point_is_sent_as_the_timeline()
    {
        var r = Assert.Single(PlexPlayback.Reports(S(null, 0), S(600, 0)));
        Assert.Equal(PlexReportKind.Resume, r.Kind);
        Assert.Equal(TimeSpan.FromSeconds(600), r.At);
    }

    [Fact]
    public void Played_through_is_a_view_and_nothing_else()
    {
        var r = Assert.Single(PlexPlayback.Reports(S(600, 0), S(null, 1)));
        Assert.Equal(PlexReportKind.Watched, r.Kind);
    }

    [Fact]
    public void Marked_unwatched_is_an_unscrobble()
    {
        Assert.Equal(PlexReportKind.Unwatched, Assert.Single(PlexPlayback.Reports(S(null, 2), S(null, 0))).Kind);
    }

    [Fact]
    public void A_resume_point_that_went_away_without_a_view_is_cleared()
    {
        var r = Assert.Single(PlexPlayback.Reports(S(600, 0), S(null, 0)));
        Assert.Equal(PlexReportKind.Resume, r.Kind);
        Assert.Equal(TimeSpan.Zero, r.At);
    }

    [Fact]
    public void Nothing_changed_sends_nothing()
    {
        Assert.Empty(PlexPlayback.Reports(S(600, 1), S(600, 1)));
    }

    [Fact]
    public void Certifications_keep_their_country()
    {
        Assert.Equal("US", PlexPlayback.Certification("PG-13")!.Board);
        var ca = PlexPlayback.Certification("ca/14A")!;
        Assert.Equal(("CA", "14A"), (ca.Board, ca.Label));
        Assert.Null(PlexPlayback.Certification(""));
    }

    [Fact]
    public void A_picture_source_names_no_address_and_reads_back()
    {
        string source = PlexPlayback.ArtSource("abc123", "/library/metadata/101/thumb/1600", 600)!;
        Assert.Equal("plex-art://abc123/600/library/metadata/101/thumb/1600", source);
        Assert.Equal(("abc123", 600, "/library/metadata/101/thumb/1600"), PlexPlayback.ParseArt(source));
        Assert.Null(PlexPlayback.ParseArt("https://image.tmdb.org/t/p/w500/x.jpg"));
        Assert.True(Couch.Media.Metadata.TmdbArtworkCache.IsCacheable(source));
    }
}

public class PlexClientTests
{
    private static readonly PlexIdentity Me = new("client-1", "1.0");

    [Fact]
    public async Task The_token_goes_in_a_header_never_in_the_address()
    {
        var http = new RecordedHttp().On("api/v2/user", """{"username":"noah"}""");
        var client = new PlexAccountClient(new HttpClient(http), Me);
        Assert.Equal("noah", await client.UserNameAsync("secret-token"));
        var request = Assert.Single(http.Requests);
        Assert.DoesNotContain("secret-token", request.RequestUri!.ToString());
        Assert.Equal("secret-token", request.Headers.GetValues("X-Plex-Token").Single());
        Assert.Equal("client-1", request.Headers.GetValues("X-Plex-Client-Identifier").Single());
    }

    [Fact]
    public async Task A_refused_token_is_a_sign_out()
    {
        var http = new RecordedHttp().On("api/v2/user", "", System.Net.HttpStatusCode.Unauthorized);
        var client = new PlexAccountClient(new HttpClient(http), Me);
        await Assert.ThrowsAsync<PlexSignedOutException>(() => client.UserNameAsync("old"));
    }
}

/// <summary>A server's library as Maru's own (Pages/Plex/PlexLibrary), and what it tells the server.</summary>
public class PlexLibraryTests
{
    private sealed class Keys : IApiKeys
    {
        public Dictionary<string, string> Values { get; } = [];
        public string? Get(string name) => Values.GetValueOrDefault(name);
        public void Set(string name, string? value) { if (value is null) Values.Remove(name); else Values[name] = value; }
    }

    internal static (PlexLibrary Library, RecordedHttp Http) Loaded(string? snapshotFile = null)
    {
        var http = new RecordedHttp()
            .On("/identity", "{}")
            .On("/library/sections/1/all?type=1", PlexSamples.Films)
            .On("/library/sections/2/all?type=2", PlexSamples.Shows)
            .On("/library/sections/2/all?type=3", PlexSamples.Seasons)
            .On("/library/sections/2/all?type=4", PlexSamples.Episodes)
            .On("/library/sections", PlexSamples.Sections)
            .On("/:/", "");
        var keys = new Keys();
        var account = new PlexAccount(keys, new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None);
        var server = PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement)[0];
        var library = new PlexLibrary(account, server, Serilog.Core.Logger.None, () => new DateTime(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc), snapshotFile: snapshotFile);
        library.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        return (library, http);
    }

    [Fact]
    public void Films_and_shows_become_Maru_items_with_negative_ids_and_streams_without_the_token()
    {
        var (library, _) = Loaded();
        var film = Assert.Single(library.Films());
        Assert.True(film.Id < 0);
        Assert.Equal("Alien", film.Title);
        Assert.Equal(600, film.State.ResumeSeconds);
        Assert.Equal(["Horror", "Science Fiction"], film.Genres);
        Assert.StartsWith("http://192.168.1.20:32400/library/parts/9001", film.Files[0].Path);
        Assert.DoesNotContain("server-token", film.Files[0].Path);
        Assert.Equal($"plex-art://machine-1/{PlexLibrary.PosterWidth}/library/metadata/101/thumb/1", film.Poster);

        var show = Assert.Single(library.Shows());
        var season = Assert.Single(show.Seasons);
        Assert.Equal(1, season.Number);
        Assert.Equal([1, 2], season.Episodes.Select(e => e.Number));
        Assert.True(season.Episodes[0].State.Watched);
        Assert.Same(show, library.Show(show.Id));
        Assert.Contains(library.PlayerHeaders(), h => h == "X-Plex-Token: server-token");
    }

    [Fact]
    public async Task A_saved_resume_point_goes_to_the_server_and_back_to_the_pages()
    {
        var (library, http) = Loaded();
        var film = library.Films()[0];
        library.SavePlayState(film.Files[0].Id, new PlayState(1200, 7020, 0, DateTime.UtcNow));
        await library.Sending;
        var sent = http.Requests.Last().RequestUri!.ToString();
        Assert.Contains("/:/timeline?ratingKey=101", sent);
        Assert.Contains("time=1200000", sent);
        Assert.Equal(1200, library.Films()[0].State.ResumeSeconds);
    }

    [Fact]
    public async Task Marking_an_episode_unwatched_unscrobbles_it()
    {
        var (library, http) = Loaded();
        var episode = library.Shows()[0].Seasons[0].Episodes[0];
        library.SetWatched([episode.FileId!.Value], false);
        await library.Sending;
        Assert.Contains("/:/unscrobble?identifier=com.plexapp.plugins.library&key=301", http.Requests.Last().RequestUri!.ToString());
        Assert.False(library.Shows()[0].Seasons[0].Episodes[0].State.Watched);
    }

    [Fact]
    public async Task A_code_entered_at_plex_tv_link_keeps_the_token_encrypted_and_a_dead_code_ends_the_wait()
    {
        var http = new RecordedHttp().On("api/v2/pins/7", """{"id":7,"code":"WXYZ","authToken":"account-token"}""")
            .On("api/v2/user", """{"username":"noah"}""").On("api/v2/resources", PlexSamples.Resources);
        var keys = new Keys();
        var account = new PlexAccount(keys, new HttpClient(http), "1.0", a => a(), Serilog.Core.Logger.None, (_, _) => Task.CompletedTask);
        var now = new DateTime(2026, 12, 12, 20, 0, 0, DateTimeKind.Utc);
        Assert.True(await account.WaitForLinkAsync(new PlexPin(7, "WXYZ", now.AddMinutes(15)), () => now, CancellationToken.None));
        Assert.Equal("account-token", keys.Get(ApiKeyNames.PlexToken));
        Assert.NotNull(keys.Get(ApiKeyNames.PlexClientId));
        Assert.Contains(ApiKeyNames.PlexToken, ApiKeyNames.OwnerOnly);

        Assert.False(await account.WaitForLinkAsync(new PlexPin(8, "LATE", now.AddMinutes(-1)), () => now, CancellationToken.None));
    }
}

internal static class PlexSamples
{
    public const string Resources = """
    [
      {"name":"Sam's Plex","product":"Plex Media Server","provides":"server","clientIdentifier":"machine-1","owned":false,"sourceTitle":"sam",
       "accessToken":"server-token","connections":[
         {"protocol":"https","address":"relay","port":8443,"uri":"https://relay.plex.direct:8443","local":false,"relay":true,"IPv6":false},
         {"protocol":"https","address":"203.0.113.5","port":32400,"uri":"https://203-0-113-5.abc.plex.direct:32400","local":false,"relay":false,"IPv6":false},
         {"protocol":"http","address":"192.168.1.20","port":32400,"uri":"http://192.168.1.20:32400","local":true,"relay":false,"IPv6":false}]},
      {"name":"the owner's phone","provides":"client,player","clientIdentifier":"phone","accessToken":"x","connections":[{"uri":"http://10.0.0.2:32500"}]}
    ]
    """;

    public const string Sections = """
    {"MediaContainer":{"Directory":[
      {"key":"1","type":"movie","title":"Films"},
      {"key":"2","type":"show","title":"TV"},
      {"key":"3","type":"artist","title":"Music"}]}}
    """;

    public const string Films = """
    {"MediaContainer":{"size":1,"totalSize":1,"Metadata":[
      {"ratingKey":"101","type":"movie","title":"Alien","year":"1979","summary":"In space.","thumb":"/library/metadata/101/thumb/1","art":"/library/metadata/101/art/1",
       "duration":7020000,"viewOffset":600000,"addedAt":1700000000,"contentRating":"R","audienceRating":9.1,
       "Genre":[{"tag":"Horror"},{"tag":"Science Fiction"}],
       "Media":[{"videoResolution":"4k","Part":[{"id":9001,"key":"/library/parts/9001/1600000000/file.mkv","size":50000000000,"file":"/media/films/Alien (1979) - 4K.mkv"}]}]}]}}
    """;

    public const string Shows = """
    {"MediaContainer":{"Metadata":[{"ratingKey":"201","type":"show","title":"Severance","year":2022,"thumb":"/library/metadata/201/thumb/1","contentRating":"TV-MA","duration":3000000,"addedAt":1700000000}]}}
    """;

    public const string Seasons = """
    {"MediaContainer":{"Metadata":[{"ratingKey":"250","type":"season","title":"Season 1","parentRatingKey":"201","index":1,"thumb":"/library/metadata/250/thumb/1"}]}}
    """;

    public const string Episodes = """
    {"MediaContainer":{"Metadata":[
      {"ratingKey":"302","type":"episode","title":"Half Loop","grandparentRatingKey":"201","parentIndex":1,"index":2,"duration":3000000,"addedAt":1700000100,
       "Media":[{"Part":[{"id":9102,"key":"/library/parts/9102/1/file.mkv","size":1}]}]},
      {"ratingKey":"301","type":"episode","title":"Good News About Hell","grandparentRatingKey":"201","parentIndex":1,"index":1,"viewCount":1,"lastViewedAt":1700500000,
       "duration":3000000,"addedAt":1700000000,"originallyAvailableAt":"2022-02-18",
       "Media":[{"Part":[{"id":9101,"key":"/library/parts/9101/1/file.mkv","size":1}]}]}]}}
    """;
}

public class CombinedMediaLibraryTests
{
    // The media folders' side: given films, play states written down.
    private sealed class Local(IReadOnlyList<FilmItem> films) : Couch.Shell.Pages.Media.IMediaLibrary
    {
        public List<long> Saved { get; } = [];
        public IReadOnlyList<FilmItem> Films() => films;
        public IReadOnlyList<ShowItem> Shows() => [];
        public FilmItem? Film(long id) => films.FirstOrDefault(f => f.Id == id);
        public ShowItem? Show(long id) => null;
        public PlayState GetPlayState(long fileId) => PlayState.None;
        public void SavePlayState(long fileId, PlayState state) => Saved.Add(fileId);
        public void SetWatched(IReadOnlyList<long> fileIds, bool watched) => Saved.AddRange(fileIds);
    }

    [Fact]
    public void Plex_films_and_shows_join_Watch_and_their_writes_go_to_their_server()
    {
        var (plex, _) = PlexLibraryTests.Loaded();
        var local = new Local([]);
        var combined = new CombinedMediaLibrary(local, () => [plex]);
        var film = Assert.Single(combined.Films());
        Assert.Single(combined.Shows());
        Assert.Same(film, combined.Film(film.Id));
        Assert.True(plex.HasFile(film.Files[0].Id));
        combined.SavePlayState(film.Files[0].Id, new PlayState(1500, 7020, 0, DateTime.UtcNow));
        Assert.Empty(local.Saved);
        Assert.Equal(1500, combined.GetPlayState(film.Files[0].Id).ResumeSeconds);
        combined.SavePlayState(5, PlayState.None);
        Assert.Equal([5L], local.Saved);
    }

    [Fact]
    public void A_title_in_the_folders_too_shows_once_as_the_file_on_this_PC_and_none_while_signed_out()
    {
        var (plex, _) = PlexLibraryTests.Loaded();
        var mine = plex.Films()[0] with { Id = 12 };
        var combined = new CombinedMediaLibrary(new Local([mine]), () => [plex]);
        Assert.Equal(12, Assert.Single(combined.Films()).Id);
        Assert.Single(new CombinedMediaLibrary(new Local([mine]), () => []).Films());
    }

    [Theory]
    [InlineData("http://192.168.1.20:32400/library/parts/9001/file.mkv", true)]
    [InlineData("HTTPS://plex.example/x", true)]
    [InlineData(@"D:\Films\Alien (1979)\Alien.mkv", false)]
    [InlineData(null, false)]
    public void A_streamed_file_is_told_by_its_address(string? path, bool remote) =>
        Assert.Equal(remote, Couch.Shell.Pages.Media.PlayRequest.IsRemotePath(path));
}

public class PlexQualityTests
{
    [Fact]
    public void Automatic_plays_the_original_except_over_the_relay()
    {
        Assert.True(PlexQuality.Resolve(PlexQuality.Automatic, relay: false).IsOriginal);
        Assert.Equal(PlexQuality.RelayCap, PlexQuality.Resolve(PlexQuality.Automatic, relay: true));
        var four = PlexQuality.ById("720-4");
        Assert.Equal(four, PlexQuality.Resolve(four, relay: true));
        Assert.Equal(PlexQuality.Automatic, PlexQuality.ById("nonsense"));
    }

    [Fact]
    public void A_lower_quality_is_the_servers_transcode_of_that_item_from_where_it_stopped_with_no_token()
    {
        var (library, http) = PlexLibraryTests.Loaded();
        var film = library.Films()[0];
        var streams = new PlexStreams(id => library.HasFile(id) ? library : null, null);
        var request = PlayRequest.ForFilm(film, film.Files[0], TimeSpan.FromMinutes(10));
        Assert.Equal(PlexQuality.All.Count, streams.Choices(request).Count);
        Assert.StartsWith("Automatic (Original)", streams.Choices(request)[0].Label);
        Assert.Equal(film.Files[0].Path, streams.Address(request, request.StartAt)); // Automatic on this network: the file itself

        streams.Choose("720-4");
        string url = streams.Address(request, request.StartAt);
        Assert.Contains("/video/:/transcode/universal/start.m3u8?", url);
        Assert.Contains("path=%2Flibrary%2Fmetadata%2F101", url);
        Assert.Contains("maxVideoBitrate=4000", url);
        Assert.Contains("videoResolution=1280x720", url);
        Assert.Contains("offset=600", url);
        Assert.Contains("protocol=hls", url);
        Assert.Contains("X-Plex-Platform=Chrome", url); // the platform's own profile picks HLS, H.264 and AAC
        Assert.DoesNotContain("Profile-Extra", url);
        Assert.DoesNotContain("server-token", url);
        Assert.Equal("720-4", streams.Chosen(request));

        streams.Stopped();
        SpinWait.SpinUntil(() => http.Requests.Any(r => r.RequestUri!.ToString().Contains("/video/:/transcode/universal/stop?session=")), 30_000);
        Assert.Contains(http.Requests, r => r.RequestUri!.ToString().Contains("/video/:/transcode/universal/stop?session="));
    }

    private const string AlienDetails = """
    {"MediaContainer":{"Metadata":[{"ratingKey":"101","type":"movie","title":"Alien","Media":[{"Part":[{"id":9001,"key":"/library/parts/9001/1/file.mkv","Stream":[
      {"id":1,"streamType":1,"codec":"hevc"},
      {"id":2,"streamType":3,"codec":"pgs","languageCode":"fre"},
      {"id":3,"streamType":3,"codec":"srt","languageCode":"eng","displayTitle":"English (SRT External)","key":"/library/streams/3"}]}]}]}]}}
    """;

    [Fact]
    public void Only_the_subtitle_files_beside_the_video_on_the_server_are_added_the_ones_inside_it_the_player_reads_itself()
    {
        var subs = PlexJson.Subtitles(JsonDocument.Parse(AlienDetails).RootElement, 9001);
        var only = Assert.Single(subs);
        Assert.Equal("/library/streams/3", only.Key);
        Assert.Equal("eng", only.Language);
        Assert.Empty(PlexJson.Subtitles(JsonDocument.Parse(AlienDetails).RootElement, 1234));
    }

    [Fact]
    public async Task A_films_server_subtitles_come_with_the_servers_address_and_no_token()
    {
        var (library, http) = PlexLibraryTests.Loaded();
        http.On("/library/metadata/101", AlienDetails);
        var film = library.Films()[0];
        var streams = new PlexStreams(id => library.HasFile(id) ? library : null, null);
        var subs = await streams.SubtitlesAsync(PlayRequest.ForFilm(film, film.Files[0], null));
        var only = Assert.Single(subs);
        Assert.Equal("http://192.168.1.20:32400/library/streams/3", only.Address);
        Assert.Equal("eng", only.Language);
    }

    [Fact]
    public async Task A_films_credits_start_at_its_first_credits_marker_and_are_asked_for_once()
    {
        var (library, http) = PlexLibraryTests.Loaded();
        http.On("/library/metadata/101?includeMarkers=1", """
        {"MediaContainer":{"Metadata":[{"ratingKey":"101","type":"movie","title":"Alien","Marker":[
          {"type":"credits","startTimeOffset":6900000,"endTimeOffset":7020000,"final":true},
          {"type":"intro","startTimeOffset":1000,"endTimeOffset":60000},
          {"type":"credits","startTimeOffset":6600000,"endTimeOffset":6800000}]}]}}
        """);
        var film = library.Films()[0];
        IStreamChoices streams = new PlexStreams(id => library.HasFile(id) ? library : null, null);
        Assert.Equal(TimeSpan.FromMinutes(110), await streams.CreditsStartAsync(film.Files[0].Id));
        int asked = http.Requests.Count;
        Assert.Equal(TimeSpan.FromMinutes(110), await streams.CreditsStartAsync(film.Files[0].Id));
        Assert.Equal(asked, http.Requests.Count);
        Assert.Null(PlexJson.CreditsStart(JsonDocument.Parse(AlienDetails).RootElement)); // the server has not looked
    }

    [Fact]
    public void A_copy_that_would_not_open_makes_the_original_play_until_a_quality_is_chosen_again()
    {
        var (library, http) = PlexLibraryTests.Loaded();
        http.On("/video/:/transcode/universal/decision", """{"MediaContainer":{"generalDecisionCode":2000,"generalDecisionText":"Cannot direct play","transcodeDecisionCode":4005,"transcodeDecisionText":"No transcode target"}}""");
        var film = library.Films()[0];
        var streams = new PlexStreams(id => library.HasFile(id) ? library : null, null);
        var request = PlayRequest.ForFilm(film, film.Files[0], TimeSpan.FromMinutes(10));
        streams.Choose("720-4");
        Assert.Contains("start.m3u8", streams.Address(request, request.StartAt));
        streams.Failed(request, TimeSpan.FromMinutes(10));
        Assert.Equal(film.Files[0].Path, streams.Address(request, request.StartAt));
        SpinWait.SpinUntil(() => http.Requests.Any(r => r.RequestUri!.ToString().Contains("/transcode/universal/decision?")), 30_000);
        Assert.Contains(http.Requests, r => r.RequestUri!.ToString().Contains("/transcode/universal/decision?"));
        streams.Choose("720-2");
        Assert.Contains("start.m3u8", streams.Address(request, request.StartAt));
    }

    [Fact]
    public void Last_times_list_is_there_at_once_on_the_next_start_without_the_token()
    {
        string file = Path.Combine(Path.GetTempPath(), "maru-plex-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var (first, _) = PlexLibraryTests.Loaded(file);
            Assert.True(File.Exists(file));
            Assert.DoesNotContain("server-token", File.ReadAllText(file));

            var keys = new Dictionary<string, string>();
            var account = new PlexAccount(new MemoryKeys(), new HttpClient(new RecordedHttp()), "1.0", a => a(), Serilog.Core.Logger.None);
            var server = PlexJson.Servers(JsonDocument.Parse(PlexSamples.Resources).RootElement)[0];
            var next = new PlexLibrary(account, server, Serilog.Core.Logger.None, snapshotFile: file);
            Assert.False(next.HasData);
            Assert.True(next.Restore());
            Assert.True(next.HasData);
            Assert.Null(next.LoadedUtc); // the server is still read again
            var film = Assert.Single(next.Films());
            Assert.Equal(first.Films()[0].Title, film.Title);
            Assert.Equal(first.Films()[0].Files[0].Path, film.Files[0].Path);
            Assert.Equal(("101", 0, 0), next.Locate(film.Files[0].Id)!.Value);
            Assert.Single(next.Shows());
        }
        finally { File.Delete(file); }
    }

    private sealed class MemoryKeys : IApiKeys
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Get(string name) => _values.GetValueOrDefault(name);
        public void Set(string name, string? value) { if (value is null) _values.Remove(name); else _values[name] = value; }
    }
}
