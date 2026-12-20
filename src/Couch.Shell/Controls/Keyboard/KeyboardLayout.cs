using System;
using System.Collections.Generic;
using System.Linq;

namespace Couch.Shell.Controls.Keyboard;

public enum KeyKind
{
    /// <summary>Types its text (a letter, digit or symbol).</summary>
    Character,
    Space,
    Backspace,
    /// <summary>Finished: hands the text to the caller.</summary>
    Done,
    /// <summary>The next letter is a capital (one shot).</summary>
    Shift,
    /// <summary>Switches to another layout (letters, numbers and symbols).</summary>
    Layout,
}

/// <summary>
/// One key. Span is its width in key units (a letter is 1, the wide keys 2, space 4); every row
/// of a layout adds up to the same width, so the rows line up as a grid. Icon names an icon from
/// Design/Icons.axaml shown instead of the label (the label is still what the key is called).
/// </summary>
public sealed record KeyDef(KeyKind Kind, string Label, string Text = "", int Span = 1, string? Icon = null, string? Target = null)
{
    public static KeyDef Char(string c) => new(KeyKind.Character, c, c);
    public static KeyDef SpaceKey() => new(KeyKind.Space, "space", " ", 4);
    public static KeyDef BackspaceKey() => new(KeyKind.Backspace, "delete", Span: 2, Icon: "IconBackspace");
    public static KeyDef DoneKey() => new(KeyKind.Done, "Done", Span: 2);
    public static KeyDef ShiftKey() => new(KeyKind.Shift, "shift", Icon: "IconShift");
    public static KeyDef LayoutKey(string label, string target) => new(KeyKind.Layout, label, Span: 2, Target: target);

    public override string ToString() => Label;
}

/// <summary>A keyboard layout: rows of keys, top to bottom.</summary>
public sealed class KeyboardLayout
{
    public KeyboardLayout(string name, IReadOnlyList<IReadOnlyList<KeyDef>> rows)
    {
        Name = name;
        Rows = rows;
        Width = rows.Count == 0 ? 0 : rows.Max(r => r.Sum(k => k.Span));
    }

    public string Name { get; }
    public IReadOnlyList<IReadOnlyList<KeyDef>> Rows { get; }

    /// <summary>The widest row, in key units.</summary>
    public int Width { get; }

    /// <summary>Where a key starts in its row, in key units.</summary>
    public int StartOf(int row, int index)
    {
        int x = 0;
        for (int i = 0; i < index; i++) x += Rows[row][i].Span;
        return x;
    }

    /// <summary>The middle of a key, in key units.</summary>
    public double CenterOf(int row, int index) => StartOf(row, index) + Rows[row][index].Span / 2.0;

    /// <summary>The key in a row that covers x (key units); the nearest end when x is outside the row.</summary>
    public int IndexAt(int row, double x)
    {
        var keys = Rows[row];
        double start = 0;
        for (int i = 0; i < keys.Count; i++)
        {
            double end = start + keys[i].Span;
            if (x < end) return i;
            start = end;
        }
        return keys.Count - 1;
    }
}

/// <summary>
/// The two layouts: letters (QWERTY, as on the design system's gallery page) and numbers with
/// symbols. Every row is 10 key units wide. The bottom row is the same on both: layout switch,
/// space, delete, Done, so those keys are always in the same place.
/// </summary>
public static class KeyboardLayouts
{
    public const string LettersName = "letters";
    public const string SymbolsName = "symbols";

    private static IReadOnlyList<KeyDef> Chars(string chars) => [.. chars.Select(c => KeyDef.Char(c.ToString()))];

    private static IReadOnlyList<KeyDef> BottomRow(string switchLabel, string target) =>
        [KeyDef.LayoutKey(switchLabel, target), KeyDef.SpaceKey(), KeyDef.BackspaceKey(), KeyDef.DoneKey()];

    public static readonly KeyboardLayout Letters = new(LettersName,
    [
        Chars("qwertyuiop"),
        Chars("asdfghjkl'"),
        [KeyDef.ShiftKey(), .. Chars("zxcvbnm,.")],
        BottomRow("123", SymbolsName),
    ]);

    public static readonly KeyboardLayout Symbols = new(SymbolsName,
    [
        Chars("1234567890"),
        Chars("-/:;()&@!?"),
        Chars(".,'\"+=*%#_"),
        BottomRow("abc", LettersName),
    ]);

    public static readonly IReadOnlyList<KeyboardLayout> All = [Letters, Symbols];

    public static KeyboardLayout Get(string name) =>
        All.FirstOrDefault(l => l.Name == name) ?? throw new ArgumentException($"no keyboard layout called {name}", nameof(name));
}
