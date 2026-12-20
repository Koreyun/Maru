using System;
using System.Collections.Generic;
using Avalonia.Input;

namespace Couch.Shell.Input;

/// <summary>
/// Tells a key's press from the repeats Windows sends while it is held down. On the controller only
/// moves repeat (<see cref="NavActions.Repeats"/>); a keyboard repeated everything: Enter held a moment
/// too long opened a game and pressed what came up next, Escape went back page after page, and F3
/// opened and closed the quick menu.
/// </summary>
public sealed class KeyHold
{
    /// <summary>Windows' longest wait before the first repeat is 1 s; a key heard longer ago was let go elsewhere (a game got its release).</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(1200);

    /// <summary>One for the shell's windows: a key pressed in one may still be held as the other opens.</summary>
    public static KeyHold Shared { get; } = new();

    private readonly Dictionary<Key, TimeSpan> _down = [];

    /// <summary>A key down, now: true when it was already down.</summary>
    public bool IsRepeat(Key key) => IsRepeat(key, TimeSpan.FromMilliseconds(Environment.TickCount64));

    public bool IsRepeat(Key key, TimeSpan now)
    {
        bool repeat = _down.TryGetValue(key, out var last) && now - last <= Longest;
        _down[key] = now;
        return repeat;
    }

    public void Up(Key key) => _down.Remove(key);

    /// <summary>Whether a held key's repeats act: moves do, and the shoulders' keys where they are the volume (the player).</summary>
    public static bool MayRepeat(NavAction action, bool shouldersRepeat) =>
        action.Repeats() || (shouldersRepeat && action is NavAction.PreviousTab or NavAction.NextTab);
}
