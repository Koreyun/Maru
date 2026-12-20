using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.Session;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// Other programs' taskbar attention flashes (ITaskbarFlashes). Watching: a hidden window on its
/// own thread registered with RegisterShellHookWindow (winuser.h), which Windows tells about every
/// window that starts flashing (the shell hook message with HSHELL_FLASH; lParam is the window).
/// Watching changes nothing in Windows. Stopping one: FlashWindowEx with FLASHW_STOP on that window,
/// the documented way to end a flash. The handler runs on the thread pool, never on the hook's thread.
/// </summary>
public sealed class WindowsTaskbarFlashes : ITaskbarFlashes, IDisposable
{
    private const int HshellFlash = 0x8006; // HSHELL_REDRAW | HSHELL_HIGHBIT
    private const uint WmQuit = 0x12;

    private readonly object _gate = new();
    private Action<FlashSeen>? _flashed;
    private Thread? _thread;
    private uint _threadId;
    private readonly WndProc _proc; // one per watcher, alive as long as it is (its window class points at it)
    private readonly string _className = $"MaruTaskbarFlashes{Environment.ProcessId}_{Guid.NewGuid():N}";
    private uint _shellMessage;

    public WindowsTaskbarFlashes()
    {
        _proc = (h, msg, w, l) =>
        {
            if (msg != 0 && msg == _shellMessage && (int)w == HshellFlash) Raise(l);
            return DefWindowProc(h, msg, w, l);
        };
    }

    public void Watch(Action<FlashSeen> flashed)
    {
        lock (_gate)
        {
            _flashed = flashed;
            if (_thread is not null) return;
            // Not disposed: if the thread starts after the 5 s wait, its ready.Set() on a disposed
            // event would throw on a raw thread and end the agent mid-session.
            var ready = new ManualResetEventSlim();
            Exception? failed = null;
            _thread = new Thread(() => Run(ready, e => failed = e)) { IsBackground = true, Name = "maru taskbar flashes" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            if (failed is not null)
            {
                _thread = null;
                throw new InvalidOperationException("the taskbar flash watch could not start: " + failed.Message, failed);
            }
        }
    }

    public void Unwatch()
    {
        Thread? thread;
        uint id;
        lock (_gate)
        {
            _flashed = null;
            thread = _thread;
            id = _threadId;
            _thread = null;
            _threadId = 0;
        }
        if (thread is null) return;
        if (id != 0) PostThreadMessage(id, WmQuit, 0, 0);
        thread.Join(TimeSpan.FromSeconds(2));
    }

    public bool StopFlash(nint window)
    {
        if (window == 0 || !IsWindow(window)) return false;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 0 /* FLASHW_STOP */ };
        FlashWindowEx(ref info);
        return true;
    }

    public void Dispose() => Unwatch();

    private void Run(ManualResetEventSlim ready, Action<Exception> fail)
    {
        nint hwnd = 0;
        try
        {
            _threadId = GetCurrentThreadId();
            _shellMessage = RegisterWindowMessage("SHELLHOOK");
            var cls = new WndClass
            {
                Size = (uint)Marshal.SizeOf<WndClass>(),
                Proc = Marshal.GetFunctionPointerForDelegate(_proc),
                Instance = GetModuleHandle(null),
                ClassName = _className,
            };
            // A second watch by this watcher finds its class from the first (ERROR_CLASS_ALREADY_EXISTS).
            if (RegisterClassEx(ref cls) == 0 && Marshal.GetLastWin32Error() is int error && error != 1410)
                throw new System.ComponentModel.Win32Exception(error);
            // A tool window that is never shown: it has no taskbar button and takes no focus.
            hwnd = CreateWindowEx(0x80 /* WS_EX_TOOLWINDOW */, cls.ClassName, "", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, cls.Instance, 0);
            if (hwnd == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (!RegisterShellHookWindow(hwnd)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            fail(ex);
            if (hwnd != 0) DestroyWindow(hwnd);
            ready.Set();
            return;
        }
        ready.Set();
        while (GetMessage(out var m, 0, 0, 0) > 0)
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
        DeregisterShellHookWindow(hwnd);
        DestroyWindow(hwnd);
    }

    private void Raise(nint window)
    {
        var handler = _flashed;
        if (handler is null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { handler(new FlashSeen(window, Describe(window))); }
            catch { /* the handler logs its own trouble */ }
        });
    }

    private static string Describe(nint window)
    {
        var text = new System.Text.StringBuilder(256);
        GetWindowText(window, text, text.Capacity);
        GetWindowThreadProcessId(window, out uint pid);
        string name;
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch { name = "?"; }
        return $"0x{window:X} '{text}' ({name} {pid})";
    }

    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClass cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterShellHookWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, System.Text.StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
