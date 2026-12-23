namespace Couch.Core.Input;

/// <summary>
/// The PlayStation and Switch pads the agent reads from their own HID reports. XInput does not see
/// them, and Windows.Gaming.Input, which the shell uses, gives a program without the front no
/// buttons, so the agent (the buttons that start couch mode, the quick menu over a game) reads
/// the reports as the pads send them. The layouts are the ones SDL documents in its HIDAPI drivers
/// (SDL_hidapi_ps4.c, SDL_hidapi_ps5.c, SDL_hidapi_switch.c; zlib licence).
/// </summary>
public static class HidPads
{
    private const int SwitchPro = 0x2009;

    private static bool IsDualSense(ushort product) => product is 0x0CE6 or 0x0DF2;

    /// <summary>
    /// A pad this can read: DualSense, DualSense Edge, DualShock 4, Switch Pro Controller. Sony's
    /// wireless adapter is not one: it stays plugged in, so it would count as a pad that is always on.
    /// </summary>
    public static bool Knows(ushort vendor, ushort product) => vendor switch
    {
        PadFamilies.Sony => IsDualSense(product) || product is 0x05C4 or 0x09CC,
        PadFamilies.Nintendo => product == SwitchPro,
        _ => false,
    };

    /// <summary>
    /// One input report, its ID first, as the shell's button model; null for a report that holds no
    /// buttons (or is too short). Same places, same buttons as RawPadMapping.
    /// </summary>
    public static GamepadState? Parse(ushort vendor, ushort product, ReadOnlySpan<byte> r)
    {
        if (r.Length < 2 || !Knows(vendor, product)) return null;
        if (vendor == PadFamilies.Nintendo) return r[0] switch
        {
            0x3F when r.Length >= 12 => SwitchSimple(r[1..]),
            0x30 or 0x21 when r.Length >= 12 => SwitchFull(r[3..]),
            _ => null,
        };
        if (IsDualSense(product)) return r[0] switch
        {
            // Over Bluetooth, until a program asks for more, it speaks as a DualShock 4 does. Windows
            // hands such a report over at its longest length, 78.
            0x01 when r.Length is 10 or 78 => Sony(r[1..], buttons: 4, triggers: 7),
            0x01 when r.Length >= 11 => Sony(r[1..], buttons: 7, triggers: 4),
            0x31 when r.Length >= 12 => Sony(r[2..], buttons: 7, triggers: 4),
            _ => null,
        };
        return r[0] switch
        {
            0x01 when r.Length >= 10 => Sony(r[1..], buttons: 4, triggers: 7),
            // The long Bluetooth report: two bytes more in front, the first saying whether it holds buttons.
            0x11 when r.Length >= 12 && (r[1] & 0x80) != 0 => Sony(r[3..], buttons: 4, triggers: 7),
            _ => null,
        };
    }

    private static GamepadState Sony(ReadOnlySpan<byte> p, int buttons, int triggers)
    {
        byte face = p[buttons], rest = p[buttons + 1];
        var b = Hat(face & 0x0F);
        // The PS button, in the byte after; the bits beside it are the touchpad's click and a counter.
        if (p.Length > buttons + 2 && (p[buttons + 2] & 0x01) != 0) b |= GamepadButtons.Guide;
        if ((face & 0x10) != 0) b |= GamepadButtons.X;
        if ((face & 0x20) != 0) b |= GamepadButtons.A;
        if ((face & 0x40) != 0) b |= GamepadButtons.B;
        if ((face & 0x80) != 0) b |= GamepadButtons.Y;
        if ((rest & 0x01) != 0) b |= GamepadButtons.LeftShoulder;
        if ((rest & 0x02) != 0) b |= GamepadButtons.RightShoulder;
        if ((rest & 0x10) != 0) b |= GamepadButtons.Back;
        if ((rest & 0x20) != 0) b |= GamepadButtons.Start;
        if ((rest & 0x40) != 0) b |= GamepadButtons.LeftThumb;
        if ((rest & 0x80) != 0) b |= GamepadButtons.RightThumb;
        return new GamepadState(true, b, Axis8(p[0]), Up(Axis8(p[1])), Up(Axis8(p[3])), p[triggers], p[triggers + 1], Axis8(p[2]));
    }

    private static GamepadState SwitchSimple(ReadOnlySpan<byte> p)
    {
        var b = Hat(p[2]);
        if ((p[0] & 0x01) != 0) b |= GamepadButtons.A;
        if ((p[0] & 0x02) != 0) b |= GamepadButtons.B;
        if ((p[0] & 0x04) != 0) b |= GamepadButtons.X;
        if ((p[0] & 0x08) != 0) b |= GamepadButtons.Y;
        if ((p[0] & 0x10) != 0) b |= GamepadButtons.LeftShoulder;
        if ((p[0] & 0x20) != 0) b |= GamepadButtons.RightShoulder;
        if ((p[1] & 0x01) != 0) b |= GamepadButtons.Back;
        if ((p[1] & 0x02) != 0) b |= GamepadButtons.Start;
        if ((p[1] & 0x04) != 0) b |= GamepadButtons.LeftThumb;
        if ((p[1] & 0x08) != 0) b |= GamepadButtons.RightThumb;
        if ((p[1] & 0x10) != 0) b |= GamepadButtons.Guide; // Home
        return new GamepadState(true, b, Axis16(p[3], p[4]), Up(Axis16(p[5], p[6])), Up(Axis16(p[9], p[10])),
            Trigger(p[0], 0x40), Trigger(p[0], 0x80), Axis16(p[7], p[8]));
    }

    private static GamepadState SwitchFull(ReadOnlySpan<byte> p)
    {
        var b = GamepadButtons.None;
        if ((p[0] & 0x01) != 0) b |= GamepadButtons.X;
        if ((p[0] & 0x02) != 0) b |= GamepadButtons.Y;
        if ((p[0] & 0x04) != 0) b |= GamepadButtons.A;
        if ((p[0] & 0x08) != 0) b |= GamepadButtons.B;
        if ((p[0] & 0x40) != 0) b |= GamepadButtons.RightShoulder;
        if ((p[1] & 0x01) != 0) b |= GamepadButtons.Back;
        if ((p[1] & 0x02) != 0) b |= GamepadButtons.Start;
        if ((p[1] & 0x04) != 0) b |= GamepadButtons.RightThumb;
        if ((p[1] & 0x08) != 0) b |= GamepadButtons.LeftThumb;
        if ((p[1] & 0x10) != 0) b |= GamepadButtons.Guide; // Home
        if ((p[2] & 0x01) != 0) b |= GamepadButtons.DPadDown;
        if ((p[2] & 0x02) != 0) b |= GamepadButtons.DPadUp;
        if ((p[2] & 0x04) != 0) b |= GamepadButtons.DPadRight;
        if ((p[2] & 0x08) != 0) b |= GamepadButtons.DPadLeft;
        if ((p[2] & 0x40) != 0) b |= GamepadButtons.LeftShoulder;
        // Two 12-bit axes in three bytes; here up already grows.
        return new GamepadState(true, b, Axis12(p[3] | (p[4] & 0x0F) << 8), Axis12(p[4] >> 4 | p[5] << 4), Axis12(p[7] >> 4 | p[8] << 4),
            Trigger(p[2], 0x80), Trigger(p[0], 0x80), Axis12(p[6] | (p[7] & 0x0F) << 8));
    }

    private static byte Trigger(byte buttons, byte bit) => (buttons & bit) != 0 ? byte.MaxValue : (byte)0;

    private static short Axis8(byte v) => (short)(v * 257 - 32768);

    private static short Axis16(byte low, byte high) => (short)((low | high << 8) - 32768);

    // A stick reaches about 1400 to either side of the middle of its 12 bits.
    private static short Axis12(int v) => (short)Math.Clamp((v - 2048) * 32767 / 1400, -32767, 32767);

    /// <summary>The reports' Y grows downwards, the button model's upwards.</summary>
    private static short Up(short down) => (short)Math.Clamp(-(int)down, -32767, 32767);

    private static GamepadButtons Hat(int v) => v switch
    {
        0 => GamepadButtons.DPadUp,
        1 => GamepadButtons.DPadUp | GamepadButtons.DPadRight,
        2 => GamepadButtons.DPadRight,
        3 => GamepadButtons.DPadDown | GamepadButtons.DPadRight,
        4 => GamepadButtons.DPadDown,
        5 => GamepadButtons.DPadDown | GamepadButtons.DPadLeft,
        6 => GamepadButtons.DPadLeft,
        7 => GamepadButtons.DPadUp | GamepadButtons.DPadLeft,
        _ => GamepadButtons.None,
    };
}
