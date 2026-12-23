using Couch.Core.Input;
using Couch.Core.Settings;

namespace Couch.Tests.Input;

public class PadComboTests
{
    private static GamepadState Pad(GamepadButtons b) => new(true, b, 0, 0);

    [Theory]
    [InlineData("View+Menu", GamepadButtons.Back | GamepadButtons.Start)]
    [InlineData(" menu + VIEW ", GamepadButtons.Back | GamepadButtons.Start)]
    [InlineData("Xbox", GamepadButtons.Guide)]
    [InlineData("LB+RB+Down", GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.DPadDown)]
    [InlineData("", GamepadButtons.None)]
    public void Reads_buttons(string text, GamepadButtons expected)
    {
        Assert.Null(PadCombo.Parse(text).Problem);
        Assert.Equal(expected, PadCombo.ButtonsOf(text));
    }

    [Theory]
    [InlineData("A")]               // would fire in every game
    [InlineData("View+Square")]
    [InlineData("A+B+X+Y+LB")]
    [InlineData("View++Menu")]
    public void Refuses_what_cannot_work(string text) => Assert.NotNull(PadCombo.Parse(text).Problem);

    [Fact]
    public void What_is_written_reads_back_the_same()
    {
        foreach (var (name, button) in PadCombo.Names)
        {
            var combo = new PadCombo(button | GamepadButtons.Back);
            Assert.Equal(combo.Buttons, PadCombo.ButtonsOf(combo.ToString(), GamepadButtons.None) | (button == GamepadButtons.Back ? button : 0));
            Assert.Contains(name, combo.ToString());
        }
    }

    [Fact]
    public void The_recorder_takes_every_button_held_together_once_all_are_let_go()
    {
        var r = new PadComboRecorder();
        Assert.False(r.Update(Pad(GamepadButtons.A)));      // the press that opened it
        Assert.False(r.Update(Pad(GamepadButtons.None)));
        Assert.False(r.Update(Pad(GamepadButtons.LeftShoulder)));
        Assert.False(r.Update(Pad(GamepadButtons.LeftShoulder | GamepadButtons.DPadDown)));
        Assert.False(r.Update(Pad(GamepadButtons.DPadDown)));
        Assert.True(r.Update(Pad(GamepadButtons.None)));
        Assert.Equal("LB+Down", new PadCombo(r.Held).ToString());
    }

    [Fact]
    public void Buttons_for_the_desk_give_way_to_the_same_ones_for_the_quick_menu()
    {
        Assert.Equal(GamepadButtons.None, PadCombo.ForDesk(new CouchSettings()));
        Assert.Equal(GamepadButtons.None, PadCombo.ForDesk(new CouchSettings { DeskButtons = "Menu+View" }));
        Assert.Equal(GamepadButtons.LeftThumb | GamepadButtons.RightThumb, PadCombo.ForDesk(new CouchSettings { DeskButtons = "LS+RS" }));
    }

    [Fact]
    public void The_PS_and_Home_buttons_are_the_Xbox_button()
    {
        var ps4 = new byte[10]; ps4[0] = 0x01; ps4[5] = 0x08; ps4[7] = 0x01;
        Assert.Equal(GamepadButtons.Guide, HidPads.Parse(PadFamilies.Sony, 0x09CC, ps4)!.Value.Buttons);
        var ps5 = new byte[64]; ps5[0] = 0x01; ps5[8] = 0x08; ps5[10] = 0x01;
        Assert.Equal(GamepadButtons.Guide, HidPads.Parse(PadFamilies.Sony, 0x0CE6, ps5)!.Value.Buttons);
        var home = new byte[12]; home[0] = 0x3F; home[2] = 0x10; home[3] = 0x08;
        Assert.Equal(GamepadButtons.Guide, HidPads.Parse(PadFamilies.Nintendo, 0x2009, home)!.Value.Buttons);
        var full = new byte[13]; full[0] = 0x30; full[4] = 0x10;
        Assert.Equal(GamepadButtons.Guide, HidPads.Parse(PadFamilies.Nintendo, 0x2009, full)!.Value.Buttons);
    }
}
