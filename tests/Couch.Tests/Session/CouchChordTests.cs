using Couch.Core.Input;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Setup;

namespace Couch.Tests.Session;

/// <summary>
/// View + Menu held at the desk starts couch mode (CouchChord), also inside the 20 seconds in which a
/// controller that only connects is ignored.
/// </summary>
public class CouchChordTests : SessionTestBase
{
    private const GamepadButtons Chord = GamepadButtons.Back | GamepadButtons.Start;

    private sealed class Pad : IGamepad
    {
        public GamepadButtons Held { get; set; }
        public int Reads { get; private set; }
        public GamepadState Read() { Reads++; return new GamepadState(true, Held, 0, 0); }
    }

    private readonly Pad _pad = new();

    public CouchChordTests() => HaveTvSnapshotFromThisBoot();

    /// <summary>Runs the watcher for this long; <paramref name="at"/> is told the seconds gone after every wait.</summary>
    private void Run(double seconds, Action<double> at, SetupGate? gate = null)
    {
        var watcher = new ControllerWatcher(W.Settings, W.Ports, W.Session(), W.Log, gate, _pad);
        using var stop = new CancellationTokenSource();
        var start = W.Clock.UtcNow;
        W.Clock.OnSleep = now =>
        {
            double t = (now - start).TotalSeconds;
            at(t);
            if (t >= seconds || State.Couch) stop.Cancel();
        };
        watcher.Run(stop.Token);
    }

    [Fact]
    public void Held_it_starts_couch_mode_although_the_desk_was_in_use_a_second_ago()
    {
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        Run(20, t => { if (t >= 5) _pad.Held = Chord; });
        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: View + Menu held 2 s") && l.EndsWith("-> couch"));
    }

    [Fact]
    public void Held_from_the_moment_the_controller_is_switched_on_it_counts_without_letting_go()
    {
        W.Idle.Seconds = 1;
        double started = 0;
        Run(30, t =>
        {
            if (t >= 4) { W.Controller.TurnOn(); _pad.Held = Chord; }
            if (!State.Couch) started = t;
        });
        Assert.True(State.Couch);
        Assert.InRange(started, 5, 9);
    }

    [Fact]
    public void Connecting_alone_is_still_ignored_while_the_desk_is_in_use()
    {
        W.Idle.Seconds = 1;
        Run(60, t => { if (t >= 4) W.Controller.TurnOn(); });
        Assert.False(State.Couch);
        Assert.Contains(W.LogLines(), l => l.Contains("desk in use (idle 1 s) - ignored; View + Menu held starts couch mode"));
    }

    [Fact]
    public void Other_buttons_can_be_chosen_and_the_old_ones_do_nothing_then()
    {
        W.Settings = Couch.Core.Settings.SettingsCatalog.With(W.Settings, nameof(CouchSettings.CouchButtons), "LS+RS");
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        Run(20, t => { if (t >= 5) _pad.Held = Chord; });
        Assert.False(State.Couch);
        Run(20, t => { if (t >= 5) _pad.Held = GamepadButtons.LeftThumb | GamepadButtons.RightThumb; });
        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: LS + RS held 2 s"));
    }

    [Fact]
    public void One_press_of_the_Xbox_button_starts_it_when_it_is_chosen()
    {
        W.Settings = Couch.Core.Settings.SettingsCatalog.With(W.Settings, nameof(CouchSettings.CouchButtons), "Xbox");
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        Run(20, t => _pad.Held = t is >= 5 and < 5.12 ? GamepadButtons.Guide : GamepadButtons.None);
        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: the Xbox button pressed"));
    }

    [Fact]
    public void The_press_that_switches_the_controller_on_is_not_that_press()
    {
        W.Settings = Couch.Core.Settings.SettingsCatalog.With(W.Settings, nameof(CouchSettings.CouchButtons), "Xbox");
        W.Idle.Seconds = 1;
        Run(20, t =>
        {
            if (t >= 4) W.Controller.TurnOn();
            _pad.Held = t is >= 4 and < 7 ? GamepadButtons.Guide : GamepadButtons.None;
        });
        Assert.False(State.Couch);
    }

    [Fact]
    public void A_short_press_or_one_button_does_nothing()
    {
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        Run(30, t => _pad.Held = t is >= 5 and < 6.4 ? Chord : t is >= 10 and < 20 ? GamepadButtons.Start : GamepadButtons.None);
        Assert.False(State.Couch);
    }

    [Fact]
    public void Buttons_already_held_when_the_watching_starts_wait_for_a_fresh_press()
    {
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        _pad.Held = Chord;
        Run(30, _ => { });
        Assert.False(State.Couch);
    }

    [Fact]
    public void Not_with_the_setting_off_nor_before_setup_nor_with_another_controller()
    {
        W.Idle.Seconds = 1;
        W.Controller.TurnOn();
        void Hold(double t) { if (t >= 5) _pad.Held = Chord; }

        W.Settings = TestPc.After(new CouchSettings { CouchChord = false });
        Run(20, Hold);
        Assert.False(State.Couch);
        Assert.Equal(0, _pad.Reads);

        _pad.Held = GamepadButtons.None;
        W.Settings = TestPc.Settings;
        W.Controller.Hid = false; // some other pad than the one setup chose
        Run(20, Hold);
        Assert.False(State.Couch);
        Assert.Contains(W.LogLines(), l => l.EndsWith("the couch controller is not on - ignored"));
    }

    [Fact]
    public void With_no_controller_on_no_buttons_are_read()
    {
        Run(60, _ => { });
        Assert.Equal(0, _pad.Reads);
    }
}
