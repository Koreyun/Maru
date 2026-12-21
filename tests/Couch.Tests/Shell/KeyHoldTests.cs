using Avalonia.Controls;
using Avalonia.Input;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell;

/// <summary>A keyboard repeats a key held down; only moves may repeat (as on the controller), never a press.</summary>
public class KeyHoldTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void A_key_held_down_is_one_press_until_it_is_let_go()
    {
        var hold = new KeyHold();
        Assert.False(hold.IsRepeat(Key.Enter, Ms(0)));
        Assert.True(hold.IsRepeat(Key.Enter, Ms(500)));  // Windows' first repeat
        Assert.True(hold.IsRepeat(Key.Enter, Ms(533)));
        Assert.True(hold.IsRepeat(Key.Enter, Ms(1600))); // slow frames between
        hold.Up(Key.Enter);
        Assert.False(hold.IsRepeat(Key.Enter, Ms(1650)));
    }

    [Fact]
    public void Each_key_has_its_own_hold()
    {
        var hold = new KeyHold();
        Assert.False(hold.IsRepeat(Key.Enter, Ms(0)));
        Assert.False(hold.IsRepeat(Key.Escape, Ms(50)));
        hold.Up(Key.Enter);
        Assert.True(hold.IsRepeat(Key.Escape, Ms(600)));
    }

    [Fact]
    public void A_key_let_go_in_another_window_is_a_new_press_later()
    {
        var hold = new KeyHold();
        Assert.False(hold.IsRepeat(Key.Enter, Ms(0))); // started a game, which got the key's release
        Assert.False(hold.IsRepeat(Key.Enter, Ms(60_000)));
    }

    [Theory]
    [InlineData(NavAction.Activate, false, false)]
    [InlineData(NavAction.Back, false, false)]
    [InlineData(NavAction.View, false, false)]
    [InlineData(NavAction.NextTab, false, false)]
    [InlineData(NavAction.NextTab, true, true)]
    [InlineData(NavAction.Down, false, true)]
    [InlineData(NavAction.PageDown, false, true)]
    public void Only_moves_repeat_while_held(NavAction action, bool shouldersRepeat, bool acts) =>
        Assert.Equal(acts, KeyHold.MayRepeat(action, shouldersRepeat));

    private sealed class TextPage : Button, ITextInputTarget
    {
        public bool HandleKey(Key key) => true;
        public void TypeText(string text) { }
    }

    [Fact]
    public void Keys_never_reach_the_search_behind_an_open_menu() => Headless.Run(() =>
    {
        var frame = new NavigationFrame();
        var window = Headless.Show(frame, 1920, 1080);
        try
        {
            var page = new TextPage { Content = "search" };
            frame.Push(page);
            Headless.Settle();
            Assert.Same(page, frame.TextTarget);
            frame.OpenOverlay(new Button { Content = "menu" });
            Assert.Null(frame.TextTarget);
            frame.CloseOverlay();
            Assert.Same(page, frame.TextTarget);
        }
        finally { window.Close(); }
    });
}
