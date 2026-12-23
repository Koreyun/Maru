using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Recovery;

/// <summary>
/// docs/RELEASE-1.0.md A-07: a failure at any step of Enter leaves the desk exactly as it was
/// before Enter (displays, sound device, window animations, window positions), with the state
/// saying desk, and the steps undone newest first.
/// </summary>
public class RollbackTests : SessionTestBase
{
    public static TheoryData<string, int> EveryStep()
    {
        var data = new TheoryData<string, int>();
        foreach (var step in EnterStep.InOrder)
        {
            data.Add(step, 1);
            data.Add(step, 0); // the owner's baseline: animations off stay off
        }
        return data;
    }

    private void AssertDeskAsBefore(int minAnimateBefore, IReadOnlyList<string> windowsBefore, bool windowsSaved = true)
    {
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Comms);
        Assert.Equal(minAnimateBefore, W.Desktop.MinAnimate);
        if (windowsSaved) Assert.Equal(windowsBefore, W.Desktop.RestoredWindows.Last());
        Assert.False(W.Frontend.Open);
        var s = State;
        Assert.False(s.Couch);
        Assert.False(s.Entering);
        Assert.Empty(s.EnterSteps);
        Assert.Equal("", s.SavedAudioId);
        Assert.Equal(-1, s.SavedMinAnimate);
    }

    [Theory]
    [MemberData(nameof(EveryStep))]
    public void A_failure_at_any_step_of_enter_puts_the_desk_back(string step, int minAnimate)
    {
        HaveTvSnapshotFromThisBoot();
        W.Desktop.MinAnimate = minAnimate;
        W.Icons.Places["bin"] = (10, 10);
        var windowsBefore = W.Desktop.Windows;
        var session = W.Session();
        session.CrashTestStep = step;

        var ex = Assert.Throws<CrashTestException>(() => session.Enter());

        Assert.Contains(step, ex.Message);
        int at = EnterStep.InOrder.ToList().IndexOf(step);
        AssertDeskAsBefore(minAnimate, windowsBefore, windowsSaved: at >= EnterStep.InOrder.ToList().IndexOf(EnterStep.Windows));
        Assert.Contains(W.LogLines(), l => l.StartsWith($"enter: failed in the '{step}' step"));
        Assert.Contains("rollback: done; the state says desk", W.LogLines());
        // Every step begun is undone, and only those.
        foreach (var done in EnterStep.InOrder.Take(at + 1)) Assert.Contains($"rollback: {done}: undone", W.LogLines());
        foreach (var later in EnterStep.InOrder.Skip(at + 1)) Assert.DoesNotContain($"rollback: {later}: undoing", W.LogLines());
    }

    [Fact]
    public void The_steps_are_undone_newest_first()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        // The last step: everything else is done (the quiet steps come after the frontend shows).
        session.CrashTestStep = EnterStep.TaskbarFlashes;
        Assert.Throws<CrashTestException>(() => session.Enter());

        var hw = W.Hardware();
        int failed = hw.IndexOf("frontend start");
        var after = hw.Skip(failed + 1).ToList();
        int Pos(string h) { int i = after.FindIndex(x => x.StartsWith(h, StringComparison.Ordinal)); Assert.True(i >= 0, h + " not found in " + string.Join(", ", after)); return i; }
        // update hold, do not disturb, frontend, couch, animations, displays, windows, desk sound, loading screen, TV.
        Assert.True(Pos("active hours restore") < Pos("dnd restore"));
        Assert.True(Pos("dnd restore") < Pos("frontend close"));
        Assert.True(Pos("frontend close") < Pos("min animate 1"));
        Assert.True(Pos("min animate 1") < Pos("restore desk"));
        Assert.True(Pos("restore desk") < Pos("restore 2 windows"));
        Assert.True(Pos("restore 2 windows") < Pos("audio default"));
        Assert.True(Pos("audio default") < Pos("curtain end"));
        Assert.True(Pos("curtain end") < Pos("tv home"));

        var log = LogFrom("enter: failed");
        Assert.Equal("enter: failed in the 'taskbar-flashes' step (CrashTestException: crash test: Enter fails as the 'taskbar-flashes' step starts (MARU_CRASH_TEST)); rolling back [taskbar-flashes, update-hold, do-not-disturb, frontend, couch, animations, displays, windows, desk-sound, loading-screen, tv], newest first", log[0]);
        Assert.Equal(
            ["taskbar-flashes", "update-hold", "do-not-disturb", "frontend", "couch", "animations", "displays", "windows", "desk-sound", "loading-screen", "tv"],
            log.Where(l => l.StartsWith("rollback: ") && l.EndsWith(": undoing")).Select(l => l["rollback: ".Length..^": undoing".Length]));
    }

    [Fact]
    public void A_switch_that_throws_halfway_is_put_back_from_the_desk_snapshot()
    {
        // No TV-only capture yet (first switch after a boot): MultiMonitorTool, step by step, and it
        // fails after making the TV the main display with the desk still on.
        StepsWork();
        var mmt = W.Steps.Effect!;
        W.Steps.Effect = args =>
        {
            mmt(args);
            if (args == "/SetPrimary HEC002F") throw new InvalidOperationException("MultiMonitorTool crashed");
        };
        var session = W.Session();

        Assert.Throws<InvalidOperationException>(() => session.Enter());

        AssertDeskAsBefore(1, W.Desktop.Windows);
        Assert.Contains("display: restoring captured desk arrangement -> result 0 (0 = ok)", W.LogLines());
    }

    [Fact]
    public void A_throw_after_couch_mode_started_rolls_the_whole_session_back()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Started += () => throw new IOException("the pipe broke");

        Assert.Throws<IOException>(() => session.Enter());

        AssertDeskAsBefore(1, W.Desktop.Windows);
        Assert.Equal(1, W.Frontend.Closes);
    }

    [Fact]
    public void A_failing_undo_is_logged_and_the_rest_still_runs()
    {
        // The step-by-step switch throws halfway, and the way back fails too: the desk snapshot is
        // refused and MultiMonitorTool throws. The other steps are still undone.
        StepsWork();
        var mmt = W.Steps.Effect!;
        W.Steps.Effect = args =>
        {
            if (args.StartsWith("/SetPrimary", StringComparison.Ordinal) || args.StartsWith(@"/disable \\.\", StringComparison.Ordinal))
                throw new IOException("MultiMonitorTool is gone");
            mmt(args);
        };
        W.Displays.RestoreResult = 5;
        var session = W.Session();

        Assert.Throws<IOException>(() => session.Enter());

        var log = W.LogLines();
        Assert.Contains("rollback: displays: IOException: MultiMonitorTool is gone", log);
        Assert.Contains("rollback: displays: could not be undone (see above); carrying on with the rest", log);
        Assert.Contains("rollback: windows: undone", log);
        Assert.Contains("rollback: tv: undone", log);
        Assert.Contains("tv home", W.Hardware());
        Assert.False(State.Couch);
        Assert.False(State.Entering);
    }

    [Fact]
    public void Entering_when_already_in_couch_mode_never_rolls_back_the_running_session()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        W.Frontend.Open = false;
        session.CrashTestStep = EnterStep.Frontend; // never marked: this call does not enter
        Assert.False(session.Enter());
        Assert.True(State.Couch);
        Assert.Equal("tv", W.Displays.Arrangement);
    }

    [Fact]
    public void A_good_entry_leaves_no_entering_mark_and_records_its_process()
    {
        HaveTvSnapshotFromThisBoot();
        var session = new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 };
        session.Enter();
        var s = State;
        Assert.True(s.Couch);
        Assert.False(s.Entering);
        Assert.Empty(s.EnterSteps);
        Assert.Equal(4242, s.SessionPid);
        Assert.Equal(W.Clock.BootTimeUtc.Ticks, s.SessionBootTicks);
        Assert.Equal(0, s.ShellRestarts);
    }

    [Fact]
    public void Desk_mode_after_an_entry_left_halfway_puts_the_desk_back()
    {
        // The old bug: screens on the TV, state.json says desk, so Desk mode did nothing.
        new RollbackScenario(W).KilledAfterTheDisplaysStep();
        Assert.True(W.Session().Leave(closeFrontend: true));
        AssertDeskAsBefore(1, W.Desktop.Windows);
    }
}
