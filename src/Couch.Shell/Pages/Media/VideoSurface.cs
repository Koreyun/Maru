using System;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// A native child window inside the shell window for mpv to draw into: Avalonia's
/// NativeControlHost makes the window (its default child, so the shell calls no Windows API
/// itself), and its handle is given to mpv as "wid". mpv then renders with its own GPU output
/// (gpu-next, the one that does HDR), not through Avalonia.
///
/// Why a child window and not mpv's render API (mpv_render_context drawing into an Avalonia
/// OpenGL surface): with "wid" mpv owns a D3D11 swap chain, so it can switch it to HDR10 and
/// pass the film's colour space to Windows (target-colorspace-hint), time frames to the
/// display itself (display-sync, no UI-thread stalls), and decode and present on the GPU with
/// no copy. The render API would draw into Avalonia's 8-bit SDR composition through GL
/// interop (ANGLE on Windows): no HDR, frame pacing tied to the UI thread, and more code that
/// has to be right. The price is airspace: nothing Avalonia draws can sit on top of it.
///
/// A native child window is always drawn above Avalonia's own content in the same window, so
/// the player's overlay is drawn by mpv itself, inside the video (<see cref="MpvOverlayPresenter"/>);
/// a transparent owned window on top (<see cref="PlayerOverlayWindow"/>) is the fallback, and
/// is not seen over full-screen video on the TV.
/// </summary>
public sealed class VideoSurface : NativeControlHost
{
    /// <summary>The child window exists (raised on the UI thread, after layout).</summary>
    public event Action<long>? HandleCreated;

    /// <summary>The child window is about to be destroyed: mpv must let go of it first.</summary>
    public event Action? HandleDestroying;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        long value = handle.Handle.ToInt64();
        Dispatcher.UIThread.Post(() => HandleCreated?.Invoke(value));
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        HandleDestroying?.Invoke();
        base.DestroyNativeControlCore(control);
    }
}
