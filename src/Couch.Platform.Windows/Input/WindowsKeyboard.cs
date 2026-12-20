using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Input;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The controller-as-keys keyboard (Core IKeyOutput): SendInput with the virtual key and its scan
/// code, down then up, as a real keyboard sends them (the arrows as extended keys). Only called
/// while a keyboard-only app has the front (Core AppKeysPoller), so nothing is sent otherwise.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsKeyboard : IKeyOutput
{
    private const uint InputKeyboard = 1;
    private const uint ExtendedKey = 0x0001, KeyUp = 0x0002;

    /// <summary>How many taps Windows refused (a program running as administrator has the front, UIPI): logged by the caller.</summary>
    public long Refused { get; private set; }

    public void Tap(AppKey key)
    {
        var (vk, extended) = key switch
        {
            AppKey.Up => ((ushort)0x26, true),
            AppKey.Down => ((ushort)0x28, true),
            AppKey.Left => ((ushort)0x25, true),
            AppKey.Right => ((ushort)0x27, true),
            AppKey.Enter => ((ushort)0x0D, false),
            AppKey.Space => ((ushort)0x20, false),
            _ => ((ushort)0x1B, false), // Escape
        };
        ushort scan = (ushort)MapVirtualKeyW(vk, 0);
        uint flags = extended ? ExtendedKey : 0;
        var inputs = new[]
        {
            new Input { Type = InputKeyboard, Keyboard = new KeyboardInput { Vk = vk, Scan = scan, Flags = flags } },
            new Input { Type = InputKeyboard, Keyboard = new KeyboardInput { Vk = vk, Scan = scan, Flags = flags | KeyUp } },
        };
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length) Refused++;
    }

    /// <summary>The program that owns the window in front (its process name, no ".exe"), or null.</summary>
    public static string? FrontProcess()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    /// <summary>INPUT sized for its largest member (MOUSEINPUT: 40 bytes in all on 64-bit), as SendInput checks.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
