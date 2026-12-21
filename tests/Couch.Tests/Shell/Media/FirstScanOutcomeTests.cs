using System.Collections.Concurrent;
using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

/// <summary>
/// The first scan says what it changed, so Home is not built again for a scan of an unchanged
/// library (most starts; 15 to 25 ms of the interface in the first second, desk 2026-11-19).
/// </summary>
public sealed class FirstScanOutcomeTests
{
    private static async Task<MediaScanOutcome> FirstScan(MediaScanOutcome found)
    {
        var posted = new ConcurrentQueue<Action>();
        var scan = new BackgroundMediaScan([@"D:\films"], (_, _) => Task.FromResult(found), posted.Enqueue, Serilog.Core.Logger.None);
        int finished = 0;
        scan.Finished += () => finished++;
        scan.Start();
        await scan.Completion;
        while (posted.TryDequeue(out var a)) a();
        Assert.Equal(1, finished); // the pages still hear that the first scan is over
        return scan.LastOutcome;
    }

    [Fact]
    public async Task An_unchanged_library_says_nothing_changed()
    {
        Assert.False((await FirstScan(new MediaScanOutcome(false, 0, 0))).Changed);
    }

    [Fact]
    public async Task A_scan_that_found_something_says_so()
    {
        var o = await FirstScan(new MediaScanOutcome(true, 2, 0));
        Assert.True(o.Changed);
        Assert.Equal(2, o.Added);
    }

    [Fact]
    public async Task A_scan_that_does_not_say_counts_as_a_change()
    {
        var posted = new ConcurrentQueue<Action>();
        var scan = new BackgroundMediaScan([@"D:\films"], (_, _) => Task.CompletedTask, posted.Enqueue, Serilog.Core.Logger.None);
        scan.Start();
        await scan.Completion;
        while (posted.TryDequeue(out var a)) a();
        Assert.True(scan.LastOutcome.Changed);
    }
}
