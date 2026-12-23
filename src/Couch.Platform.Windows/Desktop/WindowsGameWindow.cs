using System.Runtime.InteropServices;
using Couch.Core.QuickMenu;

namespace Couch.Platform.Windows.Desktop;

/// <summary>The game's picture and whether it is minimised, for the quick menu. Reads only.</summary>
public sealed class WindowsGameWindow : IGameWindow
{
    public bool Minimised(nint window) => IsIconic(window);

    public GamePicture? Take(nint window)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1); // the main screen, from 0,0
        if (window == 0 || IsIconic(window) || !GetWindowRect(window, out var r)) return null;
        if (r.Left > 0 || r.Top > 0 || r.Right < w || r.Bottom < h) return null;
        // An HDR screen first (GDI would cut its bright parts off); an ordinary one as it is.
        if (Displays.HdrScreenPicture.Take(out string how) is { } hdr && hdr.Width == w && hdr.Height == h) return hdr with { How = how };
        nint screen = GetDC(0);
        if (screen == 0) return null;
        nint dc = 0, bitmap = 0, old = 0;
        try
        {
            dc = CreateCompatibleDC(screen);
            // Straight into memory this program can read: no second copy out of the graphics card's.
            var info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(screen, ref info, 0, out nint bits, 0, 0);
            if (dc == 0 || bitmap == 0 || bits == 0) return null;
            old = SelectObject(dc, bitmap);
            bool copied = BitBlt(dc, 0, 0, w, h, screen, 0, 0, SrcCopy);
            GdiFlush();
            SelectObject(dc, old);
            if (!copied) return null;
            var pixels = GC.AllocateUninitializedArray<byte>(w * h * 4);
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new GamePicture(w, h, pixels) { How = "plain copy: " + how };
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            _ = ReleaseDC(0, screen);
        }
    }

    private const uint SrcCopy = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPerMeter, YPerMeter;
        public uint ColorsUsed, ColorsImportant, FirstColor;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint how);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint thing);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
