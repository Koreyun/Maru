namespace Couch.Core.Input;

/// <summary>
/// The button labels Windows.Gaming.Input gives a raw pad's buttons (GameControllerButtonLabel,
/// the same numbers), the ones the mapping uses.
/// </summary>
public enum RawButtonLabel
{
    None = 0,
    XboxBack = 1, XboxStart = 2, XboxMenu = 3, XboxView = 4,
    XboxA = 9, XboxB = 10, XboxX = 11, XboxY = 12,
    XboxLeftBumper = 13, XboxLeftTrigger = 14, XboxLeftStickButton = 15,
    XboxRightBumper = 16, XboxRightTrigger = 17, XboxRightStickButton = 18,
    Mode = 23, Select = 24, Menu = 25, View = 26, Back = 27, Start = 28, Options = 29, Share = 30,
    Up = 31, Down = 32, Left = 33, Right = 34,
    LetterA = 35, LetterB = 36, LetterC = 37, LetterL = 38, LetterR = 39, LetterX = 40, LetterY = 41, LetterZ = 42,
    Cross = 43, Circle = 44, Square = 45, Triangle = 46,
    LeftBumper = 47, LeftTrigger = 48, LeftStickButton = 49, Left1 = 50, Left2 = 51, Left3 = 52,
    RightBumper = 53, RightTrigger = 54, RightStickButton = 55, Right1 = 56, Right2 = 57, Right3 = 58,
    Plus = 63, Minus = 64,
}

/// <summary>A raw pad's D-pad (GameControllerSwitchPosition, the same numbers).</summary>
public enum RawSwitchPosition
{
    Center = 0, Up = 1, UpRight = 2, Right = 3, DownRight = 4, Down = 5, DownLeft = 6, Left = 7, UpLeft = 8,
}

/// <summary>One reading of a raw pad: its buttons, its switches (the D-pad), its axes (0..1, 0.5 at rest).</summary>
public sealed record RawPadReading(bool[] Buttons, RawSwitchPosition[] Switches, double[] Axes);

/// <summary>
/// A PlayStation or Switch pad's raw reading as the shell's one button model (GamepadState), so
/// the same place does the same thing on every pad:
/// <list type="bullet">
/// <item>PlayStation: Cross confirms (A), Circle backs (B), Square is X, Triangle is Y, Options is
/// Menu, Create (Share) is View, L1/R1 the bumpers, L2/R2 the triggers (the Western layout).</item>
/// <item>Switch: by position, not by letter. B (bottom) confirms, A (right) backs, Y (left) is X,
/// X (top) is Y; + is Menu, − is View, L/R the bumpers, ZL/ZR the triggers.</item>
/// </list>
/// Buttons are found by the label Windows gives them; a pad whose buttons all say None uses the
/// usual HID order for its family (<see cref="FallbackLabels"/>). The D-pad is the first switch;
/// the left stick is the first two axes (HID X and Y, Y growing downwards). The right stick and
/// analogue triggers are not read: their axis order differs between models.
/// </summary>
public static class RawPadMapping
{
    /// <summary>The usual HID order of a DualShock 4 / DualSense (Square, Cross, Circle, Triangle, L1, R1, L2, R2, Create, Options, L3, R3).</summary>
    public static readonly RawButtonLabel[] PlayStationOrder =
    [
        RawButtonLabel.Square, RawButtonLabel.Cross, RawButtonLabel.Circle, RawButtonLabel.Triangle,
        RawButtonLabel.Left1, RawButtonLabel.Right1, RawButtonLabel.Left2, RawButtonLabel.Right2,
        RawButtonLabel.Share, RawButtonLabel.Options, RawButtonLabel.Left3, RawButtonLabel.Right3,
    ];

    /// <summary>The usual HID order of a Switch Pro Controller (B, A, Y, X, L, R, ZL, ZR, −, +, left stick, right stick).</summary>
    public static readonly RawButtonLabel[] SwitchOrder =
    [
        RawButtonLabel.LetterB, RawButtonLabel.LetterA, RawButtonLabel.LetterY, RawButtonLabel.LetterX,
        RawButtonLabel.LetterL, RawButtonLabel.LetterR, RawButtonLabel.Left2, RawButtonLabel.Right2,
        RawButtonLabel.Minus, RawButtonLabel.Plus, RawButtonLabel.Left3, RawButtonLabel.Right3,
    ];

    /// <summary>Stick past this (of 32767) counts as use for the glyphs (the navigator's own threshold is higher).</summary>
    public const short ActivityStick = 12000;

    /// <summary>The labels to map by: Windows' own when it gave any, else the family's usual order.</summary>
    public static RawButtonLabel[] FallbackLabels(PadFamily family, IReadOnlyList<RawButtonLabel> labels, int buttonCount)
    {
        if (labels.Any(l => l != RawButtonLabel.None)) return [.. labels];
        var order = family == PadFamily.Switch ? SwitchOrder : family == PadFamily.PlayStation ? PlayStationOrder : [];
        return [.. Enumerable.Range(0, buttonCount).Select(i => i < order.Length ? order[i] : RawButtonLabel.None)];
    }

    /// <summary>What one labelled button means in the button model (None for buttons the shell does not use).</summary>
    public static GamepadButtons ButtonOf(PadFamily family, RawButtonLabel label) => label switch
    {
        // PlayStation (and any pad labelled with the shapes): Cross confirms.
        RawButtonLabel.Cross => GamepadButtons.A,
        RawButtonLabel.Circle => GamepadButtons.B,
        RawButtonLabel.Square => GamepadButtons.X,
        RawButtonLabel.Triangle => GamepadButtons.Y,
        // Letters: on a Switch pad by position (B is where Xbox's A is), else as written.
        RawButtonLabel.LetterB => family == PadFamily.Switch ? GamepadButtons.A : GamepadButtons.B,
        RawButtonLabel.LetterA => family == PadFamily.Switch ? GamepadButtons.B : GamepadButtons.A,
        RawButtonLabel.LetterY => family == PadFamily.Switch ? GamepadButtons.X : GamepadButtons.Y,
        RawButtonLabel.LetterX => family == PadFamily.Switch ? GamepadButtons.Y : GamepadButtons.X,
        RawButtonLabel.XboxA => GamepadButtons.A,
        RawButtonLabel.XboxB => GamepadButtons.B,
        RawButtonLabel.XboxX => GamepadButtons.X,
        RawButtonLabel.XboxY => GamepadButtons.Y,
        RawButtonLabel.Options or RawButtonLabel.Plus or RawButtonLabel.Start or RawButtonLabel.Menu
            or RawButtonLabel.XboxMenu or RawButtonLabel.XboxStart => GamepadButtons.Start,
        RawButtonLabel.Share or RawButtonLabel.Minus or RawButtonLabel.Select or RawButtonLabel.View or RawButtonLabel.Back
            or RawButtonLabel.XboxView or RawButtonLabel.XboxBack => GamepadButtons.Back,
        RawButtonLabel.Left1 or RawButtonLabel.LeftBumper or RawButtonLabel.LetterL or RawButtonLabel.XboxLeftBumper => GamepadButtons.LeftShoulder,
        RawButtonLabel.Right1 or RawButtonLabel.RightBumper or RawButtonLabel.LetterR or RawButtonLabel.XboxRightBumper => GamepadButtons.RightShoulder,
        RawButtonLabel.Left3 or RawButtonLabel.LeftStickButton or RawButtonLabel.XboxLeftStickButton => GamepadButtons.LeftThumb,
        RawButtonLabel.Right3 or RawButtonLabel.RightStickButton or RawButtonLabel.XboxRightStickButton => GamepadButtons.RightThumb,
        RawButtonLabel.Up => GamepadButtons.DPadUp,
        RawButtonLabel.Down => GamepadButtons.DPadDown,
        RawButtonLabel.Left => GamepadButtons.DPadLeft,
        RawButtonLabel.Right => GamepadButtons.DPadRight,
        _ => GamepadButtons.None,
    };

    private static bool IsLeftTrigger(RawButtonLabel l) => l is RawButtonLabel.Left2 or RawButtonLabel.LeftTrigger or RawButtonLabel.XboxLeftTrigger;

    private static bool IsRightTrigger(RawButtonLabel l) => l is RawButtonLabel.Right2 or RawButtonLabel.RightTrigger or RawButtonLabel.XboxRightTrigger;

    /// <summary>A reading as the button model's state.</summary>
    public static GamepadState Map(PadFamily family, IReadOnlyList<RawButtonLabel> labels, RawPadReading reading)
    {
        var buttons = GamepadButtons.None;
        byte lt = 0, rt = 0;
        for (int i = 0; i < reading.Buttons.Length && i < labels.Count; i++)
        {
            if (!reading.Buttons[i]) continue;
            var label = labels[i];
            if (IsLeftTrigger(label)) lt = byte.MaxValue;
            else if (IsRightTrigger(label)) rt = byte.MaxValue;
            else buttons |= ButtonOf(family, label);
        }
        if (reading.Switches.Length > 0) buttons |= DPad(reading.Switches[0]);
        short x = 0, y = 0;
        if (reading.Axes.Length >= 2)
        {
            x = Axis(reading.Axes[0]);
            y = (short)-Axis(reading.Axes[1]); // HID's Y grows downwards; XInput's grows up
        }
        return new GamepadState(true, buttons, x, y, 0, lt, rt);
    }

    /// <summary>Anything pressed or pushed: the pad is in use (for the glyphs).</summary>
    public static bool InUse(GamepadState s) =>
        s.Buttons != GamepadButtons.None || s.LeftTrigger > 0 || s.RightTrigger > 0
        || Math.Abs((int)s.LeftX) >= ActivityStick || Math.Abs((int)s.LeftY) >= ActivityStick;

    private static GamepadButtons DPad(RawSwitchPosition p) => p switch
    {
        RawSwitchPosition.Up => GamepadButtons.DPadUp,
        RawSwitchPosition.UpRight => GamepadButtons.DPadUp | GamepadButtons.DPadRight,
        RawSwitchPosition.Right => GamepadButtons.DPadRight,
        RawSwitchPosition.DownRight => GamepadButtons.DPadDown | GamepadButtons.DPadRight,
        RawSwitchPosition.Down => GamepadButtons.DPadDown,
        RawSwitchPosition.DownLeft => GamepadButtons.DPadDown | GamepadButtons.DPadLeft,
        RawSwitchPosition.Left => GamepadButtons.DPadLeft,
        RawSwitchPosition.UpLeft => GamepadButtons.DPadUp | GamepadButtons.DPadLeft,
        _ => GamepadButtons.None,
    };

    private static short Axis(double v) => (short)Math.Clamp(Math.Round((Math.Clamp(v, 0, 1) - 0.5) * 2 * 32767), -32767, 32767);
}

/// <summary>
/// Two controller sources read as one (XInput's pads and the raw PlayStation and Switch pads):
/// buttons together, the stick pushed furthest, the triggers' largest, as XInputGamepad combines
/// its own slots. The glyphs follow whichever source was pressed last.
/// </summary>
public sealed class CombinedGamepad(IGamepad first, IGamepad? second) : IGamepad, IPadActivity
{
    public GamepadState Read()
    {
        var a = first.Read();
        return second is null ? a : Combine(a, second.Read());
    }

    public string? LastUsedPad
    {
        get
        {
            var x = first as IPadActivity;
            var y = second as IPadActivity;
            if (x?.LastUsedPad is null) return y?.LastUsedPad;
            if (y?.LastUsedPad is null) return x.LastUsedPad;
            return y.LastUsedAt > x.LastUsedAt ? y.LastUsedPad : x.LastUsedPad;
        }
    }

    public long LastUsedAt => Math.Max((first as IPadActivity)?.LastUsedAt ?? 0, (second as IPadActivity)?.LastUsedAt ?? 0);

    public static GamepadState Combine(GamepadState a, GamepadState b)
    {
        if (!b.Connected) return a;
        if (!a.Connected) return b;
        bool bStick = Math.Abs((int)b.LeftX) + Math.Abs((int)b.LeftY) > Math.Abs((int)a.LeftX) + Math.Abs((int)a.LeftY);
        return new GamepadState(true, a.Buttons | b.Buttons,
            bStick ? b.LeftX : a.LeftX, bStick ? b.LeftY : a.LeftY,
            Math.Abs((int)b.RightY) > Math.Abs((int)a.RightY) ? b.RightY : a.RightY,
            Math.Max(a.LeftTrigger, b.LeftTrigger), Math.Max(a.RightTrigger, b.RightTrigger),
            // The right stick's horizontal axis too (added to GamepadState last): it was dropped
            // whenever both sources had a pad, and mouse mode's second stick reads it.
            Math.Abs((int)b.RightX) > Math.Abs((int)a.RightX) ? b.RightX : a.RightX);
    }
}
