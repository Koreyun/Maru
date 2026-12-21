using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Session;

namespace Couch.Tests.Recovery;

/// <summary>docs/RELEASE-1.0.md A-09: the shell crashes during couch mode; the agent starts it again once, then goes back to the desk.</summary>
public class ShellExitTests : SessionTestBase
{
    [Theory]
    [InlineData(true, null, 0, 1, ShellExitAction.Desk)]      // exit not known: the prototype's rule
    [InlineData(false, 1, 0, 1, ShellExitAction.Desk)]        // not the Maru shell: never restarted
    [InlineData(true, 0, 0, 1, ShellExitAction.Desk)]         // closed normally (Exit, --test-exit)
    [InlineData(true, 70, 0, 1, ShellExitAction.Restart)]     // its own crash code
    [InlineData(true, 1, 0, 1, ShellExitAction.Restart)]      // taskkill /F
    [InlineData(true, -1, 1, 1, ShellExitAction.DeskAfterCrash)]
    [InlineData(true, -1, 0, 0, ShellExitAction.DeskAfterCrash)] // ShellRestartsAfterCrash = 0
    [InlineData(true, -1, 2, 3, ShellExitAction.Restart)]
    public void The_rule(bool maru, int? code, int sofar, int allowed, ShellExitAction expected) =>
        Assert.Equal(expected, ShellExitRule.Decide(maru, code, sofar, allowed).Action);

    private (CouchSession, ControllerWatcher) InCouch()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        var watcher = Watcher(session);
        session.Enter();
        watcher.Step();
        return (session, watcher);
    }

    [Fact]
    public void A_killed_shell_is_started_again_once_then_the_desk_comes_back()
    {
        var (_, watcher) = InCouch();
        Assert.Equal(1, W.Frontend.Starts);

        W.Frontend.Ends(1); // killed
        watcher.Step();
        watcher.Step();
        Assert.True(State.Couch);
        Assert.Equal(2, W.Frontend.Starts);
        Assert.Equal(1, State.ShellRestarts);
        Assert.Contains("watch: the shell ended with exit code 1 (a crash or a kill); starting it again (1 of 1, ShellRestartsAfterCrash)", W.LogLines());

        watcher.Step(); // it is running again
        W.Frontend.Ends(70); // and crashes again
        watcher.Step();
        watcher.Step();
        Assert.False(State.Couch);
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(2, W.Frontend.Starts);
        Assert.Contains("watch: the shell ended with exit code 70 (a crash or a kill) again after 1 restart(s) -> desk", W.LogLines());
        Assert.Contains("watch: frontend closed -> desk", W.LogLines());
    }

    [Fact]
    public void A_shell_closed_normally_goes_back_to_the_desk_at_once()
    {
        var (_, watcher) = InCouch();
        W.Frontend.Ends(0);
        watcher.Step();
        watcher.Step();
        Assert.False(State.Couch);
        Assert.Equal(1, W.Frontend.Starts);
    }

    [Fact]
    public void With_no_restarts_allowed_a_crash_goes_straight_to_the_desk()
    {
        W.Settings = TestPc.After(new CouchSettings { ShellRestartsAfterCrash = 0 });
        var (_, watcher) = InCouch();
        W.Frontend.Ends(-1);
        watcher.Step();
        watcher.Step();
        Assert.False(State.Couch);
        Assert.Equal(1, W.Frontend.Starts);
    }

    [Fact]
    public void A_new_session_gets_its_restart_again()
    {
        var (session, watcher) = InCouch();
        W.Frontend.Ends(1);
        watcher.Step();
        watcher.Step();
        Assert.Equal(1, State.ShellRestarts);
        session.Leave(true);
        Assert.Equal(0, State.ShellRestarts);
        session.Enter();
        Assert.Equal(0, State.ShellRestarts);
    }

    [Fact]
    public void The_frontend_watcher_restarts_it_too_and_two_watchers_start_only_one_shell()
    {
        var (session, background) = InCouch();
        string run = session.StartRun();
        int killedAt = 0, sleeps = 0;
        bool inStep = false;
        W.Clock.OnSleep = _ =>
        {
            sleeps++;
            if (sleeps == 3) { W.Frontend.Ends(1); killedAt = sleeps; }
            if (sleeps == 40) { W.Frontend.Ends(0); } // later closed normally: desk
            if (inStep) return;
            inStep = true;
            try { background.Step(); } finally { inStep = false; }
        };
        new FrontendWatcher(W.Settings, W.Ports, session, W.Log).Run(run);
        W.Clock.OnSleep = null;

        Assert.True(killedAt > 0);
        Assert.Equal(2, W.Frontend.Starts); // one restart, not two
        Assert.False(State.Couch);
    }
}
