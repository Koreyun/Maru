using Couch.Media;
using Couch.Media.Data;
using Couch.Media.Parsing;
using Couch.Media.Playback;
using Couch.Media.Scanning;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>Round 3 of the bug hunt (2026-12-17): what a person did with a film outlives its file's name.</summary>
public sealed class MediaHuntTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly FakeMediaFileSystem _fs = new();
    private readonly MediaDatabase _db;
    private readonly DateTime _now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public MediaHuntTests() => _db = MediaDatabase.OpenInMemory(ListSink.Logger(_log), () => _now);

    public void Dispose() => _db.Dispose();

    private void Index(params string[] folders) =>
        new MediaIndexer(_fs, _db, ListSink.Logger(_log), new FilenameParser(maxYear: 2027)).Update(folders);

    [Fact]
    public void Part_two_of_a_story_is_its_own_film_and_takes_nothing_from_part_one()
    {
        const string dir = @"D:\Films\Godfather\";
        string two = dir + "The Godfather Part 2.mkv";
        _fs.Add(dir + "The Godfather.mkv").Add(two).AddText(dir + "The Godfather.nfo", "https://www.themoviedb.org/movie/238").Add(dir + "The Godfather-poster.jpg");
        Assert.Null(Couch.Media.Metadata.NfoReader.ForFilm(_fs, two, ownFolder: false));
        Assert.Null(Couch.Media.Metadata.LocalArtwork.ForFilm(_fs, two, ownFolder: false).Poster);
        _fs.Add(dir + "The Godfather Part 2-poster.jpg");
        Assert.Equal(dir + "The Godfather Part 2-poster.jpg", Couch.Media.Metadata.LocalArtwork.ForFilm(_fs, two, ownFolder: false).Poster);

        // Half of one film still shares its film's.
        foreach (string half in new[] { "The Godfather cd2.mkv", "The Godfather (1972) part 2.mkv" })
        {
            string name = half.StartsWith("The Godfather (") ? "The Godfather (1972)" : "The Godfather";
            _fs.AddText(dir + name + ".nfo", "https://www.themoviedb.org/movie/238").Add(dir + name + "-poster.jpg");
            Assert.Equal(dir + name + ".nfo", Couch.Media.Metadata.NfoReader.ForFilm(_fs, dir + half, ownFolder: false)?.Path);
            Assert.Equal(dir + name + "-poster.jpg", Couch.Media.Metadata.LocalArtwork.ForFilm(_fs, dir + half, ownFolder: false).Poster);
        }
    }

    private PlayState StateOf(string path) => _db.GetPlayState(_db.FileByPath(path)!.Id);

    // ---- round 5: names ----

    private IEnumerable<(string, int?)> FilmNames => _db.Films().Select(f => (f.Title, f.Year)).OrderBy(f => f.Title);
    private IEnumerable<(string, int?)> ShowNames => _db.Shows().Select(f => (f.Title, f.Year)).OrderBy(f => f.Title);

    [Theory]
    [InlineData("The Matrix Trilogy (1999-2003)")]
    [InlineData("Matrix Films 2003")]
    public void Films_in_a_collection_folder_with_a_year_stay_films_of_their_own(string folder)
    {
        _fs.Add($@"D:\Films\{folder}\The Matrix.mkv", 1).Add($@"D:\Films\{folder}\The Matrix Reloaded.mkv", 2).Add($@"D:\Films\{folder}\The Matrix Revolutions.mkv", 3);
        Index(@"D:\Films");
        Assert.Equal([("The Matrix", null), ("The Matrix Reloaded", null), ("The Matrix Revolutions", null)], FilmNames);
    }

    [Fact]
    public void One_films_own_folder_still_names_every_copy_in_it()
    {
        _fs.Add(@"D:\Films\Alien (1979)\Alien.mkv", 1).Add(@"D:\Films\Alien (1979)\Alien Directors Version.mkv", 2).Add(@"D:\Films\Heat (1995)\grp-heat.mkv", 3);
        Index(@"D:\Films");
        Assert.Equal([("Alien", 1979), ("Heat", 1995)], FilmNames);
    }

    [Theory]
    [InlineData("L\u00e9on (1994)", "Leon.mkv", "Leon Making Of.mkv")]
    [InlineData("Ocean's Eleven (2001)", "Oceans Eleven.mkv", "Oceans Eleven Commentary.mkv")]
    [InlineData("The Matrix (1999)", "Matrix.mkv", "Matrix Making Of.mkv")]
    [InlineData("The Lord of the Rings (2001)", "lotr pt1.mkv", "lotr pt2.mkv")]
    public void One_films_folder_spelled_another_way_is_still_one_film(string folder, string a, string b)
    {
        _fs.Add($@"D:\Films\{folder}\{a}", 1);
        Index(@"D:\Films");
        var first = Assert.Single(_db.Films());
        _fs.Add($@"D:\Films\{folder}\{b}", 2);
        Index(@"D:\Films");
        Assert.Equal((first.Id, first.Title, first.Year), Assert.Single(_db.Films().Select(f => (f.Id, f.Title, f.Year))));
        Assert.NotNull(first.Year);
    }

    [Fact]
    public void A_film_a_person_identified_is_not_split()
    {
        _fs.Add(@"D:\Films\Disney (2023)\Frozen.mkv", 1);
        Index(@"D:\Films");
        var film = Assert.Single(_db.Films());
        _db.PinFilm(film.Id, 109445, "Frozen", 2013);
        _fs.Add(@"D:\Films\Disney (2023)\Moana.mkv", 2);
        Index(@"D:\Films");
        Assert.Equal(film.Id, _db.FileByPath(@"D:\Films\Disney (2023)\Frozen.mkv")!.FilmId);
        Assert.NotNull(_db.FilmPin(_db.Films().Single(f => f.Id == film.Id)));
    }

    [Fact]
    public void A_film_given_its_own_name_back_lets_the_other_films_details_go()
    {
        _fs.Add(@"D:\Films\Films 2023\Barbie.mkv", 1);
        Index(@"D:\Films");
        long id = _db.Films()[0].Id;
        _db.SetFilmDetails(id, new MediaDetails(TmdbId: 5, Overview: "Some other film of 2023."));
        _db.MarkFilmChecked(id);
        _fs.Add(@"D:\Films\Films 2023\Oppenheimer.mkv", 2);
        Index(@"D:\Films");
        var barbie = _db.Films().Single(f => f.Title == "Barbie");
        Assert.Equal((id, null, null, null), (barbie.Id, barbie.TmdbId, barbie.Overview, barbie.MatchCheckedUtc)); // looked up again by its own name
    }

    [Fact]
    public void An_episode_wrongly_taken_by_a_4K_file_goes_back_to_its_own_file()
    {
        string own = @"D:\TV\Show\Show.S01E04.mkv", wide = @"D:\TV\Show\Show.S01E03-4K.mkv";
        _fs.Add(own, 1).Add(wide, 2);
        Index(@"D:\TV");
        long Id(string p) => _db.FileByPath(p)!.Id;
        long four = _db.EpisodesOfFile(Id(own)).Single();
        _db.LinkEpisode(four, Id(wide)); // as an older Maru read "-4K"
        _db.SetParsedBy(0);
        Index(@"D:\TV");
        Assert.Equal(Id(own), _db.EpisodeFile(four));
        Assert.Equal([3, 4], _db.Episodes(_db.Shows()[0].Id).Select(x => x.Number).Order());
    }

    [Fact]
    public void Two_shows_of_one_name_loose_in_one_folder_stay_two()
    {
        _fs.Add(@"D:\TV\Downloads\House.of.Cards.1990.S01E01.mkv", 1).Add(@"D:\TV\Downloads\House.of.Cards.S01E01.mkv", 2);
        Index(@"D:\TV");
        Assert.Equal(2, _db.Shows().Count);
    }

    [Fact]
    public void A_collection_that_grows_lets_its_first_film_go_back_to_its_own_name()
    {
        _fs.Add(@"D:\Films\Films 2023\Barbie.mkv", 1);
        Index(@"D:\Films");
        long id = _db.FileByPath(@"D:\Films\Films 2023\Barbie.mkv")!.Id;
        _db.SavePlayState(id, new PlayState(600, 7000, 0, _now));
        _fs.Add(@"D:\Films\Films 2023\Oppenheimer.mkv", 2);
        Index(@"D:\Films");
        Assert.Equal([("Barbie", null), ("Oppenheimer", null)], FilmNames);
        Assert.Equal(600, _db.GetPlayState(id).ResumeSeconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_show_whose_files_name_the_year_only_now_and_then_is_one_show(bool yearLast)
    {
        string with = @"D:\TV\The Flash\Season 1\The.Flash.2014.S01E01.mkv", without = @"D:\TV\The Flash\Season 2\The.Flash.S02E01.mkv";
        _fs.Add(yearLast ? without : with, 1);
        Index(@"D:\TV");
        _fs.Add(yearLast ? with : without, 2);
        Index(@"D:\TV");
        Assert.Equal([("The Flash", 2014)], ShowNames);
        Assert.Equal([1, 2], _db.Seasons(_db.Shows()[0].Id).Select(s => s.Number).Order());
    }

    [Fact]
    public void Two_shows_of_one_name_in_folders_of_their_own_stay_two()
    {
        _fs.Add(@"D:\TV\Battlestar Galactica\Season 1\S01E01.mkv", 1).Add(@"D:\TV\Battlestar Galactica (2003)\Season 1\S01E01.mkv", 2);
        Index(@"D:\TV");
        Assert.Equal([("Battlestar Galactica", null), ("Battlestar Galactica", 2003)], ShowNames.OrderBy(s => s.Item2 ?? 0));
    }

    [Fact]
    public void Files_filed_by_older_rules_are_filed_again_once_and_keep_what_was_watched()
    {
        // As an older Maru left them.
        string[] matrix = [@"D:\Films\The Matrix Trilogy (1999-2003)\The Matrix.mkv", @"D:\Films\The Matrix Trilogy (1999-2003)\The Matrix Reloaded.mkv"];
        string bad = @"D:\TV\Breaking Bad (2008-2013)\Season 1\S01E01-4K.mkv", ep = @"D:\TV\Show\Season 1\Show - Ep05.mkv", two = @"D:\TV\Show\Season 1\Show.S01E01.S01E02.mkv";
        foreach (var (p, i) in matrix.Append(bad).Append(ep).Append(two).Select((p, i) => (p, i))) _fs.Add(p, 100 + i);
        Index(@"D:\Films", @"D:\TV");
        _db.SetParsedBy(0);
        long Id(string p) => _db.FileByPath(p)!.Id;
        long trilogy = _db.EnsureFilm("The Matrix Trilogy (1999", 2003), epFilm = _db.EnsureFilm("Show - Ep05", null);
        foreach (var p in matrix) _db.LinkFilm(Id(p), trilogy, null);
        foreach (long e in _db.EpisodesOfFile(Id(ep))) _db.UnlinkEpisode(e);
        _db.LinkFilm(Id(ep), epFilm, null);
        foreach (long e in _db.EpisodesOfFile(Id(bad))) _db.UnlinkEpisode(e);
        long show = _db.EnsureShow("Breaking Bad (2008", 2013);
        _db.LinkEpisode(_db.EnsureEpisode(show, 1, 1), Id(bad));
        _db.LinkEpisode(_db.EnsureEpisode(show, 1, 4), Id(bad));
        _db.UnlinkEpisode(_db.EpisodesOfFile(Id(two)).Last());
        _db.PruneEmpty();
        _db.SetShowDetails(show, new MediaDetails(Overview: "A teacher."));
        _db.SavePlayState(Id(bad), new PlayState(null, 3000, 1, _now));

        Index(@"D:\Films", @"D:\TV");

        Assert.Equal([("The Matrix", null), ("The Matrix Reloaded", null)], FilmNames);
        Assert.Equal([("Breaking Bad", 2008), ("Show", null)], ShowNames);
        var bb = _db.Shows().Single(s => s.Title == "Breaking Bad");
        Assert.Equal(show, bb.Id); // the same row, renamed; looked up again by its right name
        Assert.Null(bb.Overview);
        Assert.Equal([1], _db.Episodes(bb.Id).Select(x => x.Number)); // no episode 4 from "4K"
        Assert.Equal([1, 2, 5], _db.Episodes(_db.Shows().Single(s => s.Title == "Show").Id).Select(x => x.Number).Order());
        Assert.True(_db.GetPlayState(Id(bad)).Watched);

        // Once: what a person does after that is not undone by the next look.
        Assert.Single(_log, l => l.Contains("filed again"));
        Index(@"D:\Films", @"D:\TV");
        Assert.Single(_log, l => l.Contains("filed again"));
    }

    [Fact]
    public void A_renamed_film_keeps_its_resume_point_and_number()
    {
        _fs.Add(@"D:\Films\Alien.mkv", 5000).Add(@"D:\Films\Heat (1995).mkv", 6000);
        Index(@"D:\Films");
        long id = _db.FileByPath(@"D:\Films\Alien.mkv")!.Id;
        var state = new PlayState(600, 7000, 1, _now);
        _db.SavePlayState(id, state);

        _fs.Files.Remove(@"D:\Films\Alien.mkv");
        _fs.Add(@"D:\Films\Alien (1979)\Alien (1979).mkv", 5000);
        Index(@"D:\Films");

        Assert.Equal(id, _db.FileByPath(@"D:\Films\Alien (1979)\Alien (1979).mkv")!.Id);
        Assert.Equal(state, _db.GetPlayState(id));
        Assert.Equal([("Alien", (int?)1979), ("Heat", 1995)], _db.Films().Select(f => (f.Title, f.Year)).OrderBy(f => f.Title));
    }

    [Fact]
    public void Files_that_cannot_be_told_apart_are_not_taken_for_each_other()
    {
        _fs.Add(@"D:\Films\Alien (1979).mkv", 5000).Add(@"D:\Films\Heat (1995).mkv", 5000);
        Index(@"D:\Films");
        _db.SavePlayState(_db.FileByPath(@"D:\Films\Alien (1979).mkv")!.Id, new PlayState(null, 7000, 1, _now));

        _fs.Files.Clear();
        _fs.Add(@"D:\Films\Big (1988).mkv", 5000);
        Index(@"D:\Films");

        Assert.Equal(PlayState.None, StateOf(@"D:\Films\Big (1988).mkv"));
    }

    [Fact]
    public void A_renamed_show_folder_keeps_what_was_watched()
    {
        _fs.Add(@"D:\Shows\Dark\Season 1\S01E01.mkv", 1).Add(@"D:\Shows\Dark\Season 1\S01E02.mkv", 2);
        Index(@"D:\Shows");
        _db.SavePlayState(_db.FileByPath(@"D:\Shows\Dark\Season 1\S01E01.mkv")!.Id, new PlayState(null, 3000, 1, _now));

        _fs.Files.Clear();
        _fs.Add(@"D:\Shows\Dark (2017)\Season 1\S01E01.mkv", 1).Add(@"D:\Shows\Dark (2017)\Season 1\S01E02.mkv", 2);
        Index(@"D:\Shows");

        var show = Assert.Single(_db.Shows());
        Assert.Equal(2017, show.Year);
        var episodes = _db.Episodes(show.Id);
        Assert.Equal([true, false], episodes.OrderBy(e => e.Number).Select(e => _db.GetPlayState(e.FileId!.Value).Watched));
    }

    [Theory]
    [InlineData(false)] // the better copy stands beside the old one
    [InlineData(true)]  // or took its place between two scans
    public void A_better_copy_of_a_watched_episode_is_watched_too(bool replaced)
    {
        const string old = @"D:\Shows\Severance\Season 1\Severance S01E01 720p.mkv", better = @"D:\Shows\Severance\Season 1\Severance S01E01 1080p.mkv";
        _fs.Add(old, 10);
        Index(@"D:\Shows");
        _db.SavePlayState(_db.FileByPath(old)!.Id, new PlayState(null, 3000, 1, _now));

        if (replaced) _fs.Files.Remove(old);
        _fs.Add(better, 20);
        Index(@"D:\Shows");

        var ep = Assert.Single(_db.Episodes(_db.Shows().Single().Id));
        Assert.Equal(better, _db.FileById(ep.FileId!.Value)!.Path);
        Assert.True(_db.GetPlayState(ep.FileId!.Value).Watched);
    }

    [Fact]
    public void Deleting_the_copy_that_was_watched_leaves_the_episode_watched()
    {
        const string old = @"D:\Shows\Severance\Season 1\Severance S01E01 720p.mkv", better = @"D:\Shows\Severance\Season 1\Severance S01E01 1080p.mkv";
        _fs.Add(old, 10);
        Index(@"D:\Shows");
        _fs.Add(better, 20);
        Index(@"D:\Shows");
        _db.SavePlayState(_db.FileByPath(better)!.Id, new PlayState(null, 3000, 1, _now));

        _fs.Files.Remove(better);
        Index(@"D:\Shows");

        Assert.True(StateOf(old).Watched);
    }

    [Fact]
    public void A_new_film_or_show_never_takes_the_watchlist_place_of_a_deleted_one()
    {
        _fs.Add(@"D:\M\Heat (1995).mkv", 1).Add(@"D:\M\Alien (1979).mkv", 2).Add(@"D:\M\Dark\Season 1\S01E01.mkv", 3);
        Index(@"D:\M");
        long film = _db.Films().Max(f => f.Id), show = _db.Shows().Single().Id;
        _db.SetOnWatchlist("film", film, true);
        _db.SetOnWatchlist("show", show, true);

        foreach (var f in _db.FilesOfFilm(film)) _fs.Files.Remove(f.Path);
        _fs.Files.Remove(@"D:\M\Dark\Season 1\S01E01.mkv");
        Index(@"D:\M");
        _fs.Add(@"D:\M\Big (1988).mkv", 4).Add(@"D:\M\Severance\Season 1\S01E01.mkv", 5);
        Index(@"D:\M");

        Assert.NotEqual(film, _db.Films().Single(f => f.Title == "Big").Id);
        Assert.NotEqual(show, _db.Shows().Single().Id);
        Assert.Empty(_db.Watchlist());
    }

    // ---- subtitles and chapters ----

    private static MediaTrack Sub(int id, string? lang, bool selected = false, bool forced = false, bool external = false) =>
        new(id, TrackKind.Subtitle, null, lang, "subrip", false, forced, external, selected, null);

    [Fact]
    public void Downloaded_subtitles_are_the_ones_shown_the_next_time()
    {
        var kept = new FileSettings { SubtitleChosen = true, SubtitleTrack = int.MaxValue, SubtitleLanguage = "eng" };
        Assert.Equal(new TrackChoice.SubtitlePick(3), TrackChoice.Subtitle([Sub(1, "eng", forced: true), Sub(2, "eng"), Sub(3, "eng", external: true)], kept, null, "eng"));
        // Their file is gone: the whole track inside, before the forced lines.
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle([Sub(1, "eng", forced: true), Sub(2, "eng")], kept, null, "eng"));
    }

    [Fact]
    public void A_subtitle_file_beside_the_film_with_no_language_in_its_name_is_shown()
    {
        Assert.Null(TrackChoice.Subtitle([Sub(1, null, selected: true, external: true)], null, "eng", "eng"));
        // One in the language asked for goes first, and one that names another language stays off.
        Assert.Equal(new TrackChoice.SubtitlePick(2), TrackChoice.Subtitle([Sub(1, null, selected: true, external: true), Sub(2, "eng")], null, "eng", "eng"));
        Assert.Equal(new TrackChoice.SubtitlePick(null), TrackChoice.Subtitle([Sub(1, "kor", selected: true, external: true)], null, "eng", "eng"));
    }

    [Fact]
    public void Skip_intro_never_skips_the_film()
    {
        var length = TimeSpan.FromMinutes(100);
        Assert.Empty(IntroChapters.Find([new(TimeSpan.Zero, "Intro")], length));
        Assert.Empty(IntroChapters.Find([new(TimeSpan.Zero, "Opening"), new(TimeSpan.FromMinutes(12), "Chapter 2")], length));
        Assert.Single(IntroChapters.Find([new(TimeSpan.Zero, "Opening"), new(TimeSpan.FromMinutes(2), "Chapter 2")], length));
    }
}
