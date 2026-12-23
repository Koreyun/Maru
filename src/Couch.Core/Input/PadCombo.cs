namespace Couch.Core.Input;

/// <summary>
/// Controller buttons held together, as the settings hold them ("View+Menu", "LB+RB+Down", "Xbox").
/// Names are the Xbox ones; the same places on a PlayStation or Switch pad count as the same
/// buttons, and Xbox is the PS or Home button there.
/// </summary>
public sealed record PadCombo(GamepadButtons Buttons)
{
    public const int Most = 4;

    /// <summary>The names, in the order a combination is written.</summary>
    public static readonly IReadOnlyList<(string Name, GamepadButtons Button)> Names =
    [
        ("Xbox", GamepadButtons.Guide), ("View", GamepadButtons.Back), ("Menu", GamepadButtons.Start),
        ("LB", GamepadButtons.LeftShoulder), ("RB", GamepadButtons.RightShoulder),
        ("LS", GamepadButtons.LeftThumb), ("RS", GamepadButtons.RightThumb),
        ("A", GamepadButtons.A), ("B", GamepadButtons.B), ("X", GamepadButtons.X), ("Y", GamepadButtons.Y),
        ("Up", GamepadButtons.DPadUp), ("Down", GamepadButtons.DPadDown), ("Left", GamepadButtons.DPadLeft), ("Right", GamepadButtons.DPadRight),
    ];

    /// <summary>The Xbox (PS, Home) button by itself: a press counts, since holding it switches the controller off.</summary>
    public bool IsGuide => Buttons == GamepadButtons.Guide;

    public override string ToString() => string.Join('+', Names.Where(n => Buttons.HasFlag(n.Button)).Select(n => n.Name));

    /// <summary>As the settings and the log show it: "View + Menu".</summary>
    public static string Show(GamepadButtons buttons) => new PadCombo(buttons).ToString().Replace("+", " + ");

    /// <summary>What opens the quick menu; none when it is switched off (QuickMenuChord).</summary>
    public static GamepadButtons ForQuickMenu(Settings.CouchSettings s) => s.QuickMenuChord ? ButtonsOf(s.QuickMenuButtons, QuickMenu.QuickMenuChord.Buttons) : GamepadButtons.None;

    /// <summary>What starts couch mode at the desk; none when it is switched off (CouchChord).</summary>
    public static GamepadButtons ForCouch(Settings.CouchSettings s) => s.CouchChord ? ButtonsOf(s.CouchButtons, QuickMenu.QuickMenuChord.Buttons) : GamepadButtons.None;

    /// <summary>What goes back to the desk; none unless set, and none when the quick menu has the same buttons.</summary>
    public static GamepadButtons ForDesk(Settings.CouchSettings s) => ButtonsOf(s.DeskButtons) is var b && b != ForQuickMenu(s) ? b : GamepadButtons.None;

    /// <summary>For a sentence: "View and Menu", "the Xbox button".</summary>
    public string Words => IsGuide ? "the Xbox button" : Couch.Core.Support.PlainWords.List([.. Names.Where(n => Buttons.HasFlag(n.Button)).Select(n => n.Name)]);

    /// <summary>Reads "View+Menu". Empty is off: no combination and no problem.</summary>
    public static (PadCombo? Combo, string? Problem) Parse(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return (null, null);
        var buttons = GamepadButtons.None;
        foreach (var part in t.Split('+', StringSplitOptions.TrimEntries))
        {
            var known = Names.FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
            if (known.Name is null) return (null, $"\"{part}\" is not a button. Write it like View+Menu.");
            buttons |= known.Button;
        }
        return Check(buttons) is { } problem ? (null, problem) : (new PadCombo(buttons), null);
    }

    /// <summary>Why these buttons cannot be a combination, or null. One ordinary button alone would fire in every game.</summary>
    public static string? Check(GamepadButtons buttons)
    {
        int count = System.Numerics.BitOperations.PopCount((uint)buttons);
        if (count == 0) return "Hold the buttons you want.";
        if (count == 1 && buttons != GamepadButtons.Guide) return "One button is not enough. Hold two or more, or press the Xbox button.";
        return count > Most ? $"Use at most {Most} buttons." : null;
    }

    /// <summary>The settings' text as buttons; <paramref name="fallback"/> when it cannot be read.</summary>
    public static GamepadButtons ButtonsOf(string? text, GamepadButtons fallback = GamepadButtons.None) =>
        Parse(text) is { Problem: null } p ? p.Combo?.Buttons ?? GamepadButtons.None : fallback;
}

/// <summary>
/// Records a combination from the pad: every button held together counts, and it is done once all
/// are let go. What was already held when the recording began (the A that opened it) does not count.
/// </summary>
public sealed class PadComboRecorder
{
    private bool _clear;

    /// <summary>The buttons seen so far.</summary>
    public GamepadButtons Held { get; private set; }

    /// <summary>One reading. True once, when the buttons were let go and something was recorded.</summary>
    public bool Update(GamepadState state)
    {
        var now = state.Connected ? state.Buttons : GamepadButtons.None;
        if (!_clear) { _clear = now == GamepadButtons.None; return false; }
        if (now == GamepadButtons.None) return Held != GamepadButtons.None;
        Held |= now;
        return false;
    }

    public void Again() { Held = GamepadButtons.None; _clear = false; }
}
