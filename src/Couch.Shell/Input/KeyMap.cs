using Avalonia.Input;

namespace Couch.Shell.Input;

/// <summary>
/// Keyboard keys mapped to the same NavActions as the controller, so the shell can be driven
/// from the desk while developing (and by a keyboard on the couch). Holding a key repeats
/// through Windows' own key repeat.
/// </summary>
public static class KeyMap
{
    public static NavAction? Map(Key key) => key switch
    {
        Key.Up => NavAction.Up,
        Key.Down => NavAction.Down,
        Key.Left => NavAction.Left,
        Key.Right => NavAction.Right,
        Key.Enter or Key.Space => NavAction.Activate,
        Key.Escape or Key.Back or Key.BrowserBack => NavAction.Back,
        Key.Apps => NavAction.Menu,          // the context-menu key, as Start
        Key.BrowserHome => NavAction.Guide,   // placeholder
        Key.PageUp => NavAction.PageUp,       // LT
        Key.PageDown => NavAction.PageDown,   // RT
        Key.BrowserSearch => NavAction.Y,     // Search
        // A keyboard on the couch had no X and no quick menu. Function keys,
        // never letters: a letter on the search page would be typed and acted on both.
        Key.F2 => NavAction.X,                // X: options for the focused item
        Key.F3 => NavAction.View,             // View: the quick menu
        Key.F1 => NavAction.Menu,             // Start: many keyboards have no context-menu key
        Key.Tab => NavAction.NextTab,         // RB; unmapped, Avalonia's own Tab order took the focus anywhere
        _ => null,
    };

    /// <summary>The key with what is held: Shift+Tab is LB; any other held key means the press is not ours.</summary>
    public static NavAction? Map(Key key, KeyModifiers held) => (key, held) switch
    {
        (_, KeyModifiers.None) => Map(key),
        (Key.Tab, KeyModifiers.Shift) => NavAction.PreviousTab,
        _ => null,
    };
}
