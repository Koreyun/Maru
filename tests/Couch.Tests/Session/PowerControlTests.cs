using Couch.Core.Ipc;
using Couch.Core.Power;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// The power menu and the sleep timer in the agent, with fakes:
/// the desk is always back BEFORE the PC sleeps, shuts down or restarts; the PC stays on when
/// the desk cannot be put back; nothing real ever sleeps.
/// </summary>
public class PowerControlTests : SessionTestBase
{
    public PowerControlTests() => HaveTvSnapshotFromThisBoot();

    private PowerControl Power(CouchSession session, SessionPorts? ports = null) => new(W.Settings, session, ports ?? W.Ports, W.Log);

    private CouchSession InCouch()
    {
        var session = W.Session();
        Assert.True(session.Enter());
        Assert.Equal("tv", W.Displays.Arrangement);
        return session;
    }

    private int Hw(string start)
    {
        var hw = W.Hardware();
        int i = hw.FindLastIndex(h => h.StartsWith(start, StringComparison.Ordinal));
        Assert.True(i >= 0, $"'{start}' not in: {string.Join(", ", hw)}");
        return i;
    }

    [Theory]
    [InlineData(PowerAction.Sleep, "sleep")]
    [InlineData(PowerAction.ShutDown, "shutdown")]
    [InlineData(PowerAction.Restart, "restart")]
    public void From_couch_mode_the_desk_comes_back_before_the_PC_power(PowerAction action, string call)
    {
        var session = InCouch();
        var outcome = Power(session).Run(action, "test");

        Assert.True(outcome.Ok);
        Assert.Equal([call], W.Power.Calls);
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.False(State.Couch);
        // Screens, windows, sound and the quiet couch all back before the power call.
        Assert.True(Hw("restore desk") < Hw("power " + call));
        Assert.True(Hw("restore 2 windows") < Hw("power " + call));
        Assert.True(Hw("dnd restore") < Hw("power " + call));
        Assert.True(Hw("active hours restore") < Hw("power " + call));
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        var log = W.LogLines();
        Assert.Contains("power: before: couch mode is on; TV control on", log);
        Assert.Contains("power: putting the desk back first, so it is right when the PC wakes or starts", log);
        Assert.Contains("power: after leaving: the state says desk", log);
        Assert.Contains("power: waiting 5 s so the TV's command goes out before the PC's power changes (PowerTvOffWaitSeconds)", log);
    }

    [Fact]
    public void At_the_desk_sleep_needs_no_leaving()
    {
        var outcome = Power(W.Session()).Run(PowerAction.Sleep, "test");
        Assert.True(outcome.Ok);
        Assert.Equal(["sleep"], W.Power.Calls);
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("restore"));
        Assert.Contains("power: before: at the desk; TV control on", W.LogLines());
        Assert.Contains("power: pc: after: awake again", W.LogLines());
    }

    [Fact]
    public void When_the_desk_cannot_come_back_the_PC_stays_on()
    {
        InCouch();
        // Leave could not finish (as when the screens fail and the state stays couch, so Desk mode can try again).
        var session = new CouchSession(W.Settings, W.Ports, W.Paths, new StuckInCouch(W.State), W.Log);
        var outcome = Power(session).Run(PowerAction.ShutDown, "test");
        Assert.False(outcome.Ok);
        Assert.Empty(W.Power.Calls);
        Assert.Contains(W.LogLines(), l => l.StartsWith("power: the desk could not be put back") && l.EndsWith("the PC stays on"));
    }

    [Fact]
    public void Turn_off_the_TV_sends_only_the_TVs_off_command()
    {
        var session = InCouch();
        var outcome = Power(session).Run(PowerAction.TvOff, "test");
        Assert.True(outcome.Ok);
        Assert.Equal("tv sleep", W.Hardware()[^1]);
        Assert.True(State.Couch); // couch mode and the PC stay as they are
        Assert.Empty(W.Power.Calls);
        Assert.Contains("power: tv: before: on as far as is known; sending its off command (the TV driver's sleep)", W.LogLines());
        Assert.Contains("power: tv: after: off command sent (it goes out in the background)", W.LogLines());
    }

    [Fact]
    public void Turn_off_the_TV_with_TV_control_off_sends_nothing()
    {
        W.Settings = TestPc.After(new CouchSettings { TvControl = false });
        var outcome = Power(W.Session()).Run(PowerAction.TvOff, "test");
        Assert.False(outcome.Ok);
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("tv"));
    }

    [Fact]
    public void Everything_off_is_desk_then_TV_off_then_sleep()
    {
        var session = InCouch();
        var outcome = Power(session).Run(PowerAction.EverythingOff, "the sleep timer");
        Assert.True(outcome.Ok);
        Assert.True(Hw("restore desk") < Hw("tv sleep"));
        Assert.True(Hw("tv sleep") < Hw("power sleep"));
        Assert.Equal(["sleep"], W.Power.Calls);
        Assert.False(State.Couch);
    }

    [Theory]
    [InlineData("shutdown", "shutdown")]
    [InlineData("desk", null)]
    public void Everything_off_ends_with_the_chosen_off_action(string offAction, string? call)
    {
        W.Settings = TestPc.After(new CouchSettings { SleepTimerOffAction = offAction });
        var session = InCouch();
        Power(session).Run(PowerAction.EverythingOff, "the sleep timer");
        Assert.Equal(call is null ? [] : [call], W.Power.Calls);
        Assert.Contains(W.Hardware(), h => h == "tv sleep");
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void Everything_off_does_not_send_the_TV_to_sleep_twice()
    {
        W.Settings = TestPc.After(new CouchSettings { TvOnExit = "sleep" });
        var session = InCouch();
        Power(session).Run(PowerAction.EverythingOff, "the sleep timer");
        Assert.Single(W.Hardware(), h => h == "tv sleep");
        Assert.Contains("power: the TV was sent to sleep on leaving (TvOnExit sleep); not sent again", W.LogLines());
    }

    [Fact]
    public void A_refused_power_call_is_logged_and_says_so()
    {
        W.Power.Throws = true;
        var outcome = Power(W.Session()).Run(PowerAction.Restart, "test");
        Assert.False(outcome.Ok);
        Assert.Contains(W.LogLines(), l => l.StartsWith("power: pc: Windows refused to restart: Win32Exception: Access is denied"));
    }

    [Fact]
    public void A_dry_run_never_sleeps_shuts_down_or_turns_off_the_TV()
    {
        var dry = DryRun.Wrap(W.Ports, W.Log);
        var session = W.Session(dry);
        session.Enter();
        foreach (var a in Enum.GetValues<PowerAction>()) new PowerControl(W.Settings, session, dry, W.Log).Run(a, "dry run");
        Assert.Empty(W.Power.Calls);
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("tv") || h.StartsWith("power"));
        var log = W.LogLines();
        Assert.Contains("dry-run: would put the PC to sleep", log);
        Assert.Contains("dry-run: would shut the PC down", log);
        Assert.Contains("dry-run: would restart the PC", log);
        Assert.Contains("dry-run: would put the TV to sleep", log);
    }

    [Fact]
    public void The_desk_simulation_only_logs_the_power_too()
    {
        var sim = DeskSimulation.Wrap(W.Ports, W.Log);
        Assert.IsType<DryRun.Power>(sim.Power);
        Assert.IsType<DryRun.Tv>(sim.Tv);
    }

    [Fact]
    public void A_second_press_while_one_runs_is_refused()
    {
        var session = W.Session();
        PowerControl? power = null;
        PowerOutcome? second = null;
        var ports = W.Ports with { Power = new ReentrantPower(() => second = power!.Run(PowerAction.Sleep, "again")) };
        power = new PowerControl(W.Settings, session, ports, W.Log);
        Assert.True(power.Run(PowerAction.ShutDown, "first").Ok);
        Assert.False(second!.Ok);
        Assert.Contains("power: sleep asked (again) while another power action runs; ignored", W.LogLines());
    }

    // ---- from the shell ----

    [Fact]
    public void The_shells_PowerRequest_runs_the_action()
    {
        var session = W.Session();
        new ShellRequests(session, W.Log, power: Power(session)).Handle(new PowerRequest("sleep", "Sleep chosen in the main menu"));
        Assert.Equal(["sleep"], W.Power.Calls);
        Assert.Contains("power: sleep chosen (shell: Sleep chosen in the main menu)", W.LogLines());
    }

    [Fact]
    public void An_unknown_power_action_or_no_power_control_does_nothing()
    {
        var session = W.Session();
        new ShellRequests(session, W.Log, power: Power(session)).Handle(new PowerRequest("hibernate", "?"));
        new ShellRequests(session, W.Log).Handle(new PowerRequest("sleep", "?"));
        Assert.Empty(W.Power.Calls);
        Assert.Contains("shell: power: 'hibernate' is not a power action this version knows; nothing done", W.LogLines());
        Assert.Contains("shell: power: sleep asked (?), but this agent has no power control; nothing done", W.LogLines());
    }

    [Fact]
    public void Action_names_round_trip()
    {
        foreach (var a in Enum.GetValues<PowerAction>()) Assert.Equal(a, PowerActions.Parse(PowerActions.Name(a)));
        Assert.Null(PowerActions.Parse("hibernate"));
        Assert.Null(PowerActions.Parse(null));
    }

    /// <summary>A state that keeps saying couch, as after a Leave whose screens failed.</summary>
    private sealed class StuckInCouch(IStateStore inner) : IStateStore
    {
        public CouchState Load() => inner.Load();
        public void Save(CouchState state)
        {
            state.Couch = true;
            inner.Save(state);
        }
    }

    private sealed class ReentrantPower(Action during) : IPower
    {
        public void Sleep() { }
        public void ShutDown() => during();
        public void Restart() { }
    }
}
