using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Controls.Keyboard;

/// <summary>
/// The controller-first on-screen keyboard, built from the design system's CouchKey: rows of
/// keys from a KeyboardLayout, moved through with KeyboardNavigator's rules (wrap within a row,
/// leave at the top and bottom) and typed with KeyboardEditor. From anywhere on it: A types the
/// key, B deletes before the caret, X types a space, LT/RT move the caret, Start is Done. The page forwards NavActions with <see cref="HandleAction"/> and
/// physical typing with <see cref="TypeText"/>.
/// </summary>
public sealed class OnScreenKeyboard : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = T.Size.KeyGap };
    private readonly Dictionary<CouchKey, (int Row, int Index)> _where = [];
    private readonly List<List<CouchKey>> _keys = [];
    private readonly KeyboardEditor _editor;
    private readonly KeyboardNavigator _nav;
    private bool _typed; // the last thing done was typing on a real keyboard

    public OnScreenKeyboard(string initial = "", int maxLength = KeyboardEditor.DefaultMaxLength, bool autoCapitalize = false)
    {
        _editor = new KeyboardEditor(initial, maxLength, autoCapitalize);
        _nav = new KeyboardNavigator(_editor.Layout);
        HorizontalAlignment = HorizontalAlignment.Left;
        // A user control clips to its box unless told not to: a focused key at an edge lost its corners.
        ClipToBounds = false;
        Content = _rows;
        Build();
    }

    public string Text => _editor.Text;

    /// <summary>The text before and after the caret (LT/RT move it).</summary>
    public string BeforeCaret => _editor.BeforeCaret;
    public string AfterCaret => _editor.AfterCaret;

    /// <summary>Raised after the text or the caret changed (the text field redraws).</summary>
    public event Action? Edited;

    /// <summary>Raised after every change to the text.</summary>
    public event Action<string>? TextChanged;

    /// <summary>Done was pressed, with the text.</summary>
    public event Action<string>? Done;

    /// <summary>The keyboard's width in design pixels (10 keys and their gaps).</summary>
    public static double DesignWidth => T.Size.KeyWidth(KeyboardLayouts.Letters.Width);

    public bool HasFocus => FocusedKey() is not null;

    /// <summary>The kind of the focused key (Done, Backspace, a letter...), or null with no key focused.</summary>
    public KeyKind? FocusedKind =>
        FocusedKey() is { } key && _where.TryGetValue(key, out var at) ? _editor.Layout.Rows[at.Row][at.Index].Kind : null;

    /// <summary>Puts the focus on a key (the first letter by default).</summary>
    public void FocusKey(int row = 0, int index = 0)
    {
        _nav.MoveTo(row, index);
        _keys[_nav.Row][_nav.Index].Focus(NavigationMethod.Directional);
    }

    /// <summary>The first letter, where the cursor starts.</summary>
    public InputElement StartKey => _keys[0][0];

    /// <summary>For screenshots: shows the focus look on a key without taking focus.</summary>
    public void PreviewFocus(int row, int index) => _keys[row][index].Classes.Add("focus-preview");

    /// <summary>True when the keyboard dealt with the action (a move within it, X, Y).</summary>
    public bool HandleAction(NavAction action)
    {
        _typed = false;
        if (FocusedKey() is not { } key) return false;
        var (row, index) = _where[key];
        if (row != _nav.Row || index != _nav.Index) _nav.MoveTo(row, index); // focus came by touch or from outside
        switch (action)
        {
            // The keyboard's buttons: A types the key,
            // B deletes (and leaves when there is nothing to delete), X is space, LT/RT move
            // the caret, Start is Done. Y is the page's: it closes the keyboard.
            case NavAction.Back:
                if (_editor.Caret == 0) return false;
                Apply(_editor.Erase());
                return true;
            case NavAction.X: Apply(_editor.Space()); return true;
            case NavAction.PageUp: Apply(_editor.MoveCaret(-1)); return true;
            case NavAction.PageDown: Apply(_editor.MoveCaret(1)); return true;
            case NavAction.Menu: Done?.Invoke(_editor.Text); return true;
            case NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right:
                if (_nav.Move(action) != KeyMove.Moved) return false; // off the edge: the page moves on
                _keys[_nav.Row][_nav.Index].Focus(NavigationMethod.Directional);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Typing from a physical keyboard.</summary>
    public void TypeText(string text) { _typed = true; Apply(_editor.Type(text)); }

    public void Erase() { _typed = true; Apply(_editor.Erase()); }

    public void Space() { _typed = true; Apply(_editor.Space()); }

    /// <summary>Enter right after typing on a real keyboard is Done; it used to press the key in focus
    /// and add its letter. After a move on the keys (or with focus elsewhere) false: Enter presses.</summary>
    public bool EnterAfterTyping()
    {
        // Still "typed" after it: a second Enter, with nothing to go to yet, is Done again, never a letter.
        if (!_typed || !HasFocus) return false;
        Done?.Invoke(_editor.Text);
        return true;
    }

    public void Clear() => Apply(_editor.Clear());

    private CouchKey? FocusedKey() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is CouchKey k && _where.ContainsKey(k) ? k : null;

    private void Press(KeyDef def)
    {
        _typed = false;
        var result = _editor.Press(def);
        if (result == KeyResult.Done) { Done?.Invoke(_editor.Text); return; }
        Apply(result);
    }

    private KeyResult Apply(KeyResult result)
    {
        switch (result)
        {
            case KeyResult.TextChanged:
                Relabel(); // shift may have released
                TextChanged?.Invoke(_editor.Text);
                Edited?.Invoke();
                break;
            case KeyResult.CaretMoved:
                Relabel(); // auto-capitals follow the caret
                Edited?.Invoke();
                CouchSounds.Player.Play(Couch.Core.Design.UiSound.Move);
                break;
            case KeyResult.None:
                // A button that changes nothing (space twice, the caret at the end) bumps softly.
                CouchSounds.Player.Play(Couch.Core.Design.UiSound.Bump);
                break;
            case KeyResult.ShiftChanged:
                Relabel();
                break;
            case KeyResult.LayoutChanged:
                bool focused = HasFocus;
                _nav.Switch(_editor.Layout);
                Build();
                if (focused) _keys[_nav.Row][_nav.Index].Focus(NavigationMethod.Directional);
                break;
        }
        return result;
    }

    private void Build()
    {
        _rows.Children.Clear();
        _where.Clear();
        _keys.Clear();
        var layout = _editor.Layout;
        for (int r = 0; r < layout.Rows.Count; r++)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Size.KeyGap };
            var keys = new List<CouchKey>();
            for (int i = 0; i < layout.Rows[r].Count; i++)
            {
                var def = layout.Rows[r][i];
                var key = new CouchKey { Content = Face(def) };
                if (def.Span == 2) key.Classes.Add("wide");
                else if (def.Span > 2) { key.Classes.Add("wide"); key.Width = T.Size.KeyWidth(def.Span); }
                if (def.Kind == KeyKind.Done) key.Classes.Add("action");
                if (def.Kind == KeyKind.Shift && _editor.Shifted) key.Classes.Add("shifted");
                key.Click += (_, _) => Press(def);
                _where[key] = (r, i);
                keys.Add(key);
                line.Children.Add(key);
            }
            _keys.Add(keys);
            _rows.Children.Add(line);
        }
    }

    private void Relabel()
    {
        var layout = _editor.Layout;
        for (int r = 0; r < _keys.Count; r++)
            for (int i = 0; i < _keys[r].Count; i++)
            {
                var def = layout.Rows[r][i];
                if (def.Kind == KeyKind.Character) _keys[r][i].Content = Face(def);
                if (def.Kind == KeyKind.Shift) _keys[r][i].Classes.Set("shifted", _editor.Shifted);
            }
    }

    private object Face(KeyDef def) => def.Icon is { } icon
        ? new PathIcon { Data = ScreenCanvas.Resource<Geometry>(icon), Width = T.Size.IconSize, Height = T.Size.IconSize }
        : _editor.LabelOf(def);
}
