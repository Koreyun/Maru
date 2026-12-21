using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Recovery;

/// <summary>docs/RELEASE-1.0.md A-07: a session that never finished leaving is found on start and the desk is put back from the snapshots.</summary>
public class RecoveryRuleTests : SessionTestBase
{
    private static readonly DateTime Boot = new(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void At_the_desk_there_is_nothing_to_do()
    {
        var check = RecoveryRule.Check(new CouchState(), ownerAlive: false);
        Assert.False(check.Needed);
        Assert.Equal(RecoveryAction.Nothing, RecoveryRule.Decide(check, recoverDeskOnStart: true));
    }

    [Fact]
    public void A_session_whose_agent_still_runs_is_left_to_it()
    {
        var check = RecoveryRule.Check(new CouchState { Couch = true, SessionPid = 4242 }, ownerAlive: true);
        Assert.Equal(RecoveryKind.None, check.Kind);
        Assert.Contains("still running", check.Line);
    }

    [Theory]
    [InlineData(true, false, RecoveryKind.LeftInCouch)]
    [InlineData(false, true, RecoveryKind.LeftEntering)]
    [InlineData(true, true, RecoveryKind.LeftEntering)] // between "couch" and the end of Enter: undo the steps
    public void A_stale_session_is_found(bool couch, bool entering, RecoveryKind kind)
    {
        var check = RecoveryRule.Check(new CouchState { Couch = couch, Entering = entering, SessionPid = 4242 }, ownerAlive: false);
        Assert.Equal(kind, check.Kind);
        Assert.Equal(RecoveryAction.Restore, RecoveryRule.Decide(check, recoverDeskOnStart: true));
        Assert.Equal(RecoveryAction.Offer, RecoveryRule.Decide(check, recoverDeskOnStart: false));
    }

    [Fact]
    public void The_owner_counts_only_in_the_same_boot_and_another_process()
    {
        var s = new CouchState { Couch = true, SessionPid = 4242, SessionBootTicks = Boot.Ticks };
        Assert.True(RecoveryRule.OwnerMayBeAlive(s, currentPid: 100, Boot, pid => pid == 4242));
        Assert.True(RecoveryRule.OwnerMayBeAlive(s, currentPid: 100, Boot.AddSeconds(30), pid => pid == 4242)); // the boot time wobbles
        Assert.False(RecoveryRule.OwnerMayBeAlive(s, currentPid: 100, Boot, pid => false));                     // gone
        Assert.False(RecoveryRule.OwnerMayBeAlive(s, currentPid: 100, Boot.AddDays(1), pid => true));           // restarted since: a reused ID
        Assert.False(RecoveryRule.OwnerMayBeAlive(s, currentPid: 4242, Boot, pid => true));                     // this very process
        Assert.False(RecoveryRule.OwnerMayBeAlive(new CouchState { Couch = true }, 100, Boot, pid => true));    // from before 1.0
        Assert.False(RecoveryRule.OwnerMayBeAlive(s, 100, Boot, pid => throw new InvalidOperationException()));
    }

    [Fact]
    public void An_agent_killed_in_couch_mode_is_put_back_exactly_on_the_next_start()
    {
        HaveTvSnapshotFromThisBoot();
        W.Desktop.MinAnimate = 0;
        var windowsBefore = W.Desktop.Windows;
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        Assert.Equal("tv", W.Displays.Arrangement);
        // The agent is killed here. A new one starts:
        var next = new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 };
        var s = State;
        var check = RecoveryRule.Check(s, RecoveryRule.OwnerMayBeAlive(s, 5000, W.Clock.BootTimeUtc, _ => false));
        Assert.Equal(RecoveryKind.LeftInCouch, check.Kind);

        var plan = RecoveryRule.Plan(check, s, W.Settings, W.Paths, W.Files);
        Assert.Equal(
        [
            "recovery: would restore the TV: home (TvOnExit)",
            "recovery: would restore the couch frontend: closed",
            "recovery: would restore the screens: the desk arrangement captured before couch mode (desk-snapshot.bin, 408 bytes), then HDR refreshed (RefreshHdrOnReturn)",
            "recovery: would restore window positions: 2 from windows.txt",
            $"recovery: would restore the sound device {FakeAudio.DeskSpeakers}, communications {FakeAudio.DeskSpeakers}",
            "recovery: would restore window animations: 0 (as before couch mode)",
            "recovery: would restore notifications: ToastEnabled 1, Global not set (as before couch mode, DoNotDisturbInCouchMode)",
            "recovery: would restore Windows Update's active hours: Start 8, End 17, Smart not set (as before couch mode, HoldUpdateRestartsInCouchMode)",
            "recovery: would restore taskbar flashes: nothing to put back (they were only watched while couch mode ran)",
            "recovery: would restore Auto HDR: AutoHDREnable 0 (as before couch mode, AutoHdrInCouchMode)",
            "recovery: would restore the loading screen: ended",
            "recovery: would restore the state: desk",
        ], plan);

        Assert.True(next.RecoverDesk(check));
        // The quiet couch is put back exactly as it was, by an agent that never saw it change.
        Assert.Equal(1, W.DoNotDisturb.ToastEnabled);
        Assert.Null(W.DoNotDisturb.GlobalToasts);
        Assert.Equal((8, 17), (W.UpdateRestarts.Start, W.UpdateRestarts.End));
        Assert.Equal(0, W.AutoHdr.Switch);

        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(0, W.Desktop.MinAnimate);
        Assert.Equal(windowsBefore, W.Desktop.RestoredWindows.Last());
        Assert.False(W.Frontend.Open);
        Assert.False(State.Couch);
        // The plan matched what was done: the desk snapshot's 408 bytes were applied.
        Assert.Contains("restore desk", W.Hardware());
    }

    [Fact]
    public void An_agent_killed_halfway_into_couch_mode_is_undone_in_reverse_on_the_next_start()
    {
        var scenario = new RollbackScenario(W);
        scenario.KilledAfterTheDisplaysStep();
        var s = State;
        var check = RecoveryRule.Check(s, ownerAlive: false);
        Assert.Equal(RecoveryKind.LeftEntering, check.Kind);
        Assert.Equal("recovery: couch mode was being entered by agent pid 4242, which is gone; steps begun: [tv, loading-screen, desk-sound, windows, displays]", check.Line);
        Assert.Equal(
        [
            "recovery: would restore the screens: the desk arrangement captured before couch mode (desk-snapshot.bin, 408 bytes), then HDR refreshed (RefreshHdrOnReturn)",
            "recovery: would restore window positions: 2 from windows.txt",
            $"recovery: would restore the sound device {FakeAudio.DeskSpeakers}, communications {FakeAudio.DeskSpeakers}",
            "recovery: would restore the loading screen: ended",
            "recovery: would restore the TV: home (TvOnExit)",
            "recovery: would restore the state: desk",
        ], RecoveryRule.Plan(check, s, W.Settings, W.Paths, W.Files));

        Assert.True(W.Session().RecoverDesk(check));

        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Comms);
        Assert.Equal(1, W.Desktop.MinAnimate); // never touched, never changed
        Assert.Single(W.Desktop.RestoredWindows);
        Assert.False(State.Entering);
        Assert.Equal(["restore desk", "hdr refresh 1200", "restore 2 windows"], W.Hardware().Where(h => h.StartsWith("restore") || h.StartsWith("hdr")));
    }

    [Fact]
    public void In_a_dry_run_the_restore_only_says_what_it_would_do()
    {
        var scenario = new RollbackScenario(W);
        scenario.KilledAfterTheDisplaysStep();
        var dry = W.Session(DryRun.Wrap(W.Ports, W.Log));
        Assert.True(dry.RecoverDesk(RecoveryRule.Check(State, false)));
        Assert.Equal("tv", W.Displays.Arrangement); // untouched
        Assert.Contains("dry-run: would apply a captured screen arrangement (408 bytes)", W.LogLines());
        Assert.Contains($"dry-run: would make {FakeAudio.DeskSpeakers} the default sound device", W.LogLines());
        Assert.Contains("dry-run: would put 2 windows back", W.LogLines());
    }

    [Fact]
    public void Nothing_saved_says_so_in_the_plan()
    {
        var s = new CouchState { Entering = true, EnterSteps = [EnterStep.Tv, EnterStep.LoadingScreen, EnterStep.DeskSound, EnterStep.Windows, EnterStep.Displays, EnterStep.Animations] };
        var settings = TestPc.After(new CouchSettings { TvControl = false, RefreshHdrOnReturn = false });
        var plan = RecoveryRule.Plan(RecoveryRule.Check(s, false), s, settings, W.Paths, W.Files);
        Assert.Contains("recovery: would restore window animations: none saved, left as they are", plan);
        Assert.Contains("recovery: would restore the screens: no saved arrangement; the TV switched off step by step", plan);
        Assert.Contains("recovery: would restore window positions: none saved", plan);
        Assert.Contains("recovery: would restore the sound devices: none saved, left as they are", plan);
        Assert.DoesNotContain(plan, l => l.Contains("the TV:"));
    }
}

/// <summary>The kill scenario shared by the rollback and recovery tests.</summary>
internal sealed class RollbackScenario(FakeWorld w)
{
    /// <summary>
    /// What a kill (or a power cut) right after the displays switched leaves behind: the TV is the
    /// only screen, Windows moved the sound to it, and the state says entering with five steps.
    /// </summary>
    public void KilledAfterTheDisplaysStep()
    {
        w.Files.Binary[w.Paths.DeskSnapshot] = System.Text.Encoding.ASCII.GetBytes("desk".PadRight(408));
        w.Files.Files[w.Paths.Windows] = string.Join("\r\n", w.Desktop.Windows);
        w.Displays.Arrangement = "tv";
        w.Audio.DisplaysChanged("desk", "tv");
        w.State.Save(new CouchState
        {
            Entering = true,
            EnterSteps = [EnterStep.Tv, EnterStep.LoadingScreen, EnterStep.DeskSound, EnterStep.Windows, EnterStep.Displays],
            SavedAudioId = FakeAudio.DeskSpeakers,
            SavedCommsAudioId = FakeAudio.DeskSpeakers,
            SessionPid = 4242,
            SessionBootTicks = w.Clock.BootTimeUtc.Ticks,
        });
    }
}
