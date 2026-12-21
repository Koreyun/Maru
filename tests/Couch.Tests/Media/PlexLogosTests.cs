using System.Text.Json;
using Couch.Media.Metadata;
using Couch.Media.Plex;
using Couch.Shell.Pages.Plex;

namespace Couch.Tests.Media;

/// <summary>
/// seen on a TV, 2026-12-14: Plex titles (X-Men) had no logo on the Watch shelf, while a media
/// folder's (Blade Runner 2049) did. The server's Guid list names the TMDB title; its logo is
/// asked of TMDB once and kept.
/// </summary>
public class PlexLogosTests
{
    [Fact]
    public void An_items_tmdb_id_comes_from_its_guid_list()
    {
        var item = PlexJson.Item(JsonDocument.Parse("""
            {"ratingKey":"7","type":"movie","title":"X-Men","Guid":[{"id":"imdb://tt0120903"},{"id":"tmdb://36657"},{"id":"tvdb://1"}]}
            """).RootElement)!;
        Assert.Equal(36657, item.TmdbId);
        var none = PlexJson.Item(JsonDocument.Parse("""{"ratingKey":"8","type":"movie","title":"Home video"}""").RootElement)!;
        Assert.Null(none.TmdbId);
    }

    private sealed class Tmdb : IMetadataClient
    {
        public List<string> Asked { get; } = [];
        public bool IsAvailable => true;
        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);
        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
        public Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default)
        {
            Asked.Add("movie " + tmdbId);
            return Task.FromResult<RemoteExtras?>(new RemoteExtras(null, null, [], LogoUrl: tmdbId == 36657 ? "https://image.tmdb.org/t/p/w500/xmen.png" : null));
        }
        public Task<RemoteExtras?> GetShowExtrasAsync(int tmdbId, CancellationToken ct = default)
        {
            Asked.Add("tv " + tmdbId);
            return Task.FromResult<RemoteExtras?>(new RemoteExtras(null, null, [], LogoUrl: "https://image.tmdb.org/t/p/w500/show.png"));
        }
    }

    [Fact]
    public async Task Logos_are_asked_of_tmdb_once_and_kept_for_next_time()
    {
        string file = Path.Combine(Path.GetTempPath(), "maru-tests", Guid.NewGuid().ToString("N"), "logos.json");
        var films = new[]
        {
            new PlexItem("1", "movie", "X-Men") { TmdbId = 36657 },
            new PlexItem("2", "movie", "No logo") { TmdbId = 5 },
            new PlexItem("3", "show", "A show") { TmdbId = 1399 },
            new PlexItem("4", "movie", "Home video"),
        };
        var tmdb = new Tmdb();
        var logos = new PlexLogos(file);
        int version = logos.Version;
        Assert.Null(logos.Get(films[0]));

        await logos.FetchAsync(films, () => tmdb, Serilog.Core.Logger.None);

        Assert.Equal("https://image.tmdb.org/t/p/w500/xmen.png", logos.Get(films[0]));
        Assert.Equal("", logos.Get(films[1])); // asked: TMDB has none
        Assert.Equal("https://image.tmdb.org/t/p/w500/show.png", logos.Get(films[2]));
        Assert.Null(logos.Get(films[3]));
        Assert.True(logos.Version > version);
        Assert.Equal(["movie 36657", "movie 5", "tv 1399"], tmdb.Asked);

        // Asked once: again, and after a restart, nothing goes to TMDB.
        await logos.FetchAsync(films, () => tmdb, Serilog.Core.Logger.None);
        var again = new PlexLogos(file);
        await again.FetchAsync(films, () => tmdb, Serilog.Core.Logger.None);
        Assert.Equal(3, tmdb.Asked.Count);
        Assert.Equal("https://image.tmdb.org/t/p/w500/xmen.png", again.Get(films[0]));
    }

    /// <summary>
    /// rc.49 on seen on a TV, 2026-12-14: the first run asked for 1,256 titles and told the screen
    /// every ten, so Home rebuilt its rows 113 times in 74 s and flashed as if pressed.
    /// </summary>
    [Fact]
    public async Task The_screen_hears_once_however_many_titles_are_asked()
    {
        var many = Enumerable.Range(1, 237).Select(i => new PlexItem(i.ToString(), "movie", "Film " + i) { TmdbId = 1000 + i }).ToList();
        var logos = new PlexLogos(null);
        int heard = 0;
        logos.Changed += () => heard++;

        await logos.FetchAsync(many, () => new Tmdb(), Serilog.Core.Logger.None);

        Assert.Equal(1, heard);
        Assert.Equal("", logos.Get(many[^1]));
    }
}
