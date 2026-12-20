using System.Runtime.InteropServices;

namespace Couch.Media.Playback.Mpv;

/// <summary>
/// libmpv's render API in its software form (mpv/render.h, MPV_RENDER_API_TYPE_SW): mpv decodes
/// and scales the picture, and <see cref="Render"/> draws the newest frame into memory the caller
/// owns, so the shell can lay it under its own scrims like any picture (a native video window
/// would always sit on top of them). Only the five calls the preview needs. Not thread-safe:
/// one thread renders; <see cref="Updated"/> may come on any of mpv's threads.
/// </summary>
public sealed class MpvSoftwareRender : IDisposable
{
    // mpv_render_param_type values (render.h).
    private const int ParamInvalid = 0, ParamApiType = 1, ParamBlockForTargetTime = 12, ParamSwSize = 17, ParamSwFormat = 18, ParamSwStride = 19, ParamSwPointer = 20;

    /// <summary>MPV_RENDER_UPDATE_FRAME: a new frame is ready to render.</summary>
    private const ulong UpdateFrame = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RenderParam
    {
        public int Type;
        public IntPtr Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CreateFn(out IntPtr ctx, IntPtr mpv, [In] RenderParam[] param);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int RenderFn(IntPtr ctx, [In] RenderParam[] param);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong UpdateFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetUpdateCallbackFn(IntPtr ctx, UpdateCallback callback, IntPtr callbackCtx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UpdateCallback(IntPtr callbackCtx);

    private readonly FreeFn _free;
    private readonly RenderFn _render;
    private readonly UpdateFn _update;
    private readonly SetUpdateCallbackFn _setCallback;
    private readonly UpdateCallback _callback; // kept alive while mpv holds it
    private IntPtr _ctx;

    internal MpvSoftwareRender(IntPtr lib, IntPtr mpv)
    {
        T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
        var create = Get<CreateFn>("mpv_render_context_create");
        _free = Get<FreeFn>("mpv_render_context_free");
        _render = Get<RenderFn>("mpv_render_context_render");
        _update = Get<UpdateFn>("mpv_render_context_update");
        _setCallback = Get<SetUpdateCallbackFn>("mpv_render_context_set_update_callback");
        IntPtr sw = Marshal.StringToCoTaskMemUTF8("sw");
        try
        {
            int code = create(out _ctx, mpv, [new() { Type = ParamApiType, Data = sw }, new() { Type = ParamInvalid }]);
            if (code < 0 || _ctx == IntPtr.Zero) throw new MpvException($"mpv render context (sw) could not be made ({code}); this libmpv may be too old", code);
        }
        finally { Marshal.FreeCoTaskMem(sw); }
        _callback = _ => Updated?.Invoke();
        _setCallback(_ctx, _callback, IntPtr.Zero);
    }

    /// <summary>mpv has something new (a frame, usually). Comes on mpv's own thread: only signal, never render here.</summary>
    public event Action? Updated;

    /// <summary>True when a new frame is waiting to be rendered (mpv_render_context_update).</summary>
    public bool FrameWaiting() => _ctx != IntPtr.Zero && (_update(_ctx) & UpdateFrame) != 0;

    /// <summary>
    /// Draws the newest frame, scaled to <paramref name="width"/> x <paramref name="height"/>, as
    /// 32-bit BGRx ("bgr0") into <paramref name="buffer"/> (rows <paramref name="stride"/> bytes apart,
    /// a multiple of 64 for mpv's fast path). Never waits for the frame's display time.
    /// </summary>
    public void Render(IntPtr buffer, int width, int height, int stride)
    {
        if (_ctx == IntPtr.Zero) throw new ObjectDisposedException(nameof(MpvSoftwareRender));
        var size = GCHandle.Alloc(new[] { width, height }, GCHandleType.Pinned);
        var strideBox = GCHandle.Alloc(new[] { (nuint)stride }, GCHandleType.Pinned);
        var block = GCHandle.Alloc(new[] { 0 }, GCHandleType.Pinned);
        IntPtr format = Marshal.StringToCoTaskMemUTF8("bgr0");
        try
        {
            int code = _render(_ctx,
            [
                new() { Type = ParamSwSize, Data = size.AddrOfPinnedObject() },
                new() { Type = ParamSwFormat, Data = format },
                new() { Type = ParamSwStride, Data = strideBox.AddrOfPinnedObject() },
                new() { Type = ParamSwPointer, Data = buffer },
                new() { Type = ParamBlockForTargetTime, Data = block.AddrOfPinnedObject() },
                new() { Type = ParamInvalid },
            ]);
            if (code < 0) throw new MpvException($"mpv render (sw) failed ({code})", code);
        }
        finally
        {
            Marshal.FreeCoTaskMem(format);
            size.Free();
            strideBox.Free();
            block.Free();
        }
    }

    /// <summary>mpv_render_context_free: before the mpv instance is destroyed.</summary>
    public void Dispose()
    {
        var ctx = Interlocked.Exchange(ref _ctx, IntPtr.Zero);
        if (ctx == IntPtr.Zero) return;
        Updated = null;
        _free(ctx);
    }
}
