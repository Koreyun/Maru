using Couch.Core.Input;
using Couch.Core.QuickMenu;

namespace Couch.Tests.QuickMenu;

public class FocusHandBackTests
{
    private static readonly GamepadState B = new(true, GamepadButtons.B, 0, 0), Free = new(true, GamepadButtons.None, 0, 0);
    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void The_game_waits_until_the_button_that_closed_the_menu_is_let_go()
    {
        var back = new FocusHandBack();
        Assert.False(back.Ready(B, Ms(0)));
        Assert.False(back.Ready(B, Ms(300)));
        Assert.False(back.Ready(Free, Ms(310)));
        Assert.True(back.Ready(Free, Ms(350)));
    }

    [Fact]
    public void A_button_down_again_at_once_starts_the_wait_over()
    {
        var back = new FocusHandBack();
        Assert.False(back.Ready(Free, Ms(0)));
        Assert.False(back.Ready(B, Ms(20)));
        Assert.False(back.Ready(Free, Ms(50)));
        Assert.True(back.Ready(Free, Ms(90)));
    }

    [Fact]
    public void A_button_held_on_does_not_keep_the_game_waiting_for_good() =>
        Assert.True(new FocusHandBack().Ready(B, FocusHandBack.AtMost));

    [Fact]
    public void With_no_controller_it_goes_back_almost_at_once()
    {
        var back = new FocusHandBack();
        Assert.False(back.Ready(GamepadState.None, Ms(0)));
        Assert.True(back.Ready(GamepadState.None, Ms(40)));
    }
}
