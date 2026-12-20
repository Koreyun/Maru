using Avalonia;
using Avalonia.Controls;

namespace Couch.Shell.Capture;

/// <summary>
/// The capture modes' own window only hosts the pages; the pictures are rendered offscreen
/// (RenderTargetBitmap). It is placed far outside every screen, without a frame, a taskbar
/// button or activation, so a capture never shows anything on the desk or the TV and never
/// takes focus from what the person is doing.
/// </summary>
internal static class OffScreen
{
    public static void Place(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowDecorations = WindowDecorations.None;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(-32000, -32000);
    }
}
