using Couch.Core.Browse;
using Couch.Media;
using Couch.Media.Browse;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Parsing;
using Couch.Tests.Fakes;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Media;

/// <summary>The films and shows grids' sort and filter, and TMDB's full record kept in media.db's side table.</summary>
public sealed class MediaBrowseTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);

    private sealed record Item(string Title, int AddedDaysAgo, int? Year, double? Rating, bool Watched, params string[] Genres);

    private static readonly Item[] Items =
    [
        new("Heat", 30, 1995, 7.9, true, "Crime", "Drama"),
        new("Alien", 2, 1979, 8.2, false, "Horror", "Science Fiction"),
        new("Arrival", 10, 2016, null, false, "Science Fiction", "Drama"),
        new("Home Video", 1, null, null, false),
    ];

    private static MediaFacts Facts(Item i) => new(i.Title, Now.AddDays(-i.AddedDaysAgo), i.Year, i.Rating, i.Watched, i.Genres);

    private static string[] Titles(MediaView view) => [.. MediaBrowse.Apply(Items, view, Facts).Select(i => i.Title)];

    [Fact]
    public void Each_sort_orders_as_its_name_says_with_unknowns_last()
    {
        Assert.Equal(["Alien", "Arrival", "Heat", "Home Video"], Titles(MediaView.Default));
        Assert.Equal(["Home Video", "Alien", "Arrival", "Heat"], Titles(MediaView.Default with { Sort = MediaSortOrder.RecentlyAdded }));
        Assert.Equal(["Arrival", "Heat", "Alien", "Home Video"], Titles(MediaView.Default with { Sort = MediaSortOrder.Year }));
        Assert.Equal(["Alien", "Heat", "Arrival", "Home Video"], Titles(MediaView.Default with { Sort = MediaSortOrder.Rating }));
    }

    [Fact]
    public void Recently_watched_and_shortest_first_put_the_unknown_last()
    {
        MediaFacts More(Item i) => Facts(i) with
        {
            LastWatchedUtc = i.Title switch { "Heat" => Now.AddDays(-20), "Arrival" => Now.AddDays(-1), _ => null },
            Minutes = i.Title switch { "Heat" => 170, "Alien" => 117, "Arrival" => 116, _ => null },
        };
        string[] Sorted(MediaSortOrder s) => [.. MediaBrowse.Apply(Items, MediaView.Default with { Sort = s }, More).Select(i => i.Title)];
        Assert.Equal(["Arrival", "Heat", "Alien", "Home Video"], Sorted(MediaSortOrder.RecentlyWatched));
        Assert.Equal(["Arrival", "Alien", "Heat", "Home Video"], Sorted(MediaSortOrder.Length));
        // Kept in views.json by name, like the others.
        Assert.Equal(MediaSortOrder.Length, MediaView.Decode(new MediaView(MediaSortOrder.Length, new MediaFilter()).Encode()).Sort);
    }

    [Fact]
    public void The_sort_sheet_offers_the_extra_orders_only_with_the_setting()
    {
        Assert.Equal(4, Couch.Shell.Pages.Media.MediaGridViewModel.SortsFor(Couch.Shell.Pages.Media.MediaGridKind.Films, more: false).Count);
        Assert.Equal([MediaSortOrder.RecentlyWatched, MediaSortOrder.Length],
            Couch.Shell.Pages.Media.MediaGridViewModel.SortsFor(Couch.Shell.Pages.Media.MediaGridKind.Films, more: true).Skip(4));
        Assert.Equal([MediaSortOrder.RecentlyWatched],
            Couch.Shell.Pages.Media.MediaGridViewModel.SortsFor(Couch.Shell.Pages.Media.MediaGridKind.Shows, more: true).Skip(4));
        Assert.Equal("Shortest first", Couch.Shell.Pages.Media.MediaGridViewModel.SortName(MediaSortOrder.Length));
    }

    [Fact]
    public void A_remembered_extra_sort_falls_back_to_the_default_once_the_setting_is_off()
    {
        var films = Couch.Shell.Pages.Media.MediaGridKind.Films;
        var remembered = new MediaView(MediaSortOrder.Length, new MediaFilter { UnwatchedOnly = true });
        Assert.Equal(remembered, Couch.Shell.Pages.Media.MediaGridViewModel.Offered(remembered, films, more: true));
        var off = Couch.Shell.Pages.Media.MediaGridViewModel.Offered(remembered, films, more: false);
        Assert.Equal(MediaView.Default.Sort, off.Sort);
        Assert.True(off.Filter.UnwatchedOnly); // the filter stays
        // Shows never offer Shortest first, even with the setting on.
        Assert.Equal(MediaView.Default.Sort, Couch.Shell.Pages.Media.MediaGridViewModel.Offered(remembered, Couch.Shell.Pages.Media.MediaGridKind.Shows, more: true).Sort);
        var rating = MediaView.Default with { Sort = MediaSortOrder.Rating };
        Assert.Equal(rating, Couch.Shell.Pages.Media.MediaGridViewModel.Offered(rating, films, more: false));
    }

    [Fact]
    public void Unwatched_and_genre_narrow_together()
    {
        Assert.Equal(["Alien", "Arrival", "Home Video"], Titles(new MediaView(MediaSortOrder.Name, new MediaFilter { UnwatchedOnly = true })));
        Assert.Equal(["Arrival"], Titles(new MediaView(MediaSortOrder.Name, new MediaFilter { UnwatchedOnly = true, Genre = "drama" })));
        Assert.Equal(["Drama", "Science Fiction", "Crime", "Horror"], MediaBrowse.Genres(Items, Facts));
    }

    [Fact]
    public void A_view_round_trips_and_is_remembered()
    {
        var view = new MediaView(MediaSortOrder.Rating, new MediaFilter { UnwatchedOnly = true, Genre = "Action & Adventure" });
        Assert.Equal(view, MediaView.Decode(view.Encode()));
        Assert.Equal(MediaView.Default, MediaView.Decode("sort=Loudest"));
        var files = new FakeFileSystem();
        new ViewMemory(files, @"C:\m\views.json").Set(MediaView.FilmsKey, view.Encode());
        Assert.Equal(view, MediaView.Decode(new ViewMemory(files, @"C:\m\views.json").Get(MediaView.FilmsKey)));
        Assert.Null(new ViewMemory(files, @"C:\m\views.json").Get(MediaView.ShowsKey)); // each grid its own
    }
}

/// <summary>TMDB's full record: asked once per matched film, kept, and media.db stays openable by an older Maru.</summary>
public sealed class MediaExtrasTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly DateTime _now = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);
    private readonly FakeMediaFileSystem _fs = new();

    public void Dispose() => SqliteConnection.ClearAllPools();

    private sealed class FakeTmdb : IMetadataClient
    {
        public int ExtrasAsked { get; private set; }
        public bool IsAvailable => true;
        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) =>
            Task.FromResult<RemoteFilm?>(new RemoteFilm(348, title, year, "In space.", null, null) { Genres = ["Horror"] });
        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
        public Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default)
        {
            ExtrasAsked++;
            return Task.FromResult<RemoteExtras?>(new RemoteExtras(117, new AgeRating("GB", "15"), ["Sigourney Weaver", "Tom Skerritt"], 8091, "Alien Collection", ImdbId: "tt0078748"));
        }
    }

    [Fact]
    public async Task A_matched_film_gets_its_certification_runtime_cast_and_collection_once()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        _fs.Add(@"D:\Films\Alien (1979).mkv");
        new MediaIndexer(_fs, db, ListSink.Logger(_log), new FilenameParser(2027)).Update([@"D:\Films"]);
        var tmdb = new FakeTmdb();

        await new MediaMatcher(db, tmdb, _fs, ListSink.Logger(_log), () => _now).MatchAsync();
        await new MediaMatcher(db, tmdb, _fs, ListSink.Logger(_log), () => _now).MatchAsync();

        var x = Assert.Single(db.Films()).Extras;
        Assert.Equal(1, tmdb.ExtrasAsked); // kept: not asked on every scan
        Assert.Equal(117, x.RuntimeMinutes);
        Assert.Equal("15", x.Certification!.Badge);
        Assert.Equal("tt0078748", x.ImdbId);
        Assert.Null(x.Rating); // IMDb's list has not been read yet
        Assert.Equal(["Sigourney Weaver", "Tom Skerritt"], x.CastNames);
        Assert.Equal((8091, "Alien Collection"), (x.CollectionId, x.CollectionName));
        Assert.NotNull(x.CheckedUtc);
    }

    [Fact]
    public async Task A_client_without_full_records_saves_that_it_asked()
    {
        using var db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);
        _fs.Add(@"D:\Films\Alien (1979).mkv");
        new MediaIndexer(_fs, db, ListSink.Logger(_log), new FilenameParser(2027)).Update([@"D:\Films"]);
        // The interface's own answer (no full records): nothing to show, and not asked again.
        await new MediaMatcher(db, new OfflineButMatching(), _fs, ListSink.Logger(_log), () => _now).MatchAsync();
        var x = Assert.Single(db.Films()).Extras;
        Assert.Null(x.Certification);
        Assert.NotNull(x.CheckedUtc);
    }

    private sealed class OfflineButMatching : IMetadataClient
    {
        public bool IsAvailable => true;
        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(new RemoteFilm(1, title, year, null, null, null));
        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
    }

    [Fact]
    public void An_older_media_library_opens_at_its_version_and_keeps_working_for_the_older_Maru()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "media.db");
        try
        {
            using (var db = MediaDatabase.Open(path, ListSink.Logger(_log), () => _now))
            {
                long id = db.EnsureFilm("Alien", 1979);
                db.SetFilmExtras(id, new MediaExtras(117, new AgeRating("GB", "15"), CheckedUtc: _now));
                Assert.Equal(MediaDatabase.SchemaVersion, db.Version); // the side table is not a schema step
            }
            // The older build reads films as before, and its films query sees no new column.
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT id, title, year, tmdb_id, overview, poster, fanart, match_checked_utc, added_utc, genres FROM films";
                using var r = cmd.ExecuteReader();
                Assert.True(r.Read());
                Assert.Equal("Alien", r.GetString(1));
                Assert.Equal(10, r.FieldCount);
            }
            using (var again = MediaDatabase.Open(path, ListSink.Logger(_log), () => _now))
                Assert.Equal("15", again.Films().Single().Extras.Certification!.Badge);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
