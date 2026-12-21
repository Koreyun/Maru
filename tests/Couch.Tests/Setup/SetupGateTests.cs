using Couch.Core.IO;
using Couch.Core.Session;
using Couch.Core.Setup;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Setup;

/// <summary>A-13: before setup, nothing in the agent starts couch mode on this PC's defaults.</summary>
public class SetupGateTests : SessionTestBase
{
    private static readonly AppPaths Paths = new(@"C:\Users\test\AppData\Local");

    /// <summary>A new PC: no mark, no earlier session, screens the defaults do not name.</summary>
    private static (SetupGate Gate, FirstRun Run) NotSetUp()
    {
        var run = new FirstRun(new FakeFileSystem(), Paths, () => ["SAM7066", "DEL41A9"]);
        return (new SetupGate(run, run.Check()), run);
    }

    [Fact]
    public void Before_setup_the_watcher_ignores_the_controller_on_an_idle_desk()
    {
        HaveTvSnapshotFromThisBoot();
        var (gate, _) = NotSetUp();
        var watcher = new ControllerWatcher(W.Settings, W.Ports, W.Session(), W.Log, gate);
        int hardware = W.Hardware().Count;
        W.Idle.Seconds = 500;
        W.Controller.TurnOn();
        watcher.Step();
        Assert.False(State.Couch);
        Assert.Equal(hardware, W.Hardware().Count); // nothing switched, nothing woken
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: not set up yet; ignoring the controller", StringComparison.Ordinal));
    }

    [Fact]
    public void Once_setup_is_saved_the_same_watcher_starts_couch_mode()
    {
        HaveTvSnapshotFromThisBoot();
        var (gate, run) = NotSetUp();
        var watcher = new ControllerWatcher(W.Settings, W.Ports, W.Session(), W.Log, gate);
        run.MarkDone("1.0.0", W.Clock.UtcNow); // the shell's setup finished while the tray ran
        W.Controller.TurnOn();
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Fact]
    public void Before_setup_resume_stays_at_the_desk()
    {
        HaveTvSnapshotFromThisBoot();
        W.Controller.TurnOn();
        var (gate, _) = NotSetUp();
        Assert.False(new ResumeRule(W.Settings, W.Ports, W.Session(), W.Log, gate).Run());
        Assert.False(State.Couch);
        Assert.Empty(W.Hardware());
        Assert.Contains(W.LogLines(), l => l.StartsWith("resume: not set up yet", StringComparison.Ordinal));
    }

    [Fact]
    public void Before_setup_the_hotkey_and_tv_mode_are_refused_with_a_log_line()
    {
        // The tray's TV mode and the shortcut both ask the gate with their own name (Tray.Switch).
        var (gate, _) = NotSetUp();
        Assert.False(gate.Allows("hotkey: switch", W.Log));
        Assert.False(gate.Allows("tray: TV mode", W.Log));
        Assert.Contains(W.LogLines(), l => l.StartsWith("hotkey: switch: not set up yet", StringComparison.Ordinal));
        Assert.Contains(W.LogLines(), l => l.StartsWith("tray: TV mode: not set up yet", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_gate_everything_works_as_before()
    {
        // The session tests (and RealLogSequenceTests) build watchers without a gate: unchanged.
        HaveTvSnapshotFromThisBoot();
        var watcher = new ControllerWatcher(W.Settings, W.Ports, W.Session(), W.Log);
        W.Controller.TurnOn();
        watcher.Step();
        Assert.True(State.Couch);
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, false)] // set up already
    [InlineData(false, false, false, false)] // a dry run
    [InlineData(false, true, true, false)] // no shell to open it with
    public void The_first_start_opens_setup_by_itself(bool setUp, bool live, bool notice, bool opens) =>
        Assert.Equal(opens, SetupGate.OpensSetupAtStart(setUp, live, notice));

    [Fact]
    public void The_tray_words_name_the_app_and_say_what_to_do()
    {
        Assert.Equal("Set up Maru…", SetupGate.TrayItem);
        Assert.StartsWith("Set up Maru to use it on your TV", SetupGate.BalloonText);
    }
}
