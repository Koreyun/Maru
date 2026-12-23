using System.Diagnostics;
using Couch.Core.Input;
using Couch.Core.QuickMenu;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Couch.Platform.Windows.Desktop;

/// <summary>
/// The window in front, for the quick menu: which one it is, and putting one in front.
/// Windows only lets the program the user last used move the focus, so by default an Alt tap
/// comes first when another program is in front (Core AltTap: never Alt alone, which would leave
/// Edge listening for its toolbar instead of the page); it is the QuickMenuTapAltForFocus setting and can
/// be switched off.
/// </summary>
public sealed unsafe class WindowsForeground(bool tapAltForFocus) : IForegroundWindows, IDisposable
{
    private static HWND H(nint h) => new((void*)h);

    // ---- the last app in front before one of Windows' switchers came up ----
    // Holding View + Menu opens Windows' recent-windows list on some Windows 11 builds, and the
    // app under it in the Z order is then already the one it would switch to. A foreground hook
    // remembers the last ordinary window in front instead.

    private delegate void WinEventProc(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint pid, uint thread, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
    private const uint EventSystemForeground = 0x0003, OutOfContext = 0x0000;

    private WinEventProc? _proc;
    private nint _hook;
    private nint _lastApp;
    private Func<nint, bool>? _ignore;

    /// <summary>
    /// Starts remembering the last ordinary window in front (not a switcher, not one that
    /// <paramref name="ignore"/> names). Call on a thread with a message loop (the interface thread).
    /// </summary>
    public void RememberForeground(Func<nint, bool> ignore)
    {
        if (_hook != 0) return;
        _ignore = ignore;
        _proc = (_, _, hwnd, idObject, _, _, _) => { if (idObject == 0) Seen(hwnd); };
        _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, _proc, 0, 0, OutOfContext);
        Seen(Foreground());
    }

    private void Seen(nint hwnd)
    {
        if (hwnd == 0 || !Exists(hwnd) || IsSwitcher(hwnd)) return;
        if (_ignore?.Invoke(hwnd) == true) return;
        _lastApp = hwnd;
    }

    public void Dispose()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
    }

    public nint Foreground() => (nint)PInvoke.GetForegroundWindow().Value;

    public bool Exists(nint window) => window != 0 && PInvoke.IsWindow(H(window));

    public bool BringToFront(nint window)
    {
        if (!Exists(window)) return false;
        if (PInvoke.IsIconic(H(window))) PInvoke.ShowWindow(H(window), SHOW_WINDOW_CMD.SW_RESTORE);
        uint front;
        PInvoke.GetWindowThreadProcessId(PInvoke.GetForegroundWindow(), &front);
        return AltTap.Ask(tapAltForFocus, front == (uint)Environment.ProcessId, TapAlt, () => PInvoke.SetForegroundWindow(H(window)));
    }

    /// <summary>The Alt tap (Core AltTap), also the loading screen's.</summary>
    internal static void TapAlt()
    {
        foreach (var (key, up) in AltTap.Keys) PInvoke.keybd_event(key, 0, up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0, 0);
    }

    public nint UnderSwitcher(nint window)
    {
        if (!Exists(window) || !IsSwitcher(window)) return window;
        // The app that was in front before the switcher came up, when it is still open.
        if (_lastApp != 0 && Exists(_lastApp) && PInvoke.IsWindowVisible(H(_lastApp)) && !PInvoke.IsIconic(H(_lastApp))) return _lastApp;
        // GW_HWNDNEXT walks down the Z order: the first ordinary app window under the switcher.
        for (HWND h = PInvoke.GetWindow(H(window), GET_WINDOW_CMD.GW_HWNDNEXT); h.Value != null; h = PInvoke.GetWindow(h, GET_WINDOW_CMD.GW_HWNDNEXT))
        {
            if (!PInvoke.IsWindowVisible(h) || PInvoke.IsIconic(h) || PInvoke.GetWindowTextLength(h) == 0) continue;
            if ((PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & 0x80) != 0) continue; // tool windows
            if (PInvoke.GetWindow(h, GET_WINDOW_CMD.GW_OWNER).Value != null) continue;           // owned dialogs
            uint pid;
            PInvoke.GetWindowThreadProcessId(h, &pid);
            if (_ignore?.Invoke((nint)h.Value) == true || string.Equals(ProcessName(pid), "explorer", StringComparison.OrdinalIgnoreCase)) continue;
            return (nint)h.Value;
        }
        return 0;
    }

    private bool IsSwitcher(nint window)
    {
        uint pid;
        PInvoke.GetWindowThreadProcessId(H(window), &pid);
        Span<char> cls = stackalloc char[80];
        int c = PInvoke.GetClassName(H(window), cls);
        Span<char> title = stackalloc char[256];
        int t = PInvoke.GetWindowText(H(window), title);
        return SystemSwitcher.Is(ProcessName(pid), new string(cls[..Math.Max(0, c)]), new string(title[..Math.Max(0, t)]));
    }

    /// <summary>
    /// The process's name ("explorer"), as Process.ProcessName gives it. Read from the program's
    /// path with the least access first: Process.ProcessName lists every process on the PC to
    /// find one (3 ms each with 430 running, on the interface thread at every change of the window
    /// in front and four times per quick menu; this is 0.02 ms). A process that will not be opened
    /// that way (a protected one) is asked the old way.
    /// </summary>
    public static string ProcessName(uint pid) => NameFromPath(pid) ?? SlowName(pid, "");

    private static string SlowName(uint pid, string unknown)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return unknown; }
    }

    private static string? NameFromPath(uint pid)
    {
        if (pid == 0) return null;
        nint h = OpenProcess(QueryLimitedInformation, false, pid);
        if (h == 0) return null;
        try
        {
            Span<char> buffer = stackalloc char[1024];
            int size = buffer.Length;
            fixed (char* b = buffer)
                if (!QueryFullProcessImageNameW(h, 0, b, ref size) || size <= 0) return null;
            return ShortName(buffer[..size]);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>
    /// A program's path named as Process.ProcessName names it: the file's name with ".exe" taken
    /// off and any other extension kept ("Foo.Bar.exe" is "Foo.Bar", "saver.scr" stays "saver.scr").
    /// Path.GetFileNameWithoutExtension also took off ".scr" or ".com".
    /// </summary>
    public static string ShortName(ReadOnlySpan<char> path)
    {
        int slash = path.LastIndexOfAny('\\', '/');
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4].ToString() : name.ToString();
    }

    private const uint QueryLimitedInformation = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, char* name, ref int size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    public string Describe(nint window)
    {
        if (!Exists(window)) return $"0x{window:X} (gone)";
        Span<char> buffer = stackalloc char[256];
        int n = PInvoke.GetWindowText(H(window), buffer);
        uint pid;
        PInvoke.GetWindowThreadProcessId(H(window), &pid);
        string name = NameFromPath(pid) ?? SlowName(pid, "?");
        return $"0x{window:X} '{new string(buffer[..Math.Max(0, n)])}' ({name} {pid})";
    }
}
