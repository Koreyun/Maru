using Couch.Core.Curtain;
using Couch.Core.Power;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>Bug hunt 2026-12-17: couch mode itself (the watcher, the desk's windows, the sleep timer, the loading screen).</summary>
public class SessionHuntTests : SessionTestBase
{
    public SessionHuntTests() => HaveTvSnapshotFromThisBoot();

    [Fact]
    public void An_entry_that_fails_is_not_tried_again_for_the_same_controller()
    {
        var session = W.Session();
        session.CrashTestStep = EnterStep.Displays;
        var watcher = Watcher(session);
        W.Idle.Seconds = 500;
        watcher.Step();
        W.Controller.TurnOn();
        Assert.ThrowsAny<Exception>(watcher.Step);
        Assert.False(State.Couch);

        session.CrashTestStep = null;
        for (int i = 0; i < 5; i++) watcher.Step(); // the controller stays on
        Assert.Single(W.LogLines(), l => l.StartsWith("watch: controller on, desk idle", StringComparison.Ordinal));
        Assert.False(State.Couch);

        // Switched off and on again is a new ask.
        W.Controller.TurnOff();
        watcher.Step();
        W.Controller.TurnOn();
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void An_earlier_sessions_window_list_does_not_outlive_a_session_that_remembers_none()
    {
        var w = new FakeWorld(TestPc.After(new CouchSettings { RestoreWindowPositions = false }));
        w.Files.Binary[w.Paths.TvSnapshot] = System.Text.Encoding.ASCII.GetBytes("tv".PadRight(208));
        w.Files.Files[w.Paths.TvSnapshotBoot] = w.Clock.BootTimeUtc.Ticks.ToString();
        w.Files.Files[w.Paths.Windows] = "1|1|0|0|10|10";
        Assert.True(w.Session().Enter());
        Assert.False(w.Files.FileExists(w.Paths.Windows));
    }

    [Fact]
    public void Choosing_another_episode_early_on_does_not_turn_everything_off()
    {
        var log = new List<string>();
        var timer = new SleepTimer(ListSink.Logger(log));
        var now = new DateTime(2026, 12, 17, 23, 0, 0, DateTimeKind.Utc);
        timer.StartAtEnd(new PlayingNow("1.mkv", "One", TimeSpan.FromMinutes(40)));
        timer.Tick(now, new PlayingNow("1.mkv", "One", TimeSpan.FromMinutes(35)));
        var tick = timer.Tick(now, new PlayingNow("2.mkv", "Two", TimeSpan.FromMinutes(44)));
        Assert.False(tick.Fire);
        Assert.Null(tick.Cancelled);
        Assert.Equal("Two", timer.PlayingTitle);

        // Its own end, with the next one starting over the credits, still counts.
        timer.Tick(now, new PlayingNow("2.mkv", "Two", TimeSpan.FromMinutes(5)));
        Assert.True(timer.Tick(now, new PlayingNow("3.mkv", "Three", TimeSpan.FromMinutes(44))).Fire);
    }

    [Fact]
    public void Waiting_for_a_shell_that_never_came_ends_with_the_session()
    {
        // The TV's own ask for couch mode counts as still switching until this wait ends.
        W.Frontend.OpensWhenStarted = false;
        var session = W.Session();
        string run = session.StartRun();
        session.Enter();
        var start = W.Clock.UtcNow;
        W.Clock.OnSleep = now => { if (now - start > TimeSpan.FromSeconds(6) && State.RunId == run) session.StartRun(); };
        new FrontendWatcher(W.Settings, W.Ports, session, W.Log).Run(run);
        W.Clock.OnSleep = null;
        Assert.True(W.Clock.UtcNow - start < TimeSpan.FromSeconds(15), $"{W.Clock.UtcNow - start}");
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("frontend never appeared", StringComparison.Ordinal));
    }

    [Fact]
    public void A_loading_screen_that_is_closing_is_waited_out()
    {
        int looks = 0, waits = 0;
        Assert.True(CurtainEnding.WaitGone(() => ++looks < 4, () => waits++, 10));
        Assert.Equal(3, waits);
        Assert.False(CurtainEnding.WaitGone(() => true, () => waits++, 10));
        Assert.Equal(13, waits);
    }
}
