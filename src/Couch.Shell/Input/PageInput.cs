using Avalonia.Input;

namespace Couch.Shell.Input;

/// <summary>
/// The one way a page takes presses before the normal rule (move focus, press, back) runs:
/// the video player (the D-pad seeks), the on-screen keyboard (wraps within a row, X and Y),
/// search, settings (a focused stepper owns Left and Right), the show page (Y marks watched).
/// <see cref="InputRouter"/> offers each action to the page on top once, through
/// <see cref="INavigationSurface.OfferToPage"/>; return false to let the normal rule run.
/// A page may pass the action on to its focused control the same way.
/// </summary>
public interface INavActionHandler
{
    bool HandleAction(NavAction action);
}

/// <summary>A page that takes typing from a physical keyboard (search).</summary>
public interface ITextInputTarget
{
    /// <summary>Keys that edit rather than navigate (Backspace, Space). True when the page took it.</summary>
    bool HandleKey(Key key);

    /// <summary>Typed text (letters, digits, symbols, space).</summary>
    void TypeText(string text);
}
