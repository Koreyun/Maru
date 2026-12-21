using Couch.Core.Input;
using Couch.Shell.Input;

namespace Couch.Tests.Shell;

public class GamepadNavigatorTests
{
    private static GamepadState Pad(GamepadButtons b = GamepadButtons.None, short x = 0, short y = 0) => new(true, b, x, y);
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static GamepadNavigator Primed()
    {
        var n = new GamepadNavigator();
        Assert.Empty(n.Update(Pad(), Ms(0)));
        return n;
    }

    [Fact]
    public void A_button_held_through_a_dropout_does_not_fire_again()
    {
        var n = Primed();
        Assert.Contains(NavAction.Activate, n.Update(Pad(GamepadButtons.A | GamepadButtons.DPadDown), Ms(10)));
        Assert.Empty(n.Update(new GamepadState(false, GamepadButtons.None, 0, 0), Ms(40)));
        Assert.Empty(n.Update(Pad(GamepadButtons.A | GamepadButtons.DPadDown), Ms(70)));
        Assert.Empty(n.Update(Pad(), Ms(100)));
        Assert.Equal([NavAction.Activate], n.Update(Pad(GamepadButtons.A), Ms(130)));
    }

    [Fact]
    public void A_press_fires_once_on_the_way_down_not_while_held()
    {
        var n = Primed();
        Assert.Equal([NavAction.Activate], n.Update(Pad(GamepadButtons.A), Ms(10)));
        Assert.Empty(n.Update(Pad(GamepadButtons.A), Ms(2000)));  // buttons never repeat
        Assert.Empty(n.Update(Pad(), Ms(2010)));
        Assert.Equal([NavAction.Activate], n.Update(Pad(GamepadButtons.A), Ms(2020)));
    }

    [Fact]
    public void A_direction_still_held_goes_on_after_another_was_brushed()
    {
        var n = Primed();
        Assert.Equal([NavAction.Down], n.Update(Pad(GamepadButtons.DPadDown), Ms(10)));
        Assert.Equal([NavAction.Right], n.Update(Pad(GamepadButtons.DPadDown | GamepadButtons.DPadRight), Ms(100)));
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadDown), Ms(150)));
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadDown), Ms(540)));
        Assert.Equal([NavAction.Down], n.Update(Pad(GamepadButtons.DPadDown), Ms(560)));
        Assert.Empty(n.Update(Pad(), Ms(600)));
        Assert.Empty(n.Update(Pad(), Ms(2000)));
    }

    [Fact]
    public void Buttons_map_to_actions()
    {
        var n = Primed();
        Assert.Equal([NavAction.Back], n.Update(Pad(GamepadButtons.B), Ms(10)));
        Assert.Equal([NavAction.Guide], n.Update(Pad(GamepadButtons.Guide), Ms(30)));
        Assert.Equal([NavAction.X, NavAction.Y], n.Update(Pad(GamepadButtons.X | GamepadButtons.Y), Ms(40)));
        Assert.Equal([NavAction.PreviousTab], n.Update(Pad(GamepadButtons.LeftShoulder), Ms(50)));
        Assert.Equal([NavAction.NextTab], n.Update(Pad(GamepadButtons.RightShoulder), Ms(60)));
        Assert.Empty(n.Update(Pad(), Ms(70)));
    }

    [Fact]
    public void Start_and_View_fire_when_tapped_and_let_go()
    {
        var n = Primed();
        Assert.Empty(n.Update(Pad(GamepadButtons.Start), Ms(10)));   // not on the way down...
        Assert.Equal([NavAction.Menu], n.Update(Pad(), Ms(120)));    // ...on release
        Assert.Empty(n.Update(Pad(GamepadButtons.Back), Ms(200)));
        Assert.Equal([NavAction.View], n.Update(Pad(), Ms(300)));
    }

    [Fact]
    public void View_and_Start_held_together_are_the_quick_menu_chord_not_two_taps()
    {
        var n = Primed();
        Assert.Empty(n.Update(Pad(GamepadButtons.Back), Ms(0)));
        Assert.Empty(n.Update(Pad(GamepadButtons.Back | GamepadButtons.Start), Ms(50)));
        Assert.Empty(n.Update(Pad(GamepadButtons.Start), Ms(700)));  // View let go first
        Assert.Empty(n.Update(Pad(), Ms(720)));                      // then Start: neither fires
    }

    [Fact]
    public void A_long_hold_of_Start_is_not_a_tap()
    {
        var n = Primed();
        n.Update(Pad(GamepadButtons.Start), Ms(0));
        Assert.Empty(n.Update(Pad(), GamepadNavigator.TapMax + Ms(1)));
    }

    [Fact]
    public void The_stick_pushed_down_is_Down_because_XInput_Y_is_positive_up()
    {
        var n = Primed();
        Assert.Equal([NavAction.Down], n.Update(Pad(y: -30000), Ms(10)));
        Assert.Empty(n.Update(Pad(), Ms(20)));
        Assert.Equal([NavAction.Up], n.Update(Pad(y: 30000), Ms(30)));
        Assert.Equal(NavAction.Down, GamepadNavigator.StickDirection(0, -GamepadNavigator.StickPressThreshold, null));
    }

    [Fact]
    public void A_resting_or_worn_stick_inside_the_dead_zone_does_nothing()
    {
        var n = Primed();
        foreach (short v in new short[] { 3000, -7849, 9000, -12000, 15999 })
        {
            Assert.Empty(n.Update(Pad(x: v), Ms(10)));
            Assert.Empty(n.Update(Pad(y: v), Ms(20)));
        }
    }

    [Fact]
    public void The_stick_held_down_repeats_like_the_dpad()
    {
        var n = Primed();
        Assert.Equal([NavAction.Down], n.Update(Pad(y: -25000), Ms(0)));
        Assert.Empty(n.Update(Pad(y: -25000), GamepadNavigator.InitialRepeatDelay - Ms(1)));
        Assert.Equal([NavAction.Down], n.Update(Pad(y: -25000), GamepadNavigator.InitialRepeatDelay));
    }

    [Fact]
    public void Holding_a_direction_speeds_up_on_a_long_hold()
    {
        Assert.Equal(GamepadNavigator.RepeatInterval, GamepadNavigator.RepeatIntervalAfter(Ms(500)));
        Assert.Equal(GamepadNavigator.FastRepeatInterval, GamepadNavigator.RepeatIntervalAfter(GamepadNavigator.AccelerateAfter + GamepadNavigator.AccelerateOver));
        var mid = GamepadNavigator.RepeatIntervalAfter(GamepadNavigator.AccelerateAfter + GamepadNavigator.AccelerateOver / 2);
        Assert.True(mid < GamepadNavigator.RepeatInterval && mid > GamepadNavigator.FastRepeatInterval);

        // Counted on a fake clock: more moves in the third second of a hold than in the first.
        var n = Primed();
        int First(double from, double to)
        {
            int count = 0;
            for (double t = from; t < to; t += 16) count += n.Update(Pad(GamepadButtons.DPadRight), Ms(t)).Count;
            return count;
        }
        int early = First(0, 1000);
        First(1000, 3000);
        int third = First(3000, 4000);
        Assert.True(third > early, $"first second {early}, fourth second {third}");
    }

    [Fact]
    public void Triggers_page_with_hysteresis_and_repeat()
    {
        var n = Primed();
        Assert.Empty(n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightTrigger: GamepadNavigator.TriggerPressThreshold - 1), Ms(10)));
        Assert.Equal([NavAction.PageDown], n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightTrigger: 200), Ms(20)));
        Assert.Empty(n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightTrigger: GamepadNavigator.TriggerReleaseThreshold), Ms(30)));
        Assert.Equal([NavAction.PageDown], n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightTrigger: 200), Ms(30) + GamepadNavigator.InitialRepeatDelay));
        Assert.Empty(n.Update(Pad(), Ms(2000)));
        Assert.Equal([NavAction.PageUp], n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, LeftTrigger: 255), Ms(2010)));
    }

    [Fact]
    public void The_right_stick_scrolls()
    {
        var n = Primed();
        Assert.Equal([NavAction.ScrollDown], n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightY: -30000), Ms(10)));
        Assert.Empty(n.Update(Pad(), Ms(20)));
        Assert.Equal([NavAction.ScrollUp], n.Update(new GamepadState(true, GamepadButtons.None, 0, 0, RightY: 30000), Ms(30)));
    }

    [Fact]
    public void A_held_direction_repeats_after_the_initial_delay_at_the_repeat_rate()
    {
        var n = Primed();
        var start = Ms(100);
        Assert.Equal([NavAction.Down], n.Update(Pad(GamepadButtons.DPadDown), start));
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadDown), start + GamepadNavigator.InitialRepeatDelay - Ms(1)));
        Assert.Equal([NavAction.Down], n.Update(Pad(GamepadButtons.DPadDown), start + GamepadNavigator.InitialRepeatDelay));
        var next = start + GamepadNavigator.InitialRepeatDelay + GamepadNavigator.RepeatInterval;
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadDown), next - Ms(1)));
        Assert.Equal([NavAction.Down], n.Update(Pad(GamepadButtons.DPadDown), next));
    }

    [Fact]
    public void A_slow_frame_gives_one_repeat_not_a_burst()
    {
        var n = Primed();
        n.Update(Pad(GamepadButtons.DPadRight), Ms(0));
        Assert.Equal([NavAction.Right], n.Update(Pad(GamepadButtons.DPadRight), Ms(5000)));
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadRight), Ms(5001)));
    }

    [Fact]
    public void Letting_go_stops_the_repeat()
    {
        var n = Primed();
        n.Update(Pad(GamepadButtons.DPadLeft), Ms(0));
        Assert.Empty(n.Update(Pad(), Ms(100)));
        Assert.Empty(n.Update(Pad(), Ms(1000)));
    }

    [Fact]
    public void The_newest_direction_is_the_one_that_repeats()
    {
        var n = Primed();
        n.Update(Pad(GamepadButtons.DPadDown), Ms(0));
        Assert.Equal([NavAction.Right], n.Update(Pad(GamepadButtons.DPadDown | GamepadButtons.DPadRight), Ms(200)));
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadDown | GamepadButtons.DPadRight), Ms(450)));
        Assert.Equal([NavAction.Right], n.Update(Pad(GamepadButtons.DPadDown | GamepadButtons.DPadRight), Ms(600)));
    }

    [Fact]
    public void The_stick_steers_by_its_stronger_axis_with_hysteresis()
    {
        var n = Primed();
        Assert.Empty(n.Update(Pad(x: GamepadNavigator.StickPressThreshold - 1), Ms(10)));
        Assert.Equal([NavAction.Right], n.Update(Pad(x: GamepadNavigator.StickPressThreshold), Ms(20)));
        // Easing off to between the thresholds keeps it held (no second Right).
        Assert.Empty(n.Update(Pad(x: GamepadNavigator.StickReleaseThreshold + 1), Ms(30)));
        Assert.Empty(n.Update(Pad(x: GamepadNavigator.StickReleaseThreshold - 1), Ms(40)));
        // Diagonal up-left, mostly up: Up.
        Assert.Equal([NavAction.Up], n.Update(Pad(x: -20000, y: 30000), Ms(50)));
    }

    [Fact]
    public void The_stick_and_dpad_in_the_same_direction_are_one_press()
    {
        var n = Primed();
        Assert.Equal([NavAction.Left], n.Update(Pad(GamepadButtons.DPadLeft, x: -30000), Ms(10)));
        Assert.Empty(n.Update(Pad(x: -30000), Ms(20)));
    }

    [Fact]
    public void A_button_already_held_when_the_shell_gets_the_pad_does_not_fire()
    {
        var n = new GamepadNavigator();
        Assert.Empty(n.Update(Pad(GamepadButtons.A), Ms(0)));
        Assert.Empty(n.Update(Pad(GamepadButtons.A), Ms(16)));
        n.Update(Pad(), Ms(32));
        Assert.Equal([NavAction.Activate], n.Update(Pad(GamepadButtons.A), Ms(48)));

        n.Reset(); // the window lost and got back the front
        Assert.Empty(n.Update(Pad(GamepadButtons.B), Ms(64)));
    }

    [Fact]
    public void A_disconnected_pad_holds_nothing()
    {
        var n = Primed();
        n.Update(Pad(GamepadButtons.DPadUp), Ms(0));
        Assert.Empty(n.Update(GamepadState.None, Ms(1000)));
        // Still held when it comes back: pressed before the dropout, so not again until let go.
        Assert.Empty(n.Update(Pad(GamepadButtons.DPadUp), Ms(1010)));
        Assert.Empty(n.Update(Pad(), Ms(1020)));
        Assert.Equal([NavAction.Up], n.Update(Pad(GamepadButtons.DPadUp), Ms(1030)));
    }

    [Fact]
    public void A_press_that_resets_the_pad_ends_that_readings_other_presses()
    {
        // The screensaver: Up of a diagonal wakes it (and resets the pad); Right in the same
        // reading must not then move focus on the page it uncovered.
        var n = Primed();
        var acted = new List<NavAction>();
        n.Run(Pad(GamepadButtons.DPadUp | GamepadButtons.DPadRight), Ms(10), a => { acted.Add(a); n.Reset(); });
        Assert.Equal([NavAction.Up], acted);
        // Still held after the reset: the next reading is the starting point, nothing fires.
        acted.Clear();
        n.Run(Pad(GamepadButtons.DPadUp | GamepadButtons.DPadRight), Ms(30), acted.Add);
        Assert.Empty(acted);
        // Without a reset, both presses of a reading are acted on, as before.
        n.Run(Pad(), Ms(50), acted.Add);
        n.Run(Pad(GamepadButtons.DPadUp | GamepadButtons.DPadRight), Ms(70), acted.Add);
        Assert.Equal([NavAction.Up, NavAction.Right], acted);
    }
}
