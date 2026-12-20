using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Controls.Keyboard;

/// <summary>
/// A page that asks for some text with the on-screen keyboard (a name, a folder, a TV address)
/// and returns it through <see cref="Result"/>.
/// Done returns the text; B returns null and leaves the caller's value as it was.
/// A physical keyboard types into it too.
/// </summary>
public sealed class KeyboardPage : UserControl, INavActionHandler, ITextInputTarget, IButtonHints
{
    private readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CouchTextField _field;
    private readonly Func<bool>? _goBack;

    public KeyboardPage(string title, string initial = "", string? placeholder = null, bool autoCapitalize = true,
        int maxLength = KeyboardEditor.DefaultMaxLength, Func<bool>? goBack = null)
    {
        _goBack = goBack;
        Keyboard = new OnScreenKeyboard(initial, maxLength, autoCapitalize);
        _field = new CouchTextField
        {
            Text = Keyboard.Text,
            Placeholder = placeholder,
            Width = OnScreenKeyboard.DesignWidth,
        };
        Keyboard.Edited += () => KeyboardHints.Show(_field, Keyboard, placeholder);
        Keyboard.Done += t =>
        {
            _result.TrySetResult(t);
            _goBack?.Invoke();
        };
        var heading = new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Width = OnScreenKeyboard.DesignWidth };
        heading.Classes.Add("title");
        var column = new StackPanel
        {
            Spacing = T.Space.L,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { heading, _field, Keyboard },
        };
        Content = ScreenCanvas.Wrap(column);
        // B (or Escape) pops the page: that is "cancelled" unless Done already answered.
        DetachedFromVisualTree += (_, _) => _result.TrySetResult(null);
    }

    public OnScreenKeyboard Keyboard { get; }

    public Task<string?> Result => _result.Task;

    public bool HandleAction(NavAction action)
    {
        if (Keyboard.HandleAction(action)) return true;
        // Y is Search on every page; here it does nothing (B leaves once the text is empty).
        return false;
    }

    public System.Collections.Generic.IReadOnlyList<ButtonHint>? Hints(InputElement? focused) => KeyboardHints.For(Keyboard);

    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Back: Keyboard.Erase(); return true;
            case Key.Space: Keyboard.Space(); return true;
            case Key.Enter: return Keyboard.EnterAfterTyping();
            default: return false;
        }
    }

    public void TypeText(string text) => Keyboard.TypeText(text);
}

/// <summary>What the controller does on the keyboard, the same on every page that has one.</summary>
public static class KeyboardHints
{
    /// <summary>The hint bar while a key is focused.</summary>
    /// <remarks>
    /// A names the focused key (Delete on the delete key, Done on Done, as the PIN pad says
    /// Delete on its own); B says Delete only while it deletes: with the caret at the start (LT)
    /// B leaves, though there is text after it.
    /// </remarks>
    public static System.Collections.Generic.IReadOnlyList<ButtonHint>? For(OnScreenKeyboard keyboard) => keyboard.HasFocus
        ?
        [
            new(HintButton.A, ActivateWord(keyboard.FocusedKind)), new(HintButton.B, keyboard.BeforeCaret.Length > 0 ? "Delete" : "Back"),
            new(HintButton.X, "Space"), new(HintButton.Menu, "Done"),
        ]
        : null;

    /// <summary>What A does on a key: "Type" a letter, "Delete", "Space", "Done"; "Select" for Shift and the layout keys.</summary>
    public static string ActivateWord(KeyKind? kind) => kind switch
    {
        KeyKind.Backspace => "Delete",
        KeyKind.Space => "Space",
        KeyKind.Done => "Done",
        KeyKind.Shift or KeyKind.Layout => "Select",
        _ => "Type",
    };

    /// <summary>The field shows the text with the caret where it is (LT/RT move it); the placeholder only when it is empty.</summary>
    public static void Show(CouchTextField field, OnScreenKeyboard keyboard, string? placeholder)
    {
        field.Text = keyboard.BeforeCaret;
        field.AfterCaret = keyboard.AfterCaret;
        field.Placeholder = keyboard.Text.Length == 0 ? placeholder : null;
    }
}
