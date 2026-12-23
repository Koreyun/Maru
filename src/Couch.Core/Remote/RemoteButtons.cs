namespace Couch.Core.Remote;

/// <summary>
/// The buttons on the phone remote's page. Each one is
/// something the controller can already do: the shell turns it into the same NavAction a pad
/// press makes (Couch.Shell.Input.PhoneRemoteInput), so the remote can never reach anything the
/// controller cannot. There is deliberately no button for files, settings or the PC itself.
/// </summary>
public enum RemoteButton
{
    Up,
    Down,
    Left,
    Right,

    /// <summary>A: select.</summary>
    A,

    /// <summary>B: back.</summary>
    B,

    /// <summary>X: the focused item's options.</summary>
    X,

    /// <summary>Y: Search.</summary>
    Y,

    /// <summary>Menu (Start): the quick menu.</summary>
    Menu,

    /// <summary>View: the quick menu, as Menu (a page opened before an update still has its button).</summary>
    View,

    /// <summary>Play or pause: A, but only while a film plays (where A plays and pauses).</summary>
    PlayPause,

    /// <summary>Back 10 s: Left, but only while a film plays.</summary>
    Back10,

    /// <summary>Forward 10 s: Right, but only while a film plays.</summary>
    Forward10,

    /// <summary>Removes the last letter in a search or keyboard field (the on-screen keyboard's backspace).</summary>
    Erase,

    /// <summary>The TV's own volume up (the quick menu's TvVolumeRequest path); only while the TV's volume applies.</summary>
    VolumeUp,

    /// <summary>The TV's own volume down.</summary>
    VolumeDown,

    /// <summary>The TV's sound muted, or back on.</summary>
    Mute,

    /// <summary>"Back to the desk": the same question B on Home asks; nothing happens until it is answered.</summary>
    Desk,
}

/// <summary>The names the page sends ("up", "play-pause") and the rules for typed text.</summary>
public static class RemoteButtons
{
    /// <summary>Every button by the name the page sends.</summary>
    public static IReadOnlyDictionary<string, RemoteButton> ByName { get; } = Enum.GetValues<RemoteButton>()
        .ToDictionary(Name, b => b, StringComparer.Ordinal);

    /// <summary>The name on the wire: "up", "a", "play-pause", "back-10".</summary>
    public static string Name(RemoteButton b) => b switch
    {
        RemoteButton.PlayPause => "play-pause",
        RemoteButton.Back10 => "back-10",
        RemoteButton.Forward10 => "forward-10",
        RemoteButton.VolumeUp => "volume-up",
        RemoteButton.VolumeDown => "volume-down",
        _ => b.ToString().ToLowerInvariant(),
    };

    /// <summary>The button a name stands for; null for anything else (an unknown name is never guessed at).</summary>
    public static RemoteButton? Parse(string? name) =>
        name is not null && ByName.TryGetValue(name, out var b) ? b : null;

    /// <summary>The most text one send types (a search is a few words).</summary>
    public const int MaxText = 64;

    /// <summary>
    /// The text as it is typed into the field: control characters (new lines, escapes) dropped,
    /// at most <see cref="MaxText"/> characters; empty when nothing is left.
    /// </summary>
    public static string CleanText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var kept = new System.Text.StringBuilder(Math.Min(text.Length, MaxText));
        foreach (char c in text)
        {
            if (kept.Length >= MaxText) break;
            if (char.IsControl(c) || char.IsSurrogate(c) || c is (char)0x2028 or (char)0x2029) continue;
            kept.Append(c);
        }
        return kept.ToString();
    }
}
