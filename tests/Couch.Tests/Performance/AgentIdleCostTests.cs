using Couch.Core.Input;
using Couch.Core.QuickMenu;
using Couch.Core.Session;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Performance;

/// <summary>
/// What the agent costs while it sits at the desk all day (A-17): how often it
/// reads the controller, and that cutting those reads did not slow down picking up the pad.
/// Counted on fake clocks, so a minute takes no time.
/// </summary>
public sealed class AgentIdleCostTests : SessionTestBase
{
    private sealed class CountingPad(GamepadState state) : IGamepad
    {
        public GamepadState State { get; set; } = state;
        public int Reads { get; private set; }
        public GamepadState Read() { Reads++; return State; }
    }

    private static readonly GamepadState Nothing = new(true, GamepadButtons.None, 0, 0);
    private static readonly GamepadState Chord = new(true, QuickMenuChord.Buttons, 0, 0);

    /// <summary>Runs the poller the way QuickMenuWatcher does (sleeping what each step says) for a span of fake time.</summary>
    private static (int Steps, int Fired, TimeSpan? FirstFire) RunFor(QuickMenuPoller poller, TimeSpan from, TimeSpan length)
    {
        int steps = 0, fired = 0;
        TimeSpan? first = null;
        var now = from;
        while (now < from + length)
        {
            var (f, wait) = poller.Step(now);
            steps++;
            if (f) { fired++; first ??= now; }
            now += wait;
        }
        return (steps, fired, first);
    }

    [Theory]
    [InlineData(true, false)]  // a shell connected, at the desk
    [InlineData(false, false)] // no shell
    [InlineData(false, true)]  // couch mode but no shell
    public void The_quick_menu_reads_no_pad_outside_couch_mode_with_a_shell(bool shell, bool couch)
    {
        var pad = new CountingPad(Chord); // even with the chord held all minute
        var poller = new QuickMenuPoller(pad, new QuickMenuChord(), () => shell, () => couch);
        var (steps, fired, _) = RunFor(poller, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Equal(0, pad.Reads);
        Assert.Equal(0, fired);
        // It only looks again twice a second (before: 30 pad reads a second with a shell connected).
        Assert.InRange(steps, 1, 120);
    }

    [Fact]
    public void In_couch_mode_the_chord_is_read_about_30_times_a_second_and_fires_on_time()
    {
        var pad = new CountingPad(Nothing);
        var chord = new QuickMenuChord();
        var poller = new QuickMenuPoller(pad, chord, () => true, () => true);
        RunFor(poller, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        int perSecond = pad.Reads;
        Assert.InRange(perSecond, 25, 35);

        pad.State = Chord;
        var (_, fired, first) = RunFor(poller, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        Assert.Equal(1, fired); // once per hold
        // As snappy as before: fires within one poll of the hold time.
        Assert.InRange(first!.Value - TimeSpan.FromSeconds(1), chord.Hold, chord.Hold + 2 * QuickMenuChord.PollInterval);
    }

    [Fact]
    public void Couch_mode_starting_turns_the_chord_on_at_the_next_step_and_a_held_chord_must_be_pressed_again()
    {
        bool couch = false;
        var pad = new CountingPad(Chord); // held at the desk already
        var poller = new QuickMenuPoller(pad, new QuickMenuChord(), () => true, () => couch);
        RunFor(poller, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.Equal(0, pad.Reads);

        couch = true; // the agent's Session.Started wakes the watcher, so this is the very next step
        var (_, fired, _) = RunFor(poller, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));
        Assert.True(poller.Watching);
        Assert.True(pad.Reads > 0);
        Assert.Equal(0, fired); // held from before: not a fresh press

        pad.State = Nothing;
        RunFor(poller, TimeSpan.FromSeconds(7), TimeSpan.FromMilliseconds(100));
        pad.State = Chord;
        Assert.Equal(1, RunFor(poller, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(1)).Fired);

        couch = false; // back at the desk: no more reads
        RunFor(poller, TimeSpan.FromSeconds(9), TimeSpan.FromMilliseconds(10));
        int reads = pad.Reads;
        RunFor(poller, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1));
        Assert.Equal(reads, pad.Reads);
        Assert.False(poller.Watching);
    }

    [Fact]
    public void The_couch_flag_reads_state_json_only_when_it_changed()
    {
        (DateTime, long)? stamp = (new DateTime(2026, 11, 16, 1, 0, 0, DateTimeKind.Utc), 400);
        bool couch = false;
        var flag = new CouchFlag(() => stamp, () => couch);
        for (int i = 0; i < 120; i++) Assert.False(flag.InCouch()); // a minute at the desk
        Assert.Equal(1, flag.Loads);

        couch = true;
        stamp = (new DateTime(2026, 11, 16, 1, 0, 1, DateTimeKind.Utc), 410); // the session saved state.json
        Assert.True(flag.InCouch());
        Assert.Equal(2, flag.Loads);

        flag.Invalidate(); // Session.Started
        Assert.True(flag.InCouch());
        Assert.Equal(3, flag.Loads);

        stamp = null; // no state.json: the desk
        Assert.False(flag.InCouch());
        Assert.Equal(3, flag.Loads);
    }

    private sealed class CountingController(FakeController inner, FakeClock clock) : IController
    {
        public int Reads { get; private set; }
        public List<DateTime> SawAPad { get; } = [];

        public int ConnectedMask()
        {
            Reads++;
            int mask = inner.ConnectedMask();
            if (mask != 0) SawAPad.Add(clock.UtcNow);
            return mask;
        }

        public bool HidDevicePresent(string hardwareIdPart)
        {
            Reads++;
            bool present = inner.HidDevicePresent(hardwareIdPart);
            if (present) SawAPad.Add(clock.UtcNow);
            return present;
        }
    }

    private SessionPorts PortsWith(IController controller) => W.Ports with { Controller = controller };

    [Fact]
    public void The_controller_watcher_reads_xinput_at_most_30_times_a_minute_at_the_desk()
    {
        var counting = new CountingController(W.Controller, W.Clock);
        var ports = PortsWith(counting);
        var watcher = new ControllerWatcher(W.Settings, ports, W.Session(ports), W.Log);
        int atStart = counting.Reads;
        var end = W.Clock.UtcNow.AddMinutes(1);
        using var stop = new CancellationTokenSource();
        W.Clock.OnSleep = now => { if (now >= end) stop.Cancel(); };
        watcher.Run(stop.Token);
        Assert.InRange(counting.Reads - atStart, 1, 30);
    }

    [Fact]
    public void Picking_up_the_pad_at_an_idle_desk_still_starts_couch_mode_within_four_seconds()
    {
        // The controller watcher's timing (port first: Watch-Controller polls every 2 s and checks
        // the pad again 2 s later): at most 2 s to see it, 2 s to be sure it is ours. The quick
        // menu's change in polling must not move this.
        HaveTvSnapshotFromThisBoot();
        W.Idle.Seconds = 600; // nobody at the desk for ten minutes
        var counting = new CountingController(W.Controller, W.Clock);
        var ports = PortsWith(counting);
        var session = W.Session(ports);
        var watcher = new ControllerWatcher(W.Settings, ports, session, W.Log);
        var from = W.Clock.UtcNow.AddSeconds(7);
        DateTime? pickedUp = null;
        using var stop = new CancellationTokenSource();
        W.Clock.OnSleep = now =>
        {
            // Picked up in the middle of a poll interval (the fake clock moves in whole sleeps).
            if (now >= from && pickedUp is null) { W.Controller.TurnOn(); pickedUp = now.AddSeconds(-1); }
            if (now > from.AddMinutes(2) || W.State.Load().Couch) stop.Cancel();
        };
        watcher.Run(stop.Token);

        Assert.True(State.Couch);
        Assert.Contains(W.LogLines(), l => l.StartsWith("watch: controller on, desk idle") && l.EndsWith("-> couch"));
        // SawAPad[0]: the poll that saw it appear; [1]: the check that it is ours, right before entering.
        var decided = counting.SawAPad[1] - pickedUp!.Value;
        Assert.InRange(decided, TimeSpan.Zero, TimeSpan.FromSeconds(4));
    }
}
