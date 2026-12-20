using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Couch.Platform.Windows.Desktop;

/// <summary>
/// Sizes a window past the edge of its screen, which Windows normally refuses (it clamps a
/// window to the desktop when it is moved or sized). Only the navigation profile uses it
/// (<c>Maru.exe --profile-nav FILE --profile-4k</c>), to make the shell draw a full
/// 3840 x 2160 frame on a 1440p desk monitor, as it does on the 4K TV.
/// </summary>
public static unsafe class WindowBounds
{
    /// <summary>Moves and sizes the window in physical pixels without asking it first (no clamping), and without activating it.</summary>
    public static bool Force(nint hwnd, int x, int y, int width, int height) =>
        PInvoke.SetWindowPos(new HWND((void*)hwnd), HWND.Null, x, y, width, height,
            SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

    /// <summary>The window's outer size in physical pixels, or (0, 0).</summary>
    public static (int Width, int Height) Size(nint hwnd)
    {
        if (!PInvoke.GetWindowRect(new HWND((void*)hwnd), out RECT r)) return (0, 0);
        return (r.right - r.left, r.bottom - r.top);
    }
}
