namespace Couch.Core.Input;

/// <summary>
/// The Alt tap that lets Maru move the focus (Windows allows it only to the program used last).
/// The tap goes to whatever is in front, and Alt pressed and let go alone opens that app's menu
/// bar: Edge then listens for its own toolbar and no key reaches the page any more. So an unused key goes
/// between: Alt with another key is not a menu press, and the unused key means nothing to anyone.
/// And with one of Maru's own windows in front no tap is needed.
/// </summary>
public static class AltTap
{
    private const byte Alt = 0x12;

    /// <summary>A virtual key Windows assigns to nothing (0xE8, "unassigned").</summary>
    public const byte Unused = 0xE8;

    /// <summary>The virtual keys to send, in order.</summary>
    public static IReadOnlyList<(byte Key, bool Up)> Keys { get; } = [(Alt, false), (Unused, false), (Unused, true), (Alt, true)];

    /// <summary>
    /// Asks for the front: at once when Maru's own window has it (a tap only if that was refused),
    /// after a tap otherwise. True when Windows gave it.
    /// </summary>
    public static bool Ask(bool allowed, bool ownWindowInFront, Action tap, Func<bool> ask)
    {
        if (!allowed) return ask();
        if (ownWindowInFront && ask()) return true;
        tap();
        return ask();
    }
}
