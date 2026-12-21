using Couch.Core.Input;
using Couch.Core.Ipc;
using Couch.Core.QuickMenu;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Input;

/// <summary>Mouse mode on the controller (FEATURE-RESEARCH item 12): the arithmetic, the buttons, the shortcut and when it is off by itself.</summary>
public sealed class MouseModeTests
{
    private sealed class Mouse : IMouseOutput
    {
        public List<string> Sent { get; } = [];
        public int X, Y, Wheels, HWheel;
        public void Move(int dx, int dy) { X += dx; Y += dy; Sent.Add($"move {dx},{dy}"); }
        public void Button(MouseButton button, bool down) => Sent.Add($"{button} {(down ? "down" : "up")}");
        public void Wheel(int delta, bool horizontal) { if (horizontal) HWheel += delta; else Wheels += delta; Sent.Add($"wheel {delta} {(horizontal ? "h" : "v")}"); }
    }

    private sealed class Indicator : IMouseModeIndicator
    {
        public List<string> Shown { get; } = [];
        public void Show(bool on, string text) => Shown.Add(text);
    }

    private sealed class Pad : IGamepad
    {
        public GamepadState State { get; set; } = new(true, GamepadButtons.None, 0, 0);
        public int Reads { get; private set; }
        public GamepadState Read() { Reads++; return State; }
    }

    private static readonly MouseModeOptions Even = new() { Acceleration = 0, DeadZone = 0.24, SpeedPixelsPerSecond = 1000 };

    // ---- the stick ----

    [Theory]
    [InlineData(0, 0)]
    [InlineData(7000, 0)]       // inside 24 %: a resting stick never drifts
    [InlineData(-5000, 5000)]   // 21.6 % on the diagonal: still at rest (the dead zone is round)
    public void A_stick_inside_the_dead_zone_does_nothing(short x, short y) =>
        Assert.Equal((0.0, 0.0), StickMath.Shape(x, y, 0.24, 0.5));

    [Fact]
    public void Movement_starts_gently_at_the_dead_zones_edge_and_reaches_full_speed_at_the_rim()
    {
        var (justOut, _) = StickMath.Shape(8000, 0, 0.24, 0);
        Assert.InRange(justOut, 0, 0.01);
        Assert.Equal(1.0, StickMath.Shape(32767, 0, 0.24, 0).X, 3);
        Assert.Equal(-1.0, StickMath.Shape(-32768, 0, 0.24, 0).X, 2);
        // XInput's Y is up; the screen's is down.
        Assert.True(StickMath.Shape(0, 32767, 0.24, 0).Y < -0.99);
    }

    [Fact]
    public void Acceleration_makes_small_pushes_finer_and_leaves_a_full_push_alone()
    {
        double even = StickMath.Shape(20000, 0, 0.24, 0).X;
        double curved = StickMath.Shape(20000, 0, 0.24, 1).X;
        Assert.True(curved < even / 2, $"{curved} vs {even}");
        Assert.Equal(1.0, StickMath.Shape(32767, 0, 0.24, 1).X, 3);
        var (dx, dy) = StickMath.Shape(32767, 32767, 0.24, 0.5);
        Assert.True(Math.Sqrt(dx * dx + dy * dy) <= 1.0001, "a diagonal is never faster than straight");
    }

    [Fact]
    public void A_full_push_for_a_second_moves_the_pointer_by_the_speed_setting()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even);
        var full = new GamepadState(true, GamepadButtons.None, 32767, 0);
        for (int i = 0; i < 125; i++) map.Step(full, 0.008, mouse);
        Assert.InRange(mouse.X, 995, 1000);
        Assert.Equal(0, mouse.Y);
    }

    [Fact]
    public void Slow_movement_carries_its_fractions_so_it_is_smooth()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even);
        var slow = new GamepadState(true, GamepadButtons.None, 9000, 0); // a few pixels a second
        for (int i = 0; i < 1000; i++) map.Step(slow, 0.008, mouse);
        Assert.True(mouse.X > 0, "a slow push still moves");
        Assert.All(mouse.Sent, s => Assert.Equal("move 1,0", s));
    }

    [Fact]
    public void A_stall_never_flings_the_pointer()
    {
        var mouse = new Mouse();
        new MouseMapper(Even).Step(new GamepadState(true, GamepadButtons.None, 32767, 0), 5.0, mouse);
        Assert.Equal(100, mouse.X); // capped at 0.1 s
    }

    [Fact]
    public void The_other_stick_scrolls_up_down_and_sideways()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even);
        var up = new GamepadState(true, GamepadButtons.None, 0, 0, RightY: 32767);
        for (int i = 0; i < 125; i++) map.Step(up, 0.008, mouse);
        Assert.InRange(mouse.Wheels, 14 * 120 - 10, 14 * 120); // 14 notches a second, up is positive
        Assert.Equal(0, mouse.X);
        var right = new GamepadState(true, GamepadButtons.None, 0, 0, RightX: 32767);
        map.Step(right, 0.1, mouse);
        Assert.True(mouse.HWheel > 0);
    }

    [Fact]
    public void The_right_stick_can_be_the_pointer_and_then_the_left_one_scrolls()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even with { PointerOnLeftStick = false });
        map.Step(new GamepadState(true, GamepadButtons.None, 0, 32767, RightX: 32767), 0.1, mouse);
        Assert.Equal(100, mouse.X);
        Assert.True(mouse.Wheels > 0);
        Assert.Equal(0, mouse.Y);
    }

    // ---- the buttons ----

    [Fact]
    public void A_is_the_left_button_and_B_the_right_one_pressed_and_let_go_once_each()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even);
        map.Step(new GamepadState(true, GamepadButtons.A, 0, 0), 0.008, mouse);
        map.Step(new GamepadState(true, GamepadButtons.A, 0, 0), 0.008, mouse);
        map.Step(new GamepadState(true, GamepadButtons.B, 0, 0), 0.008, mouse);
        map.Step(new GamepadState(true, GamepadButtons.None, 0, 0), 0.008, mouse);
        Assert.Equal(["Left down", "Left up", "Right down", "Right up"], mouse.Sent);
    }

    [Fact]
    public void Turning_off_or_losing_the_pad_lets_go_of_a_held_button()
    {
        var mouse = new Mouse();
        var map = new MouseMapper(Even);
        map.Step(new GamepadState(true, GamepadButtons.A, 0, 0), 0.008, mouse);
        map.Step(GamepadState.None, 0.008, mouse);
        Assert.Equal(["Left down", "Left up"], mouse.Sent);
    }

    [Fact]
    public void While_view_is_held_no_button_clicks()
    {
        var mouse = new Mouse();
        new MouseMapper(Even).Step(new GamepadState(true, GamepadButtons.Back | GamepadButtons.A, 0, 0), 0.008, mouse);
        Assert.Empty(mouse.Sent);
    }

    // ---- the shortcut ----

    [Fact]
    public void View_held_and_a_stick_clicked_toggles_once_per_click()
    {
        var s = new MouseModeShortcut();
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.None, 0, 0))); // primes
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.LeftThumb, 0, 0))); // a stick click alone: a game's
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.None, 0, 0)));
        Assert.True(s.Update(new GamepadState(true, GamepadButtons.Back | GamepadButtons.LeftThumb, 0, 0)));
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.Back | GamepadButtons.LeftThumb, 0, 0))); // held: once
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.Back, 0, 0)));
        Assert.True(s.Update(new GamepadState(true, GamepadButtons.Back | GamepadButtons.RightThumb, 0, 0)));
    }

    [Fact]
    public void A_click_already_down_when_watching_starts_must_be_let_go_first()
    {
        var s = new MouseModeShortcut();
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.Back | GamepadButtons.LeftThumb, 0, 0)));
        Assert.False(s.Update(new GamepadState(true, GamepadButtons.Back | GamepadButtons.LeftThumb, 0, 0)));
    }

    // ---- on, off, and never over the shell ----

    private static (MouseModePoller Poller, MouseModeState State, Pad Pad, Mouse Mouse, Indicator Shown, List<string> Log, Func<FrontOwner> SetFront, Action<FrontOwner> Front, Action<bool> Couch)
        World(MouseModeOptions? options = null)
    {
        var pad = new Pad();
        var mouse = new Mouse();
        var shown = new Indicator();
        var lines = new List<string>();
        var state = new MouseModeState(ListSink.Logger(lines), shown);
        var front = FrontOwner.Other;
        bool couch = true;
        var poller = new MouseModePoller(pad, state, new MouseMapper(options ?? Even), new MouseModeShortcut(), mouse, () => true, () => couch, () => front);
        return (poller, state, pad, mouse, shown, lines, () => front, f => front = f, c => couch = c);
    }

    private static readonly GamepadState Shortcut = new(true, GamepadButtons.Back | GamepadButtons.LeftThumb, 0, 0);
    private static readonly GamepadState Rest = new(true, GamepadButtons.None, 0, 0);
    private static readonly GamepadState PushRight = new(true, GamepadButtons.None, 32767, 0);

    private static TimeSpan Turn(MouseModePoller p, Pad pad, GamepadState s, ref double t)
    {
        pad.State = s;
        t += 0.008;
        return p.Step(TimeSpan.FromSeconds(t));
    }

    [Fact]
    public void It_is_off_by_default_and_sends_nothing_while_off_whatever_the_pad_does()
    {
        var w = World();
        double t = 0;
        foreach (var s in new[] { Rest, PushRight, new GamepadState(true, GamepadButtons.A | GamepadButtons.B, 32767, 32767, RightY: 32767) })
            Assert.Equal(MouseModePoller.WatchInterval, Turn(w.Poller, w.Pad, s, ref t));
        Assert.False(w.State.On);
        Assert.Empty(w.Mouse.Sent); // a game reading the same pad sees nothing from Maru
        Assert.Equal(MouseModeOptions.From(TestPc.Settings) with { }, MouseModeOptions.From(TestPc.Settings));
        Assert.True(TestPc.Settings.MouseModeShortcut);
    }

    [Fact]
    public void The_shortcut_turns_it_on_with_a_toast_and_the_pointer_moves_then_off_again()
    {
        var w = World();
        double t = 0;
        Turn(w.Poller, w.Pad, Rest, ref t);
        Assert.Equal(MouseModePoller.ActiveInterval, Turn(w.Poller, w.Pad, Shortcut, ref t));
        Assert.True(w.State.On);
        Assert.Equal([MouseModeState.OnText], w.Shown.Shown);
        Turn(w.Poller, w.Pad, Rest, ref t);
        for (int i = 0; i < 10; i++) Turn(w.Poller, w.Pad, PushRight, ref t);
        Assert.True(w.Mouse.X > 0);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Assert.False(w.State.On);
        Assert.Equal([MouseModeState.OnText, MouseModeState.OffText], w.Shown.Shown);
        Assert.Contains(w.Log, l => l.Contains("mouse mode: on -> off (View held and a stick clicked)", StringComparison.Ordinal));
        Assert.Contains(w.Log, l => l.Contains("mouse mode: off -> on", StringComparison.Ordinal));
    }

    [Fact]
    public void Never_active_while_the_shell_has_the_front_and_its_coming_forward_turns_it_off()
    {
        var w = World();
        double t = 0;
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Assert.True(w.State.On);
        w.Front(FrontOwner.Shell);
        int before = w.Mouse.Sent.Count;
        Turn(w.Poller, w.Pad, PushRight, ref t);
        Assert.False(w.State.On);
        Assert.Equal(before, w.Mouse.Sent.Count);
        Assert.Contains(w.Log, l => l.Contains("shell came to the front", StringComparison.Ordinal));
        // Turned on while the shell is in front (the shortcut), still nothing is sent there.
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, PushRight, ref t);
        Assert.True(w.State.On);
        Assert.False(w.State.Active);
        Assert.Equal(before, w.Mouse.Sent.Count);
    }

    [Fact]
    public void The_quick_menu_pauses_it_without_turning_it_off()
    {
        var w = World();
        double t = 0;
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        w.Front(FrontOwner.QuickMenu);
        int x = w.Mouse.X;
        Turn(w.Poller, w.Pad, PushRight, ref t);
        Assert.Equal(x, w.Mouse.X);
        Assert.True(w.State.On);
        w.Front(FrontOwner.Other);
        Turn(w.Poller, w.Pad, PushRight, ref t);
        Turn(w.Poller, w.Pad, PushRight, ref t);
        Assert.True(w.Mouse.X > x);
    }

    [Fact]
    public void A_held_from_the_quick_menu_is_not_a_click_until_it_is_let_go_and_pressed_again()
    {
        // Bug hunt round 2: A chose "Mouse mode" (or Close) in the quick menu; the front went back
        // to the game with A still down, and the next step sent a left click wherever the pointer was.
        var w = World();
        double t = 0;
        var a = new GamepadState(true, GamepadButtons.A, 0, 0);
        w.Front(FrontOwner.QuickMenu);
        Turn(w.Poller, w.Pad, a, ref t);
        w.State.Set(true, "the quick menu's Mouse mode row");
        w.Front(FrontOwner.Other);
        Turn(w.Poller, w.Pad, a, ref t);
        Turn(w.Poller, w.Pad, a, ref t);
        Assert.DoesNotContain(w.Mouse.Sent, m => m.StartsWith("Left", StringComparison.Ordinal));
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, a, ref t);
        Turn(w.Poller, w.Pad, Rest, ref t);
        Assert.Equal(["Left down", "Left up"], w.Mouse.Sent.Where(m => m.StartsWith("Left", StringComparison.Ordinal)));
    }

    [Fact]
    public void Turned_on_in_a_game_it_turns_off_as_its_own_hint_says()
    {
        var pad = new Pad();
        var state = new MouseModeState(ListSink.Logger([]), new Indicator());
        var poller = new MouseModePoller(pad, state, new MouseMapper(Even), new MouseModeShortcut(), new Mouse(), () => true, () => true, () => FrontOwner.Other, () => true);
        double t = 0;
        Turn(poller, pad, Rest, ref t);
        state.Toggle("the quick menu's Mouse mode row");
        Turn(poller, pad, Shortcut, ref t);
        Assert.False(state.On);
    }

    [Fact]
    public void The_shortcut_is_the_games_own_while_a_game_runs()
    {
        // Round 2: View and a stick click inside a game turned mouse mode on over it.
        var pad = new Pad();
        var mouse = new Mouse();
        var lines = new List<string>();
        var state = new MouseModeState(ListSink.Logger(lines), new Indicator());
        bool game = true;
        var poller = new MouseModePoller(pad, state, new MouseMapper(Even), new MouseModeShortcut(), mouse, () => true, () => true, () => FrontOwner.Other, () => game);
        double t = 0;
        Turn(poller, pad, Rest, ref t);
        Turn(poller, pad, Shortcut, ref t);
        Turn(poller, pad, Rest, ref t);
        Turn(poller, pad, Shortcut, ref t);
        Assert.False(state.On);
        Assert.Empty(mouse.Sent);
        Assert.Single(lines, l => l.Contains("the shortcut was pressed during a game", StringComparison.Ordinal));
        // The quick menu's row still works during a game.
        state.Toggle("the quick menu's Mouse mode row");
        Assert.True(state.On);
        state.Set(false, "test");
        // After the game, the shortcut is back.
        game = false;
        Turn(poller, pad, Rest, ref t);
        Turn(poller, pad, Shortcut, ref t);
        Assert.True(state.On);
    }

    [Fact]
    public void Leaving_couch_mode_or_losing_the_pad_turns_it_off_and_lets_go()
    {
        var w = World();
        double t = 0;
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Turn(w.Poller, w.Pad, new GamepadState(true, GamepadButtons.A, 0, 0), ref t);
        w.Couch(false);
        Assert.Equal(MouseModePoller.IdleInterval, Turn(w.Poller, w.Pad, Rest, ref t));
        Assert.False(w.State.On);
        Assert.Equal("Left up", w.Mouse.Sent[^1]);
        int reads = w.Pad.Reads;
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Assert.Equal(reads, w.Pad.Reads); // at the desk the pad is never read

        w.Couch(true);
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Assert.True(w.State.On);
        Turn(w.Poller, w.Pad, GamepadState.None, ref t);
        Assert.False(w.State.On);
        Assert.Contains(w.Log, l => l.Contains("the controller went", StringComparison.Ordinal));
    }

    [Fact]
    public void With_the_shortcut_switched_off_only_the_quick_menu_turns_it_on()
    {
        var w = World(Even with { Shortcut = false });
        double t = 0;
        Turn(w.Poller, w.Pad, Rest, ref t);
        Turn(w.Poller, w.Pad, Shortcut, ref t);
        Assert.False(w.State.On);
        w.State.Toggle("the quick menu");
        Assert.True(w.State.On);
    }

    [Fact]
    public void Settings_shape_the_options()
    {
        var s = SettingsCatalog.With(SettingsCatalog.With(SettingsCatalog.With(TestPc.Settings, "MouseModeStick", "right"), "MouseModeSpeed", 2000), "MouseModeAcceleration", 0);
        var o = MouseModeOptions.From(s);
        Assert.False(o.PointerOnLeftStick);
        Assert.Equal(2000, o.SpeedPixelsPerSecond);
        Assert.Equal(0, o.Acceleration);
        Assert.True(MouseModeOptions.From(TestPc.Settings).PointerOnLeftStick);
        Assert.Equal(0.24, MouseModeOptions.From(TestPc.Settings).DeadZone, 3);
    }

    // ---- the quick menu and the pipe ----

    [Fact]
    public async Task The_quick_menu_offers_mouse_mode_with_its_state_and_closes_after_switching()
    {
        bool on = false;
        int asked = 0;
        var m = new QuickMenuModel(new VolumeControl(new NoVolume(), Serilog.Core.Logger.None), NoRunningGame.Instance, () => Task.FromResult(true),
            Serilog.Core.Logger.None, mouseMode: new MouseModeChoice(() => on, () => { asked++; on = !on; return Task.FromResult(true); }));
        m.Open("test");
        Assert.Contains(QuickMenuItem.MouseMode, m.Items);
        Assert.False(m.MouseModeOn);
        await m.Choose(QuickMenuItem.MouseMode);
        Assert.Equal(1, asked);
        Assert.False(m.IsOpen);
        var without = new QuickMenuModel(new VolumeControl(new NoVolume(), Serilog.Core.Logger.None), NoRunningGame.Instance, () => Task.FromResult(true), Serilog.Core.Logger.None);
        without.Open("test");
        Assert.DoesNotContain(QuickMenuItem.MouseMode, without.Items);
    }

    [Fact]
    public void The_agent_switches_it_when_the_shell_asks_and_the_messages_travel()
    {
        Assert.Contains(nameof(ToggleMouseMode), IpcCodec.KnownTypes);
        Assert.Contains(nameof(MouseModeChanged), IpcCodec.KnownTypes);
        Assert.Equal(new ToggleMouseMode("the quick menu"), IpcCodec.Decode(IpcCodec.Encode(new ToggleMouseMode("the quick menu"))));
        Assert.Equal(new MouseModeChanged(true), IpcCodec.Decode(IpcCodec.Encode(new MouseModeChanged(true))));
    }

    private sealed class NoVolume : ISystemVolume
    {
        public VolumeLevel? Read() => null;
        public void SetLevel(float scalar) { }
        public void SetMuted(bool muted) { }
    }
}
