using Couch.Core.Input;

namespace Couch.Tests.Input;

/// <summary>The PlayStation and Switch pads' own reports (HidPads), by the layouts SDL documents. No real pad has been tried here.</summary>
public class HidPadsTests
{
    private const ushort Sony = PadFamilies.Sony, Nintendo = PadFamilies.Nintendo;
    private const ushort DualSense = 0x0CE6, DualShock4 = 0x09CC, SwitchPro = 0x2009;
    private const GamepadButtons Chord = GamepadButtons.Back | GamepadButtons.Start;

    /// <summary>A report of this length, sticks at rest (0x80), then the bytes given by place.</summary>
    private static byte[] Report(byte id, int length, int sticks, params (int At, byte Value)[] bytes)
    {
        var r = new byte[length];
        r[0] = id;
        for (int i = 0; i < 4; i++) r[sticks + i] = 0x80;
        foreach (var (at, value) in bytes) r[at] = value;
        return r;
    }

    public static TheoryData<string, ushort, byte[]> SonyChords => new()
    {
        { "DualSense, USB", DualSense, Report(0x01, 64, 1, (8, 0x08), (9, 0x30)) },
        { "DualSense, Bluetooth, short", DualSense, Report(0x01, 10, 1, (5, 0x08), (6, 0x30)) },
        { "DualSense, Bluetooth, short, as long as Windows makes it", DualSense, Report(0x01, 78, 1, (5, 0x08), (6, 0x30)) },
        { "DualSense, Bluetooth, long", DualSense, Report(0x31, 78, 2, (9, 0x08), (10, 0x30)) },
        { "DualShock 4, USB", DualShock4, Report(0x01, 64, 1, (5, 0x08), (6, 0x30)) },
        { "DualShock 4, Bluetooth, long", DualShock4, Report(0x11, 78, 3, (1, 0xC0), (7, 0x08), (8, 0x30)) },
    };

    [Theory]
    [MemberData(nameof(SonyChords))]
    public void Create_and_Options_are_View_and_Menu(string what, ushort product, byte[] report)
    {
        var s = HidPads.Parse(Sony, product, report)!.Value;
        Assert.True(s.Connected, what);
        Assert.Equal(Chord, s.Buttons);
        Assert.InRange((int)s.LeftX, -300, 300);
        Assert.InRange((int)s.LeftY, -300, 300);
    }

    [Fact]
    public void Cross_confirms_and_the_sticks_grow_upwards()
    {
        // Cross and up on the D-pad; left stick fully up, right stick fully right; L2 half in.
        var s = HidPads.Parse(Sony, DualSense, Report(0x01, 64, 1, (2, 0x00), (3, 0xFF), (5, 0x80), (8, 0x20)))!.Value;
        Assert.Equal(GamepadButtons.A | GamepadButtons.DPadUp, s.Buttons);
        Assert.Equal(32767, s.LeftY);
        Assert.Equal(32767, s.RightX);
        Assert.Equal(0x80, s.LeftTrigger);
        Assert.Equal(0, s.RightTrigger);
    }

    [Fact]
    public void A_Switch_pad_is_read_by_place_in_both_its_reports()
    {
        byte[] simple = [0x3F, 0x01, 0x03, 0x08, 0x00, 0x80, 0x00, 0x00, 0x00, 0x80, 0x00, 0x80]; // B, minus and plus; left stick up
        var a = HidPads.Parse(Nintendo, SwitchPro, simple)!.Value;
        Assert.Equal(GamepadButtons.A | Chord, a.Buttons);
        Assert.Equal(0, a.LeftX);
        Assert.Equal(32767, a.LeftY);

        byte[] full = [0x30, 0x00, 0x80, 0x04, 0x03, 0x02, 0x00, 0x08, 0xFF, 0x00, 0x08, 0x80]; // the same and up on the D-pad
        var b = HidPads.Parse(Nintendo, SwitchPro, full)!.Value;
        Assert.Equal(GamepadButtons.A | Chord | GamepadButtons.DPadUp, b.Buttons);
        Assert.Equal(0, b.LeftX);
        Assert.Equal(32767, b.LeftY);
        Assert.Equal(0, b.RightX);
        Assert.Equal(0, b.RightY);
    }

    [Fact]
    public void Other_reports_and_other_pads_say_nothing()
    {
        Assert.Null(HidPads.Parse(Sony, DualSense, [0x01, 0x80]));                  // cut short
        Assert.Null(HidPads.Parse(Sony, DualSense, new byte[64]));                  // an ID it does not know
        Assert.Null(HidPads.Parse(Sony, DualShock4, Report(0x11, 78, 3)));          // a long report without buttons
        Assert.Null(HidPads.Parse(Nintendo, SwitchPro, [0x81, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Null(HidPads.Parse(PadFamilies.Microsoft, 0x0B13, Report(0x01, 64, 1)));
        Assert.False(HidPads.Knows(Sony, 0x0BA0));                                  // the adapter, always plugged in
    }
}
