using Couch.Core.Design;

namespace Couch.Tests.Design;

public sealed class StartupTimelineTests
{
    private TimeSpan _now;
    private StartupTimeline Timeline() => new(() => _now);

    [Fact]
    public void A_step_is_kept_the_first_time_it_is_reached()
    {
        var t = Timeline();
        _now = TimeSpan.FromMilliseconds(500);
        Assert.Equal(TimeSpan.FromMilliseconds(500), t.Mark("home built"));
        _now = TimeSpan.FromMilliseconds(900);
        Assert.Equal(TimeSpan.FromMilliseconds(500), t.Mark("home built")); // a page built again does not move it
        Assert.Equal(TimeSpan.FromMilliseconds(500), t.At("home built"));
        Assert.Null(t.At(StartupTimeline.FirstFrame));
    }

    [Fact]
    public void Steps_are_listed_in_the_order_they_were_reached()
    {
        var t = Timeline();
        _now = TimeSpan.FromMilliseconds(80); t.Mark("main");
        _now = TimeSpan.FromMilliseconds(840); t.Mark(StartupTimeline.FirstFrame);
        _now = TimeSpan.FromMilliseconds(841); t.Mark(StartupTimeline.Interactive);
        Assert.Equal(["main", StartupTimeline.FirstFrame, StartupTimeline.Interactive], t.Marks.Select(m => m.Name));
        Assert.Equal("main 80 ms, first frame 840 ms, home interactive 841 ms", t.Describe());
    }

    [Fact]
    public void Work_deferred_past_the_first_frame_waits_for_it_and_runs_once_in_order()
    {
        // The online look's set-up and the folder watchers wait for Home's first frame (HomeRoutes, ShellStartup).
        var t = Timeline();
        var ran = new List<string>();
        t.WhenReached(StartupTimeline.FirstFrame, () => ran.Add("watchers"));
        t.WhenReached(StartupTimeline.FirstFrame, () => ran.Add("online look"));
        t.Mark("home built");
        Assert.Empty(ran);
        t.Mark(StartupTimeline.FirstFrame);
        Assert.Equal(["watchers", "online look"], ran);
        t.Mark(StartupTimeline.FirstFrame);
        Assert.Equal(2, ran.Count);
        // Asked after the frame: at once.
        t.WhenReached(StartupTimeline.FirstFrame, () => ran.Add("late"));
        Assert.Equal("late", ran[^1]);
    }

    [Fact]
    public void The_budgets_say_which_step_was_late_or_never_came()
    {
        var t = Timeline();
        _now = TimeSpan.FromMilliseconds(900); t.Mark(StartupTimeline.FirstFrame);
        Assert.Equal(["home interactive: never reached"], StartupBudget.Misses(t, StartupBudget.Shell));
        _now = TimeSpan.FromMilliseconds(2000); t.Mark(StartupTimeline.Interactive);
        Assert.Equal(["home interactive: 2000 ms > budget 1250 ms"], StartupBudget.Misses(t, StartupBudget.Shell));
    }

    [Fact]
    public void The_budgets_are_the_ones_in_budgets_json()
    {
        Assert.Equal(1200, StartupBudget.FirstFrame.TotalMilliseconds);
        Assert.Equal(1250, StartupBudget.Interactive.TotalMilliseconds);
        Assert.Equal(600, StartupBudget.TrayReady.TotalMilliseconds);
        Assert.True(StartupBudget.Interactive >= StartupBudget.FirstFrame);
    }
}
