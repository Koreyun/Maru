using Couch.Core.Session;
using Couch.Tests.Fakes;

namespace Couch.Tests.Recovery;

/// <summary>docs/RELEASE-1.0.md A-06: the controller watcher never dies silently.</summary>
public class WatcherSupervisorTests
{
    private readonly FakeWorld W = new();

    [Fact]
    public void A_failing_watcher_is_restarted_after_5_s_then_30_s()
    {
        var starts = new List<DateTime>();
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        using var stop = new CancellationTokenSource();
        sup.Run(_ =>
        {
            starts.Add(W.Clock.UtcNow);
            if (starts.Count <= 2) throw new InvalidOperationException("XInput went away");
            stop.Cancel(); // the third start runs until the tray quits
        }, stop.Token);

        Assert.Equal(3, starts.Count);
        Assert.Equal(TimeSpan.FromSeconds(5), starts[1] - starts[0]);
        Assert.Equal(TimeSpan.FromSeconds(30), starts[2] - starts[1]);
        Assert.False(sup.Stopped);
        var log = W.LogLines();
        Assert.Contains("watch: the controller watcher failed: InvalidOperationException: XInput went away", log);
        Assert.Contains("watch: restarting the controller watcher in 5 s (failure 1 of 3 allowed in 10 minutes)", log);
        Assert.Contains("watch: restarting the controller watcher in 30 s (failure 2 of 3 allowed in 10 minutes)", log);
        Assert.Equal(2, log.Count(l => l == "watch: starting the controller watcher again"));
    }

    [Fact]
    public void Three_failures_in_ten_minutes_stop_it_and_say_so()
    {
        string? gaveUp = null;
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        sup.GaveUp += line => gaveUp = line;
        sup.Run(_ => throw new InvalidOperationException("broken"), CancellationToken.None);

        Assert.True(sup.Stopped);
        Assert.Equal(3, sup.Starts);
        Assert.NotNull(gaveUp);
        Assert.StartsWith("watch: the controller watcher failed 3 times in 10 minutes; it is not started again (last: InvalidOperationException: broken)", gaveUp);
        Assert.Contains(gaveUp, W.LogLines());
    }

    [Fact]
    public void Failures_far_apart_keep_it_going_with_the_longest_wait()
    {
        int n = 0;
        var waits = new List<TimeSpan>();
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        sup.Restarting += (_, wait) => waits.Add(wait);
        using var stop = new CancellationTokenSource();
        sup.Run(_ =>
        {
            n++;
            if (n == 6) { stop.Cancel(); return; }
            W.Clock.Advance(TimeSpan.FromMinutes(20)); // it ran fine for a while before failing
            throw new IOException("blip");
        }, stop.Token);

        Assert.False(sup.Stopped);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)], waits);
    }

    [Fact]
    public void A_watcher_that_returns_by_itself_counts_as_a_failure()
    {
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        sup.Run(_ => { }, CancellationToken.None);
        Assert.True(sup.Stopped);
        Assert.Contains(W.LogLines(), l => l.Contains("(last: it ended by itself)"));
    }

    [Fact]
    public void Quitting_during_the_wait_ends_it_at_once()
    {
        using var stop = new CancellationTokenSource();
        int sleeps = 0;
        W.Clock.OnSleep = _ => { if (++sleeps == 2) stop.Cancel(); };
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        sup.Run(_ => throw new InvalidOperationException("x"), stop.Token);
        Assert.Equal(1, sup.Starts);
        Assert.False(sup.Stopped);
    }

    [Fact]
    public void A_watcher_stopped_by_the_tray_is_not_a_failure()
    {
        using var stop = new CancellationTokenSource();
        var sup = new WatcherSupervisor(W.Clock, W.Log);
        sup.Run(t => { stop.Cancel(); t.ThrowIfCancellationRequested(); }, stop.Token);
        Assert.Equal(1, sup.Starts);
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("failed"));
    }
}
