using Couch.Core.Browse;
using Couch.Core.Profiles;
using Couch.Media.Data;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Profiles;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>Cast on the pause screen (FEATURE-RESEARCH item 5): who is in it, and where else in this library.</summary>
public class CastAlsoInTests
{
    private readonly List<string> _log = [];
    private readonly DateTime _now = new(2026, 11, 19, 22, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_cast_comes_with_their_other_films_and_shows_in_this_library()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        long alien = db.EnsureFilm("Alien", 1979), avatar = db.EnsureFilm("Avatar", 2009), ghost = db.EnsureFilm("Ghostbusters", 1984), heat = db.EnsureFilm("Heat", 1995);
        db.SetFilmExtras(alien, new MediaExtras(117, null, Cast: ["Sigourney Weaver", "Tom Skerritt", "John Hurt"], CheckedUtc: _now));
        db.SetFilmExtras(avatar, new MediaExtras(162, null, Cast: ["Sam Worthington", "Sigourney Weaver"], CheckedUtc: _now));
        db.SetFilmExtras(ghost, new MediaExtras(105, null, Cast: ["Bill Murray", "Sigourney Weaver"], CheckedUtc: _now));
        db.SetFilmExtras(heat, new MediaExtras(170, null, Cast: ["Al Pacino"], CheckedUtc: _now));

        var cast = db.CastWithAlsoIn("film", alien, people: 2, perPerson: 2);
        Assert.Equal(["Sigourney Weaver", "Tom Skerritt"], cast.Select(c => c.Name)); // billing order, at most 2
        Assert.Equal(["Avatar", "Ghostbusters"], cast[0].AlsoIn.Select(w => w.Title)); // newest first, never Alien itself
        Assert.Empty(cast[1].AlsoIn);
        Assert.Empty(db.CastWithAlsoIn("film", db.EnsureFilm("Unmatched", 2020))); // no details yet: nothing
    }

    [Fact]
    public void A_film_kept_as_several_versions_is_never_also_in_itself_and_is_named_once()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        long alien = db.EnsureFilm("Alien", 1979), cut = db.EnsureFilm("Alien Director's Cut", 1979);
        long avatar = db.EnsureFilm("Avatar", 2009), avatar4k = db.EnsureFilm("Avatar 4K", 2009);
        db.SetFilmDetails(alien, new MediaDetails(TmdbId: 348));
        db.SetFilmDetails(cut, new MediaDetails(TmdbId: 348));
        db.SetFilmDetails(avatar, new MediaDetails(TmdbId: 19995));
        db.SetFilmDetails(avatar4k, new MediaDetails(TmdbId: 19995));
        foreach (long f in new[] { alien, cut }) db.SetFilmExtras(f, new MediaExtras(117, null, Cast: ["Sigourney Weaver"], CheckedUtc: _now));
        foreach (long f in new[] { avatar, avatar4k }) db.SetFilmExtras(f, new MediaExtras(162, null, Cast: ["Sigourney Weaver"], CheckedUtc: _now));

        var cast = db.CastWithAlsoIn("film", alien);
        Assert.Single(cast[0].AlsoIn); // Avatar once, and never the Director's Cut of what plays
        Assert.Contains(cast[0].AlsoIn[0].Id, new[] { avatar, avatar4k });
    }

    [Fact]
    public void A_Kids_profile_reads_only_titles_inside_its_limits_on_the_pause_screen()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        long moana = db.EnsureFilm("Moana", 2016), alien = db.EnsureFilm("Alien", 1979), zoo = db.EnsureFilm("Zootopia", 2016);
        db.SetFilmExtras(moana, new MediaExtras(107, new AgeRating("CA", "G"), Cast: ["Shared Actor"], CheckedUtc: _now));
        db.SetFilmExtras(alien, new MediaExtras(117, new AgeRating("CA", "18A"), Cast: ["Shared Actor"], CheckedUtc: _now));
        db.SetFilmExtras(zoo, new MediaExtras(108, new AgeRating("CA", "G"), Cast: ["Shared Actor"], CheckedUtc: _now));
        var kid = new UserProfile { Id = "mia", Name = "Mia", Picture = "teal", Kids = true, Limits = new RatingLimits { CanadianFilm = "PG" } };
        var library = new ProfileMediaLibrary(new DatabaseMediaLibrary(db), () => new ProfileScope(kid, new ProfileData(), allowUnrated: false));
        var everyone = new ProfileMediaLibrary(new DatabaseMediaLibrary(db), () => ProfileScope.Everyone);

        Assert.Equal(["Zootopia"], library.Cast("film", moana)[0].AlsoIn.Select(w => w.Title));
        Assert.Equal(["Zootopia", "Alien"], everyone.Cast("film", moana)[0].AlsoIn.Select(w => w.Title));
    }
}
