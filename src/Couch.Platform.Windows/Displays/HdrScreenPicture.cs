using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.QuickMenu;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The main screen's picture while it is in HDR, through DXGI's desktop duplication (which gives the light
/// itself; GDI cuts off everything brighter than 80 nits). Reads only; one frame, then everything is let go.
/// </summary>
public static unsafe class HdrScreenPicture
{
    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidOutput5 = new("80A07424-AB52-42EB-833C-0C42FD282D98");
    private static readonly Guid IidOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");
    private static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    // Vtable slots, counted from IUnknown (d3d11.h, dxgi1_2.h, dxgi1_5.h, dxgi1_6.h).
    private const int Release_ = 2, QueryInterface_ = 0;
    private const int FactoryEnumAdapters1 = 12, AdapterEnumOutputs = 7, Output5DuplicateOutput1 = 26, Output6GetDesc1 = 27;
    private const int DuplicationAcquireNextFrame = 8, DuplicationReleaseFrame = 14;
    private const int DeviceCreateTexture2D = 5, ContextMap = 14, ContextUnmap = 15, ContextCopyResource = 47, TextureGetDesc = 10;

    private const uint Rgba16Float = 10; // DXGI_FORMAT_R16G16B16A16_FLOAT
    private const int Hdr10Space = 12; // DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020
    private const int WaitTimeout = unchecked((int)0x887A0027);
    private static readonly TimeSpan FrameWithin = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// The picture, or null with why (the main screen is not in HDR, or Windows refused). Said also on success.
    /// </summary>
    public static GamePicture? Take(out string how)
    {
        // DuplicateOutput1 wants a thread that knows each screen's own scale.
        nint before = SetThreadDpiAwarenessContext(-4);
        try { return TakeNow(out how); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException) { how = ex.GetType().Name; return null; }
        finally { if (before != 0) SetThreadDpiAwarenessContext(before); }
    }

    private static GamePicture? TakeNow(out string how)
    {
        nint factory = 0, adapter = 0, output = 0;
        try
        {
            if (CreateDXGIFactory1(IidFactory1, out factory) < 0) { how = "no DXGI"; return null; }
            for (uint a = 0; a < 16; a++)
            {
                adapter = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(factory, FactoryEnumAdapters1))(factory, a, Address(ref adapter)) < 0) break;
                for (uint o = 0; o < 16; o++)
                {
                    output = 0;
                    if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(adapter, AdapterEnumOutputs))(adapter, o, Address(ref output)) < 0) break;
                    if (Describe(output) is { Attached: not 0, Left: 0, Top: 0 } main)
                    {
                        if (main.ColorSpace != Hdr10Space) { how = "the main screen is not in HDR"; return null; }
                        return Duplicate(adapter, output, out how);
                    }
                    Let(ref output);
                }
                Let(ref adapter);
            }
            how = "no main screen found";
            return null;
        }
        finally { Let(ref output); Let(ref adapter); Let(ref factory); }
    }

    private static GamePicture? Duplicate(nint adapter, nint output, out string how)
    {
        nint output5 = 0, device = 0, context = 0, duplication = 0, resource = 0, texture = 0, copy = 0;
        bool holdsFrame = false;
        try
        {
            if (!SdrWhite(out double white)) { how = "the screen's SDR brightness could not be read"; return null; }
            if (Query(output, IidOutput5, out output5) < 0) { how = "no IDXGIOutput5"; return null; }
            int hr = D3D11CreateDevice(adapter, 0, 0, 0x20 /* BGRA */, 0, 0, 7, out device, out _, out context);
            if (hr < 0) { how = $"no device (0x{hr:X8})"; return null; }
            uint format = Rgba16Float;
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint*, nint*, int>)Slot(output5, Output5DuplicateOutput1))(output5, device, 0, 1, &format, Address(ref duplication));
            if (hr < 0) { how = $"the screen could not be read (0x{hr:X8})"; return null; }

            // The first answers may hold only the mouse pointer: a frame that was presented is the picture.
            var since = Stopwatch.StartNew();
            FrameInfo info = default;
            while (true)
            {
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, FrameInfo*, nint*, int>)Slot(duplication, DuplicationAcquireNextFrame))(duplication, 50, &info, Address(ref resource));
                if (hr >= 0)
                {
                    holdsFrame = true;
                    if (info.LastPresentTime != 0) break;
                    Let(ref resource);
                    ReleaseFrame(duplication);
                    holdsFrame = false;
                }
                else if (hr != WaitTimeout) { how = $"no frame (0x{hr:X8})"; return null; }
                if (since.Elapsed > FrameWithin) { how = "no frame in time"; return null; }
            }
            if (Query(resource, IidTexture2D, out texture) < 0) { how = "the frame is no texture"; return null; }
            TextureDesc desc;
            ((delegate* unmanaged[Stdcall]<nint, TextureDesc*, void>)Slot(texture, TextureGetDesc))(texture, &desc);
            if (desc.Format != Rgba16Float) { how = $"the frame has format {desc.Format}"; return null; }
            int w = (int)desc.Width, h = (int)desc.Height;
            desc = desc with { MipLevels = 1, ArraySize = 1, SampleCount = 1, SampleQuality = 0, Usage = 3 /* staging */, BindFlags = 0, CpuAccess = 0x20000 /* read */, Misc = 0 };
            hr = ((delegate* unmanaged[Stdcall]<nint, TextureDesc*, nint, nint*, int>)Slot(device, DeviceCreateTexture2D))(device, &desc, 0, Address(ref copy));
            if (hr < 0) { how = $"no memory for it (0x{hr:X8})"; return null; }
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(context, ContextCopyResource))(context, copy, texture);
            Mapped mapped;
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Slot(context, ContextMap))(context, copy, 0, 1 /* read */, 0, &mapped);
            if (hr < 0) { how = $"it could not be read back (0x{hr:X8})"; return null; }
            var pixels = GC.AllocateUninitializedArray<byte>(w * h * 4);
            try
            {
                var table = HdrPicture.Table(white);
                nint data = mapped.Data;
                uint pitch = mapped.RowPitch;
                Parallel.For(0, h, y => HdrPicture.Row(new ReadOnlySpan<ushort>((void*)(data + (nint)y * (nint)pitch), w * 4), pixels.AsSpan(y * w * 4, w * 4), table));
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(context, ContextUnmap))(context, copy, 0); }
            how = $"HDR, ordinary white at {white * 80:0} nits";
            return new GamePicture(w, h, pixels);
        }
        finally
        {
            Let(ref copy); Let(ref texture); Let(ref resource);
            if (holdsFrame) ReleaseFrame(duplication);
            Let(ref duplication); Let(ref context); Let(ref device); Let(ref output5);
        }
    }

    private static void ReleaseFrame(nint duplication) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(duplication, DuplicationReleaseFrame))(duplication);

    private readonly record struct Main(int Attached, int Left, int Top, int ColorSpace);

    private static Main? Describe(nint output)
    {
        if (Query(output, IidOutput6, out nint output6) < 0) return null;
        try
        {
            OutputDesc1 d;
            if (((delegate* unmanaged[Stdcall]<nint, OutputDesc1*, int>)Slot(output6, Output6GetDesc1))(output6, &d) < 0) return null;
            return new Main(d.Attached, d.Left, d.Top, d.ColorSpace);
        }
        finally { Let(ref output6); }
    }

    /// <summary>The main screen's ordinary white in units of 80 nits (Windows' "SDR content brightness").</summary>
    private static bool SdrWhite(out double white) => (white = WindowsHdr.MainScreenSdrWhite() ?? 0) > 0;

    private static nint Slot(nint thing, int slot) => (*(nint**)thing)[slot];
    private static nint* Address(ref nint local) => (nint*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref local); // locals only: they do not move

    private static int Query(nint thing, Guid iid, out nint found)
    {
        nint f = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(thing, QueryInterface_))(thing, &iid, &f);
        found = f;
        return hr;
    }

    private static void Let(ref nint thing)
    {
        if (thing != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(thing, Release_))(thing);
        thing = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut, PointerX, PointerY, PointerVisible;
        public uint MetadataBytes, PointerShapeBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, Misc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped { public nint Data; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc1
    {
        public fixed char Device[32];
        public int Left, Top, Right, Bottom, Attached, Rotation;
        public nint Monitor;
        public uint BitsPerColor;
        public int ColorSpace;
        public fixed float Numbers[11]; // primaries, white point, least, most and full-frame light
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid riid, out nint factory);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint featureLevels, uint levelCount,
        uint sdkVersion, out nint device, out int featureLevel, out nint context);
}
