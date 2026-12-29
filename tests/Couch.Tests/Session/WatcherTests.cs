using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Tests.Session;

public class WatcherTests : SessionTestBase
{
    private (CouchSession session, ControllerWatcher watcher) InCouch()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        var watcher = Watcher(session);
        W.Controller.TurnOn();
        session.Enter();
        watcher.Step();
        return (session, watcher);
    }

    [Fact]
    public void Windows_leaves_the_TV_on_during_couch_mode_and_not_at_the_desk()
    {
        // 2026-12-29: a paused YouTube, and Windows' own 10 minutes turned the TV's signal off.
        var (session, watcher) = InCouch();
        Assert.True(W.ScreenAwake.Held);

        session.Leave(closeFrontend: true);
        watcher.Step();
        Assert.False(W.ScreenAwake.Held);
    }

    [Fact]
    public void With_KeepTvSignalInCouchMode_off_Windows_keeps_its_own_time()
    {
        W.Settings = TestPc.After(new CouchSettings { KeepTvSignalInCouchMode = false });
        InCouch();
        Assert.False(W.ScreenAwake.Held);
    }

    [Fact]
    public void Windows_refusing_to_leave_the_screen_on_does_not_stop_the_watcher()
    {
        W.ScreenAwake.Throws = true;
        InCouch();
        Assert.True(State.Couch);
        Assert.Single(W.LogLines(), l => l.Contains("screen-off time could not be changed"));
    }

    [Fact]
    public void Keyboard_use_inside_the_grace_period_does_not_leave()
    {
        var (_, watcher) = InCouch();
        W.Controller.TurnOff();
        W.Idle.Seconds = 0;
        W.Clock.Advance(TimeSpan.FromSeconds(60)); // walking to the couch after the TV Mode shortcut
        watcher.Step();
        Assert.True(State.Couch);

        W.Clock.Advance(TimeSpan.FromSeconds(40)); // grace (90 s) is over
        watcher.Step();
        Assert.False(State.Couch);
    }

    [Fact]
    public void Keyboard_use_with_the_controller_off_does_not_end_a_film_like_2026_11_18_23_57_06()
    {
        // A film started from Ondol on the TV remote has no controller on: a touch of the mouse
        // at the desk ended couch mode four minutes into the film.
        var (session, watcher) = InCouch();
        W.Controller.TurnOff();
        W.Clock.Advance(TimeSpan.FromMinutes(4));
        session.Player.Changed(open: true, W.Clock.UtcNow);
        W.Idle.Seconds = 0;
        watcher.Step();
        Assert.True(State.Couch);
        Assert.Contains("watch: keyboard/mouse used, controller off, but the player is open; staying in couch mode", W.LogLines());

        // Closed a minute ago: still inside the grace after the player.
        session.Player.Changed(open: false, W.Clock.UtcNow);
        W.Clock.Advance(TimeSpan.FromSeconds(60));
        watcher.Step();
        Assert.True(State.Couch);

        // Long enough after it closed, the desk rule applies again.
        W.Clock.Advance(TimeSpan.FromSeconds(40));
        watcher.Step();
        Assert.False(State.Couch);
    }

    [Fact]
    public void Keyboard_use_with_the_controller_still_on_does_not_leave()
    {
        var (_, watcher) = InCouch();
        W.Clock.Advance(TimeSpan.FromMinutes(5));
        W.Idle.Seconds = 0;
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void The_controller_check_after_keyboard_use_runs_at_most_every_ten_seconds()
    {
        var (_, watcher) = InCouch();
        W.Clock.Advance(TimeSpan.FromMinutes(5));
        W.Idle.Seconds = 0;
        watcher.Step();                 // controller on: checked, stays
        W.Controller.TurnOff();
        W.Clock.Advance(TimeSpan.FromSeconds(5));
        watcher.Step();                 // within 10 s of the last check: not checked yet
        Assert.True(State.Couch);
        W.Clock.Advance(TimeSpan.FromSeconds(6));
        watcher.Step();
        Assert.False(State.Couch);
    }

    [Fact]
    public void A_controller_connecting_while_a_game_is_closing_changes_nothing()
    {
        // During a session the controller drops and reconnects (Bluetooth) while a game shuts
        // down. The frontend's process stays alive the whole time, so nothing happens.
        var (_, watcher) = InCouch();
        int hw = W.Hardware().Count;
        W.Controller.TurnOff();
        watcher.Step();
        W.Controller.TurnOn();
        watcher.Step();
        watcher.Step();
        Assert.True(State.Couch);
        Assert.Equal(hw, W.Hardware().Count);
    }

    [Fact]
    public void One_missed_frontend_check_is_not_enough_to_leave()
    {
        var (_, watcher) = InCouch();
        W.Frontend.Open = false;
        watcher.Step();
        W.Frontend.Open = true;        // a blip (the frontend restarting its window)
        watcher.Step();
        W.Frontend.Open = false;
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void A_frontend_that_never_opened_is_not_counted_as_closed()
    {
        HaveTvSnapshotFromThisBoot();
        W.Frontend.OpensWhenStarted = false;
        var session = W.Session();
        var watcher = Watcher(session);
        session.Enter();
        watcher.Step();
        watcher.Step();
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void Frontend_closing_does_not_leave_when_the_setting_is_off()
    {
        W.Settings = TestPc.After(new CouchSettings { RestoreDeskWhenFrontendCloses = false });
        var (_, watcher) = InCouch();
        W.Frontend.Open = false;
        watcher.Step();
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void Without_a_hardware_id_any_xinput_controller_counts()
    {
        W.Settings = TestPc.After(new CouchSettings { ControllerHardwareId = "" }, nameof(CouchSettings.ControllerHardwareId));
        var watcher = Watcher(W.Session());
        HaveTvSnapshotFromThisBoot();
        watcher.Step();
        W.Controller.Mask = 1;
        W.Controller.Hid = false;
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void Idle_before_the_controller_appeared_is_what_counts()
    {
        // Idle 19 s (threshold 20) when the pad appears: the desk was in use.
        var watcher = Watcher(W.Session());
        W.Idle.Seconds = 19;
        watcher.Step();
        W.Controller.TurnOn();
        W.Idle.Seconds = 25;
        watcher.Step();
        Assert.False(State.Couch);
    }

    [Theory]
    [InlineData(20, 600, 20)]
    [InlineData(0, 600, 595)]
    [InlineData(0, 30, 60)]
    [InlineData(0, null, 300)]
    public void Idle_threshold_follows_the_prototype(int setting, int? screenOff, int expected)
    {
        W.Settings = TestPc.After(new CouchSettings { CouchIdleSeconds = setting });
        W.Idle.ScreenOff = screenOff;
        Assert.Equal(expected, ControllerRules.IdleThreshold(W.Settings, W.Idle));
    }

    // ---- frontend watcher (manual and resume runs) ----

    [Fact]
    public void A_newer_run_stops_an_older_frontend_watcher()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        string run = session.StartRun();
        session.Enter();
        W.Clock.OnSleep = _ => { if (State.RunId == run) session.StartRun(); };
        new FrontendWatcher(W.Settings, W.Ports, session, W.Log).Run(run);
        W.Clock.OnSleep = null;
        Assert.True(State.Couch);
        Assert.DoesNotContain("frontend closed -> desk", W.LogLines());
    }

    [Fact]
    public void Frontend_watcher_needs_four_misses_three_seconds_apart()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        string run = session.StartRun();
        session.Enter();
        var closedAt = W.Clock.UtcNow.AddSeconds(10);
        W.Clock.OnSleep = now => { if (now >= closedAt) W.Frontend.Open = false; };
        new FrontendWatcher(W.Settings, W.Ports, session, W.Log).Run(run);
        W.Clock.OnSleep = null;
        Assert.False(State.Couch);
        Assert.Contains("watching couch frontend", W.LogLines());
        Assert.Contains("frontend closed -> desk", W.LogLines());
    }

    // ---- resume ----

    [Fact]
    public void Resume_needs_two_positive_controller_checks_in_a_row()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        int checks = 0;
        // A stale "still connected" from before sleep, then gone, then really back.
        var answers = new[] { true, false, true, true };
        W.Clock.OnSleep = _ => { W.Controller.Hid = answers[Math.Min(checks, answers.Length - 1)]; checks++; };
        Assert.True(new ResumeRule(W.Settings, W.Ports, session, W.Log).Run());
        W.Clock.OnSleep = null;
        Assert.Contains("controller detected -> couch", W.LogLines());
    }

    [Fact]
    public void Resume_without_the_controller_goes_to_the_desk()
    {
        var session = W.Session();
        Assert.False(new ResumeRule(W.Settings, W.Ports, session, W.Log).Run());
        Assert.Contains("no controller -> desk", W.LogLines());
    }

    [Fact]
    public void A_second_resume_event_within_twenty_seconds_is_ignored()
    {
        var session = W.Session();
        var rule = new ResumeRule(W.Settings, W.Ports, session, W.Log);
        Assert.False(rule.IsDuplicate());
        session.StartRun();
        W.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(rule.IsDuplicate());
        W.Clock.Advance(TimeSpan.FromSeconds(16));
        Assert.False(rule.IsDuplicate());
    }
}
