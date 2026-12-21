using Couch.Shell.Controls.Keyboard;
using Couch.Shell.Input;

namespace Couch.Tests.Shell.Keyboard;

public class KeyboardLayoutTests
{
    [Fact]
    public void Every_row_of_every_layout_is_the_same_width()
    {
        foreach (var layout in KeyboardLayouts.All)
        {
            Assert.Equal(10, layout.Width);
            Assert.All(layout.Rows, row => Assert.Equal(10, row.Sum(k => k.Span)));
        }
    }

    [Fact]
    public void Both_layouts_share_the_bottom_row_and_can_reach_each_other()
    {
        foreach (var layout in KeyboardLayouts.All)
        {
            var bottom = layout.Rows[^1];
            Assert.Equal([KeyKind.Layout, KeyKind.Space, KeyKind.Backspace, KeyKind.Done], bottom.Select(k => k.Kind));
            var target = KeyboardLayouts.Get(bottom[0].Target!);
            Assert.NotEqual(layout.Name, target.Name);
        }
        Assert.Throws<ArgumentException>(() => KeyboardLayouts.Get("klingon"));
    }

    [Fact]
    public void All_letters_and_digits_are_on_the_keyboard()
    {
        string all = string.Concat(KeyboardLayouts.All.SelectMany(l => l.Rows).SelectMany(r => r).Where(k => k.Kind == KeyKind.Character).Select(k => k.Text));
        foreach (char c in "abcdefghijklmnopqrstuvwxyz0123456789") Assert.Contains(c, all);
    }

    [Fact]
    public void IndexAt_finds_the_key_under_a_column()
    {
        var l = KeyboardLayouts.Letters;
        Assert.Equal(0, l.IndexAt(3, 0.5));  // 123
        Assert.Equal(1, l.IndexAt(3, 2.5));  // space covers 2..6
        Assert.Equal(1, l.IndexAt(3, 5.9));
        Assert.Equal(2, l.IndexAt(3, 6.0));  // delete
        Assert.Equal(3, l.IndexAt(3, 99));   // past the end: the last key
        Assert.Equal(7.0, l.CenterOf(3, 2));
    }
}

public class KeyboardNavigatorTests
{
    private static KeyboardNavigator At(int row, int index)
    {
        var n = new KeyboardNavigator(KeyboardLayouts.Letters);
        n.MoveTo(row, index);
        return n;
    }

    [Fact]
    public void Left_and_right_wrap_within_the_row()
    {
        var n = At(0, 9); // p
        Assert.Equal(KeyMove.Moved, n.Move(NavAction.Right));
        Assert.Equal("q", n.Current.Label);
        Assert.Equal(KeyMove.Moved, n.Move(NavAction.Left));
        Assert.Equal("p", n.Current.Label);
        var bottom = At(3, 0); // 123
        bottom.Move(NavAction.Left);
        Assert.Equal(KeyKind.Done, bottom.Current.Kind);
    }

    [Fact]
    public void Up_from_the_top_and_down_from_the_bottom_leave_the_keyboard()
    {
        var top = At(0, 3);
        Assert.Equal(KeyMove.Leave, top.Move(NavAction.Up));
        Assert.Equal((0, 3), (top.Row, top.Index)); // stays put
        var bottom = At(3, 1);
        Assert.Equal(KeyMove.Leave, bottom.Move(NavAction.Down));
        Assert.Equal((3, 1), (bottom.Row, bottom.Index));
    }

    [Fact]
    public void Down_and_up_keep_the_column_across_wide_keys()
    {
        var n = At(0, 2); // e, column 2.5
        n.Move(NavAction.Down); Assert.Equal("d", n.Current.Label);
        n.Move(NavAction.Down); Assert.Equal("x", n.Current.Label);  // shift z x: x covers 2..3
        n.Move(NavAction.Down); Assert.Equal(KeyKind.Space, n.Current.Kind);
        n.Move(NavAction.Up); Assert.Equal("x", n.Current.Label);
        n.Move(NavAction.Up); n.Move(NavAction.Up);
        Assert.Equal("e", n.Current.Label);
    }

    [Fact]
    public void A_sideways_move_sets_a_new_column()
    {
        var n = At(0, 2); // e
        n.Move(NavAction.Down);   // d
        n.Move(NavAction.Right);  // f, column 3.5
        n.Move(NavAction.Up);
        Assert.Equal("r", n.Current.Label);
    }

    [Fact]
    public void Entering_from_above_or_below_lands_on_the_key_under_that_spot()
    {
        var n = new KeyboardNavigator(KeyboardLayouts.Letters);
        n.Enter(fromAbove: true, 7.2);
        Assert.Equal("i", n.Current.Label);    // q w e r t y u i: i covers 7..8
        n.Enter(fromAbove: false, 7.2);
        Assert.Equal(KeyKind.Backspace, n.Current.Kind);
        n.Move(NavAction.Up);
        Assert.Equal("m", n.Current.Label);    // shift z x c v b n m: m covers 7..8
    }

    [Fact]
    public void Switching_layout_keeps_the_cursor_in_place()
    {
        var n = At(0, 4); // t
        n.Switch(KeyboardLayouts.Symbols);
        Assert.Equal("5", n.Current.Label);
        var bottom = At(3, 0);
        bottom.Switch(KeyboardLayouts.Symbols);
        Assert.Equal(KeyKind.Layout, bottom.Current.Kind);
        Assert.Equal("abc", bottom.Current.Label);
    }

    [Fact]
    public void Activate_and_back_are_not_moves()
    {
        Assert.Equal(KeyMove.None, At(0, 0).Move(NavAction.Activate));
        Assert.Equal(KeyMove.None, At(0, 0).Move(NavAction.Back));
    }
}

public class KeyboardEditorTests
{
    private static KeyDef Key(string c) => KeyDef.Char(c);

    [Fact]
    public void Typing_deleting_and_spacing()
    {
        var e = new KeyboardEditor();
        Assert.Equal(KeyResult.TextChanged, e.Press(Key("h")));
        e.Press(Key("i"));
        Assert.Equal(KeyResult.TextChanged, e.Press(KeyDef.SpaceKey()));
        e.Press(Key("x"));
        Assert.Equal("hi x", e.Text);
        Assert.Equal(KeyResult.TextChanged, e.Press(KeyDef.BackspaceKey()));
        Assert.Equal("hi ", e.Text);
        Assert.Equal(KeyResult.Done, e.Press(KeyDef.DoneKey()));
    }


    [Fact]
    public void Space_never_starts_the_text_or_doubles()
    {
        var e = new KeyboardEditor();
        Assert.Equal(KeyResult.None, e.Space());
        e.Press(Key("a"));
        e.Space();
        Assert.Equal(KeyResult.None, e.Space());
        Assert.Equal("a ", e.Text);
    }

    [Fact]
    public void Erase_on_empty_does_nothing_and_removes_whole_characters()
    {
        var e = new KeyboardEditor();
        Assert.Equal(KeyResult.None, e.Erase());
        e.Type("Pokémon");
        e.Type("é"); // e + combining acute: one character
        Assert.Equal(KeyResult.TextChanged, e.Erase());
        Assert.Equal("Pokémon", e.Text);
        Assert.Equal(7, e.Length);
        e.Clear();
        Assert.Equal("", e.Text);
    }

    [Fact]
    public void Shift_capitalises_one_letter()
    {
        var e = new KeyboardEditor();
        Assert.Equal(KeyResult.ShiftChanged, e.Press(KeyDef.ShiftKey()));
        Assert.Equal("A", e.LabelOf(Key("a")));
        e.Press(Key("a"));
        e.Press(Key("b"));
        Assert.Equal("Ab", e.Text);
        Assert.Equal("a", e.LabelOf(Key("a")));
        Assert.Equal("delete", e.LabelOf(KeyDef.BackspaceKey()));
    }

    [Fact]
    public void AutoCapitalize_shifts_the_first_letter_and_after_a_sentence()
    {
        var e = new KeyboardEditor(autoCapitalize: true);
        Assert.True(e.Shifted);
        e.Press(Key("n"));
        Assert.False(e.Shifted);
        e.Type("oah.");
        e.Space();
        Assert.True(e.Shifted);
        e.Press(Key("h"));
        Assert.Equal("Noah. H", e.Text);
        e.Clear();
        Assert.True(e.Shifted);
    }

    [Fact]
    public void Layout_keys_switch_the_layout()
    {
        var e = new KeyboardEditor();
        Assert.Equal(KeyResult.LayoutChanged, e.Press(KeyboardLayouts.Letters.Rows[^1][0]));
        Assert.Equal(KeyboardLayouts.SymbolsName, e.Layout.Name);
        e.Press(KeyboardLayouts.Symbols.Rows[^1][0]);
        Assert.Equal(KeyboardLayouts.LettersName, e.Layout.Name);
    }

    [Fact]
    public void Text_stops_at_the_maximum_length()
    {
        var e = new KeyboardEditor(maxLength: 3);
        e.Type("abcdef");
        Assert.Equal("abc", e.Text);
        Assert.Equal(KeyResult.None, e.Press(Key("x")));
        Assert.Equal(KeyResult.None, e.Space());
    }

    [Fact]
    public void A_physical_keyboard_types_text_without_control_characters()
    {
        var e = new KeyboardEditor("half");
        Assert.Equal(KeyResult.TextChanged, e.Type(" life\t"));
        Assert.Equal("half life", e.Text);
        Assert.Equal(KeyResult.None, e.Type("\b"));
        Assert.Equal(KeyResult.None, e.Type(""));
    }
}
