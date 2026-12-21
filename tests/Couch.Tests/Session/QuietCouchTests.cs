using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// A quiet couch: notification banners off, Windows Update's
/// restarts held and taskbar flashes stopped while couch mode runs, and EXACTLY the previous state
/// back on leaving, in a rollback and after a crash. All with fakes; nothing real is touched.
/// </summary>
public class QuietCouchTests : SessionTestBase
{
    public QuietCouchTests() => HaveTvSnapshotFromThisBoot();

    // ---- do not disturb ----

    [Fact]
    public void Entering_turns_banners_off_after_saving_what_was_there_and_leaving_puts_it_back_exactly()
    {
        W.DoNotDisturb.ToastEnabled = 1;
        W.DoNotDisturb.GlobalToasts = null; // not there at all, as on a fresh Windows
        var session = W.Session();
        var dnd = W.DoNotDisturb;
        session.Enter();
        Assert.Equal(0, dnd.ToastEnabled);
        Assert.Equal(0, dnd.GlobalToasts);
        Assert.Equal("ToastEnabled=1;Global=absent", State.SavedDoNotDisturb);

        session.Leave(closeFrontend: true);

        Assert.Equal(1, dnd.ToastEnabled);
        Assert.Null(dnd.GlobalToasts); // removed again, not left at 0 or 1
        Assert.Equal("", State.SavedDoNotDisturb);
        var log = W.LogLines();
        Assert.Contains(log, l => l.StartsWith("do not disturb: before: banners on"));
        Assert.Contains(log, l => l.StartsWith("do not disturb: after: banners off"));
        Assert.Contains(log, l => l.StartsWith("leave: do not disturb: before: banners off") && l.EndsWith("putting back ToastEnabled 1, Global not set"));
        Assert.Contains(log, l => l.StartsWith("leave: do not disturb: after: banners on"));
    }

    [Fact]
    public void A_restore_that_fails_keeps_the_old_values_so_the_next_leave_puts_them_back()
    {
        // Bug hunt round 2: Leave cleared the saved values even when the restore threw; the next
        // Enter then found banners "already off" and saved nothing, so they never came back.
        var dnd = W.DoNotDisturb;
        dnd.ToastEnabled = 1;
        var session = W.Session();
        session.Enter();
        dnd.RestoreThrows = true;
        session.Leave(closeFrontend: true);
        Assert.False(State.Couch);
        Assert.Equal(0, dnd.ToastEnabled);
        Assert.Equal("ToastEnabled=1;Global=absent", State.SavedDoNotDisturb);
        dnd.RestoreThrows = false;
        session.Enter();
        Assert.Equal("ToastEnabled=1;Global=absent", State.SavedDoNotDisturb); // banners already off: kept
        session.Leave(closeFrontend: true);
        Assert.Equal(1, dnd.ToastEnabled);
        Assert.Equal("", State.SavedDoNotDisturb);
    }

    [Fact]
    public void Banners_changed_by_the_person_since_a_failed_restore_are_theirs_to_keep()
    {
        var dnd = W.DoNotDisturb;
        dnd.ToastEnabled = 1;
        dnd.GlobalToasts = 0;
        var session = W.Session();
        session.Enter();
        dnd.RestoreThrows = true;
        session.Leave(closeFrontend: true);
        dnd.RestoreThrows = false;
        (dnd.ToastEnabled, dnd.GlobalToasts) = (1, 1); // turned on in Windows since
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal((1, 1), (dnd.ToastEnabled, dnd.GlobalToasts));
    }

    [Fact]
    public void A_half_done_restore_does_not_replace_the_persons_own_values_at_the_next_enter()
    {
        // One of the two switches went back, then Windows refused the other: the next Enter read
        // that half as "before" and kept it, so the other switch stayed off at the desk for good.
        var dnd = W.DoNotDisturb;
        dnd.ToastEnabled = 1;
        dnd.GlobalToasts = 1;
        var session = W.Session();
        session.Enter();
        dnd.RestoreThrows = true;
        session.Leave(closeFrontend: true);
        dnd.ToastEnabled = 1; // the half that worked
        dnd.RestoreThrows = false;
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal((1, 1), (dnd.ToastEnabled, dnd.GlobalToasts));
    }

    [Fact]
    public void A_failed_active_hours_restore_is_not_overwritten_by_the_held_hours_at_the_next_enter()
    {
        // The next Enter read the hours still held from last time as "before" and saved them over
        // the person's own, which were then never put back.
        var hours = W.UpdateRestarts;
        var session = W.Session();
        session.Enter();
        string own = State.SavedActiveHours;
        Assert.NotEqual("", own);
        hours.RestoreThrows = true;
        session.Leave(closeFrontend: true);
        Assert.Equal(own, State.SavedActiveHours);
        hours.RestoreThrows = false;
        hours.LocalHour = (hours.LocalHour + 5) % 24; // a later evening: the held hours no longer cover the next 18 h
        session.Enter();
        Assert.Equal(own, State.SavedActiveHours);
        session.Leave(closeFrontend: true);
        Assert.Equal((8, 17), (hours.Start, hours.End));
    }

    [Fact]
    public void The_old_values_are_in_the_state_before_banners_go_off()
    {
        string? inState = null, step = null;
        var before = W.DoNotDisturb.Read().Saved;
        // Read the state file at the moment TurnOn runs: a crash right after still puts the old values back.
        var probe = new ProbeDnd(W, () => { var s = W.State.Load(); inState = s.SavedDoNotDisturb; step = s.EnterSteps[^1]; });
        new CouchSession(W.Settings, W.Ports with { DoNotDisturb = probe }, W.Paths, W.State, W.Log).Enter();
        Assert.Equal(before, inState);
        Assert.Equal(EnterStep.DoNotDisturb, step);
    }

    [Fact]
    public void Banners_already_off_are_left_alone_and_stay_off_at_the_desk()
    {
        W.DoNotDisturb.ToastEnabled = 0;
        W.DoNotDisturb.GlobalToasts = 0;
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.DoNotDisturb.TurnOns);
        Assert.Empty(W.DoNotDisturb.Restored);
        Assert.Equal((0, 0), (W.DoNotDisturb.ToastEnabled, W.DoNotDisturb.GlobalToasts));
        Assert.Contains("do not disturb: already on; left as it is, and left on at the desk", W.LogLines());
    }

    [Fact]
    public void A_refused_change_never_stops_couch_mode_and_what_was_saved_still_goes_back()
    {
        W.DoNotDisturb.TurnOnThrows = true;
        W.UpdateRestarts.HoldThrows = true;
        var session = W.Session();
        Assert.True(session.Enter());
        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("do not disturb: UnauthorizedAccessException: registry refused; carrying on"));
        Assert.Contains(W.LogLines(), l => l.StartsWith("update restarts: UnauthorizedAccessException: HKLM refused; carrying on"));
        session.Leave(closeFrontend: true);
        Assert.Single(W.DoNotDisturb.Restored);
        Assert.Equal((8, 17), (W.UpdateRestarts.Start, W.UpdateRestarts.End));
    }

    [Fact]
    public void Switched_off_it_touches_nothing_and_says_nothing()
    {
        W.Settings = TestPc.After(new CouchSettings { DoNotDisturbInCouchMode = false, HoldUpdateRestartsInCouchMode = false, StopTaskbarFlashesInCouchMode = false });
        var session = W.Session();
        session.Enter();
        Assert.False(W.Flashes.Watching);
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.DoNotDisturb.TurnOns);
        Assert.Empty(W.UpdateRestarts.Holds);
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("do not disturb") || l.Contains("update restarts") || l.Contains("taskbar flash"));
        Assert.DoesNotContain(EnterStep.DoNotDisturb, State.EnterSteps);
    }

    // ---- update restarts ----

    [Fact]
    public void Active_hours_start_now_for_the_held_hours_and_the_persons_own_come_back()
    {
        W.UpdateRestarts.Start = 8;
        W.UpdateRestarts.End = 17;
        W.UpdateRestarts.LocalHour = 20;
        var session = W.Session();
        session.Enter();
        Assert.Equal((20, 14), W.UpdateRestarts.Holds.Single()); // 18 hours from 20:00
        Assert.Equal("Start=8;End=17;Smart=absent", State.SavedActiveHours);
        Assert.Contains(W.LogLines(), l => l.StartsWith("update restarts: before: active hours 8 to 17"));
        Assert.Contains(W.LogLines(), l => l.StartsWith("update restarts: after: active hours 20 to 14"));

        session.Leave(closeFrontend: true);
        Assert.Equal((8, 17), (W.UpdateRestarts.Start, W.UpdateRestarts.End));
        Assert.Null(W.UpdateRestarts.Smart);
        Assert.Equal("", State.SavedActiveHours);
    }

    [Fact]
    public void Automatic_active_hours_are_switched_to_manual_for_the_session_and_back_to_automatic()
    {
        W.UpdateRestarts.Smart = 1;
        var session = W.Session();
        session.Enter();
        Assert.Equal(0, W.UpdateRestarts.Smart);
        session.Leave(closeFrontend: true);
        Assert.Equal(1, W.UpdateRestarts.Smart);
        Assert.Equal((8, 17), (W.UpdateRestarts.Start, W.UpdateRestarts.End));
    }

    [Fact]
    public void Hours_that_already_cover_the_session_are_left_as_they_are()
    {
        W.Settings = TestPc.After(new CouchSettings { UpdateHoldHours = 6 });
        W.UpdateRestarts.Start = 11;
        W.UpdateRestarts.End = 5; // 11:00 to 05:00, past midnight
        W.UpdateRestarts.LocalHour = 20;
        var session = W.Session();
        session.Enter();
        Assert.Empty(W.UpdateRestarts.Holds);
        Assert.Equal("", State.SavedActiveHours);
        Assert.Contains("update restarts: the active hours already cover the next 6 h; left as they are", W.LogLines());
    }

    [Theory]
    [InlineData(8, 17, 9, 8, true)]
    [InlineData(8, 17, 9, 9, false)]
    [InlineData(11, 5, 20, 9, true)]
    [InlineData(11, 5, 20, 10, false)]
    [InlineData(11, 5, 3, 2, true)]
    [InlineData(11, 5, 6, 1, false)]
    [InlineData(5, 5, 6, 1, false)]
    public void Covers_counts_hours_across_midnight(int start, int end, int from, int hours, bool covers) =>
        Assert.Equal(covers, UpdateHoldRule.Covers(start, end, from, hours));

    [Fact]
    public void The_hold_never_asks_for_more_than_Windows_allows()
    {
        var now = new ActiveHours("x", 8, 17, false, 23, "");
        Assert.Equal((23, 17), UpdateHoldRule.Plan(now, 99)); // 18 hours at most
        Assert.Equal((23, 0), UpdateHoldRule.Plan(now, 1));
    }

    // ---- taskbar flashes ----

    [Fact]
    public void A_flash_during_couch_mode_is_stopped_and_logged_and_none_after_leaving()
    {
        var session = W.Session();
        session.Enter();
        Assert.True(W.Flashes.Watching);
        W.Flashes.Flash(0x1234, "0x1234 'Discord' (Discord 4100)");
        Assert.Equal([(nint)0x1234], W.Flashes.Stopped);
        Assert.Contains("taskbar flash: before: 0x1234 'Discord' (Discord 4100) is flashing for attention; stopping it (StopTaskbarFlashesInCouchMode)", W.LogLines());
        Assert.Contains("taskbar flash: after: stopped", W.LogLines());

        session.Leave(closeFrontend: true);
        Assert.False(W.Flashes.Watching);
        session.Quiet.OnFlash(new FlashSeen(0x5678, "late"));
        Assert.Single(W.Flashes.Stopped);
    }

    // ---- rollback and crash recovery ----

    [Fact]
    public void Leaving_says_so_once_the_state_says_desk()
    {
        var session = W.Session();
        bool? desk = null;
        session.Left += () => desk = !State.Couch; // what MusicPause plays again on
        session.Enter();
        Assert.Null(desk);
        session.Leave(closeFrontend: true);
        Assert.True(desk);
    }

    [Fact]
    public void A_failure_in_the_last_quiet_step_rolls_the_others_back_exactly()
    {
        W.UpdateRestarts.Smart = 1;
        var session = W.Session();
        session.CrashTestStep = EnterStep.TaskbarFlashes; // the last step since the quiet steps follow the frontend
        Assert.Throws<CrashTestException>(() => session.Enter());
        Assert.Equal((1, null), (W.DoNotDisturb.ToastEnabled, W.DoNotDisturb.GlobalToasts));
        Assert.Equal((8, 17, 1), (W.UpdateRestarts.Start, W.UpdateRestarts.End, W.UpdateRestarts.Smart));
        Assert.False(W.Flashes.Watching);
        Assert.Equal(("", ""), (State.SavedDoNotDisturb, State.SavedActiveHours));
        var log = W.LogLines();
        Assert.Contains(log, l => l.StartsWith("rollback: do not disturb: before: banners off"));
        Assert.Contains(log, l => l.StartsWith("rollback: update restarts: after: active hours 8 to 17 (automatic)"));
    }

    [Fact]
    public void A_crash_as_the_hold_starts_is_undone_on_the_next_start_from_the_state()
    {
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        // Simulate the agent dying between saving the hours and finishing: the state says entering.
        var s = State;
        s.Couch = false;
        s.Entering = true;
        s.EnterSteps = [EnterStep.Tv, EnterStep.LoadingScreen, EnterStep.Displays, EnterStep.DoNotDisturb, EnterStep.UpdateHold];
        W.State.Save(s);

        var check = RecoveryRule.Check(State, ownerAlive: false);
        Assert.Equal(RecoveryKind.LeftEntering, check.Kind);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files);
        Assert.Contains("recovery: would restore Windows Update's active hours: Start 8, End 17, Smart not set (as before couch mode, HoldUpdateRestartsInCouchMode)", plan);
        Assert.Contains("recovery: would restore notifications: ToastEnabled 1, Global not set (as before couch mode, DoNotDisturbInCouchMode)", plan);
        Assert.True(plan.ToList().FindIndex(l => l.Contains("active hours")) < plan.ToList().FindIndex(l => l.Contains("notifications")));

        Assert.True(new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 }.RecoverDesk(check));
        Assert.Equal((1, null), (W.DoNotDisturb.ToastEnabled, W.DoNotDisturb.GlobalToasts));
        Assert.Equal((8, 17), (W.UpdateRestarts.Start, W.UpdateRestarts.End));
    }

    [Fact]
    public void A_dry_run_reads_but_never_changes_notifications_hours_or_flashes()
    {
        var session = W.Session(DryRun.Wrap(W.Ports, W.Log));
        session.Enter();
        W.Flashes.Flash(0x99);
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.DoNotDisturb.TurnOns);
        Assert.Empty(W.DoNotDisturb.Restored);
        Assert.Empty(W.UpdateRestarts.Holds);
        Assert.Empty(W.Flashes.Stopped);
        var log = W.LogLines();
        Assert.Contains("dry-run: would turn Windows notification banners off (do not disturb)", log);
        Assert.Contains("dry-run: would set Windows Update's active hours to 20:00 to 14:00", log);
        Assert.Contains("dry-run: would stop the taskbar flash of window 153", log);
        Assert.Contains("dry-run: would put the notification switches back: ToastEnabled 1, Global not set", log);
        Assert.Contains("dry-run: would put Windows Update's active hours back: Start 8, End 17, Smart not set", log);
    }

    // ---- saved values ----

    [Fact]
    public void Saved_values_keep_a_missing_value_as_missing()
    {
        string text = SavedValues.Encode([new("A", 1), new("B", null), new("C", 0)]);
        Assert.Equal("A=1;B=absent;C=0", text);
        Assert.Equal([new("A", 1), new("B", (int?)null), new("C", 0)], SavedValues.Decode(text));
        Assert.Equal("A 1, B not set, C 0", SavedValues.Describe(text));
        Assert.Empty(SavedValues.Decode(""));
        Assert.Equal([new("A", 1)], SavedValues.Decode("A=1;junk;=3;B=x"));
        Assert.Throws<ArgumentException>(() => SavedValues.Encode([new("A=B", 1)]));
    }

    /// <summary>Do not disturb that reads the state file at the moment it is turned on.</summary>
    private sealed class ProbeDnd(FakeWorld w, Action onTurnOn) : IDoNotDisturb
    {
        public QuietReading Read() => w.DoNotDisturb.Read();
        public void TurnOn() { onTurnOn(); w.DoNotDisturb.TurnOn(); }
        public void Restore(string saved) => w.DoNotDisturb.Restore(saved);
    }
}
