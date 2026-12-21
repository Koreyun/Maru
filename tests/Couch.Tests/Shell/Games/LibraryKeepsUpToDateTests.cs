using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Browse;
using Couch.Library;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Media;
using Couch.Media.Metadata;
using Couch.Platform.Windows.IO;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Home;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Ui;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>
/// P1 end to end, headless and on temporary folders only: a game folder copied in, renamed and
/// removed, and a film dropped in and taken out, reach the library by themselves (the real
/// folder watcher, the rules, the background refresh), and the screens keep their place: focus
/// stays on its game, or moves to the neighbour when its tile goes.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class LibraryKeepsUpToDateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-p1-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public LibraryKeepsUpToDateTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static readonly RefreshTimings Quick = new()
    {
        Debounce = TimeSpan.FromMilliseconds(300), MaxWait = TimeSpan.FromSeconds(5), FolderGap = TimeSpan.Zero, Backstop = null,
    };

    private LibraryAutoRefresh Auto(FolderChangeWatcher watcher) =>
        new(Quick, () => _clock.Elapsed, _posted.Enqueue, Serilog.Core.Logger.None, watcher);

    /// <summary>The owner's loop, as the shell's interface thread and its one timer would run it, until <paramref name="done"/>.</summary>
    private bool RunUntil(LibraryAutoRefresh auto, Func<bool> done, int ms = 15000)
    {
        var until = _clock.Elapsed + TimeSpan.FromMilliseconds(ms);
        while (_clock.Elapsed < until)
        {
            while (_posted.TryDequeue(out var a)) a();
            if (auto.WakeAt is { } at && at <= _clock.Elapsed) auto.Check();
            if (done()) return true;
            Thread.Sleep(20);
        }
        return done();
    }

    private static void Exe(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[128]);
    }

    [Fact]
    public void A_game_folder_copied_in_renamed_and_removed_shows_up_and_goes_without_refresh()
    {
        string games = Path.Combine(_root, "Games");
        Exe(Path.Combine(games, "Alpha", "alpha.exe"));
        var state = new GameLibraryState(new InMemoryGameLibrary(),
            _ => LibraryScan.Run([new FolderImporter(new PhysicalLibraryFiles(), [games])], Serilog.Core.Logger.None), () => Now, Serilog.Core.Logger.None);
        using var watcher = new FolderChangeWatcher(Serilog.Core.Logger.None) { Settle = TimeSpan.FromMilliseconds(150) };
        using var auto = Auto(watcher);
        auto.SetRunner(LibraryPart.Games, _ => state.RefreshInBackgroundAsync());
        auto.Watch(LibraryPart.Games, LibraryWatchFolders.ForGames(new PhysicalLibraryFiles(), new NoRegistry(), new LibraryScanOptions { GameFolders = [games] }));
        var toasts = new List<string?>();
        state.UpdatedInBackground += s => toasts.Add(GameLibraryState.QuietToast(s));

        auto.Started();
        Assert.True(RunUntil(auto, () => Installed(state).SequenceEqual(["Alpha"])), "the start's look found Alpha");
        Assert.True(RunUntil(auto, () => watcher.Watching.Count == 1));

        // Copied in: the folder first, its files after (the .exe last, as a copy does).
        Directory.CreateDirectory(Path.Combine(games, "Beta"));
        File.WriteAllText(Path.Combine(games, "Beta", "readme.txt"), "x");
        Exe(Path.Combine(games, "Beta", "beta.exe"));
        Assert.True(RunUntil(auto, () => Installed(state).SequenceEqual(["Alpha", "Beta"])), "Beta appeared: " + string.Join(", ", Installed(state)));

        Directory.Move(Path.Combine(games, "Beta"), Path.Combine(games, "Gamma"));
        Assert.True(RunUntil(auto, () => Installed(state).SequenceEqual(["Alpha", "Gamma"])), "renamed: " + string.Join(", ", Installed(state)));

        Directory.Delete(Path.Combine(games, "Alpha"), recursive: true);
        Assert.True(RunUntil(auto, () => Installed(state).SequenceEqual(["Gamma"])), "removed: " + string.Join(", ", Installed(state)));
        Assert.False(state.Find("folder:" + Path.Combine(games, "Alpha").ToLowerInvariant())!.Installed); // kept for its history

        Assert.Contains("Library updated: 1 added", toasts);
        Assert.Contains("Library updated: 1 added, 1 removed", toasts);
        Assert.Contains("Library updated: 1 removed", toasts);
    }

    private static IEnumerable<string> Installed(GameLibraryState state) => state.Games.Where(g => g.Installed).Select(g => g.Name).Order();

    [Fact]
    public async Task A_film_dropped_in_and_taken_out_shows_up_and_goes_without_refresh()
    {
        string films = Path.Combine(_root, "movies");
        string db = Path.Combine(_root, "media.db");
        Directory.CreateDirectory(films);
        // The real index (no online matching here: names come from the files).
        var scan = new BackgroundMediaScan([films], (folders, ct) => Task.FromResult(MediaScanOutcome.From(MediaScan.Run(folders, db, Serilog.Core.Logger.None), new MatchResult(0, 0, 0, false))),
            _posted.Enqueue, Serilog.Core.Logger.None);
        int finished = 0;
        var toasts = new List<string?>();
        scan.Finished += () => finished++;
        scan.UpdatedInBackground += o => toasts.Add(o.Toast());
        scan.Start();
        await scan.Completion;
        while (_posted.TryDequeue(out var a)) a();
        Assert.Equal(1, finished);

        using var watcher = new FolderChangeWatcher(Serilog.Core.Logger.None) { Settle = TimeSpan.FromMilliseconds(150) };
        using var auto = Auto(watcher);
        auto.SetRunner(LibraryPart.Films, _ => scan.RescanAsync());
        auto.Watch(LibraryPart.Films, LibraryWatchFolders.ForFilms([films]));
        Assert.True(RunUntil(auto, () => watcher.Watching.Count == 1));

        Directory.CreateDirectory(Path.Combine(films, "Alien (1979)"));
        File.WriteAllBytes(Path.Combine(films, "Alien (1979)", "Alien (1979).mkv"), new byte[4096]);
        Assert.True(RunUntil(auto, () => FilmTitles(db).Contains("Alien") && finished == 2), "Alien appeared");
        Assert.Equal(ScanStatus.Done, scan.Status); // the pages never went back to "Scanning"

        // Renamed, folder and file: the old entry goes, the new one comes.
        Directory.Move(Path.Combine(films, "Alien (1979)"), Path.Combine(films, "Aliens (1986)"));
        File.Move(Path.Combine(films, "Aliens (1986)", "Alien (1979).mkv"), Path.Combine(films, "Aliens (1986)", "Aliens (1986).mkv"));
        Assert.True(RunUntil(auto, () => FilmTitles(db).SequenceEqual(["Aliens"]) && !scan.IsRescanning), "renamed");

        Directory.Delete(Path.Combine(films, "Aliens (1986)"), recursive: true);
        Assert.True(RunUntil(auto, () => FilmTitles(db).Count == 0 && !scan.IsRescanning), "removed");
        Assert.Contains("Films and shows updated: 1 added", toasts);
        Assert.Contains("Films and shows updated: 1 removed", toasts);
    }

    private static List<string> FilmTitles(string db)
    {
        using var d = Couch.Media.Data.MediaDatabase.Open(db, Serilog.Core.Logger.None);
        return [.. d.Films().Select(f => f.Title)];
    }

    [Fact]
    public async Task A_look_again_at_unchanged_films_rebuilds_nothing()
    {
        int finished = 0, runs = 0;
        var scan = new BackgroundMediaScan([@"D:\movies"], (_, _) => { runs++; return Task.FromResult(new MediaScanOutcome(false, 0, 0)); }, _posted.Enqueue, Serilog.Core.Logger.None);
        scan.Finished += () => finished++;
        scan.Start();
        await scan.Completion;
        while (_posted.TryDequeue(out var a)) a();
        await scan.RescanAsync();
        while (_posted.TryDequeue(out var a)) a();
        Assert.Equal(2, runs);
        Assert.Equal(1, finished); // only the first scan's
        Assert.Equal(ScanStatus.Done, scan.Status);
    }

    // ---- the screens keep their place ----

    private static void Await(Task t)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!t.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(2);
        }
        Assert.True(t.IsCompleted);
        Headless.Settle();
    }

    [Fact]
    public void In_the_grid_focus_and_scroll_stay_when_a_game_arrives_and_move_to_the_neighbour_when_its_game_goes() => Headless.Run(() =>
    {
        var games = Enumerable.Range(1, 40).Select(i => Steam(i.ToString("00"), $"Game {i:00}")).ToList();
        var state = State(_ => ScanOf([.. games]), [.. games]);
        var ctx = new GamesContext { Library = state };
        using var ui = new ShellUi();
        var page = ui.Show(new GameGridPage(ctx, Couch.Library.Games.GameView.Default), ShellRoutes.GameGrid);
        ui.Press(NavAction.Down, NavAction.Down, NavAction.Down, NavAction.Right, NavAction.Right);
        var focused = Assert.IsType<CouchTile>(ui.Focused);
        string id = (string)focused.Tag!;
        var scroller = page.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Extent.Height > s.Viewport.Height);
        double offset = scroller.Offset.Y;
        Assert.True(offset > 0, "scrolled down to start with");

        // A game installed meanwhile, sorted after everything on screen.
        games.Add(Steam("99", "Zeta"));
        Await(state.RefreshInBackgroundAsync());
        Assert.Contains(page.GetVisualDescendants().OfType<CouchTile>(), t => (string?)t.Tag == "steam:99");
        Assert.Equal(id, (ui.Focused as Control)?.Tag);
        Assert.Equal(offset, scroller.Offset.Y, 1);

        // The focused game uninstalled: focus moves to the next tile, not back to the top.
        string next = Steam((int.Parse(id.Split(':')[1]) + 1).ToString("00"), "").Id;
        games.RemoveAll(g => g.Id == id);
        Await(state.RefreshInBackgroundAsync());
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<CouchTile>(), t => (string?)t.Tag == id);
        Assert.Equal(next, (ui.Focused as Control)?.Tag);
        Assert.True(scroller.Offset.Y > 0, "still where it was, not back at the top");
    });

    [Fact]
    public void On_home_focus_moves_along_its_row_when_the_focused_game_goes() => Headless.Run(() =>
    {
        var games = Enumerable.Range(1, 6).Select(i => Steam(i.ToString(), $"Game {i}", lastPlayed: Now.AddHours(-i))).ToList();
        var state = State(_ => ScanOf([.. games]), [.. games]);
        var ctx = new GamesContext { Library = state };
        using var ui = new ShellUi();
        var page = ui.Show(new HomePage(ctx), ShellRoutes.Home);
        // The third tile of the first row (Continue playing).
        page.GetVisualDescendants().OfType<CouchTile>().Where(t => t.Tag is string).ElementAt(2).Focus(Avalonia.Input.NavigationMethod.Directional);
        Headless.Settle();
        var focused = Assert.IsType<CouchTile>(ui.Focused);
        string id = (string)focused.Tag!;
        var row = ShellUi.RowOf(focused);
        var order = row!.GetVisualDescendants().OfType<CouchTile>().Select(t => t.Tag as string).OfType<string>().ToList();
        string expected = order[order.IndexOf(id) + 1];

        games.RemoveAll(g => g.Id == id);
        Await(state.RefreshInBackgroundAsync());
        Assert.Equal(expected, (ui.Focused as Control)?.Tag);
    });
}
