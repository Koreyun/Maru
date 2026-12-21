using System.Net;
using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Parsing;
using Couch.Tests.Fakes;
using Microsoft.Extensions.Configuration;

namespace Couch.Tests.Media;

/// <summary>Answers TMDB requests from recorded JSON in TestData/Media. No network.</summary>
public sealed class RecordedTmdb : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];
    public List<(Func<Uri, bool> When, HttpStatusCode Status, string File)> Routes { get; } = [];
    public Exception? Throw { get; set; }

    public RecordedTmdb On(Func<Uri, bool> when, string file, HttpStatusCode status = HttpStatusCode.OK)
    {
        Routes.Add((when, status, file));
        return this;
    }

    public static string Data(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Media", file));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Throw is not null) throw Throw;
        foreach (var (when, status, file) in Routes)
        {
            if (when(request.RequestUri!))
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Data(file)) });
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
    }
}

public class TmdbClientTests
{
    private readonly RecordedTmdb _tmdb = new();
    private readonly List<string> _log = [];

    private TmdbClient Client(string key = "0123456789abcdef0123456789abcdef") =>
        new(new HttpClient(_tmdb), new TmdbOptions { ApiKey = key }, ListSink.Logger(_log));

    private static Func<Uri, bool> Path(string p, string? query = null) =>
        u => u.AbsolutePath == "/3/" + p && (query is null || Uri.UnescapeDataString(u.Query).Contains(query));

    [Fact]
    public async Task Finds_a_film_by_title_and_year_not_just_the_most_popular()
    {
        _tmdb.On(Path("search/movie", "query=Alien"), "tmdb_search_movie_alien.json");

        var film = await Client().FindFilmAsync("Alien", 1979);

        Assert.NotNull(film);
        Assert.Equal(348, film.TmdbId);
        Assert.Equal(1979, film.Year);
        Assert.Equal("https://image.tmdb.org/t/p/w500/vfrQk5IPloGg1v9Rzbh2Eg3VGyM.jpg", film.PosterUrl);
        Assert.Equal("https://image.tmdb.org/t/p/w1280/AmR3JG1VQVxU8TfAvljUhfSFUOy.jpg", film.FanartUrl);
        Assert.StartsWith("A commercial towing ship", film.Overview);
        Assert.Equal(["Horror", "Science Fiction"], film.Genres);

        var q = Uri.UnescapeDataString(_tmdb.Requests[0].RequestUri!.Query);
        Assert.Contains("year=1979", q);
        Assert.Contains("language=en-US", q);
        Assert.Contains("include_adult=false", q);
        Assert.Contains(_log, l => l.Contains("tmdb: film \"Alien\" (1979) -> 348"));
        Assert.DoesNotContain(_log, l => l.Contains("0123456789abcdef")); // the key is never logged
    }

    [Fact]
    public async Task Without_a_year_the_exact_title_wins_over_popularity()
    {
        _tmdb.On(Path("search/movie"), "tmdb_search_movie_alien.json");
        Assert.Equal(348, (await Client().FindFilmAsync("alien", null))!.TmdbId);
    }

    [Fact]
    public async Task Original_title_and_accents_match()
    {
        _tmdb.On(Path("search/movie"), "tmdb_search_movie_amelie.json");

        Assert.Equal(194, (await Client().FindFilmAsync("Amelie", 2001))!.TmdbId);
        Assert.Equal(194, (await Client().FindFilmAsync("Le Fabuleux Destin d Amelie Poulain", null))!.TmdbId);
    }

    [Fact]
    public async Task A_wrong_year_in_the_file_name_still_finds_the_film()
    {
        _tmdb.On(Path("search/movie", "year=1978"), "tmdb_search_empty.json")
             .On(Path("search/movie"), "tmdb_search_movie_alien.json");

        var film = await Client().FindFilmAsync("Alien", 1978);

        Assert.Equal(348, film!.TmdbId); // one year out still scores
        Assert.Equal(2, _tmdb.Requests.Count);
    }

    [Fact]
    public async Task No_results_is_no_match()
    {
        _tmdb.On(Path("search/movie"), "tmdb_search_empty.json");
        Assert.Null(await Client().FindFilmAsync("Home Video 2003", null));
        Assert.Contains(_log, l => l.Contains("no match"));
    }

    [Fact]
    public async Task Finds_a_show_and_its_season()
    {
        _tmdb.On(Path("search/tv", "query=Severance"), "tmdb_search_tv_severance.json")
             .On(Path("tv/95396/season/1"), "tmdb_tv_95396_season_1.json");

        var show = await Client().FindShowAsync("Severance", null);
        var eps = await Client().GetSeasonAsync(show!.TmdbId, 1);

        Assert.Equal(95396, show.TmdbId);
        Assert.Equal(2022, show.Year);
        Assert.Equal(3, eps.Count);
        Assert.Equal(new RemoteEpisode(1, 2, "Half Loop", "The team is taken on an outing.",
            "https://image.tmdb.org/t/p/w300/1rVZbUUgOs8kGqAhsk5G8XWfI0w.jpg", new DateOnly(2022, 2, 17)), eps[1]);
        Assert.Null(eps[2].StillUrl);
    }

    [Fact]
    public async Task A_wrong_year_in_the_folder_name_still_finds_the_show()
    {
        _tmdb.On(Path("search/tv", "first_air_date_year=2023"), "tmdb_search_empty.json")
             .On(Path("search/tv"), "tmdb_search_tv_severance.json");

        Assert.Equal(95396, (await Client().FindShowAsync("Severance", 2023))!.TmdbId);
        Assert.Equal(2, _tmdb.Requests.Count);
    }

    [Fact]
    public async Task A_season_tmdb_does_not_have_is_empty()
    {
        Assert.Empty(await Client().GetSeasonAsync(95396, 9));
    }

    [Fact]
    public async Task A_v3_key_goes_in_the_query_and_a_v4_token_in_the_header()
    {
        _tmdb.On(Path("search/movie"), "tmdb_search_empty.json");

        await Client("abc123").FindFilmAsync("X", null);
        await Client("eyJhbGciOiJIUzI1NiJ9.token").FindFilmAsync("X", null);

        Assert.Contains("api_key=abc123", _tmdb.Requests[0].RequestUri!.Query);
        Assert.Null(_tmdb.Requests[0].Headers.Authorization);
        Assert.DoesNotContain("api_key", _tmdb.Requests[1].RequestUri!.Query);
        Assert.Equal("Bearer", _tmdb.Requests[1].Headers.Authorization!.Scheme);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected the key")]
    [InlineData(HttpStatusCode.TooManyRequests, "slow down")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "503")]
    public async Task Service_problems_are_unavailable_not_no_match(HttpStatusCode status, string message)
    {
        _tmdb.On(_ => true, "tmdb_error_401.json", status);

        var ex = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Client().FindFilmAsync("Alien", 1979));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task No_network_is_unavailable()
    {
        _tmdb.Throw = new HttpRequestException("No such host is known.");
        var ex = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Client().FindShowAsync("Severance", null));
        Assert.Contains("cannot be reached", ex.Message);
    }

    [Fact]
    public async Task No_key_means_not_available_and_no_request()
    {
        var client = Client(key: "");
        Assert.False(client.IsAvailable);
        await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.FindFilmAsync("Alien", 1979));
        Assert.Empty(_tmdb.Requests);
    }

    [Fact]
    public void Options_come_from_configuration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tmdb:ApiKey"] = "k",
            ["Tmdb:Language"] = "de-DE",
        }).Build();

        var o = TmdbOptions.FromConfiguration(config);
        Assert.Equal("k", o.ApiKey);
        Assert.Equal("de-DE", o.Language);
        Assert.True(o.HasKey);

        var none = TmdbOptions.FromConfiguration(new ConfigurationBuilder().Build());
        Assert.False(none.HasKey);
        Assert.Equal("en-US", none.Language);
    }

    [Theory]
    [InlineData("The Matrix", "matrix")]
    [InlineData("Amélie", "amelie")]
    [InlineData("Mr. & Mrs. Smith", "mrandmrssmith")]
    [InlineData("Alien: Romulus", "alienromulus")]
    public void Titles_compare_without_case_accents_punctuation_or_a_leading_the(string title, string normalized) =>
        Assert.Equal(normalized, TmdbClient.Normalize(title));
}

public sealed class MediaMatcherTests : IDisposable
{
    private readonly List<string> _log = [];
    private DateTime _now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
    private readonly MediaDatabase _db;
    private readonly FakeMediaFileSystem _fs = new();
    private readonly RecordedTmdb _tmdb = new();

    public MediaMatcherTests() => _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);

    public void Dispose() => _db.Dispose();

    private void Index(params string[] folders) =>
        new MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(2027)).Update(folders);

    private MediaMatcher Matcher(IMetadataClient? client = null) =>
        new(_db, client ?? new TmdbClient(new HttpClient(_tmdb), new TmdbOptions { ApiKey = "key" }, ListSink.Logger(_log)), _fs, ListSink.Logger(_log), () => _now);

    [Fact]
    public async Task Offline_the_library_keeps_file_names_and_finds_local_artwork()
    {
        _fs.Add(@"D:\Films\Alien (1979)\Alien (1979).mkv")
           .Add(@"D:\Films\Alien (1979)\poster.jpg")
           .Add(@"D:\Films\Alien (1979)\fanart.jpg")
           .Add(@"D:\Films\Heat (1995).mkv")
           .Add(@"D:\Films\Heat (1995)-poster.jpg")
           .Add(@"D:\Films\poster.jpg") // belongs to no film: the folder holds several
           .Add(@"D:\Films\Inception.mkv")
           .Add(@"D:\Shows\Severance\poster.jpg")
           .Add(@"D:\Shows\Severance\season01-poster.jpg")
           .Add(@"D:\Shows\Severance\Season 1\S01E01.mkv")
           .Add(@"D:\Shows\Severance\Season 1\S01E01-thumb.jpg");
        Index(@"D:\Films", @"D:\Shows");

        var r = await Matcher(new OfflineMetadataClient()).MatchAsync();

        var films = _db.Films().ToDictionary(f => f.Title);
        Assert.Equal(@"D:\Films\Alien (1979)\poster.jpg", films["Alien"].Poster);
        Assert.Equal(@"D:\Films\Alien (1979)\fanart.jpg", films["Alien"].Fanart);
        Assert.Equal(@"D:\Films\Heat (1995)-poster.jpg", films["Heat"].Poster);
        Assert.Null(films["Inception"].Poster);
        Assert.All(films.Values, f => Assert.Null(f.MatchCheckedUtc)); // try online once a key is there

        var show = Assert.Single(_db.Shows());
        Assert.Equal(@"D:\Shows\Severance\poster.jpg", show.Poster);
        Assert.Equal(@"D:\Shows\Severance\season01-poster.jpg", _db.Seasons(show.Id)[0].Poster);
        Assert.Equal(@"D:\Shows\Severance\Season 1\S01E01-thumb.jpg", _db.Episodes(show.Id)[0].Thumb);

        Assert.Equal(0, r.FilmsMatched);
        Assert.Equal(3, r.LocalArtworkFound);
        Assert.Contains(_log, l => l.Contains("no TMDB key"));
        Assert.Empty(_tmdb.Requests);
    }

    [Fact]
    public async Task Online_details_fill_in_and_local_artwork_still_wins()
    {
        _tmdb.On(u => u.AbsolutePath == "/3/search/movie", "tmdb_search_movie_alien.json")
             .On(u => u.AbsolutePath == "/3/search/tv", "tmdb_search_tv_severance.json")
             .On(u => u.AbsolutePath == "/3/tv/95396/season/1", "tmdb_tv_95396_season_1.json");
        _fs.Add(@"D:\Films\Alien (1979)\Alien (1979).mkv")
           .Add(@"D:\Films\Alien (1979)\poster.jpg")
           .Add(@"D:\Shows\Severance\Season 1\Severance S01E02.mkv");
        Index(@"D:\Films", @"D:\Shows");

        var r = await Matcher().MatchAsync();

        var alien = Assert.Single(_db.Films());
        Assert.Equal(348, alien.TmdbId);
        Assert.Equal(@"D:\Films\Alien (1979)\poster.jpg", alien.Poster);             // local
        Assert.Equal("https://image.tmdb.org/t/p/w1280/AmR3JG1VQVxU8TfAvljUhfSFUOy.jpg", alien.Fanart); // online
        Assert.Equal(_now, alien.MatchCheckedUtc);

        Assert.Equal(["Horror", "Science Fiction"], alien.Genres);

        var show = Assert.Single(_db.Shows());
        Assert.Equal(95396, show.TmdbId);
        Assert.Equal(["Drama", "Mystery", "Sci-Fi & Fantasy"], show.Genres);
        var ep = Assert.Single(_db.Episodes(show.Id));
        Assert.Equal("Half Loop", ep.Title);
        Assert.Equal(new DateOnly(2022, 2, 17), ep.Aired);
        Assert.Equal((1, 1, false), (r.FilmsMatched, r.ShowsMatched, r.WentOffline));
    }

    [Fact]
    public async Task A_new_episode_of_a_show_matched_before_gets_its_details()
    {
        _tmdb.On(u => u.AbsolutePath == "/3/search/tv", "tmdb_search_tv_severance.json")
             .On(u => u.AbsolutePath == "/3/tv/95396/season/1", "tmdb_tv_95396_season_1.json");
        _fs.Add(@"D:\Shows\Severance\Season 1\Severance S01E01.mkv");
        Index(@"D:\Shows");
        await Matcher().MatchAsync();

        // A week later the next episode arrives; the show is matched already.
        _now = _now.AddDays(7);
        _fs.Add(@"D:\Shows\Severance\Season 1\Severance S01E02.mkv");
        Index(@"D:\Shows");
        await Matcher().MatchAsync();

        var show = Assert.Single(_db.Shows());
        var e2 = _db.Episodes(show.Id).Single(e => e.Number == 2);
        Assert.Equal("Half Loop", e2.Title);
        Assert.NotNull(e2.Overview);

        // Once it has its details, the season is not asked for again.
        int asked = _tmdb.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("/season/"));
        _now = _now.AddDays(1);
        await Matcher().MatchAsync();
        Assert.Equal(asked, _tmdb.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("/season/")));
    }

    [Fact]
    public void A_rating_from_another_country_is_asked_for_again_after_a_week()
    {
        var m = new MediaMatcher(_db, new OfflineMetadataClient(), _fs, ListSink.Logger(_log), () => _now) { CertificationCountry = "CA" };
        Assert.True(m.ExtrasDue(MediaExtras.None)); // never asked
        Assert.False(m.ExtrasDue(new MediaExtras(Certification: new Couch.Core.Browse.AgeRating("CA", "14A"), CheckedUtc: _now.AddDays(-30), LogoUrl: "", ImdbId: "")));
        // Fetched while the country was the US (or Canada had none): again once a week has passed.
        var us = new MediaExtras(Certification: new Couch.Core.Browse.AgeRating("US", "R"), CheckedUtc: _now.AddDays(-1), LogoUrl: "", ImdbId: "tt0078748");
        Assert.False(m.ExtrasDue(us));
        Assert.True(m.ExtrasDue(us with { CheckedUtc = _now.AddDays(-8) }));
        // No certification at all is not asked again for it.
        Assert.False(m.ExtrasDue(new MediaExtras(RuntimeMinutes: 90, CheckedUtc: _now.AddDays(-30), LogoUrl: "", ImdbId: "")));
        // Asked before logos were (visual upgrade 3), or before IMDb ids were kept: once more.
        Assert.True(m.ExtrasDue(new MediaExtras(RuntimeMinutes: 90, CheckedUtc: _now.AddDays(-1), ImdbId: "")));
        Assert.True(m.ExtrasDue(new MediaExtras(RuntimeMinutes: 90, CheckedUtc: _now.AddDays(-1), LogoUrl: "")));
        // Without a wanted country (tests, older callers): asked once, as before.
        Assert.False(new MediaMatcher(_db, new OfflineMetadataClient(), _fs, ListSink.Logger(_log), () => _now).ExtrasDue(us with { CheckedUtc = _now.AddDays(-30) }));
    }

    [Fact]
    public async Task Matched_titles_are_not_asked_again_and_unknown_ones_wait_a_week()

    {
        _tmdb.On(u => u.AbsolutePath == "/3/search/movie" && u.Query.Contains("Alien"), "tmdb_search_movie_alien.json")
             .On(u => u.AbsolutePath == "/3/search/movie", "tmdb_search_empty.json");
        _fs.Add(@"D:\Films\Alien (1979).mkv").Add(@"D:\Films\Home Video.mkv");
        Index(@"D:\Films");
        await Matcher().MatchAsync();
        int first = _tmdb.Requests.Count;

        _now = _now.AddDays(1);
        await Matcher().MatchAsync();
        Assert.Equal(first, _tmdb.Requests.Count);

        _now = _now.AddDays(7);
        await Matcher().MatchAsync();
        Assert.Equal(first + 1, _tmdb.Requests.Count); // only "Home Video" again
    }

    [Fact]
    public async Task When_tmdb_goes_away_mid_run_the_rest_is_left_for_next_time()
    {
        _tmdb.Throw = new HttpRequestException("No such host is known.");
        _fs.Add(@"D:\Films\Alien (1979).mkv").Add(@"D:\Films\Heat (1995).mkv");
        Index(@"D:\Films");

        var r = await Matcher().MatchAsync();

        Assert.True(r.WentOffline);
        Assert.Single(_tmdb.Requests); // stopped asking after the first failure
        Assert.All(_db.Films(), f => Assert.Null(f.MatchCheckedUtc));
        Assert.Contains(_log, l => l.Contains("cannot be reached") && l.Contains("names from the files"));
    }
}

public class TmdbGenreTests
{
    [Fact]
    public void Film_and_show_ids_have_their_own_names_and_unknown_ids_are_skipped()
    {
        Assert.Equal(["Action", "Science Fiction"], TmdbGenres.Film([28, 878, 424242]));
        Assert.Equal(["Action & Adventure", "Sci-Fi & Fantasy"], TmdbGenres.Show([10759, 10765]));
        Assert.Empty(TmdbGenres.Film(null));
    }
}
