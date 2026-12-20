using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Couch.Shell.Controls.Keyboard;

/// <summary>What a key press did.</summary>
public enum KeyResult
{
    None,
    TextChanged,
    LayoutChanged,
    ShiftChanged,
    Done,
    /// <summary>The caret moved (LT/RT); the text is the same.</summary>
    CaretMoved,
}

/// <summary>
/// The text being typed and what each key does to it. Pure, shared by the on-screen keyboard
/// and a physical keyboard. Rules:
/// - Shift capitalises the next letter only. With AutoCapitalize the first letter of the text
///   (and of each sentence) starts shifted.
/// - Space never starts the text and never doubles (the controller makes double presses easy).
/// - Delete removes one whole character (an accented letter or emoji counts as one).
/// - Typing stops at MaxLength characters; a longer text it was given stays whole.
/// The controller's X and Y are delete and space from anywhere on the keyboard.
/// </summary>
public sealed class KeyboardEditor
{
    public const int DefaultMaxLength = 64;

    private readonly StringBuilder _text = new();

    /// <summary>Where typing goes, in UTF-16 units, always on a character boundary. At the end unless LT/RT moved it.</summary>
    private int _caret;

    public KeyboardEditor(string initial = "", int maxLength = DefaultMaxLength, bool autoCapitalize = false)
    {
        MaxLength = Math.Max(1, maxLength);
        AutoCapitalize = autoCapitalize;
        Layout = KeyboardLayouts.Letters;
        // As it is, whatever its length or spacing: through Type, a long value (a command, a path, a
        // game's name) was cut to MaxLength, and Done then saved the cut one.
        _text.Append(string.Concat(initial.Where(c => !char.IsControl(c))));
        _caret = _text.Length;
        UpdateAutoShift();
    }

    public int MaxLength { get; }
    public bool AutoCapitalize { get; }
    public string Text => _text.ToString();

    /// <summary>The caret, in characters as a person counts them (0 = before the first).</summary>
    public int Caret => new StringInfo(Text[.._caret]).LengthInTextElements;

    /// <summary>The text before and after the caret (the text field draws the caret between them).</summary>
    public string BeforeCaret => Text[.._caret];
    public string AfterCaret => Text[_caret..];

    /// <summary>Length in characters as a person counts them (an accented letter or emoji is one).</summary>
    public int Length => new StringInfo(Text).LengthInTextElements;
    public KeyboardLayout Layout { get; private set; }
    public bool Shifted { get; private set; }

    /// <summary>The label a key shows now (letters follow shift).</summary>
    public string LabelOf(KeyDef key) =>
        key.Kind == KeyKind.Character && Shifted ? key.Label.ToUpper(CultureInfo.CurrentCulture) : key.Label;

    public KeyResult Press(KeyDef key)
    {
        switch (key.Kind)
        {
            case KeyKind.Character:
                string c = Shifted ? key.Text.ToUpper(CultureInfo.CurrentCulture) : key.Text;
                if (!Append(c)) return KeyResult.None;
                Shifted = false;
                UpdateAutoShift();
                return KeyResult.TextChanged;
            case KeyKind.Space: return Space();
            case KeyKind.Backspace: return Erase();
            case KeyKind.Done: return KeyResult.Done;
            case KeyKind.Shift:
                Shifted = !Shifted;
                return KeyResult.ShiftChanged;
            case KeyKind.Layout when key.Target is { } target:
                Layout = KeyboardLayouts.Get(target);
                return KeyResult.LayoutChanged;
            default:
                return KeyResult.None;
        }
    }

    /// <summary>X on the controller, the space key, or the space bar. Never two spaces in a row, never a leading one.</summary>
    public KeyResult Space()
    {
        if (_caret == 0 || _text[_caret - 1] == ' ' || (_caret < _text.Length && _text[_caret] == ' ') || Length >= MaxLength) return KeyResult.None;
        _text.Insert(_caret, ' ');
        _caret++;
        UpdateAutoShift();
        return KeyResult.TextChanged;
    }

    /// <summary>B on the controller, the delete key, or Backspace: the character before the caret.</summary>
    public KeyResult Erase()
    {
        if (_caret == 0) return KeyResult.None;
        int start = Boundaries().Last(b => b < _caret);
        _text.Remove(start, _caret - start);
        _caret = start;
        UpdateAutoShift();
        return KeyResult.TextChanged;
    }

    /// <summary>Clears everything (a long press on delete, or a new search).</summary>
    public KeyResult Clear()
    {
        if (_text.Length == 0) return KeyResult.None;
        _text.Clear();
        _caret = 0;
        UpdateAutoShift();
        return KeyResult.TextChanged;
    }

    /// <summary>LT (-1) and RT (+1): the caret one character left or right. None at either end.</summary>
    public KeyResult MoveCaret(int by)
    {
        var bounds = Boundaries();
        int at = bounds.IndexOf(_caret);
        int to = Math.Clamp(at + by, 0, bounds.Count - 1);
        if (to == at) return KeyResult.None;
        _caret = bounds[to];
        UpdateAutoShift();
        return KeyResult.CaretMoved;
    }

    /// <summary>Every place the caret can be: the start of each character, and the end.</summary>
    private List<int> Boundaries()
    {
        var list = new List<int>(StringInfo.ParseCombiningCharacters(_text.ToString()));
        list.Add(_text.Length);
        return list;
    }

    /// <summary>Text from a physical keyboard: control characters are dropped, spaces follow the space rule.</summary>
    public KeyResult Type(string? text)
    {
        if (string.IsNullOrEmpty(text)) return KeyResult.None;
        bool changed = false;
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            string element = e.GetTextElement();
            if (element.All(char.IsControl)) continue;
            if (element.All(char.IsWhiteSpace)) changed |= Space() == KeyResult.TextChanged;
            else if (Append(element)) changed = true;
            else break;
        }
        if (!changed) return KeyResult.None;
        Shifted = false;
        UpdateAutoShift();
        return KeyResult.TextChanged;
    }

    private bool Append(string element)
    {
        if (Length >= MaxLength) return false;
        _text.Insert(_caret, element);
        _caret += element.Length;
        return true;
    }

    private void UpdateAutoShift()
    {
        if (!AutoCapitalize) return;
        string before = BeforeCaret;
        string t = before.TrimEnd();
        Shifted = t.Length == 0 || (t[^1] is '.' or '!' or '?' && before.EndsWith(' '));
    }
}
