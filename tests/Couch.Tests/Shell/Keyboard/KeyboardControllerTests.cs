using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;
using Couch.Tests.Shell.Ui;

namespace Couch.Tests.Shell.Keyboard;

/// <summary>Full controller typing: A types, B deletes, X is space, LT/RT move the caret, Start is Done, Y closes.</summary>
public class KeyboardControllerTests
{
    [Fact]
    public void The_caret_moves_with_LT_and_RT_and_typing_and_deleting_happen_there()
    {
        var e = new KeyboardEditor("halo");
        Assert.Equal(4, e.Caret);
        Assert.Equal(KeyResult.None, e.MoveCaret(1)); // already at the end
        Assert.Equal(KeyResult.CaretMoved, e.MoveCaret(-1));
        Assert.Equal(KeyResult.CaretMoved, e.MoveCaret(-1));
        Assert.Equal(("ha", "lo"), (e.BeforeCaret, e.AfterCaret));
        e.Type("l");
        Assert.Equal("hallo", e.Text);
        Assert.Equal(3, e.Caret);
        e.Erase();
        e.Erase();
        Assert.Equal("hlo", e.Text);
        Assert.Equal(1, e.Caret);
        Assert.Equal(KeyResult.CaretMoved, e.MoveCaret(-1));
        Assert.Equal(KeyResult.None, e.Erase()); // nothing before the caret
        Assert.Equal(KeyResult.None, e.Space()); // never a leading space
    }

    [Fact]
    public void The_caret_steps_over_a_whole_character_never_half_of_one()
    {
        var e = new KeyboardEditor("ét"); // e + combining acute, then t
        e.MoveCaret(-1);
        e.MoveCaret(-1);
        Assert.Equal(0, e.Caret);
        e.MoveCaret(1);
        Assert.Equal("é", e.BeforeCaret);
    }

    [Fact]
    public void Space_in_the_middle_never_makes_two_spaces()
    {
        var e = new KeyboardEditor("ab cd");
        e.MoveCaret(-2); // before the c, after the space
        Assert.Equal(KeyResult.None, e.Space());
        e.MoveCaret(-1); // before the space
        Assert.Equal(KeyResult.None, e.Space());
    }

    [Fact]
    public void LB_and_RB_do_not_throw_away_what_is_being_typed() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new Avalonia.Controls.Border(), "home");
        var page = new KeyboardPage("Name", "a long value", goBack: () => ui.Frame.GoBack());
        ui.Frame.Push(page);
        Headless.Settle();
        ui.Press(NavAction.PreviousTab);
        ui.Press(NavAction.NextTab);
        Headless.Settle();
        Assert.Same(page, ui.Frame.CurrentPage);
        Assert.False(page.Result.IsCompleted);
    });

    [Fact]
    public void The_keyboard_page_takes_the_controller_buttons() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new Avalonia.Controls.Border(), "home");
        string? answer = "unset";
        var page = new KeyboardPage("Name", "ab", goBack: () => ui.Frame.GoBack());
        _ = page.Result.ContinueWith(t => answer = t.Result, TaskScheduler.FromCurrentSynchronizationContext());
        ui.Frame.Push(page);
        Headless.Settle();
        page.Keyboard.FocusKey();
        Headless.Settle();

        ui.Press(NavAction.Activate);           // A types the focused key (q)
        Assert.Equal("abq", page.Keyboard.Text);
        ui.Press(NavAction.X);                  // X: space
        Assert.Equal("abq ", page.Keyboard.Text);
        ui.Press(NavAction.Back);               // B: delete
        Assert.Equal("abq", page.Keyboard.Text);
        ui.Press(NavAction.PageUp);             // LT: caret left
        ui.Press(NavAction.Back);
        Assert.Equal("aq", page.Keyboard.Text);
        Assert.Equal(("a", "q"), (page.Keyboard.BeforeCaret, page.Keyboard.AfterCaret));
        Assert.Equal(
            [new(HintButton.A, "Type"), new(HintButton.B, "Delete"), new(HintButton.X, "Space"), new(HintButton.Menu, "Done")],
            ui.Hints);
        ui.Press(NavAction.Menu);               // Start: Done, with the text
        Headless.Settle();
        Assert.Equal("aq", answer);
        Assert.Equal(1, ui.Frame.Pages.Count);
    });

    [Fact]
    public void Enter_after_typing_on_a_real_keyboard_is_Done_not_the_key_in_focus() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new Avalonia.Controls.Border(), "home");
        var page = new KeyboardPage("Name", "", goBack: () => ui.Frame.GoBack());
        ui.Frame.Push(page);
        Headless.Settle();
        page.Keyboard.FocusKey();
        Headless.Settle();

        Assert.False(page.HandleKey(Avalonia.Input.Key.Enter)); // nothing typed: Enter presses the key in focus
        page.TypeText("Noor");
        ui.Press(NavAction.Right);
        Assert.False(page.HandleKey(Avalonia.Input.Key.Enter)); // moved to a key since: that key
        page.TypeText("a");
        Assert.True(page.HandleKey(Avalonia.Input.Key.Enter));
        Headless.Settle();
        Assert.True(page.Result.IsCompletedSuccessfully);
        Assert.Equal("Noora", page.Result.Result);
        Assert.Equal(1, ui.Frame.Pages.Count);
    });

    [Fact]
    public void Y_never_closes_the_keyboard_and_B_leaves_once_the_text_is_empty() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        ui.Show(new Avalonia.Controls.Border(), "home");
        var page = new KeyboardPage("Name", "", goBack: () => ui.Frame.GoBack());
        ui.Frame.Push(page);
        Headless.Settle();
        page.Keyboard.FocusKey();
        Headless.Settle();
        ui.Press(NavAction.Y);                 // Y is Search on every page, never "close"
        Assert.Same(page, ui.Frame.CurrentPage);
        Assert.False(page.Result.IsCompleted);
        Assert.DoesNotContain(ui.Hints, h => h.Button == HintButton.Y);

        Assert.True(ui.Press(NavAction.Back)); // nothing to delete: B goes back
        Assert.Equal(1, ui.Frame.Pages.Count);
    });
}
