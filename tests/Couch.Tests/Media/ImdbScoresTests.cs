using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Plex;
using Couch.Tests.Fakes;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Media;

/// <summary>
/// Film and show scores come from IMDb (2026-12-15: "let's do IMDb instead"): its public list,
/// fetched about once a day and read for the library's titles only. Never touches the network here.
/// </summary>
public sealed class ImdbScoresTests : IDisposable
{
    private const string Alien = "tt0078748", Heat = "tt0113277", Unrated = "tt9999999";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "maru-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private readonly ScriptedHttp _http = new();
    private DateTime _now = new(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc);
    private bool _enabled = true;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private ImdbScores Scores() => new(_folder, new HttpClient(_http), ListSink.Logger(_log), () => _enabled, () => _now);

    private static byte[] Gz(string text)
    {
        var bytes = new MemoryStream();
        using (var gz = new GZipStream(bytes, CompressionMode.Compress)) gz.Write(Encoding.UTF8.GetBytes(text));
        return bytes.ToArray();
    }

    private static byte[] List(double alien = 8.5) => Gz(FormattableString.Invariant(
        $"tconst\taverageRating\tnumVotes\ntt0000001\t5.7\t2247\n{Alien}\t{alien}\t1012345\n{Heat}\t8.3\t765432\ntt00787480\t1.1\t9\n"));

    private void Serve(byte[] list, string etag = "\"one\"") => _http.On(HttpMethod.Get, "title.ratings.tsv.gz", r =>
    {
        if (r.Headers.IfNoneMatch.Any(t => t.Tag == etag)) return new HttpResponseMessage(HttpStatusCode.NotModified);
        var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(list) };
        answer.Headers.ETag = new EntityTagHeaderValue(etag);
        return answer;
    }, times: 1);

    [Fact]
    public async Task The_librarys_titles_get_their_scores_and_the_screen_hears_once()
    {
        Serve(List());
        var scores = Scores();
        int heard = 0;
        scores.Changed += () => heard++;

        Assert.True(await scores.FetchAsync([Alien, Heat, Unrated, null, "", "home video"]));

        Assert.Equal(8.5, scores.Get(Alien));
        Assert.Equal(8.3, scores.Get(Heat));
        Assert.Null(scores.Get(Unrated));
        Assert.Null(scores.Get("tt0000001")); // on the list, not in the library: not kept
        Assert.Equal(1, heard);
        Assert.Equal(1, scores.Version);
        Assert.Equal([Alien, Heat, Unrated], scores.Known([Alien, Heat, Unrated, "tt0000001"]).Keys.Order());
    }

    [Fact]
    public async Task A_damaged_list_is_fetched_whole_after_a_restart()
    {
        Serve(List());
        await Scores().FetchAsync([Alien]);
        File.WriteAllText(Path.Combine(_folder, "title.ratings.tsv.gz"), "damaged");
        Assert.False(await Scores().FetchAsync([Alien, Heat])); // cannot be read

        Serve(List());
        var restarted = Scores();
        Assert.True(await restarted.FetchAsync([Alien, Heat]));
        Assert.Equal(8.3, restarted.Get(Heat));
    }

    [Fact]
    public async Task A_check_made_while_the_clock_was_ahead_does_not_hold_back_the_next_one()
    {
        var right = _now;
        _now = right.AddYears(1);
        Serve(List());
        await Scores().FetchAsync([Alien]);
        _now = right;
        Serve(List(alien: 8.6), etag: "\"two\"");
        var scores = Scores();
        Assert.True(await scores.FetchAsync([Alien]));
        Assert.Equal(8.6, scores.Get(Alien));
    }

    [Fact]
    public async Task The_list_is_fetched_once_a_day_and_new_titles_are_read_from_the_one_kept()
    {
        Serve(List());
        await Scores().FetchAsync([Alien]);

        // After a restart the score is there at once; a new title needs no second download.
        var again = Scores();
        Assert.Equal(8.5, again.Get(Alien));
        Assert.True(await again.FetchAsync([Alien, Heat]));
        Assert.Equal(8.3, again.Get(Heat));
        Assert.False(await again.FetchAsync([Alien, Heat]));
        Assert.Single(_http.Seen);

        // A day later IMDb is asked again: nothing newer, so nothing is fetched or changed.
        _now = _now.AddDays(1);
        Serve(List());
        Assert.False(await again.FetchAsync([Alien]));
        Assert.Equal(2, _http.Seen.Count);

        // The next day's list is newer: every title known gets its new score, not only those asked for.
        _now = _now.AddDays(1);
        Serve(List(alien: 8.6), "\"two\"");
        Assert.True(await again.FetchAsync([Heat]));
        Assert.Equal(8.6, again.Get(Alien));
    }

    [Fact]
    public async Task A_library_with_no_imdb_titles_or_the_setting_off_asks_nothing()
    {
        Assert.False(await Scores().FetchAsync([null, "", "nm0000001"]));
        _enabled = false;
        Assert.False(await Scores().FetchAsync([Alien]));
        Assert.Empty(_http.Seen);
    }

    [Fact]
    public async Task Offline_keeps_the_scores_and_waits_an_hour_before_the_next_try()
    {
        Serve(List());
        var scores = Scores();
        await scores.FetchAsync([Alien]);
        _now = _now.AddDays(2);
        _http.Offline("title.ratings.tsv.gz");

        Assert.False(await scores.FetchAsync([Alien]));
        Assert.True(await scores.FetchAsync([Alien, Heat])); // still read from the list kept here
        Assert.Equal(8.5, scores.Get(Alien));
        Assert.Equal(2, _http.Seen.Count);
        _now = _now.AddHours(2);
        await scores.FetchAsync([Alien]);
        Assert.Equal(3, _http.Seen.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_download_that_is_not_the_list_changes_nothing(bool gzip)
    {
        Serve(List());
        var scores = Scores();
        await scores.FetchAsync([Alien]);
        _now = _now.AddDays(1);
        const string page = "<html>Sign in to this network</html>";
        Serve(gzip ? Gz(page) : Encoding.UTF8.GetBytes(page), "\"page\"");

        Assert.False(await scores.FetchAsync([Alien]));
        Assert.True(await scores.FetchAsync([Heat]));
        Assert.Equal((8.5, 8.3), (scores.Get(Alien), scores.Get(Heat)));
    }

    [Fact]
    public void A_films_score_is_kept_until_its_imdb_title_changes()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        long film = db.EnsureFilm("Alien", 1979);
        db.SetFilmExtras(film, new MediaExtras(117, CheckedUtc: _now, LogoUrl: "", ImdbId: Alien));
        Assert.Equal([Alien], db.ImdbIds());

        Assert.Equal(1, db.SetImdbRatings(new Dictionary<string, double?> { [Alien] = 8.5, [Heat] = 8.3 }));
        Assert.Equal(0, db.SetImdbRatings(new Dictionary<string, double?> { [Alien] = 8.5 })); // nothing new: no page is rebuilt
        Assert.Equal(0, db.SetImdbRatings(new Dictionary<string, double?>())); // not looked up: kept
        Assert.Equal(8.5, db.Films().Single().Extras.Rating);

        // TMDB's record asked for again (another rating country): the score stays.
        db.SetFilmExtras(film, new MediaExtras(117, CheckedUtc: _now, LogoUrl: "", ImdbId: Alien));
        Assert.Equal(8.5, db.Films().Single().Extras.Rating);
        // Identified as another film: not the old one's score.
        db.SetFilmExtras(film, new MediaExtras(170, CheckedUtc: _now, LogoUrl: "", ImdbId: Heat));
        Assert.Null(db.Films().Single().Extras.Rating);
        Assert.Equal(Heat, db.Films().Single().Extras.ImdbId);
    }

    [Theory]
    [InlineData("""{"ratingKey":"7","type":"movie","audienceRating":8.5,"audienceRatingImage":"imdb://image.rating","Guid":[{"id":"imdb://tt0078748"}]}""", 8.5)]
    [InlineData("""{"ratingKey":"7","type":"movie","rating":8.5,"ratingImage":"imdb://image.rating","audienceRating":9.4,"audienceRatingImage":"rottentomatoes://image.rating.upright","Guid":[{"id":"imdb://tt0078748"}]}""", 8.5)]
    [InlineData("""{"ratingKey":"7","type":"movie","audienceRating":8.2,"audienceRatingImage":"themoviedb://image.rating","Guid":[{"id":"imdb://tt0078748"}]}""", null)]
    [InlineData("""{"ratingKey":"7","type":"movie","audienceRating":9.1,"Guid":[{"id":"tmdb://348"},{"id":"imdb://tt0078748"}]}""", null)]
    public void A_Plex_score_counts_only_when_it_is_IMDbs(string json, double? expected)
    {
        var item = PlexJson.Item(JsonDocument.Parse(json).RootElement)!;
        Assert.Equal(expected, item.ImdbRating);
        Assert.Equal(Alien, item.ImdbId);
    }

    [Theory]
    [InlineData("tt0078748", "tt0078748")]
    [InlineData(" TT0078748 ", "tt0078748")]
    [InlineData("nm0000244", null)]
    [InlineData("tt", null)]
    [InlineData("tt12a", null)]
    [InlineData(null, null)]
    public void Only_a_title_id_counts(string? text, string? expected) => Assert.Equal(expected, ImdbScores.ValidId(text));
}
