using Couch.Core.Audio;
using Couch.Core.Ipc;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Session;
using static Couch.Tests.Tv.AndroidTvTests;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;

namespace Couch.Tests.Audio;

/// <summary>
/// The TV's volume from the controller: when it applies, the
/// throttle that coalesces a held button, the adb key commands, and the dry run. Nothing is ever
/// sent to a TV: the TV is a fake, and the adb program is FakeAdb.
/// </summary>
public class TvVolumeTests : SessionTestBase
{
    private static readonly DateTime T0 = new(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc);
    private static readonly SoundOutput TvOut = new("{tv}", "HISENSE (NVIDIA High Definition Audio)");
    private static readonly SoundOutput Speakers = new("{desk}", "Speakers (Realtek(R) Audio)");

    /// <summary>Records presses; never reaches a TV.</summary>
    private sealed class FakeTvVolume : ITvVolume
    {
        public List<(TvVolumeKey Key, int Times)> Presses { get; } = [];
        public void Press(TvVolumeKey key, int times) => Presses.Add((key, times));
    }

    // ---- when it applies ----

    [Fact]
    public void It_is_off_by_default()
    {
        Assert.False(TestPc.Settings.ControlTvVolume);
        Assert.False(TvVolumeRule.Decide(false, true, true, TvOut, "HISENSE", []).ToTv);
    }

    [Fact]
    public void It_applies_in_couch_mode_with_the_sound_going_straight_to_the_TV()
    {
        var d = TvVolumeRule.Decide(setting: true, tvControl: true, inCouch: true, TvOut, "HISENSE", []);
        Assert.True(d.ToTv, d.Why);
    }

    [Fact]
    public void Not_at_the_desk_not_without_TV_control_and_not_to_other_speakers()
    {
        Assert.Contains("couch", TvVolumeRule.Decide(true, true, false, TvOut, "HISENSE", []).Why);
        Assert.Contains("TvControl", TvVolumeRule.Decide(true, false, true, TvOut, "HISENSE", []).Why);
        Assert.False(TvVolumeRule.Decide(true, true, true, Speakers, "HISENSE", []).ToTv);
        Assert.False(TvVolumeRule.Decide(true, true, true, null, "HISENSE", []).ToTv);
        Assert.False(TvVolumeRule.Decide(true, true, true, TvOut, "", []).ToTv);
    }

    [Fact]
    public void Not_when_a_receiver_sits_on_the_TVs_device()
    {
        var d = TvVolumeRule.Decide(true, true, true, TvOut, "HISENSE", ["{tv}|ac3"]);
        Assert.False(d.ToTv);
        Assert.Contains("receiver", d.Why);
    }

    // ---- throttling and coalescing ----

    [Fact]
    public void A_single_press_goes_at_once()
    {
        var t = new TvVolumeThrottle(TimeSpan.FromMilliseconds(150));
        var send = t.Press(TvVolumeKey.Up, T0);
        Assert.Equal([(TvVolumeKey.Up, 1)], send!.Presses);
        Assert.False(t.Waiting);
    }

    [Fact]
    public void A_held_button_is_coalesced_into_one_send_per_interval()
    {
        var t = new TvVolumeThrottle(TimeSpan.FromMilliseconds(150));
        Assert.NotNull(t.Press(TvVolumeKey.Up, T0));
        // Repeats at 55 ms (GamepadNavigator's fastest): they wait for the interval.
        Assert.Null(t.Press(TvVolumeKey.Up, T0.AddMilliseconds(55)));
        Assert.Null(t.Press(TvVolumeKey.Up, T0.AddMilliseconds(110)));
        Assert.Equal(T0.AddMilliseconds(150), t.DueAt);
        Assert.Null(t.Flush(T0.AddMilliseconds(149)));
        var send = t.Flush(T0.AddMilliseconds(150));
        Assert.Equal([(TvVolumeKey.Up, 2)], send!.Presses);
        Assert.False(t.Waiting);
        // The next press inside the interval waits again.
        Assert.Null(t.Press(TvVolumeKey.Up, T0.AddMilliseconds(200)));
        Assert.Equal(T0.AddMilliseconds(300), t.DueAt);
    }

    [Fact]
    public void Up_and_down_net_out_and_two_mutes_are_nothing()
    {
        var t = new TvVolumeThrottle(TimeSpan.FromMilliseconds(150));
        Assert.NotNull(t.Press(TvVolumeKey.Up, T0)); // went at once
        t.Press(TvVolumeKey.Up, T0.AddMilliseconds(10));
        t.Press(TvVolumeKey.Down, T0.AddMilliseconds(20));
        Assert.False(t.Waiting); // up then down while waiting: nothing to send
        Assert.Null(t.Flush(T0.AddMilliseconds(500)));

        Assert.Equal([(TvVolumeKey.Mute, 1)], t.Press(TvVolumeKey.Mute, T0.AddMilliseconds(600))!.Presses);
        t.Press(TvVolumeKey.Mute, T0.AddMilliseconds(610));
        t.Press(TvVolumeKey.Mute, T0.AddMilliseconds(620)); // on and off again: nothing
        t.Press(TvVolumeKey.Mute, T0.AddMilliseconds(625));
        t.Press(TvVolumeKey.Down, T0.AddMilliseconds(630));
        var send = t.Flush(T0.AddMilliseconds(750));
        Assert.Equal([(TvVolumeKey.Mute, 1), (TvVolumeKey.Down, 1)], send!.Presses);
    }

    [Fact]
    public void Each_send_is_capped_and_the_queue_is_bounded_so_letting_go_stops_soon()
    {
        var t = new TvVolumeThrottle(TimeSpan.FromMilliseconds(150), maxPerSend: 4, maxQueued: 8);
        t.Press(TvVolumeKey.Down, T0);
        for (int i = 1; i <= 30; i++) t.Press(TvVolumeKey.Down, T0.AddMilliseconds(i));
        var first = t.Flush(T0.AddMilliseconds(150));
        Assert.Equal([(TvVolumeKey.Down, 4)], first!.Presses);
        var second = t.Flush(T0.AddMilliseconds(300));
        Assert.Equal([(TvVolumeKey.Down, 4)], second!.Presses);
        Assert.False(t.Waiting); // 30 repeats became 1 + 8 presses, not 31
    }

    [Fact]
    public void The_control_sends_through_the_throttle_logs_before_and_after_and_schedules_the_rest()
    {
        var tv = new FakeTvVolume();
        var lines = new List<string>();
        var now = T0;
        var scheduled = new List<(TimeSpan Wait, Action Run)>();
        var control = new TvVolumeControl(tv, ListSink.Logger(lines), () => now, (w, a) => scheduled.Add((w, a)));

        control.Press(TvVolumeKey.Up, "RB held in the player");
        now = now.AddMilliseconds(60);
        control.Press(TvVolumeKey.Up, "RB held in the player");
        now = now.AddMilliseconds(55);
        control.Press(TvVolumeKey.Up, "RB held in the player");

        Assert.Equal([(TvVolumeKey.Up, 1)], tv.Presses);
        var (wait, run) = Assert.Single(scheduled);
        Assert.Equal(TimeSpan.FromMilliseconds(90), wait);
        now = T0.AddMilliseconds(150);
        run();
        Assert.Equal([(TvVolumeKey.Up, 1), (TvVolumeKey.Up, 2)], tv.Presses);
        Assert.Equal(3, control.Sent);
        Assert.Contains(lines, l => l.StartsWith("tv volume: before: 0 press(es) sent") && l.Contains("-> up x1 (RB held in the player) -> after: 1"));
        Assert.Contains(lines, l => l.Contains("-> up x2 (held) -> after: 3"));
        Assert.Single(scheduled); // nothing left waiting
    }

    // ---- to the TV, and the dry run ----

    [Theory]
    [InlineData(TvVolumeKey.Up, 1, "input keyevent 24")]
    [InlineData(TvVolumeKey.Down, 3, "input keyevent 25 25 25")]
    [InlineData(TvVolumeKey.Mute, 1, "input keyevent 164")]
    [InlineData(TvVolumeKey.Up, 40, "input keyevent 24 24 24 24 24 24 24 24 24 24")]
    public void The_Android_TV_gets_its_remotes_volume_keys(TvVolumeKey key, int times, string command) =>
        Assert.Equal(command, AndroidTvCommands.Volume(key, times));

    [Fact]
    public void The_Android_TV_driver_sends_one_shell_command_per_send_in_the_background()
    {
        // FakeAdb: the adb program is never run; this only shows what would go out.
        var adb = new FakeAdb();
        W.Files.Files[@"C:\Users\test\AppData\Local\Maru\tv-address.txt"] = "192.168.1.50:5555";
        var tv = new AndroidTv(TestPc.Settings, new AdbExeTransport(adb, settleAfterConnect: TimeSpan.Zero),
            new TvAddressStore(W.Files, @"C:\Users\test\AppData\Local\Maru\tv-address.txt"), W.Log);
        tv.Press(TvVolumeKey.Down, 2);
        var batch = Assert.Single(adb.Background);
        Assert.Equal(["-s", "192.168.1.50:5555", "shell", "input keyevent 25 25"], batch[1]);
        Assert.Contains("tv: volume down x2", W.LogLines());
    }

    [Fact]
    public void With_TV_control_off_the_driver_sends_nothing()
    {
        var adb = new FakeAdb();
        W.Files.Files[@"C:\x\tv-address.txt"] = "192.168.1.50:5555";
        var tv = new AndroidTv(TestPc.After(new CouchSettings { TvControl = false }), new AdbExeTransport(adb, settleAfterConnect: TimeSpan.Zero),
            new TvAddressStore(W.Files, @"C:\x\tv-address.txt"), W.Log);
        tv.Press(TvVolumeKey.Up, 1);
        Assert.Empty(adb.Background);
    }

    [Fact]
    public void A_dry_run_only_logs_what_it_would_press()
    {
        var real = new FakeTvVolume();
        var ports = DryRun.Wrap(W.Ports with { TvVolume = real }, W.Log);
        ports.TvVolume.Press(TvVolumeKey.Up, 3);
        ports.TvVolume.Press(TvVolumeKey.Mute, 1);
        Assert.Empty(real.Presses);
        Assert.Contains("dry-run: would press the TV's volume up 3 times", W.LogLines());
        Assert.Contains("dry-run: would press the TV's volume mute 1 time", W.LogLines());
    }

    [Fact]
    public void The_desk_simulation_never_presses_the_TVs_keys_either()
    {
        var real = new FakeTvVolume();
        var ports = DeskSimulation.Wrap(W.Ports with { TvVolume = real }, W.Log);
        ports.TvVolume.Press(TvVolumeKey.Down, 1);
        Assert.Empty(real.Presses);
    }

    [Fact]
    public void The_agent_handles_the_shells_request_through_the_control()
    {
        var tv = new FakeTvVolume();
        var control = new TvVolumeControl(tv, W.Log, () => T0, (_, _) => { });
        var requests = new ShellRequests(W.Session(), W.Log, tvVolume: control);
        requests.Handle(new TvVolumeRequest("down", "LB in the player"));
        requests.Handle(new TvVolumeRequest("sideways", "a newer shell"));
        Assert.Equal([(TvVolumeKey.Down, 1)], tv.Presses);
        Assert.Contains(W.LogLines(), l => l.Contains("'sideways' is not a volume key"));
    }

    [Fact]
    public void The_request_crosses_the_pipe()
    {
        var m = (TvVolumeRequest)IpcCodec.Decode(IpcCodec.Encode(new TvVolumeRequest("mute", "the quick menu")));
        Assert.Equal("mute", m.Key);
        Assert.Equal(TvVolumeKey.Mute, TvVolumeKeys.Parse(m.Key));
    }
}
