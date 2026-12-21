using System.Reflection;
using Couch.Media.Data;
using Couch.Media.Scanning;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// One Home build reads the films and shows once (IHomeFilms.Snapshot): Continue, Recently added
/// and the watchlist each read them before, and a read of the shows reads every season and episode.
/// </summary>
public sealed class HomeReadsOnceTests : IDisposable
{
    private readonly MediaWorld _w = new();
    public void Dispose() => _w.Dispose();

    /// <summary>Every row from the media library as it was before Snapshot: a fresh read per row.</summary>
    private sealed class EachRowReads(IHomeFilms inner) : IHomeFilms
    {
        public IReadOnlyList<HomeFilm> ContinueWatching() => inner.ContinueWatching();
        public IReadOnlyList<HomeFilm> RecentlyAdded() => inner.RecentlyAdded();
        public IReadOnlyList<HomeFilm> Watchlist() => inner.Watchlist();
        public void Open(HomeFilm item) { }
        public void OpenSpace() { }
        public void OpenDetails(HomeFilm item) { }
        public void MarkWatched(HomeFilm item) { }
        public void LoadArt(HomeFilm film, Avalonia.Controls.Control tile, Action<Avalonia.Media.IImage?> set) { }
        public void LoadShelfArt(HomeFilm film, Action<Avalonia.Media.IImage?> set) { }
    }

    /// <summary>The media library, with its reads of every film and every show counted.</summary>
    public class CountedReads : DispatchProxy
    {
        public IMediaLibrary Inner { get; set; } = null!;
        public int Films { get; set; }
        public int Shows { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IMediaLibrary.Films)) Films++;
            if (method.Name == nameof(IMediaLibrary.Shows)) Shows++;
            return method.Invoke(Inner, args);
        }
    }

    [Fact]
    public void The_same_rows_from_one_read()
    {
        var paths = new List<string>();
        for (int s = 1; s <= 120; s++)
            for (int e = 1; e <= 10; e++) paths.Add($@"Shows\Show {s:000}\Season 1\Show {s:000} S01E{e:00}.mkv");
        for (int f = 1; f <= 200; f++) paths.Add($@"Films\Film {f:000} (2001)\Film {f:000} (2001).mkv");
        _w.Add([.. paths]);
        var scan = new BackgroundMediaScan([MediaWorld.Root], (_, _) => Task.CompletedTask, a => a(), Serilog.Core.Logger.None);
        var library = DispatchProxy.Create<IMediaLibrary, CountedReads>();
        var reads = (CountedReads)(object)library;
        reads.Inner = new DatabaseMediaLibrary(_w.Db);
        var media = new MediaShell(_w.Db, library, scan, new FakePlayerFactory(), new ArtworkLoader(Serilog.Core.Logger.None), Serilog.Core.Logger.None);
        var films = new MediaHomeFilms(media, () => { });
        var state = State(Steam("1", "Hades"));
        var once = new HomeViewModel(state, films: () => films);
        var each = new HomeViewModel(state, films: () => new EachRowReads(films));

        Assert.Equal(each.Rows.Select(r => (r.Title, string.Join(",", r.Films.Select(f => f.Key)))), once.Rows.Select(r => (r.Title, string.Join(",", r.Films.Select(f => f.Key)))));

        // Counted, not timed: two timings a few milliseconds apart came out the other way round on a busy PC.
        (int Films, int Shows) Reads(HomeViewModel vm)
        {
            reads.Films = reads.Shows = 0;
            _ = vm.Rows;
            return (reads.Films, reads.Shows);
        }
        Assert.Equal((1, 1), Reads(once));
        var apart = Reads(each);
        Assert.True(apart.Films > 1 && apart.Shows > 1, $"a read per row: {apart}");
    }
}
