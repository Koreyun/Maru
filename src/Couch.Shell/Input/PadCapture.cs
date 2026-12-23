using System;
using Couch.Core.Input;

namespace Couch.Shell.Input;

/// <summary>
/// While a page records buttons (PadComboPage), the controller's readings go to it alone: nothing
/// moves, nothing is pressed, and the quick menu stays shut. The page ends it by itself.
/// </summary>
public static class PadCapture
{
    /// <summary>Who hears the controller now; null: the shell, as always.</summary>
    public static Action<GamepadState>? Reader { get; private set; }

    /// <summary>The page that asked; once another is in front, the controller is the shell's again.</summary>
    public static object? Page { get; private set; }

    public static bool Active => Reader is not null;

    public static void Start(object page, Action<GamepadState> reader) => (Page, Reader) = (page, reader);

    public static void End() => (Page, Reader) = (null, null);

    /// <summary>The reader, while its page is the one in front.</summary>
    public static Action<GamepadState>? For(object? current)
    {
        if (Active && !ReferenceEquals(current, Page)) End();
        return Reader;
    }
}
