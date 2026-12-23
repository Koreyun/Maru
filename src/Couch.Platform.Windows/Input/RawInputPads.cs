using System.Runtime.InteropServices;
using Couch.Core.Input;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The PlayStation and Switch pads for the agent, through Windows' Raw Input (winuser.h), which
/// also reaches a program that is not in front. A hidden window on its own thread is told when a
/// pad comes or goes; the pads' reports are asked for (RIDEV_INPUTSINK) only while one of these pads
/// is connected, so an Xbox pad alone costs nothing here. HidPads reads the reports. Read only:
/// nothing is written to a pad.
/// </summary>
public sealed class RawInputPads : IGamepad, IDisposable
{
    public sealed record Pad(nint Device, ushort Vendor, ushort Product);

    private const uint WmInput = 0xFF, WmInputDeviceChange = 0xFE, WmQuit = 0x12;
    private const uint InputSink = 0x100, DevNotify = 0x2000;
    private const uint TypeHid = 2;
    private const uint DeviceInfoCommand = 0x2000000B, InputCommand = 0x10000003;
    private static readonly int HeaderSize = 8 + 2 * IntPtr.Size;

    private readonly Func<bool> _on;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private Dictionary<nint, (Pad Pad, GamepadState State)> _pads = [];
    private readonly WndProc _proc;
    private readonly Thread _thread;
    private readonly string _className = $"MaruPads{Environment.ProcessId}_{Guid.NewGuid():N}";
    private volatile uint _threadId;
    private uint? _flags;
    private byte[] _buffer = new byte[256];

    /// <param name="on">Whether these pads count now (setting PadNavigationBeyondXbox).</param>
    public RawInputPads(Func<bool> on, Action<string> log)
    {
        _on = on;
        _log = log;
        _proc = Handle;
        _thread = new Thread(Run) { IsBackground = true, Name = "maru other pads" };
        _thread.Start();
    }

    /// <summary>The pads HidPads knows that are connected now.</summary>
    public static IReadOnlyList<Pad> Connected()
    {
        int entry = Marshal.SizeOf<DeviceListEntry>();
        uint count = 0;
        if (GetRawInputDeviceList(null, ref count, (uint)entry) != 0 || count == 0) return [];
        count += 8; // one may come between the two calls
        var devices = new DeviceListEntry[count];
        uint got = GetRawInputDeviceList(devices, ref count, (uint)entry);
        if (got == uint.MaxValue) return [];
        var pads = new List<Pad>();
        for (int i = 0; i < got; i++)
        {
            if (devices[i].Type != TypeHid) continue;
            var info = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
            uint size = info.Size;
            if (GetRawInputDeviceInfo(devices[i].Device, DeviceInfoCommand, ref info, ref size) is 0 or uint.MaxValue) continue;
            // Generic desktop, joystick or gamepad: a pad's other parts (touch, sound) are not it again.
            if (info.UsagePage != 1 || info.Usage is not (4 or 5)) continue;
            if (HidPads.Knows((ushort)info.Vendor, (ushort)info.Product)) pads.Add(new(devices[i].Device, (ushort)info.Vendor, (ushort)info.Product));
        }
        return pads;
    }

    public GamepadState Read()
    {
        if (!_on()) return GamepadState.None;
        lock (_gate)
        {
            var all = GamepadState.None;
            foreach (var (_, state) in _pads.Values) all = CombinedGamepad.Combine(all, state);
            return all;
        }
    }

    private void Run()
    {
        nint window = 0;
        try
        {
            _threadId = GetCurrentThreadId();
            var cls = new WndClass
            {
                Size = (uint)Marshal.SizeOf<WndClass>(),
                Proc = Marshal.GetFunctionPointerForDelegate(_proc),
                Instance = GetModuleHandle(null),
                ClassName = _className,
            };
            if (RegisterClassEx(ref cls) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            // A message-only window (HWND_MESSAGE): never shown, never in front.
            window = CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0, -3, 0, cls.Instance, 0);
            if (window == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Look(window);
            while (GetMessage(out var m, 0, 0, 0) > 0) DispatchMessage(ref m);
        }
        catch (Exception ex)
        {
            _log("pads: PlayStation and Switch controllers cannot be read: " + ex.Message);
        }
        if (window != 0) DestroyWindow(window);
    }

    private nint Handle(nint window, uint message, nint w, nint l)
    {
        try
        {
            if (message == WmInputDeviceChange) Look(window);
            else if (message == WmInput) Report(l);
        }
        catch (Exception ex) { _log("pads: " + ex.Message); }
        return DefWindowProc(window, message, w, l);
    }

    /// <summary>Lists the pads again and asks for their reports only when there are any.</summary>
    private void Look(nint window)
    {
        var now = Connected();
        lock (_gate)
        {
            foreach (var p in now.Where(p => !_pads.ContainsKey(p.Device))) _log($"pads: {Name(p)} connected (read in the background)");
            foreach (var (p, _) in _pads.Values.Where(x => now.All(p => p.Device != x.Pad.Device))) _log($"pads: {Name(p)} disconnected");
            _pads = now.ToDictionary(p => p.Device, p => (p, _pads.TryGetValue(p.Device, out var old) ? old.State : new GamepadState(true, GamepadButtons.None, 0, 0)));
        }
        uint flags = now.Count > 0 ? InputSink | DevNotify : DevNotify;
        if (_flags == flags) return;
        var devices = new[]
        {
            new Registration { UsagePage = 1, Usage = 4, Flags = flags, Window = window },
            new Registration { UsagePage = 1, Usage = 5, Flags = flags, Window = window },
        };
        if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<Registration>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _flags = flags;
    }

    private static string Name(Pad p) => PadFamilies.NameOf(PadFamilies.FromVendor(p.Vendor) ?? PadFamily.Xbox, p.Product);

    private void Report(nint input)
    {
        uint size = 0;
        if (GetRawInputData(input, InputCommand, null, ref size, (uint)HeaderSize) != 0 || size == 0) return;
        if (size > _buffer.Length) _buffer = new byte[size];
        if (GetRawInputData(input, InputCommand, _buffer, ref size, (uint)HeaderSize) == uint.MaxValue) return;
        // RAWINPUTHEADER (type, size, device, wParam), then RAWHID (the length of a report, how many, the reports).
        if (BitConverter.ToUInt32(_buffer, 0) != TypeHid) return;
        nint device = IntPtr.Size == 8 ? (nint)BitConverter.ToInt64(_buffer, 8) : BitConverter.ToInt32(_buffer, 8);
        int length = BitConverter.ToInt32(_buffer, HeaderSize), count = BitConverter.ToInt32(_buffer, HeaderSize + 4);
        int last = HeaderSize + 8 + (count - 1) * length;
        if (length <= 0 || count <= 0 || last + length > size) return;
        lock (_gate)
        {
            if (!_pads.TryGetValue(device, out var known)) return;
            if (HidPads.Parse(known.Pad.Vendor, known.Pad.Product, _buffer.AsSpan(last, length)) is { } state) _pads[device] = (known.Pad, state);
        }
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WmQuit, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(1));
    }

    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceListEntry
    {
        public nint Device;
        public uint Type;
    }

    /// <summary>RID_DEVICE_INFO with its HID part (the union's longest part is 24 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public uint Size, Type;
        public uint Vendor, Product, Version;
        public ushort UsagePage, Usage;
        public uint Rest1, Rest2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Window;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint Size;
        public uint Style;
        public nint Proc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputDeviceList([Out] DeviceListEntry[]? list, ref uint count, uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)] private static extern uint GetRawInputDeviceInfo(nint device, uint command, ref DeviceInfo info, ref uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputData(nint input, uint command, [Out] byte[]? data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClass cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
