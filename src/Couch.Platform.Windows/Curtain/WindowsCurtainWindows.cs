using System.Diagnostics;
using Couch.Core.Curtain;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Couch.Platform.Windows.Curtain;

/// <summary>The Win32 side of the loading screen's window rules (CurtainDirector).</summary>
public sealed unsafe class WindowsCurtainWindows : ICurtainWindows
{
    private static HWND H(nint h) => new((void*)h);

    public nint Foreground() => (nint)PInvoke.GetForegroundWindow().Value;

    public int ProcessId(nint h)
    {
        uint pid;
        PInvoke.GetWindowThreadProcessId(H(h), &pid);
        return (int)pid;
    }

    public string ClassName(nint h)
    {
        Span<char> buffer = stackalloc char[80];
        int n = PInvoke.GetClassName(H(h), buffer);
        return n > 0 ? new string(buffer[..n]) : "";
    }

    public bool IsWindow(nint h) => h != 0 && PInvoke.IsWindow(H(h));
    public bool IsVisible(nint h) => PInvoke.IsWindowVisible(H(h));
    public bool IsIconic(nint h) => PInvoke.IsIconic(H(h));

    public WindowRect? Rect(nint h) =>
        PInvoke.GetWindowRect(H(h), out RECT r) ? new WindowRect(r.left, r.top, r.right, r.bottom) : null;

    public nint Owner(nint h) => (nint)PInvoke.GetWindow(H(h), GET_WINDOW_CMD.GW_OWNER).Value;

    public bool IsToolWindow(nint h) => (PInvoke.GetWindowLong(H(h), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & 0x80) != 0;

    public int TitleLength(nint h) => PInvoke.GetWindowTextLength(H(h));

    public string Title(nint h)
    {
        Span<char> buffer = stackalloc char[256];
        int n = PInvoke.GetWindowText(H(h), buffer);
        return n > 0 ? new string(buffer[..n]) : "";
    }

    public IReadOnlyList<nint> TopLevelWindows()
    {
        var list = new List<nint>();
        PInvoke.EnumWindows((h, _) => { list.Add((nint)h.Value); return true; }, 0);
        return list;
    }

    public string ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch { return ""; }
    }

    public bool ProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    public bool HasVisibleWindow(int pid)
    {
        bool found = false;
        PInvoke.EnumWindows((h, _) =>
        {
            if (!PInvoke.IsWindowVisible(h)) return true;
            uint p;
            PInvoke.GetWindowThreadProcessId(h, &p);
            if ((int)p == pid) { found = true; return false; }
            return true;
        }, 0);
        return found;
    }

    public void Kill(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill();
    }

    private static void TapAlt()
    {
        // Tap Alt so Windows allows the focus change.
        PInvoke.keybd_event(0x12, 0, 0, 0);
        PInvoke.keybd_event(0x12, 0, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP, 0);
    }

    public void BringToFront(nint h)
    {
        TapAlt();
        if (PInvoke.IsIconic(H(h))) PInvoke.ShowWindow(H(h), SHOW_WINDOW_CMD.SW_RESTORE);
        PInvoke.SetForegroundWindow(H(h));
    }

    public void RestoreMainWindow(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            nint h = p.MainWindowHandle;
            if (h == 0) return;
            TapAlt();
            PInvoke.ShowWindow(H(h), SHOW_WINDOW_CMD.SW_RESTORE);
            PInvoke.SetForegroundWindow(H(h));
        }
        catch { }
    }

    public void PlaceBehind(nint h, nint behind)
    {
        const SET_WINDOW_POS_FLAGS NoMoveNoSizeNoActivate =
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
        if (PInvoke.SetWindowPos(H(h), H(behind), 0, 0, 0, 0, NoMoveNoSizeNoActivate)) return;
        // Windows refuses some games' windows as the one to go under: then to the bottom of the Z
        // order, which is under the game too.
        PInvoke.SetWindowPos(H(h), new HWND((void*)1), 0, 0, 0, 0, NoMoveNoSizeNoActivate);
    }

    public void SetTopmost(nint h, bool topmost)
    {
        const SET_WINDOW_POS_FLAGS NoMoveNoSizeNoActivate =
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
        PInvoke.SetWindowPos(H(h), new HWND((void*)(topmost ? -1 : -2)), 0, 0, 0, 0, NoMoveNoSizeNoActivate);
    }
}
