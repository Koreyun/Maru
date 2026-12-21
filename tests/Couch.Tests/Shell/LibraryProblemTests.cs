using Couch.Core.Support;
using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Shell.Pages.Games;
using Couch.Tests.Fakes;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell;

/// <summary>
/// The library's problems are raised for real (RELEASE-1.0, alarming finding 5): a scan that
/// throws raises LibraryScanFailed, a library that cannot be read raises LibraryUnreadable, each
/// logged with what went wrong, and each cleared by the next scan or read that works.
/// </summary>
public sealed class LibraryProblemTests
{
    private readonly List<string> _log = [];

    private GameLibraryState Library(IGameLibrary library, Func<CancellationToken, LibraryScanResult>? scan, Func<IGameLibrary>? reopen = null) =>
        new(library, scan, () => Now, ListSink.Logger(_log), reopen);

    [Fact]
    public async Task A_scan_that_throws_raises_LibraryScanFailed_and_logs_it()
    {
        var raised = new List<CouchError>();
        var state = Library(new InMemoryGameLibrary(), _ => throw new IOException("the Steam library file is locked"));
        state.ProblemRaised += raised.Add;

        var summary = await state.RefreshAsync();

        Assert.Null(summary);
        Assert.Equal(CouchErrorKind.LibraryScanFailed, state.Problem!.Kind);
        Assert.Equal("the Steam library file is locked", state.Problem.Detail);
        Assert.Single(raised);
        Assert.Contains(_log, l => l.Contains("LibraryScanFailed") && l.Contains("locked"));
        Assert.False(state.IsRefreshing);
    }

    [Fact]
    public async Task The_games_grid_title_leaves_a_failed_scan_to_its_card()
    {
        var state = Library(new InMemoryGameLibrary(), _ => throw new IOException("the drive was not ready"));
        await state.RefreshAsync();
        var grid = new GameGridViewModel(state);

        // The card says "Your games could not be read"; "No games found" over it said something else.
        Assert.Equal(CouchErrors.Describe(CouchErrorKind.LibraryScanFailed).Title, grid.Empty!.Title);
        Assert.Equal("", grid.CountText);
    }

    [Fact]
    public async Task A_scan_that_works_again_clears_the_problem()
    {
        bool fail = true;
        var state = Library(new InMemoryGameLibrary(), _ => fail ? throw new InvalidOperationException("boom") : ScanOf(Steam("1", "Ember")));
        await state.RefreshAsync();
        Assert.NotNull(state.Problem);

        fail = false;
        await state.TryAgainAsync();
        Assert.Null(state.Problem);
        Assert.Single(state.Games);
        Assert.Contains(_log, l => l.Contains("LibraryScanFailed cleared"));
    }

    [Fact]
    public void A_library_that_cannot_be_read_raises_LibraryUnreadable()
    {
        var state = Library(new BrokenLibrary(), null);
        state.Reload();
        Assert.Equal(CouchErrorKind.LibraryUnreadable, state.Problem!.Kind);
        Assert.Contains(_log, l => l.Contains("LibraryUnreadable") && l.Contains("database disk image is malformed"));
    }

    [Fact]
    public async Task A_library_that_could_not_be_opened_stays_reported_until_it_opens_again()
    {
        bool opens = false;
        var state = Library(new InMemoryGameLibrary(), _ => ScanOf(Steam("1", "Ember")),
            reopen: () => opens ? new InMemoryGameLibrary() : throw new IOException("the file is in use"));
        state.ReportUnreadable("the file is in use");
        await state.LoadAsync(); // the stand-in library is empty, so the stores are read into it

        // The stand-in reads fine, but the saved library is still not open: the problem stays.
        Assert.Equal(CouchErrorKind.LibraryUnreadable, state.Problem!.Kind);
        Assert.Single(state.Games);

        await state.TryAgainAsync();
        Assert.Equal(CouchErrorKind.LibraryUnreadable, state.Problem!.Kind);

        opens = true;
        await state.TryAgainAsync();
        Assert.Null(state.Problem);
        Assert.Single(state.Games); // the scan after opening merged the stores in again
    }

    /// <summary>A library whose file cannot be read (every read throws, as a damaged SQLite file does).</summary>
    private sealed class BrokenLibrary : IGameLibrary
    {
        private static Exception Broken() => new InvalidOperationException("database disk image is malformed");
        public IReadOnlyList<Game> All() => throw Broken();
        public Game? Find(string id) => throw Broken();
        public void Save(Game game) => throw Broken();
        public LibraryMergeSummary Merge(IReadOnlyList<ImportResult> results, DateTime nowUtc) => throw Broken();
        public void RecordPlay(string id, DateTime startedUtc, TimeSpan duration) => throw Broken();
        public IReadOnlyList<PlaySession> Sessions(string id, int max = 50) => throw Broken();
        public void SetHidden(string id, bool hidden) => throw Broken();
        public void SetFavourite(string id, bool favourite) => throw Broken();
    }
}
