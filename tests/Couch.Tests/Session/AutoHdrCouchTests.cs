using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// Auto HDR on for couch mode (AutoHdrInCouchMode). With it off, a full-screen SDR game on the TV
/// in HDR froze the LG OLED outright. Couch mode turns it on and puts
/// the person's own setting back exactly on leaving, in a rollback and after a crash. Fakes only.
/// </summary>
public class AutoHdrCouchTests : SessionTestBase
{
    public AutoHdrCouchTests() => HaveTvSnapshotFromThisBoot();

    [Fact]
    public void Entering_turns_auto_hdr_on_after_saving_it_and_leaving_puts_it_back_off()
    {
        W.AutoHdr.Switch = 0;
        var session = W.Session();
        session.Enter();
        Assert.Equal(1, W.AutoHdr.Switch);
        Assert.Equal("AutoHDREnable=0", State.SavedAutoHdr);

        session.Leave(closeFrontend: true);

        Assert.Equal(0, W.AutoHdr.Switch);
        Assert.Equal("", State.SavedAutoHdr);
        var log = W.LogLines();
        Assert.Contains("auto hdr: before: Auto HDR off (AutoHDREnable 0)", log);
        Assert.Contains("auto hdr: after: Auto HDR on (AutoHDREnable 1)", log);
        Assert.Contains("leave: auto hdr: before: Auto HDR on (AutoHDREnable 1); putting back AutoHDREnable 0", log);
        Assert.Contains("leave: auto hdr: after: Auto HDR off (AutoHDREnable 0)", log);
    }

    [Fact]
    public void A_switch_that_was_not_there_is_removed_again()
    {
        W.AutoHdr.Switch = null;
        var session = W.Session();
        session.Enter();
        Assert.Equal(1, W.AutoHdr.Switch);
        session.Leave(closeFrontend: true);
        Assert.Null(W.AutoHdr.Switch);
    }

    [Fact]
    public void Already_on_it_is_left_alone_and_left_on_at_the_desk()
    {
        W.AutoHdr.Switch = 1;
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.AutoHdr.TurnOns);
        Assert.Empty(W.AutoHdr.Restored);
        Assert.Equal(1, W.AutoHdr.Switch);
        Assert.DoesNotContain(EnterStep.AutoHdr, State.EnterSteps);
        Assert.Contains("auto hdr: already on; left as it is, and left on at the desk", W.LogLines());
    }

    [Fact]
    public void A_refused_change_never_stops_couch_mode()
    {
        W.AutoHdr.Switch = 0;
        W.AutoHdr.TurnOnThrows = true;
        var session = W.Session();
        Assert.True(session.Enter());
        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("auto hdr: UnauthorizedAccessException: registry refused; carrying on"));
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.AutoHdr.Switch);
    }

    [Fact]
    public void A_failed_restore_keeps_the_own_value_so_the_next_leave_puts_it_back()
    {
        W.AutoHdr.Switch = 0;
        var session = W.Session();
        session.Enter();
        W.AutoHdr.RestoreThrows = true;
        session.Leave(closeFrontend: true);
        Assert.Equal(1, W.AutoHdr.Switch);
        Assert.Equal("AutoHDREnable=0", State.SavedAutoHdr);

        W.AutoHdr.RestoreThrows = false;
        session.Enter(); // finds it on (still from last time): the saved 0 is kept, not replaced
        Assert.Equal("AutoHDREnable=0", State.SavedAutoHdr);
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.AutoHdr.Switch);
        Assert.Equal("", State.SavedAutoHdr);
    }

    [Fact]
    public void Switched_off_it_touches_nothing_and_says_nothing()
    {
        W.AutoHdr.Switch = 0;
        W.Settings = TestPc.After(new CouchSettings { AutoHdrInCouchMode = false }, asWritten: nameof(CouchSettings.AutoHdrInCouchMode));
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.AutoHdr.TurnOns);
        Assert.Equal(0, W.AutoHdr.Switch);
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("auto hdr"));
    }

    [Fact]
    public void A_crash_while_entering_is_undone_from_the_state_on_the_next_start()
    {
        W.AutoHdr.Switch = 0;
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        var s = State;
        s.Couch = false;
        s.Entering = true;
        s.EnterSteps = [EnterStep.Tv, EnterStep.LoadingScreen, EnterStep.Displays, EnterStep.AutoHdr];
        W.State.Save(s);

        var check = RecoveryRule.Check(State, ownerAlive: false);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files);
        Assert.Contains("recovery: would restore Auto HDR: AutoHDREnable 0 (as before couch mode, AutoHdrInCouchMode)", plan);

        Assert.True(new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 }.RecoverDesk(check));
        Assert.Equal(0, W.AutoHdr.Switch);
        Assert.Equal("", State.SavedAutoHdr);
    }

    [Fact]
    public void Left_in_couch_mode_by_a_crash_the_recovery_puts_it_back()
    {
        W.AutoHdr.Switch = 0;
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        var check = RecoveryRule.Check(State, ownerAlive: false);
        Assert.Equal(RecoveryKind.LeftInCouch, check.Kind);
        Assert.Contains("recovery: would restore Auto HDR: AutoHDREnable 0 (as before couch mode, AutoHdrInCouchMode)",
            RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files));
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 }.RecoverDesk(check);
        Assert.Equal(0, W.AutoHdr.Switch);
    }

    [Fact]
    public void A_dry_run_reads_but_never_changes_auto_hdr()
    {
        W.AutoHdr.Switch = 0;
        var session = W.Session(DryRun.Wrap(W.Ports, W.Log));
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Equal(0, W.AutoHdr.TurnOns);
        Assert.Empty(W.AutoHdr.Restored);
        Assert.Contains("dry-run: would turn Windows' Auto HDR on", W.LogLines());
        Assert.Contains("dry-run: would put Auto HDR back: AutoHDREnable 0", W.LogLines());
    }
}

public class DirectXGlobalSettingsTests
{
    [Theory]
    [InlineData("AutoHDREnable=0;SwapEffectUpgradeEnable=1;", "0")]
    [InlineData("SwapEffectUpgradeEnable=1;AutoHDREnable=1;", "1")]
    [InlineData("autohdrenable=1", "1")]
    [InlineData("SwapEffectUpgradeEnable=1;", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Get_reads_one_switch(string? text, string? expected) =>
        Assert.Equal(expected, DirectXGlobalSettings.Get(text, DirectXGlobalSettings.AutoHdr));

    [Theory]
    [InlineData("AutoHDREnable=0;SwapEffectUpgradeEnable=1;", "1", "AutoHDREnable=1;SwapEffectUpgradeEnable=1;")]
    [InlineData("SwapEffectUpgradeEnable=1;", "1", "SwapEffectUpgradeEnable=1;AutoHDREnable=1;")]
    [InlineData(null, "1", "AutoHDREnable=1;")]
    [InlineData("AutoHDREnable=1;SwapEffectUpgradeEnable=1;", null, "SwapEffectUpgradeEnable=1;")]
    [InlineData("AutoHDREnable=1;", null, "")]
    [InlineData("Odd;AutoHDREnable=0;VRROptimizeEnable=0;", "1", "Odd;AutoHDREnable=1;VRROptimizeEnable=0;")]
    public void With_changes_only_that_switch_and_keeps_the_rest_in_place(string? text, string? value, string expected) =>
        Assert.Equal(expected, DirectXGlobalSettings.With(text, DirectXGlobalSettings.AutoHdr, value));
}
