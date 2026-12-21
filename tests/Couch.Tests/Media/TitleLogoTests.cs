using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>
/// A film's or show's title logo from TMDB (visual upgrade 3): picked from the extras' images,
/// kept with the extras, and asked for once more for anything whose extras came before logos.
/// </summary>
public class TitleLogoTests
{
    private readonly List<string> _log = [];
    private static readonly DateTime Now = new(2026, 11, 20, 3, 0, 0, DateTimeKind.Utc);

    private const string Movie = """
        { "id": 348, "runtime": 117,
          "images": { "logos": [
            { "file_path": "/fr.png", "iso_639_1": "fr", "vote_average": 9.0, "width": 900 },
            { "file_path": "/plain.png", "iso_639_1": null, "vote_average": 8.0, "width": 800 },
            { "file_path": "/en-low.png", "iso_639_1": "en", "vote_average": 4.0, "width": 1200 },
            { "file_path": "/en-best.png", "iso_639_1": "en", "vote_average": 5.3, "width": 600 } ] } }
        """;

    [Fact]
    public void The_logo_is_an_English_one_first_the_best_voted_then_one_with_no_words()
    {
        Assert.Equal(TmdbClient.ImageBase + "w500/en-best.png", TmdbClient.ParseFilmExtras(Movie, "CA")!.LogoUrl);
        string noEnglish = Movie.Replace("\"en\"", "\"de\"");
        Assert.Equal(TmdbClient.ImageBase + "w500/plain.png", TmdbClient.ParseFilmExtras(noEnglish, "CA")!.LogoUrl);
        Assert.Null(TmdbClient.ParseFilmExtras("""{ "id": 1, "images": { "logos": [] } }""", "CA")!.LogoUrl);
        Assert.Null(TmdbClient.ParseShowExtras("""{ "id": 1 }""", "CA")!.LogoUrl);
    }

    [Fact]
    public void The_logo_is_kept_with_the_extras_and_none_is_told_from_never_asked()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => Now);
        long alien = db.EnsureFilm("Alien", 1979), heat = db.EnsureFilm("Heat", 1995), old = db.EnsureFilm("Ran", 1985);
        db.SetFilmExtras(alien, new MediaExtras(117, null, CheckedUtc: Now, LogoUrl: TmdbClient.ImageBase + "w500/a.png"));
        db.SetFilmExtras(heat, new MediaExtras(170, null, CheckedUtc: Now, LogoUrl: ""));
        db.SetFilmExtras(old, new MediaExtras(160, null, CheckedUtc: Now));
        var films = db.Films().ToDictionary(f => f.Title);

        Assert.Equal(TmdbClient.ImageBase + "w500/a.png", films["Alien"].Extras.Logo);
        Assert.True(films["Heat"].Extras.LogoAsked);
        Assert.Null(films["Heat"].Extras.Logo);
        Assert.False(films["Ran"].Extras.LogoAsked);
    }
}
