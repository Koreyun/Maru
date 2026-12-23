using Couch.Core.Input;
using Couch.Core.WebApps;
using Couch.Tests.Fakes;

namespace Couch.Tests.Input;

/// <summary>The controller as keys in keyboard-only web apps (YouTube's TV screens): the taps, the repeat and when it is off.</summary>
public sealed class AppKeysTests
{
    private sealed class Keys : IKeyOutput
    {
        public List<AppKey> Taps { get; } = [];
        public void Tap(AppKey key) => Taps.Add(key);
    }

    private sealed class Pad : IGamepad
    {
        public GamepadState State { get; set; } = new(true, GamepadButtons.None, 0, 0);
        public int Reads { get; private set; }
        public GamepadState Read() { Reads++; return State; }
    }

    private static GamepadState Held(GamepadButtons b) => new(true, b, 0, 0);
    private static readonly GamepadState Rest = new(true, GamepadButtons.None, 0, 0);
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private static (AppKeysMapper Mapper, Keys Keys) Ready()
    {
        var mapper = new AppKeysMapper();
        var keys = new Keys();
        mapper.Step(Rest, TimeSpan.Zero, keys); // a pad at rest arms it
        return (mapper, keys);
    }

    [Fact]
    public void The_dpad_is_the_arrows_A_is_Enter_B_is_Escape_and_X_is_Space()
    {
        var (mapper, keys) = Ready();
        int t = 0;
        foreach (var b in new[] { GamepadButtons.DPadUp, GamepadButtons.DPadDown, GamepadButtons.DPadLeft, GamepadButtons.DPadRight, GamepadButtons.A, GamepadButtons.B, GamepadButtons.X })
        {
            mapper.Step(Held(b), Ms(t += 20), keys);
            mapper.Step(Rest, Ms(t += 20), keys);
        }
        Assert.Equal([AppKey.Up, AppKey.Down, AppKey.Left, AppKey.Right, AppKey.Enter, AppKey.Escape, AppKey.Space], keys.Taps);
    }

    [Fact]
    public void A_held_direction_repeats_after_a_pause_then_faster_on_a_long_hold()
    {
        var (mapper, keys) = Ready();
        for (int t = 0; t <= 3000; t += 10) mapper.Step(Held(GamepadButtons.DPadDown), Ms(t), keys);
        Assert.All(keys.Taps, k => Assert.Equal(AppKey.Down, k));
        // One at once, nothing until 400 ms, then every 130 ms, every 70 ms past 1.5 s.
        int first = 1, slow = (1500 - 400) / 130 + 1, fast = (3000 - 1500) / 70;
        Assert.InRange(keys.Taps.Count, first + slow + fast - 2, first + slow + fast + 2);

        var (mapper2, keys2) = Ready();
        for (int t = 0; t < 400; t += 10) mapper2.Step(Held(GamepadButtons.DPadDown), Ms(t), keys2);
        Assert.Single(keys2.Taps);
    }

    [Fact]
    public void The_stick_pushed_past_half_way_is_an_arrow_and_the_larger_axis_wins()
    {
        var (mapper, keys) = Ready();
        mapper.Step(new GamepadState(true, GamepadButtons.None, 12000, 0), Ms(10), keys); // 37 %: not yet
        Assert.Empty(keys.Taps);
        mapper.Step(new GamepadState(true, GamepadButtons.None, 30000, 9000), Ms(20), keys);
        mapper.Step(new GamepadState(true, GamepadButtons.None, 12000, 0), Ms(30), keys); // still held: past the release point
        mapper.Step(Rest, Ms(40), keys);
        mapper.Step(new GamepadState(true, GamepadButtons.None, 0, 30000), Ms(50), keys); // XInput's Y is up
        mapper.Step(Rest, Ms(60), keys);
        mapper.Step(new GamepadState(true, GamepadButtons.None, -8000, -31000), Ms(70), keys);
        Assert.Equal([AppKey.Right, AppKey.Up, AppKey.Down], keys.Taps);
    }

    [Fact]
    public void What_was_held_when_the_keys_started_is_not_a_press_until_let_go()
    {
        var mapper = new AppKeysMapper();
        var keys = new Keys();
        mapper.Step(Held(GamepadButtons.A), Ms(0), keys); // the A that opened the app
        mapper.Step(Held(GamepadButtons.A), Ms(20), keys);
        Assert.Empty(keys.Taps);
        mapper.Step(Rest, Ms(40), keys);
        mapper.Step(Held(GamepadButtons.A), Ms(60), keys);
        Assert.Equal([AppKey.Enter], keys.Taps);
    }

    [Fact]
    public void View_held_keeps_A_B_and_X_for_Maru_s_own_chords()
    {
        var (mapper, keys) = Ready();
        mapper.Step(Held(GamepadButtons.Back | GamepadButtons.A), Ms(10), keys);
        mapper.Step(Held(GamepadButtons.Back | GamepadButtons.B), Ms(20), keys);
        mapper.Step(Held(GamepadButtons.Back | GamepadButtons.X), Ms(30), keys);
        Assert.Empty(keys.Taps);
    }

    [Fact]
    public void A_controller_that_goes_sends_nothing_and_must_be_let_go_when_it_comes_back()
    {
        var (mapper, keys) = Ready();
        mapper.Step(GamepadState.None, Ms(10), keys);
        mapper.Step(Held(GamepadButtons.B), Ms(20), keys);
        Assert.Empty(keys.Taps);
    }

    [Theory]
    [InlineData(false, true, true, "youtube", true, false, "WebAppControllerKeys is off")]
    [InlineData(true, false, true, "youtube", true, false, "not in couch mode")]
    [InlineData(true, true, false, "youtube", true, false, "no shell")]
    [InlineData(true, true, true, null, true, false, "no keyboard-only app is running")]
    [InlineData(true, true, true, "youtube", true, true, "mouse mode is on")]
    [InlineData(true, true, true, "youtube", false, false, "the app is not in front")]
    [InlineData(true, true, true, "youtube", true, false, null)]
    public void The_keys_are_on_only_for_a_keyboard_only_app_in_front_in_couch_mode(bool enabled, bool couch, bool shell, string? app, bool front, bool mouse, string? why) =>
        Assert.Equal(why, new AppKeysConditions(enabled, couch, shell, app, front, mouse).WhyOff());

    [Fact]
    public void The_poller_reads_nothing_while_off_and_logs_each_change()
    {
        var pad = new Pad();
        var keys = new Keys();
        var lines = new List<string>();
        var c = new AppKeysConditions(true, true, true, null, false, false);
        var poller = new AppKeysPoller(pad, new AppKeysMapper(), keys, ListSink.Logger(lines), () => c);

        Assert.Equal(AppKeysPoller.IdleInterval, poller.Step(Ms(0)));
        Assert.Equal(0, pad.Reads);

        c = c with { App = "youtube", AppInFront = true };
        Assert.Equal(AppKeysPoller.ActiveInterval, poller.Step(Ms(16)));
        pad.State = Held(GamepadButtons.DPadRight);
        poller.Step(Ms(32));
        Assert.Equal([AppKey.Right], keys.Taps);
        pad.State = Held(GamepadButtons.None);
        poller.Step(Ms(36));
        pad.State = Held(GamepadButtons.DPadLeft);
        poller.Step(Ms(40));
        Assert.Equal([AppKey.Right, AppKey.Left], keys.Taps);
        Assert.Single(lines, l => l.Contains("first key sent to youtube", StringComparison.Ordinal)); // once, not every press

        c = c with { AppInFront = false }; // Guide brought Maru back
        poller.Step(Ms(48));
        Assert.False(poller.On);
        Assert.Contains(lines, l => l.Contains("app keys: off -> on for youtube", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("app keys: on -> off for youtube (the app is not in front)", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_YouTube_of_Maru_s_own_apps_wants_the_controller_as_keys()
    {
        Assert.Equal(["youtube"], WebAppCatalog.BuiltIns.Where(a => a.ControllerKeys).Select(a => a.Id));
        Assert.All(WebAppCatalog.BuiltIns, a => Assert.StartsWith("https://", a.IconUrl));
    }
}
