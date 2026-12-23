using System.Runtime.InteropServices;
using Couch.Core.Input;
using Windows.Win32;
using Windows.Win32.UI.Input.XboxController;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The shell's controller input: XInputGetState on all four slots, combined (buttons OR-ed,
/// the stick pushed furthest wins, the right stick and triggers likewise). Reading never
/// writes to the pads; <see cref="Rumble"/> is the only write, and the shell calls it only when
/// the ControllerRumble setting is on (off by default).
/// The Guide button (Xbox button) is not reported by the public XInputGetState. With
/// <paramref name="readGuide"/> true it is read through XInputGetStateEx, which xinput1_4.dll has
/// only as ordinal 100, without a name (setting ReadXboxButton); where that is missing, as before.
/// It also says which slot was pressed last (<see cref="LastUsedPad"/>, "xinput:0" to
/// "xinput:3"), so the button glyphs follow the pad in the hand.
/// </summary>
/// <param name="emptySlotRecheck">How often an empty slot is asked again; null: <see cref="EmptySlotRecheck"/>.</param>
/// <param name="readGuide">Whether the Guide button is wanted now; null: never.</param>
public sealed class XInputGamepad(TimeSpan? emptySlotRecheck = null, Func<bool>? readGuide = null) : IGamepad, IGamepadRumble, IPadActivity
{
    /// <summary>
    /// Asking an empty slot is slow on some systems (it searches for the device), so a slot that
    /// was empty is asked again only this often instead of on every poll.
    /// </summary>
    public static readonly TimeSpan EmptySlotRecheck = TimeSpan.FromSeconds(1);

    private const int Slots = 4;
    private readonly long[] _emptyUntil = new long[Slots];
    private readonly bool[] _connected = new bool[Slots];
    private Timer? _rumbleOff;

    public string? LastUsedPad { get; private set; }

    public long LastUsedAt { get; private set; }

    /// <summary>XINPUT_STATE with room behind it: the unnamed function writes a longer one on some versions.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct StateEx { public XINPUT_STATE State; }

    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    private static extern uint GetStateEx(uint slot, out StateEx state);

    private static volatile bool _noGuide;

    private static uint GetState(uint slot, bool guide, out XINPUT_STATE state)
    {
        if (guide && !_noGuide)
        {
            try
            {
                uint result = GetStateEx(slot, out var ex);
                state = ex.State;
                return result;
            }
            catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { _noGuide = true; }
        }
        return PInvoke.XInputGetState(slot, out state);
    }

    public GamepadState Read()
    {
        bool guide = readGuide?.Invoke() == true;
        bool connected = false;
        ushort buttons = 0;
        short x = 0, y = 0, rx = 0, ry = 0;
        byte lt = 0, rt = 0;
        int best = 0;
        long now = Environment.TickCount64;
        for (uint i = 0; i < Slots; i++)
        {
            if (_emptyUntil[i] > now) continue;
            if (GetState(i, guide, out XINPUT_STATE state) != 0)
            {
                _emptyUntil[i] = now + (long)(emptySlotRecheck ?? EmptySlotRecheck).TotalMilliseconds;
                _connected[i] = false;
                continue;
            }
            connected = true;
            _connected[i] = true;
            var pad = state.Gamepad;
            if (pad.wButtons != 0 || Math.Abs((int)pad.sThumbLX) >= RawPadMapping.ActivityStick || Math.Abs((int)pad.sThumbLY) >= RawPadMapping.ActivityStick
                || pad.bLeftTrigger > 64 || pad.bRightTrigger > 64)
            {
                LastUsedPad = XInputPads.IdOf(i);
                LastUsedAt = now;
            }
            buttons |= (ushort)pad.wButtons;
            int magnitude = Math.Abs((int)pad.sThumbLX) + Math.Abs((int)pad.sThumbLY);
            if (magnitude > best) { best = magnitude; x = pad.sThumbLX; y = pad.sThumbLY; }
            if (Math.Abs((int)pad.sThumbRY) > Math.Abs((int)ry)) ry = pad.sThumbRY;
            if (Math.Abs((int)pad.sThumbRX) > Math.Abs((int)rx)) rx = pad.sThumbRX;
            lt = Math.Max(lt, pad.bLeftTrigger);
            rt = Math.Max(rt, pad.bRightTrigger);
        }
        return new GamepadState(connected, (GamepadButtons)buttons, x, y, ry, lt, rt, rx);
    }

    public void Rumble(double strength, TimeSpan length)
    {
        ushort speed = (ushort)(Math.Clamp(strength, 0, 1) * ushort.MaxValue);
        Set(speed);
        _rumbleOff?.Dispose();
        _rumbleOff = new Timer(_ => Set(0), null, length, Timeout.InfiniteTimeSpan);
    }

    private readonly PadBuzzer _buzzer = new((slot, strength) => SetSlot((uint)slot, (ushort)(strength * ushort.MaxValue)), Task.Delay);

    /// <summary>
    /// Find my controller: this slot alone plays the pattern (Core PadBuzzer: after the press's own
    /// rumble, never two at once), on a worker (nothing waits for it). True while it buzzes.
    /// </summary>
    public bool Buzz(int slot, IReadOnlyList<RumblePulse> pattern)
    {
        if (slot is < 0 or >= Slots || PInvoke.XInputGetState((uint)slot, out _) != 0) return false;
        if (_buzzer.Play(slot, pattern) is { } playing) _ = Task.Run(() => playing);
        return true;
    }

    private static void SetSlot(uint slot, ushort speed)
    {
        var v = new XINPUT_VIBRATION { wLeftMotorSpeed = speed, wRightMotorSpeed = speed };
        PInvoke.XInputSetState(slot, in v);
    }

    private void Set(ushort speed)
    {
        for (uint i = 0; i < Slots; i++)
        {
            if (!_connected[i]) continue;
            var v = new XINPUT_VIBRATION { wLeftMotorSpeed = speed, wRightMotorSpeed = speed };
            PInvoke.XInputSetState(i, in v);
        }
    }
}
