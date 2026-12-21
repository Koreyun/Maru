using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Couch.Core.IO;
using Couch.Platform.Windows.IO;

namespace Couch.Tests.Platform;

/// <summary>
/// The folder watcher on real temporary folders (never the owner's): many changes close
/// together are one report, a missing or offline folder never throws and is watched once it is
/// back, and stopping stops everything.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class FolderChangeWatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maru-watch-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<FolderChange> _seen = new();

    public FolderChangeWatcherTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private FolderChangeWatcher Make(Func<string, bool>? exists = null, int settleMs = 300)
    {
        var w = new FolderChangeWatcher(Serilog.Core.Logger.None, exists) { Settle = TimeSpan.FromMilliseconds(settleMs), RetryInterval = TimeSpan.FromHours(1) };
        w.Changed += _seen.Enqueue;
        return w;
    }

    private static void WaitFor(Func<bool> done, int ms = 15000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) Thread.Sleep(25);
    }

    [Fact]
    public void A_burst_of_files_is_reported_once_per_folder_not_once_per_file()
    {
        string films = Path.Combine(_root, "films");
        Directory.CreateDirectory(films);
        // A 2 s gathering window: writing 40 small files fits in it even on a busy PC, so the
        // count of reports does not depend on how fast the test runs.
        using var w = Make(settleMs: 2000);
        w.Watch([new FolderWatch(films, "films", Subfolders: true, Writes: true)]);
        WaitFor(() => w.Watching.Count == 1);
        Assert.Single(w.Watching);

        Directory.CreateDirectory(Path.Combine(films, "Alien (1979)"));
        for (int i = 0; i < 40; i++) File.WriteAllBytes(Path.Combine(films, "Alien (1979)", $"part{i}.mkv"), new byte[64]);
        WaitFor(() => _seen.Sum(c => c.Count) >= 41);
        Thread.Sleep(2500); // anything still to come is in by now

        Assert.InRange(_seen.Count, 1, 6); // 80-odd notifications, a handful of reports
        Assert.All(_seen, c => Assert.Equal("films", c.Tag));
        Assert.True(_seen.Sum(c => c.Count) >= 41);
    }

    [Fact]
    public void Patterns_narrow_what_counts()
    {
        string steamapps = Path.Combine(_root, "steamapps");
        Directory.CreateDirectory(steamapps);
        using var w = Make();
        w.Watch([new FolderWatch(steamapps, "games", Patterns: ["appmanifest_*.acf", "libraryfolders.vdf"], Writes: true)]);
        WaitFor(() => w.Watching.Count == 1);

        File.WriteAllText(Path.Combine(steamapps, "downloading.tmp"), "x");
        Thread.Sleep(700);
        Assert.Empty(_seen);
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_620.acf"), "\"AppState\" { }");
        WaitFor(() => !_seen.IsEmpty);
        // Made, then written: two reports when the PC was slow in between, and only ever of that file.
        Assert.NotEmpty(_seen);
        Assert.All(_seen, c => Assert.Equal("appmanifest_620.acf", c.Example));
    }

    [Fact]
    public void A_missing_folder_does_not_throw_and_is_watched_once_it_is_there()
    {
        string later = Path.Combine(_root, "not-yet");
        using var w = Make();
        w.Watch([new FolderWatch(later, "games", Subfolders: true), new FolderWatch(@"Q:\no such drive\games", "games")]);
        WaitFor(() => w.NotConnected.Count == 2);
        Thread.Sleep(100); // the arming pass has finished
        Assert.Empty(w.Watching);
        Assert.Contains(later, w.NotConnected);
        Assert.Contains(@"Q:\no such drive\games", w.NotConnected);

        Directory.CreateDirectory(later);
        w.Retry(); // the retry timer's job
        Assert.Equal(later.TrimEnd('\\') + "|games", Assert.Single(w.Watching));
        WaitFor(() => !_seen.IsEmpty);
        Assert.Contains(_seen, c => c.Kind == FolderChangeKind.Reconnected && c.Folder == later);
    }

    [Fact]
    public void An_offline_share_is_listed_not_thrown()
    {
        // A share that does not answer: Directory.Exists says no (or throws) after its wait; either way nothing escapes.
        using var w = Make(exists: p => p.StartsWith(@"\\", StringComparison.Ordinal) ? throw new IOException("The network path was not found.") : Directory.Exists(p));
        w.Watch([new FolderWatch(@"\\nas\films", "films", Subfolders: true)]);
        WaitFor(() => w.NotConnected.Count == 1);
        Assert.Equal([@"\\nas\films"], w.NotConnected);
        Assert.Empty(w.Watching);
    }

    [Fact]
    public void Watching_a_new_list_drops_what_is_no_longer_wanted_and_keeps_the_rest()
    {
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        using var w = Make();
        w.Watch([new FolderWatch(a, "games"), new FolderWatch(b, "games")]);
        WaitFor(() => w.Watching.Count == 2);
        w.Watch([new FolderWatch(b, "games")]);
        WaitFor(() => w.Watching.Count == 1);
        Assert.EndsWith(@"\b|games", Assert.Single(w.Watching));

        File.WriteAllText(Path.Combine(a, "x.txt"), "x");
        Thread.Sleep(600);
        Assert.Empty(_seen); // a is not watched any more
    }

    [Fact]
    public void After_stopping_nothing_is_reported()
    {
        string a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);
        var w = Make();
        w.Watch([new FolderWatch(a, "games")]);
        WaitFor(() => w.Watching.Count == 1);
        w.Dispose();
        File.WriteAllText(Path.Combine(a, "x.txt"), "x");
        Thread.Sleep(600);
        Assert.Empty(_seen);
        w.Watch([new FolderWatch(a, "games")]); // after stopping: ignored, not thrown
    }
}
