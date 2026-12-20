using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core;
using Couch.Core.Input;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// Mouse mode's mouse (Core IMouseOutput): SendInput with relative moves, the two buttons and the
/// wheel, as a real mouse would send them. Only called while mouse mode is on (Core
/// MouseModePoller), so nothing is ever sent otherwise.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMouse : IMouseOutput
{
    private const uint InputMouse = 0;
    private const uint Move_ = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010, WheelFlag = 0x0800, HWheelFlag = 0x01000;

    /// <summary>How many inputs Windows refused (blocked by a program running as administrator, UIPI): logged by the caller.</summary>
    public long Refused { get; private set; }

    public void Move(int dx, int dy) => Send(dx, dy, 0, Move_);

    public void Button(MouseButton button, bool down) =>
        Send(0, 0, 0, button == MouseButton.Left ? (down ? LeftDown : LeftUp) : (down ? RightDown : RightUp));

    public void Wheel(int delta, bool horizontal) => Send(0, 0, delta, horizontal ? HWheelFlag : WheelFlag);

    private void Send(int dx, int dy, int data, uint flags)
    {
        var input = new Input
        {
            Type = InputMouse,
            Mouse = new MouseInput { Dx = dx, Dy = dy, MouseData = unchecked((uint)data), Flags = flags },
        };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1) Refused++;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    /// <summary>INPUT with its union sized for the largest member (MOUSEINPUT on 64-bit: 40 bytes in all).</summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public MouseInput Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}

/// <summary>Who has the front for mouse mode (Core FrontOwner): Maru's shell, its quick menu (by its title), or anything else.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsFrontOwner
{
    public static FrontOwner Now()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return FrontOwner.Other;
        GetWindowThreadProcessId(hwnd, out uint pid);
        string name;
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return FrontOwner.Other; }
        if (!string.Equals(name, Brand.ShellProcess, StringComparison.OrdinalIgnoreCase)) return FrontOwner.Other;
        Span<char> buffer = stackalloc char[128];
        int n = GetWindowTextW(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
        return new string(buffer[..Math.Max(0, n)]) == Brand.QuickMenuTitle ? FrontOwner.QuickMenu : FrontOwner.Shell;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, ref char text, int max);
}
