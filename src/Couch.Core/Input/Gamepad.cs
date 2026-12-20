namespace Couch.Core.Input;

/// <summary>Buttons, with the same bit values as XINPUT_GAMEPAD.wButtons (Guide is 0x0400).</summary>
[Flags]
public enum GamepadButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    Guide = 0x0400,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

/// <summary>
/// One reading of the controllers: buttons held, the left stick (-32768..32767; XInput's Y is
/// positive UP), the right stick's vertical axis (same sign), the two triggers (0..255) and the
/// right stick's horizontal axis (mouse mode's second stick, added last so nothing else changes).
/// </summary>
public readonly record struct GamepadState(bool Connected, GamepadButtons Buttons, short LeftX, short LeftY,
    short RightY = 0, byte LeftTrigger = 0, byte RightTrigger = 0, short RightX = 0)
{
    public static readonly GamepadState None = new(false, GamepadButtons.None, 0, 0);

    public bool Has(GamepadButtons b) => (Buttons & b) == b;
}

/// <summary>The controllers, read by polling. The shell's input code only sees this; Platform.Windows reads XInput.</summary>
public interface IGamepad
{
    /// <summary>The current state of all connected controllers combined (any pad drives the shell).</summary>
    GamepadState Read();
}

/// <summary>
/// A short rumble on the pads (the optional "feel" on select and at an edge). Off unless the
/// ControllerRumble setting is on; Platform.Windows implements it with XInputSetState.
/// </summary>
public interface IGamepadRumble
{
    /// <summary>Both motors at this strength (0..1) for this long, then off.</summary>
    void Rumble(double strength, TimeSpan length);

    /// <summary>
    /// One pad only (its XInput slot) plays this pattern (Find my controller, PadFind); the others
    /// stay still. False when that pad cannot rumble (nothing in the slot, or no rumble here).
    /// </summary>
    bool Buzz(int slot, IReadOnlyList<RumblePulse> pattern) => false;
}

/// <summary>Which family of pad is in use, for the button glyphs (PadFamilies says which from the vendor ID).</summary>
public enum PadFamily
{
    /// <summary>A, B, X, Y (Xbox and most XInput pads).</summary>
    Xbox,

    /// <summary>Cross, circle, square, triangle (Sony: DualSense, DualShock 4). Cross confirms (the Western layout).</summary>
    PlayStation,

    /// <summary>
    /// B, A, Y, X by position (Nintendo: the Switch Pro Controller). The button in the bottom place
    /// (B on a Switch pad) confirms, as A does on an Xbox pad: the same place, the same action.
    /// </summary>
    Switch,
}

/// <summary>Which pad was pressed last ("xinput:0", a Windows.Gaming.Input id), so the glyphs follow the pad in the hand.</summary>
public interface IPadActivity
{
    /// <summary>The id (PadInfo.Id) of the pad that last had a button pressed or a stick pushed, or null before any.</summary>
    string? LastUsedPad { get; }

    /// <summary>When it was used (Environment.TickCount64), to tell which of two sources was pressed last.</summary>
    long LastUsedAt { get; }
}

/// <summary>Reads the pads one source sees, for the status (battery, family, connection). Read only: nothing is written to a pad.</summary>
public interface IPadSource
{
    IReadOnlyList<PadInfo> ReadPads();
}
