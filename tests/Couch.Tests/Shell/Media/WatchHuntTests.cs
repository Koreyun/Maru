using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Support;
using Couch.Media.Data;
using Couch.Media.Metadata;
using Couch.Media.Playback;
using Couch.Media.Subtitles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Tests.Fakes;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Media;

/// <summary>Watch and the player, bug hunt 2026-12-17.</summary>
public sealed class WatchHuntTests : IDisposable
{
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Ep2 = @"Shows\Severance\Season 1\Severance S01E02.mkv";
    private const string Ep3 = @"Shows\Severance\Season 1\Severance S01E03.mkv";
    private const string Cd1 = @"Films\Heat (1995)\Heat (1995) cd1.mkv";
    private const string Cd2 = @"Films\Heat (1995)\Heat (1995) cd2.mkv";
    private static readonly PlaybackRules Rules = PlaybackRules.Default;

    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maru-hunt-tests", Guid.NewGuid().ToString("N"));
    private int _closed;

    public void Dispose()
    {
        _w.Dispose();
        try { Directory.Delete(_scratch, recursive: true); } catch (IOException) { }
    }

    private FakePlayer P => _factory.Player;

    private PlayRequest Episode(string path, TimeSpan? at = null)
    {
        var show = _w.Library.Shows().Single();
        return PlayRequest.ForEpisode(show, show.Episodes.Single(x => x.FileId == _w.FileId(path)), at);
    }

    private PlayerViewModel Vm(PlayRequest request, IMediaLibrary? library = null, Action<PlayerViewModel>? with = null)
    {
        var vm = new PlayerViewModel(request, library ?? _w.Library, _factory, Rules, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        vm.Closed += () => _closed++;
        with?.Invoke(vm);
        Assert.True(vm.Start());
        vm.AttachSurface(0x1234);
        return vm;
    }

    // ---- the player ----

    [Fact]
    public void A_stream_that_ends_long_before_its_end_is_a_lost_connection_not_a_watched_episode()
    {
        _w.Add(Ep1, Ep2);
        var vm = Vm(Episode(Ep1) with { Path = "http://server/library/parts/1/file.mkv" });
        P.Playing(900, 2400);
        P.EndsAt(900, 2400);

        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        Assert.Equal("The connection was lost", vm.Problem!.Title);
        Assert.False(_w.State(Ep1).Watched);
        Assert.Equal(900, _w.State(Ep1).ResumeSeconds);
        Assert.Single(P.Calls, c => c.StartsWith("open", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stream_that_ends_at_its_end_is_watched_and_the_next_episode_plays()
    {
        _w.Add(Ep1, Ep2);
        var vm = Vm(Episode(Ep1) with { Path = "http://server/library/parts/1/file.mkv" });
        P.Playing(2390, 2400);
        P.EndsAt(2391, 2400);
        Assert.True(_w.State(Ep1).Watched);
        Assert.Equal(_w.FileId(Ep2), vm.Current.FileId);
    }

    private sealed class Qualities : IStreamChoices
    {
        private string _now = "auto";
        public IReadOnlyList<StreamChoice> Choices(PlayRequest request) => [new("auto", "Automatic"), new("low", "720p")];
        public string Chosen(PlayRequest request) => _now;
        public void Choose(string id) => _now = id;
        public string Address(PlayRequest request, TimeSpan? at) => _now == "auto" ? request.Path : "http://server/low.m3u8";
        public void Stopped() { }
        public void Failed(PlayRequest request, TimeSpan at) { }
    }

    [Fact]
    public void Changing_the_quality_near_the_end_is_still_one_viewing()
    {
        _w.Add(Ep1, Ep2);
        var vm = Vm(Episode(Ep1) with { Path = "http://server/library/parts/1/file.mkv" }, with: v => v.Streams = new Qualities());
        P.Playing(2280, 2400); // 95 %
        vm.Handle(NavAction.Down);
        while (vm.Tab != PanelTab.Quality) vm.Handle(NavAction.Right);
        vm.Handle(NavAction.Activate);
        vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Activate);
        Assert.StartsWith("open low.m3u8", P.Calls[^1]);
        P.Playing(2290, 2400);
        vm.Leave();
        Assert.Equal(1, _w.State(Ep1).PlayCount);
    }

    private sealed class ThreadCheckingLibrary(IMediaLibrary inner) : IMediaLibrary
    {
        public int? CastThread;
        public IReadOnlyList<CastLink> Cast(string kind, long id) { CastThread = Environment.CurrentManagedThreadId; return inner.Cast(kind, id); }
        public IReadOnlyList<FilmItem> Films() => inner.Films();
        public IReadOnlyList<ShowItem> Shows() => inner.Shows();
        public FilmItem? Film(long id) => inner.Film(id);
        public ShowItem? Show(long id) => inner.Show(id);
        public PlayState GetPlayState(long fileId) => inner.GetPlayState(fileId);
        public void SavePlayState(long fileId, PlayState state) => inner.SavePlayState(fileId, state);
        public void SetWatched(IReadOnlyList<long> fileIds, bool watched) => inner.SetWatched(fileIds, watched);
    }

    [Fact]
    public void The_cast_is_read_on_the_thread_the_library_belongs_to()
    {
        _w.Add(Ep1, Ep2);
        var library = new ThreadCheckingLibrary(_w.Library);
        var vm = Vm(Episode(Ep1), library);
        P.Playing(10, 2400);
        P.Paused();
        vm.Tick();
        _w.Now += TimeSpan.FromSeconds(5);
        vm.Tick();
        Assert.Equal(Environment.CurrentManagedThreadId, library.CastThread);
    }

    private SubtitleFinder Finder(FakeSubtitleSearch search) =>
        new(search, new SubtitleFiles(Path.Combine(_scratch, "subtitles")), ListSink.Logger([]), _ => "8e245d9679d31e12");

    [Fact]
    public void The_next_episode_closes_the_subtitle_list_of_the_one_before()
    {
        _w.Add(Ep1, Ep2);
        var search = new FakeSubtitleSearch { Outcome = new(SubtitleProblem.None, [FakeSubtitleSearch.Result(5)], "") };
        var vm = Vm(Episode(Ep1), with: v => v.SubtitleFinder = Finder(search));
        P.Playing(10, 2400);
        vm.Handle(NavAction.X);
        vm.Handle(NavAction.Down);
        while (vm.Items[vm.FocusedItem].Kind != PanelItemKind.FindSubtitles) vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Activate);
        var list = vm.SubtitleSearch!;

        P.EndOfFile(2400);
        Assert.Equal(_w.FileId(Ep2), vm.Current.FileId);
        Assert.Null(vm.SubtitleSearch);
        Assert.True(list.IsClosed);
    }

    private sealed class SlowDownload : ISubtitleSearch
    {
        public TaskCompletionSource<SubtitleDownload> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HasKey => true;
        public SubtitleQuota? Quota => null;
        public Task<SubtitleSearchOutcome> SearchAsync(SubtitleQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SubtitleSearchOutcome(SubtitleProblem.None, [FakeSubtitleSearch.Result(9, hash: true)], ""));
        public Task<SubtitleDownload> DownloadAsync(SubtitleResult result, CancellationToken ct = default) => Answer.Task;
    }

    [Fact]
    public async Task A_subtitle_fetched_in_the_background_does_not_replace_the_one_chosen_meanwhile()
    {
        _w.Add(Ep1);
        var slow = new SlowDownload();
        var finder = new SubtitleFinder(slow, new SubtitleFiles(Path.Combine(_scratch, "subtitles")), ListSink.Logger([]), _ => "8e245d9679d31e12");
        var vm = Vm(Episode(Ep1), with: v =>
        {
            v.SubtitleFinder = finder;
            v.SubtitlePreferences = () => new SubtitlePreferences { AutoFetch = true, PreferredSubtitleLanguage = "eng" };
        });
        P.Audio.Add(new MediaTrack(1, TrackKind.Audio, null, "eng", "ac3", true, false, false, true, 6));
        P.Subtitles.Add(new MediaTrack(1, TrackKind.Subtitle, null, "deu", "subrip", false, false, false, false, null));
        P.Playing(10, 2400);

        vm.Handle(NavAction.X);
        vm.Handle(NavAction.Down);
        while (vm.Items[vm.FocusedItem].Label != "German") vm.Handle(NavAction.Down);
        vm.Handle(NavAction.Activate);
        Assert.Contains("subtitle 1", P.Calls);

        slow.Answer.SetResult(new SubtitleDownload(SubtitleProblem.None, "1\n00:00:01,000 --> 00:00:02,000\nHello\n"u8.ToArray(), null));
        await vm.AutoFetchTask;
        var added = Assert.Single(P.Calls, c => c.StartsWith("add subtitle", StringComparison.Ordinal));
        Assert.DoesNotContain("(shown)", added);
    }

    // ---- a film in two parts ----

    private FilmItem Heat() => _w.Library.Films().Single();

    [Fact]
    public void A_film_in_two_parts_with_the_first_watched_carries_on_with_the_second()
    {
        _w.Add(Cd1, Cd2);
        _w.Played(Cd1, resume: null, duration: 5100, count: 1, when: MediaWorld.Start);
        var film = Heat();
        Assert.False(film.IsWatched);
        Assert.Equal(_w.FileId(Cd2), film.CurrentFile!.Id);

        var vm = new FilmDetailsViewModel(_w.Library, film.Id, Rules);
        vm.Load();
        Assert.Equal(["Resume from part 2", "Play from start"], vm.Actions.Take(2).Select(a => a.Label));
        Assert.Equal(["Resume", "Play from start"], vm.PageActions.Select(a => a.Label));
        Assert.Equal([_w.FileId(Cd2), _w.FileId(Cd1)], vm.Actions.Take(2).Select(a => ((Play)a.Target).Request.FileId));
        Assert.Equal("Mark as watched", vm.Actions[^1].Label);

        var tile = Assert.Single(WatchRows.Continuing([film], [], Rules)).Tile;
        Assert.Equal("Part 2 of 2", tile.Subtitle);
        Assert.Equal(_w.FileId(Cd2), ((Play)tile.Target).Request.FileId);
        Assert.Empty(WatchRows.UnwatchedFilms([film]));

        // Both watched: watched, and Play starts at the first part.
        _w.Played(Cd2, resume: null, duration: 5000, count: 1, when: MediaWorld.Start.AddHours(1));
        Assert.True(Heat().IsWatched);
        Assert.Equal(_w.FileId(Cd1), Heat().CurrentFile!.Id);
        Assert.Empty(WatchRows.Continuing([Heat()], [], Rules));
    }

    [Fact]
    public void A_film_in_two_parts_is_as_long_as_the_film_not_one_part()
    {
        _w.Add(Cd1, Cd2);
        _w.Db.SetFilmExtras(Heat().Id, new MediaExtras(170, null, CheckedUtc: _w.Now));
        _w.Played(Cd1, resume: 600, duration: 5100, count: 0, when: MediaWorld.Start);
        Assert.Contains("2 h 50 min", MediaTiles.FilmDetails(Heat()));
        Assert.Equal(170, MediaTiles.Facts(Heat()).Minutes);

        var evening = new DateTime(2026, 12, 8, 21, 0, 0, DateTimeKind.Local);
        FilmDetailsViewModel Page() { var vm = new FilmDetailsViewModel(_w.Library, Heat().Id, Rules); vm.Load(); return vm; }
        Assert.Equal("Ends at " + ClockWords.Time(evening.AddMinutes(160)), Page().EndsAt(evening));
        // In the second part, how much of the film is left is not known.
        _w.Played(Cd1, resume: null, duration: 5100, count: 1, when: MediaWorld.Start);
        Assert.Null(Page().EndsAt(evening));
    }

    // ---- Continue watching ----

    [Fact]
    public void A_look_at_a_later_episode_keeps_the_show_in_Continue_watching()
    {
        _w.Add(Ep1, Ep2, Ep3);
        _w.Played(Ep1, resume: 900, duration: 2400, count: 0, when: MediaWorld.Start);
        _w.Played(Ep3, resume: null, duration: 2400, count: 0, when: MediaWorld.Start.AddHours(1)); // open for seconds
        var tile = Assert.Single(WatchRows.Continuing([], _w.Library.Shows(), Rules)).Tile;
        Assert.Equal(_w.FileId(Ep1), ((Play)tile.Target).Request.FileId);
    }

    [Fact]
    public void A_show_of_only_specials_says_so()
    {
        _w.Add(@"Shows\Sherlock\Specials\Sherlock S00E01.mkv");
        Assert.Equal("Specials", MediaTiles.ShowSubtitle(_w.Library.Shows().Single()));
    }

    // ---- long choice lists ----

    private static List<string> RowsOf(CouchSheet sheet) =>
        [.. sheet.Rows.Select(r => r.GetVisualDescendants().OfType<TextBlock>().First(t => !string.IsNullOrEmpty(t.Text)).Text!)];

    [Fact]
    public void Every_choice_can_be_reached_in_a_list_longer_than_a_sheet() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var page = ui.Show(new Button { Content = "page" });
        string? chosen = null;
        Sheets.Pick(page, "Genre", "Films", [.. Enumerable.Range(1, 12).Select(i => new SheetChoice("Genre " + i, i == 9, () => chosen = "Genre " + i))]);
        Headless.Settle();
        CouchSheet Sheet() => ui.Frame.GetVisualDescendants().OfType<CouchSheet>().Last();
        Assert.Equal(Sheets.MaxRows, Sheet().Rows.Count);
        // The one in use is behind More: focus rests there, and on it in the sheet More opens.
        Assert.Same(Sheet().Rows[^1], ui.Focused);
        ui.Press(NavAction.Activate);
        Headless.Settle();
        Assert.Equal(6, Sheet().Rows.Count);
        Assert.Same(Sheet().Rows[2], ui.Focused);
        ui.Press(NavAction.Activate);
        Assert.Equal("Genre 9", chosen);
    });

    // ---- Identify ----

    private sealed class SlowTmdb : IMetadataClient
    {
        public Dictionary<string, TaskCompletionSource<IReadOnlyList<RemoteFilm>>> Asked { get; } = [];
        public bool IsAvailable => true;
        public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);
        public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
        public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
        public Task<IReadOnlyList<RemoteFilm>> SearchFilmsAsync(string query, int? year, CancellationToken ct = default) => (Asked[query] = new()).Task;
    }

    [Fact]
    public async Task A_slow_older_Identify_search_does_not_replace_the_newer_ones_answers()
    {
        _w.Add(Cd1, Cd2);
        var tmdb = new SlowTmdb();
        var vm = new IdentifyViewModel(_w.Library, () => new MediaIdentify(_w.Db, tmdb, _w.Files, _w.Logger), IdentifyKind.Film, Heat().Id);
        var first = vm.SearchAsync();
        vm.Query = "Ronin";
        var second = vm.SearchAsync();
        tmdb.Asked["Ronin"].SetResult([new RemoteFilm(8195, "Ronin", 1998, null, null, null)]);
        await second;
        tmdb.Asked["Heat"].SetResult([new RemoteFilm(949, "Heat", 1995, null, null, null)]);
        await first;
        Assert.Equal("Ronin", Assert.Single(vm.Results).Title);
    }
}
