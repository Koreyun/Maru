using System.Runtime.InteropServices;
using Couch.Core.Desktop;
using Couch.Core.Session;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Couch.Platform.Windows.Desktop;

/// <summary>
/// Desk windows, the minimize/maximize animation setting and the pointer. Ported from
/// CouchNative.SaveWindows, RestoreWindows, GetMinAnimate, SetMinAnimate, WakeDisplay,
/// ParkCursor and CenterCursor in prototype/CouchMode.ps1.
/// </summary>
public sealed unsafe class WindowsDesktop : IDesktop
{
    private const int ToolWindow = 0x80; // WS_EX_TOOLWINDOW

    /// <summary>Every visible, titled, non-tool window, front-most first.</summary>
    public IReadOnlyList<string> SaveWindows()
    {
        var list = new List<string>();
        PInvoke.EnumWindows((h, _) =>
        {
            if (!PInvoke.IsWindowVisible(h)) return true;
            if (PInvoke.GetWindowTextLength(h) == 0) return true;
            if ((PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE) & ToolWindow) != 0) return true;
            var wp = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
            if (!PInvoke.GetWindowPlacement(h, ref wp)) return true;
            var r = wp.rcNormalPosition;
            list.Add(new WindowLine((long)(nint)h.Value, (uint)wp.showCmd, r.left, r.top, r.right, r.bottom)
            {
                Snapped = Arranged(h) && PInvoke.GetWindowRect(h, out var at) ? (at.left, at.top, at.right, at.bottom) : null,
            }.ToString());
            return true;
        }, 0);
        return list;
    }

    // IsWindowArranged is in user32 from build 20348 only: on Windows 10 every window counts as not
    // snapped, as before, instead of the missing entry point losing the whole list.
    private static readonly bool CanAskArranged = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);

    private static bool Arranged(HWND h)
    {
        if (!CanAskArranged) return false;
        try { return PInvoke.IsWindowArranged(h); }
        catch (EntryPointNotFoundException) { return false; }
    }

    // A window that is moved waits for its program. One that does not answer would hold the
    // whole way back to the desk, so it is asked first and passed over, and one
    // that stops answering in between is left behind after a moment.
    private const uint AnswerMs = 500;
    private static readonly TimeSpan MoveLimit = TimeSpan.FromSeconds(3);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint w, nint l, uint flags, uint timeoutMs, out nint result);

    private static bool Answers(nint window) =>
        SendMessageTimeout(window, 0 /* WM_NULL */, 0, 0, 0x0002 /* SMTO_ABORTIFHUNG */, AnswerMs, out _) != 0
        || !PInvoke.IsWindow(new HWND((void*)window)); // gone: passed over as such below

    private static string Owner(HWND h)
    {
        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(h, &pid);
        return $"{WindowsForeground.ProcessName(pid)} {pid}";
    }

    public IReadOnlyList<string> NotAnswering { get; private set; } = [];

    public int RestoreWindows(IReadOnlyList<string> lines)
    {
        int done = 0;
        var stuck = new List<string>();
        foreach (var w in WindowLine.InRestoreOrder(lines))
        {
            nint window = (nint)w.Handle;
            if (!Answers(window)) { stuck.Add(Owner(new HWND((void*)window))); continue; }
            int moved = 0;
            if (TimeLimit.Run(() => moved = RestoreOne([w]), MoveLimit)) done += moved;
            else stuck.Add(Owner(new HWND((void*)window)));
        }
        NotAnswering = stuck;
        return done;
    }

    private static int RestoreOne(IReadOnlyList<WindowLine> one)
    {
        int done = 0;
        foreach (var w in one)
        {
            try
            {
                var h = new HWND((void*)(nint)w.Handle);
                if (!PInvoke.IsWindow(h)) continue;
                var wp = new WINDOWPLACEMENT { length = (uint)sizeof(WINDOWPLACEMENT) };
                if (!PInvoke.GetWindowPlacement(h, ref wp)) continue;
                // A minimized window Windows will open maximized again keeps that: with no flags it
                // came back from the taskbar at its normal size.
                // Snapped, and Windows has kept it there: only its place in the stack, or it would come unsnapped.
                if (w.Snapped is { } still && Arranged(h) && PInvoke.GetWindowRect(h, out var now)
                    && (now.left, now.top, now.right, now.bottom) == still)
                {
                    if (PInvoke.SetWindowPos(h, HWND.Null, 0, 0, 0, 0, SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE)) done++;
                    continue;
                }
                wp.flags = w.State == 2 ? wp.flags & WINDOWPLACEMENT_FLAGS.WPF_RESTORETOMAXIMIZED : 0;
                wp.showCmd = (SHOW_WINDOW_CMD)w.RestoreShowCommand;
                wp.rcNormalPosition = new RECT { left = w.Left, top = w.Top, right = w.Right, bottom = w.Bottom };
                if (!PInvoke.SetWindowPlacement(h, wp)) continue;
                done++;
                // Its normal place is the one from before the snap; this is where it stood.
                if (w.Snapped is { } s)
                    PInvoke.SetWindowPos(h, HWND.Null, s.Left, s.Top, s.Right - s.Left, s.Bottom - s.Top, SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }
            catch { }
        }
        return done;
    }

    /// <summary>Windows' "animate windows when minimizing and maximizing": 1 on, 0 off, -1 unknown.</summary>
    public int GetMinAnimate()
    {
        var info = new ANIMATIONINFO { cbSize = (uint)sizeof(ANIMATIONINFO) };
        if (!PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETANIMATION, info.cbSize, &info, 0)) return -1;
        return info.iMinAnimate != 0 ? 1 : 0;
    }

    /// <summary>Changes it for this sign-in session only (nothing is written to the profile).</summary>
    public void SetMinAnimate(int value)
    {
        var info = new ANIMATIONINFO { cbSize = (uint)sizeof(ANIMATIONINFO), iMinAnimate = value };
        PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETANIMATION, info.cbSize, &info, 0);
    }

    /// <summary>Moves the mouse one pixel and back so sleeping screens turn on.</summary>
    public void WakeDisplay()
    {
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, 1, 0, 0);
        PInvoke.mouse_event(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, 0, -1, 0, 0);
    }

    /// <summary>Tucks the pointer into the bottom-right corner of the desktop.</summary>
    public void ParkCursor() => PInvoke.SetCursorPos(30000, 30000);

    public (int X, int Y)? PointerAt() => PInvoke.GetCursorPos(out var at) ? (at.X, at.Y) : null;

    public bool MovePointer(int x, int y) =>
        !PInvoke.MonitorFromPoint(new System.Drawing.Point(x, y), global::Windows.Win32.Graphics.Gdi.MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONULL).IsNull
        && PInvoke.SetCursorPos(x, y);

    public void CenterCursor() =>
        PInvoke.SetCursorPos(PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) / 2, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN) / 2);
}
