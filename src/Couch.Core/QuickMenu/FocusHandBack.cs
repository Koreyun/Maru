using Couch.Core.Input;

namespace Couch.Core.QuickMenu;

/// <summary>
/// When the closed quick menu gives the focus back: once the button that closed it is let go. Given back
/// at once, the game or the app saw that button still held and took it as a press of its own.
/// </summary>
public sealed class FocusHandBack
{
    /// <summary>A button held longer than this (or a stuck one) no longer keeps the game waiting.</summary>
    public static readonly TimeSpan AtMost = TimeSpan.FromSeconds(2);

    /// <summary>Nothing held for this long: let go, not between two readings of a bouncing button.</summary>
    public static readonly TimeSpan LetGoFor = TimeSpan.FromMilliseconds(40);

    private TimeSpan? _free;

    /// <summary>One look at the controller, this long after the menu closed: true when the focus may go back.</summary>
    public bool Ready(GamepadState pad, TimeSpan since)
    {
        if (since >= AtMost) return true;
        if (pad.Connected && pad.Buttons != GamepadButtons.None) { _free = null; return false; }
        _free ??= since;
        return since - _free >= LetGoFor;
    }
}
