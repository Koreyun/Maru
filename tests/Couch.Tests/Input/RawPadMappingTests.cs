using Couch.Core.Input;

namespace Couch.Tests.Input;

/// <summary>PlayStation and Switch pads read through Windows.Gaming.Input map onto the one button model by place.</summary>
public class RawPadMappingTests
{
    private static RawPadReading Press(int buttons, params int[] pressed) =>
        new([.. Enumerable.Range(0, buttons).Select(pressed.Contains)], [RawSwitchPosition.Center], [0.5, 0.5]);

    private static GamepadButtons Mapped(PadFamily family, RawButtonLabel[] labels, int index) =>
        RawPadMapping.Map(family, labels, Press(labels.Length, index)).Buttons;

    [Theory]
    [InlineData(RawButtonLabel.Cross, GamepadButtons.A)]
    [InlineData(RawButtonLabel.Circle, GamepadButtons.B)]
    [InlineData(RawButtonLabel.Square, GamepadButtons.X)]
    [InlineData(RawButtonLabel.Triangle, GamepadButtons.Y)]
    [InlineData(RawButtonLabel.Options, GamepadButtons.Start)]
    [InlineData(RawButtonLabel.Share, GamepadButtons.Back)]
    [InlineData(RawButtonLabel.Left1, GamepadButtons.LeftShoulder)]
    [InlineData(RawButtonLabel.Right1, GamepadButtons.RightShoulder)]
    public void PlayStation_cross_confirms_and_circle_goes_back(RawButtonLabel label, GamepadButtons button) =>
        Assert.Equal(button, RawPadMapping.ButtonOf(PadFamily.PlayStation, label));

    [Theory]
    [InlineData(RawButtonLabel.LetterB, GamepadButtons.A)] // bottom: confirm
    [InlineData(RawButtonLabel.LetterA, GamepadButtons.B)] // right: back
    [InlineData(RawButtonLabel.LetterY, GamepadButtons.X)] // left: options
    [InlineData(RawButtonLabel.LetterX, GamepadButtons.Y)] // top: search
    [InlineData(RawButtonLabel.Plus, GamepadButtons.Start)]
    [InlineData(RawButtonLabel.Minus, GamepadButtons.Back)]
    [InlineData(RawButtonLabel.LetterL, GamepadButtons.LeftShoulder)]
    [InlineData(RawButtonLabel.LetterR, GamepadButtons.RightShoulder)]
    public void Switch_buttons_map_by_place_not_by_letter(RawButtonLabel label, GamepadButtons button) =>
        Assert.Equal(button, RawPadMapping.ButtonOf(PadFamily.Switch, label));

    [Fact]
    public void Letters_on_other_pads_mean_what_they_say() =>
        Assert.Equal(GamepadButtons.A, RawPadMapping.ButtonOf(PadFamily.Xbox, RawButtonLabel.LetterA));

    [Fact]
    public void Unlabelled_playstation_buttons_use_the_usual_hid_order()
    {
        var labels = RawPadMapping.FallbackLabels(PadFamily.PlayStation, new RawButtonLabel[14], 14);
        Assert.Equal(GamepadButtons.X, Mapped(PadFamily.PlayStation, labels, 0)); // Square
        Assert.Equal(GamepadButtons.A, Mapped(PadFamily.PlayStation, labels, 1)); // Cross
        Assert.Equal(GamepadButtons.B, Mapped(PadFamily.PlayStation, labels, 2)); // Circle
        Assert.Equal(GamepadButtons.Y, Mapped(PadFamily.PlayStation, labels, 3)); // Triangle
        Assert.Equal(GamepadButtons.Start, Mapped(PadFamily.PlayStation, labels, 9)); // Options
        Assert.Equal(GamepadButtons.None, Mapped(PadFamily.PlayStation, labels, 12)); // the PS button: not used
    }

    [Fact]
    public void Unlabelled_switch_buttons_use_the_usual_hid_order()
    {
        var labels = RawPadMapping.FallbackLabels(PadFamily.Switch, new RawButtonLabel[14], 14);
        Assert.Equal(GamepadButtons.A, Mapped(PadFamily.Switch, labels, 0)); // B, bottom
        Assert.Equal(GamepadButtons.B, Mapped(PadFamily.Switch, labels, 1)); // A, right
        Assert.Equal(GamepadButtons.Start, Mapped(PadFamily.Switch, labels, 9)); // +
    }

    [Fact]
    public void Windows_own_labels_win_over_the_usual_order()
    {
        RawButtonLabel[] given = [RawButtonLabel.Cross, RawButtonLabel.None];
        Assert.Equal(given, RawPadMapping.FallbackLabels(PadFamily.PlayStation, given, 2));
    }

    [Fact]
    public void The_shoulder_triggers_are_full_trigger_presses()
    {
        var labels = RawPadMapping.FallbackLabels(PadFamily.PlayStation, new RawButtonLabel[12], 12);
        var s = RawPadMapping.Map(PadFamily.PlayStation, labels, Press(12, 6, 7));
        Assert.Equal(255, s.LeftTrigger);
        Assert.Equal(255, s.RightTrigger);
        Assert.Equal(GamepadButtons.None, s.Buttons);
    }

    [Theory]
    [InlineData(RawSwitchPosition.Up, GamepadButtons.DPadUp)]
    [InlineData(RawSwitchPosition.Right, GamepadButtons.DPadRight)]
    [InlineData(RawSwitchPosition.DownLeft, GamepadButtons.DPadDown | GamepadButtons.DPadLeft)]
    [InlineData(RawSwitchPosition.Center, GamepadButtons.None)]
    public void The_first_switch_is_the_dpad(RawSwitchPosition position, GamepadButtons buttons) =>
        Assert.Equal(buttons, RawPadMapping.Map(PadFamily.PlayStation, [], new RawPadReading([], [position], [])).Buttons);

    [Fact]
    public void The_left_stick_is_turned_into_xinputs_sign()
    {
        var up = RawPadMapping.Map(PadFamily.PlayStation, [], new RawPadReading([], [], [0.5, 0.0]));
        Assert.Equal(32767, up.LeftY); // HID's top is XInput's positive
        var left = RawPadMapping.Map(PadFamily.Switch, [], new RawPadReading([], [], [0.0, 0.5]));
        Assert.Equal(-32767, left.LeftX);
        var rest = RawPadMapping.Map(PadFamily.Switch, [], new RawPadReading([], [], [0.5, 0.5]));
        Assert.False(RawPadMapping.InUse(rest));
        Assert.True(rest.Connected);
    }

    [Fact]
    public void Two_sources_combine_as_xinputs_slots_do()
    {
        var a = new GamepadState(true, GamepadButtons.A, 1000, 0, LeftTrigger: 10);
        var b = new GamepadState(true, GamepadButtons.DPadUp, 0, -20000, RightTrigger: 255);
        var c = CombinedGamepad.Combine(a, b);
        Assert.Equal(GamepadButtons.A | GamepadButtons.DPadUp, c.Buttons);
        Assert.Equal(-20000, c.LeftY);
        Assert.Equal(10, c.LeftTrigger);
        Assert.Equal(255, c.RightTrigger);
        Assert.Equal(a, CombinedGamepad.Combine(a, GamepadState.None));
        Assert.Equal(b, CombinedGamepad.Combine(GamepadState.None, b));
        // Both right-stick axes, the one pushed further (the horizontal one was lost).
        var right = CombinedGamepad.Combine(a with { RightX = -30000 }, b with { RightX = 100, RightY = 20000 });
        Assert.Equal(-30000, right.RightX);
        Assert.Equal(20000, right.RightY);
    }
}
