using Couch.Core.Browse;
using Couch.Library.Metadata;
using Couch.Media.Metadata;

namespace Couch.Tests.Library;

/// <summary>Age ratings from the Steam store and TMDB, and the rest of a game's store details.</summary>
public sealed class AgeRatingTests
{
    [Theory]
    [InlineData("pegi", "16", "PEGI 16")]
    [InlineData("esrb", "m", "ESRB M")]
    [InlineData("esrb", "e10", "ESRB E10+")]
    [InlineData("usk", "12", "USK 12")]
    [InlineData("oflc", "ma15", "ACB MA 15+")]
    public void A_board_rating_reads_as_its_badge(string board, string value, string badge) =>
        Assert.Equal(badge, AgeRatings.FromBoard(board, value)!.Badge);

    [Theory]
    [InlineData("pegi", "17")]
    [InlineData("esrb", "rp")]
    [InlineData("esrb", "")]
    [InlineData("dejus", "16")]
    public void What_a_board_does_not_give_is_dropped(string board, string value) => Assert.Null(AgeRatings.FromBoard(board, value));

    [Fact]
    public void PEGI_wins_then_ESRB_then_a_plain_minimum_age()
    {
        Assert.Equal(new AgeRating("PEGI", "18"), AgeRatings.PickForGame(new Dictionary<string, string?> { ["esrb"] = "m", ["PEGI"] = "18" }, "17"));
        Assert.Equal(new AgeRating("ESRB", "T"), AgeRatings.PickForGame(new Dictionary<string, string?> { ["esrb"] = "t", ["pegi"] = "rp" }, null));
        Assert.Equal("18+", AgeRatings.PickForGame(new Dictionary<string, string?>(), "18")!.Badge);
        Assert.Null(AgeRatings.PickForGame(new Dictionary<string, string?>(), "0"));
    }

    [Fact]
    public void A_rating_round_trips_through_its_saved_text()
    {
        var r = new AgeRating("GB", "12A");
        Assert.Equal(r, AgeRating.Decode(r.Encode()));
        Assert.Equal("12A", r.Badge); // a film certification is its own name
        Assert.Null(AgeRating.Decode("broken"));
        Assert.Null(AgeRating.Decode(null));
    }

    private const string Appdetails = """
        {"1091500": {"success": true, "data": {
          "type": "game", "name": "Cyberpunk 2077", "required_age": 18,
          "short_description": "Cyberpunk 2077 is an open-world, action-adventure RPG set in the megalopolis of Night City &amp; beyond.<br>",
          "developers": ["CD PROJEKT RED"], "publishers": ["CD PROJEKT RED", "Someone", "Else"],
          "genres": [{"id": "1", "description": "Action"}, {"id": "3", "description": "RPG"}],
          "release_date": {"coming_soon": false, "date": "10 Dec, 2020"},
          "ratings": {"esrb": {"rating": "m", "descriptors": "Blood and Gore"}, "pegi": {"rating": "18"}, "dejus": {"rating": "18"}},
          "screenshots": [{"id": 0, "path_thumbnail": "https://cdn/1.600x338.jpg", "path_full": "https://cdn/1.1920x1080.jpg"},
                          {"id": 1, "path_full": "https://cdn/2.1920x1080.jpg"}]
        }}}
        """;

    [Fact]
    public void The_steam_store_gives_the_synopsis_rating_developer_release_and_screenshots()
    {
        var d = SteamStoreClient.ParseDetails("1091500", Appdetails)!;
        var info = d.Info;
        Assert.Equal("Cyberpunk 2077 is an open-world, action-adventure RPG set in the megalopolis of Night City & beyond.", info.Description);
        Assert.Equal(new AgeRating("PEGI", "18"), info.AgeRating);
        Assert.Equal("CD PROJEKT RED", info.Developer);
        Assert.Equal("CD PROJEKT RED and Someone", info.Publisher);
        Assert.Equal(new DateOnly(2020, 12, 10), info.Released);
        Assert.Equal(2020, info.ReleaseYear);
        Assert.Equal(["https://cdn/1.1920x1080.jpg", "https://cdn/2.1920x1080.jpg"], info.Screenshots);
    }

    [Fact]
    public void A_required_age_as_text_and_no_ratings_still_gives_a_badge()
    {
        var d = SteamStoreClient.ParseDetails("1", """{"1": {"success": true, "data": {"name": "X", "required_age": "16"}}}""")!;
        Assert.Equal("16+", d.AgeRating!.Badge);
        Assert.Null(SteamStoreClient.ParseDetails("2", """{"2": {"success": true, "data": {"name": "Y", "required_age": 0}}}""")!.AgeRating);
    }

    [Theory]
    [InlineData("10 Dec, 2020", 2020, 12, 10)]
    [InlineData("Dec 10, 2020", 2020, 12, 10)]
    [InlineData("3 March 2024", 2024, 3, 3)]
    [InlineData("Q4 2026", 2026, 0, 0)]
    [InlineData("Coming soon", 0, 0, 0)]
    public void Release_dates_read_in_the_stores_spellings(string text, int year, int month, int day)
    {
        var (date, y) = SteamStore.ParseReleaseDate(text);
        Assert.Equal(year == 0 ? null : year, y);
        Assert.Equal(month == 0 ? null : new DateOnly(year, month, day), date);
    }

    private const string TmdbMovie = """
        {"id": 348, "runtime": 117, "imdb_id": "tt0078748", "vote_average": 8.16, "vote_count": 15000,
         "belongs_to_collection": {"id": 8091, "name": "Alien Collection"},
         "release_dates": {"results": [
           {"iso_3166_1": "US", "release_dates": [{"type": 1, "certification": ""}, {"type": 3, "certification": "R"}]},
           {"iso_3166_1": "GB", "release_dates": [{"type": 4, "certification": "18"}, {"type": 3, "certification": "15"}]},
           {"iso_3166_1": "CA", "release_dates": [{"type": 3, "certification": "18A"}]}]},
         "credits": {"cast": [{"name": "Sigourney Weaver"}, {"name": "Tom Skerritt"}, {"name": "Veronica Cartwright"},
                              {"name": "Harry Dean Stanton"}, {"name": "John Hurt"}, {"name": "Ian Holm"}]}}
        """;

    [Fact]
    public void A_films_certification_is_the_viewers_countrys_theatrical_one()
    {
        var gb = TmdbClient.ParseFilmExtras(TmdbMovie, "GB")!;
        Assert.Equal("15", gb.Certification!.Badge);
        Assert.Equal(117, gb.RuntimeMinutes);
        Assert.Equal("tt0078748", gb.ImdbId);
        Assert.Equal(8091, gb.CollectionId);
        Assert.Equal("Alien Collection", gb.CollectionName);
        Assert.Equal(TmdbClient.CastShown, gb.Cast.Count);
        Assert.Equal("R", TmdbClient.ParseFilmExtras(TmdbMovie, "US")!.Certification!.Badge);
        // A country TMDB has nothing for: the US one.
        Assert.Equal("R", TmdbClient.ParseFilmExtras(TmdbMovie, "DE")!.Certification!.Badge);
    }

    [Fact]
    public void Canada_is_the_default_and_the_us_rating_stands_in_when_canada_has_none()
    {
        var options = new TmdbOptions();
        Assert.Equal("CA", options.CertificationCountry);
        var ca = TmdbClient.ParseFilmExtras(TmdbMovie, options.CertificationCountry)!.Certification!;
        Assert.Equal(new AgeRating("CA", "18A"), ca);
        // A Canadian release without a certification: the US one, never the British.
        string noCanada = TmdbMovie.Replace("\"certification\": \"18A\"", "\"certification\": \"\"");
        Assert.Equal(new AgeRating("US", "R"), TmdbClient.ParseFilmExtras(noCanada, "CA")!.Certification);
        var show = TmdbClient.ParseShowExtras("""
            {"content_ratings": {"results": [{"iso_3166_1": "US", "rating": "TV-14"}, {"iso_3166_1": "CA", "rating": "14+"}]}}
            """, "CA")!;
        Assert.Equal("14+", show.Certification!.Badge);
        Assert.Equal(new AgeRating("US", "TV-14"), TmdbClient.ParseShowExtras("""
            {"content_ratings": {"results": [{"iso_3166_1": "GB", "rating": "15"}, {"iso_3166_1": "US", "rating": "TV-14"}]}}
            """, "CA")!.Certification);
    }

    [Fact]
    public void The_rating_country_is_a_setting_shown_in_settings_and_the_PCs_own_by_default()
    {
        Assert.Equal(Couch.Core.Settings.CouchSettings.RegionRatingCountry(), new Couch.Core.Settings.CouchSettings().RatingCountry);
        var info = typeof(Couch.Core.Settings.CouchSettings).GetProperty(nameof(Couch.Core.Settings.CouchSettings.RatingCountry))!
            .GetCustomAttributes(typeof(Couch.Core.Settings.SettingInfoAttribute), false).Cast<Couch.Core.Settings.SettingInfoAttribute>().Single();
        Assert.Equal("Rating country", info.Label);
        Assert.Equal(Couch.Core.Settings.SettingGroup.Watching, info.Group);
        Assert.Contains("CA|Canada", info.Choices!);
        Assert.Contains("US|United States", info.Choices!);
    }

    [Fact]
    public void A_show_reads_its_content_rating_and_imdb_id()
    {
        var film = TmdbClient.ParseFilmExtras("""{"imdb_id": null}""", "US")!;
        Assert.Null(film.ImdbId);
        Assert.Null(film.Certification);
        var show = TmdbClient.ParseShowExtras("""
            {"episode_run_time": [0, 52], "external_ids": {"imdb_id": "tt0096697"},
             "content_ratings": {"results": [{"iso_3166_1": "US", "rating": "TV-MA"}, {"iso_3166_1": "GB", "rating": "15"}]}}
            """, "GB")!;
        Assert.Equal("15", show.Certification!.Badge);
        Assert.Equal(52, show.RuntimeMinutes);
        Assert.Equal("tt0096697", show.ImdbId);
        Assert.Null(TmdbClient.ParseShowExtras("not json", "GB"));
    }

    [Theory]
    [InlineData("en-GB", null, "CA")]
    [InlineData("en-US", null, "CA")]
    [InlineData("de", null, "CA")]
    [InlineData("en-US", "gb", "GB")]
    [InlineData("en-US", "us", "US")]
    [InlineData("en-US", "", "CA")]
    public void The_certification_country_is_the_region_else_canada(string language, string? region, string expected) =>

        Assert.Equal(expected, new TmdbOptions { Language = language, Region = region }.CertificationCountry);
}
