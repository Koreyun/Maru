using Couch.Core.Power;
using Couch.Core.Session;

namespace Couch.Tests.Session;

/// <summary>
/// Morning report 2026-11-17, question 1 (bug hunt R2-a): "Turn off the TV" in Power and the
/// screensaver said "a controller wakes everything again", but nothing woke the TV in couch mode;
/// the TV remote was the only way back. Now a controller switched on again (the agent's watcher)
/// or the next press (the shell, PowerAction.TvOn) wakes the TV through its driver (adb) and shows
/// the PC. With fakes only: the TV itself is the night-tv check.
/// </summary>
public class TvWakeFromControllerTests : SessionTestBase
{
    public TvWakeFromControllerTests() => HaveTvSnapshotFromThisBoot();

    private PowerControl Power(CouchSession session) => new(W.Settings, session, W.Ports, W.Log);

    private int TvWakes() => W.Hardware().Count(h => h == "tv wake");

    [Fact]
    public void The_state_wakes_once_and_never_from_the_press_that_turned_it_off()
    {
        var tv = new TvSleepState();
        var t0 = new DateTime(2026, 11, 19, 1, 0, 0, DateTimeKind.Utc);
        Assert.False(tv.TryWake(t0));
        tv.Slept(t0, "Power");
        Assert.False(tv.TryWake(t0.AddSeconds(0.5))); // A still held from "Turn off"
        Assert.True(tv.Asleep);
        Assert.True(tv.TryWake(t0.AddSeconds(3)));
        Assert.False(tv.TryWake(t0.AddSeconds(4))); // once
        tv.Slept(t0, "again");
        tv.Forget();
        Assert.False(tv.TryWake(t0.AddMinutes(1)));
    }

    [Fact]
    public void A_controller_switched_on_after_the_TV_was_turned_off_wakes_it_and_shows_the_PC()
    {
        var session = W.Session();
        var watcher = new ControllerWatcher(W.Settings, W.Ports, session, W.Log);
        W.Idle.Seconds = 500;
        W.Controller.TurnOn();
        watcher.Step();
        Assert.True(State.Couch);
        int wakes = TvWakes();

        Assert.True(Power(session).Run(PowerAction.TvOff, "the power menu").Ok);
        Assert.True(session.TvSleep.Asleep);
        // The pad switches itself off in the dark, then the person switches it on again.
        W.Controller.TurnOff();
        watcher.Step();
        Assert.Equal(wakes, TvWakes());
        W.Clock.Advance(TimeSpan.FromMinutes(20));
        W.Controller.TurnOn();
        watcher.Step();
        Assert.Equal(wakes + 1, TvWakes());
        Assert.False(session.TvSleep.Asleep);
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: before: TV in standby", StringComparison.Ordinal));
        Assert.True(State.Couch); // still on the couch: only the TV woke
    }

    [Fact]
    public void A_press_in_the_shell_asks_for_tv_on_which_wakes_it_only_in_couch_mode()
    {
        var session = W.Session();
        Assert.True(session.Enter());
        int wakes = TvWakes();
        var outcome = Power(session).Run(PowerAction.TvOn, "shell: the controller's Activate after the TV was turned off");
        Assert.True(outcome.Ok, outcome.Line);
        Assert.Equal(wakes + 1, TvWakes());
        Assert.Equal("tv-on", PowerActions.Name(PowerAction.TvOn));
        Assert.Equal(PowerAction.TvOn, PowerActions.Parse("tv-on"));

        Assert.True(session.Leave(true));
        wakes = TvWakes();
        Assert.False(Power(session).Run(PowerAction.TvOn, "late").Ok); // at the desk: the TV is left alone
        Assert.Equal(wakes, TvWakes());
    }

    [Fact]
    public void Leaving_or_entering_forgets_a_TV_turned_off()
    {
        var session = W.Session();
        Assert.True(session.Enter());
        Assert.True(Power(session).Run(PowerAction.TvOff, "test").Ok);
        Assert.True(session.TvSleep.Asleep);
        Assert.True(session.Leave(true));
        Assert.False(session.TvSleep.Asleep);
    }

    [Fact]
    public void The_question_says_how_to_turn_the_TV_on_again()
    {
        var q = PowerMenuModel.Question(PowerChoice.TvOff);
        Assert.Contains("controller", q.Body);
        Assert.Contains("turn the TV on again", q.Body);
    }
}
