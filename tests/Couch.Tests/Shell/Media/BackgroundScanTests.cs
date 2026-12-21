using System.Collections.Concurrent;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

public sealed class BackgroundScanTests
{
    private readonly MediaWorld _w = new();
    private readonly ConcurrentQueue<Action> _ui = new();

    private void RunUi() { while (_ui.TryDequeue(out var a)) a(); }

    [Fact]
    public void With_no_media_folders_nothing_is_scanned()
    {
        bool ran = false;
        var scan = new BackgroundMediaScan([], (_, _) => { ran = true; return Task.CompletedTask; }, _ui.Enqueue, _w.Logger);
        scan.Start();
        Assert.False(ran);
        Assert.False(scan.HasFolders);
        Assert.Equal(ScanStatus.NoFolders, scan.Status);
        Assert.Contains(_w.Log, l => l.Contains("no media folders set"));
    }

    [Fact]
    public async Task With_the_last_folder_taken_out_its_films_are_cleared_once()
    {
        IReadOnlyList<string>? scanned = null;
        bool told = false;
        var scan = new BackgroundMediaScan([], (f, _) => { scanned = f; return Task.FromResult(new MediaScanOutcome(true, 0, 3)); }, _ui.Enqueue, _w.Logger) { ClearsWithoutFolders = true };
        scan.Finished += () => told = true;
        scan.Start();
        await scan.Completion;
        RunUi();
        Assert.Empty(scanned!);
        Assert.True(told); // the pages showing those films are built again
        Assert.Equal(ScanStatus.NoFolders, scan.Status);
    }

    [Fact]
    public async Task The_scan_runs_off_the_ui_thread_and_reports_back_on_it()
    {
        var gate = new TaskCompletionSource();
        IReadOnlyList<string>? scanned = null;
        var scan = new BackgroundMediaScan([@"D:\movies"], async (folders, ct) => { scanned = folders; await gate.Task; }, _ui.Enqueue, _w.Logger);
        int finished = 0;
        scan.Finished += () => finished++;

        scan.Start(); // returns at once although the work is blocked
        Assert.Equal(ScanStatus.Running, scan.Status);
        gate.SetResult();
        await scan.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, finished); // not until the UI thread runs it
        RunUi();
        Assert.Equal(1, finished);
        Assert.Equal(ScanStatus.Done, scan.Status);
        Assert.Equal([@"D:\movies"], scanned);
    }

    [Fact]
    public async Task A_failed_scan_is_logged_and_leaves_the_library_as_it_was()
    {
        var scan = new BackgroundMediaScan([@"D:\movies"], (_, _) => throw new IOException("drive not ready"), _ui.Enqueue, _w.Logger);
        scan.Start();
        await scan.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        RunUi();
        Assert.Equal(ScanStatus.Failed, scan.Status);
        Assert.Contains(_w.Log, l => l.Contains("drive not ready"));
    }

    [Fact]
    public async Task The_real_scan_indexes_a_folder_and_matches_offline()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-scan-" + Guid.NewGuid().ToString("N"));
        string db = Path.Combine(dir, "media.db");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Films", "Alien (1979)"));
            File.WriteAllBytes(Path.Combine(dir, "Films", "Alien (1979)", "Alien (1979).mkv"), new byte[16]);
            File.WriteAllBytes(Path.Combine(dir, "Films", "Alien (1979)", "poster.jpg"), new byte[16]);
            await BackgroundMediaScan.Real(db, _w.Logger)([Path.Combine(dir, "Films")], CancellationToken.None);

            using var check = Couch.Media.Data.MediaDatabase.Open(db, _w.Logger);
            var film = Assert.Single(check.Films());
            Assert.Equal("Alien", film.Title);
            Assert.EndsWith("poster.jpg", film.Poster);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
