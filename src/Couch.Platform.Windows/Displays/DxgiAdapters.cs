using System.Runtime.InteropServices;
using Couch.Core.Video;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The graphics cards, read from DXGI (CreateDXGIFactory1, EnumAdapters1, GetDesc1): name and
/// vendor ID only. Read only: nothing is created on the card and nothing is changed. Used to
/// tell whether RTX Video can run.
/// </summary>
public static unsafe class DxgiAdapters
{
    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    // Vtable slots: IUnknown 0-2, IDXGIObject 3-6, IDXGIFactory 7-11, IDXGIFactory1.EnumAdapters1 = 12.
    private const int EnumAdapters1Slot = 12;
    // IUnknown 0-2, IDXGIObject 3-6, IDXGIAdapter 7-9, IDXGIAdapter1.GetDesc1 = 10.
    private const int GetDesc1Slot = 10;
    private const int ReleaseSlot = 2;
    private const uint SoftwareAdapterFlag = 2; // DXGI_ADAPTER_FLAG_SOFTWARE
    private const int NotFound = unchecked((int)0x887A0002); // DXGI_ERROR_NOT_FOUND

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out nint factory);

    /// <summary>The hardware adapters in DXGI's order (the first drives the main screen); empty when DXGI cannot be read.</summary>
    public static IReadOnlyList<GpuInfo> Read()
    {
        var list = new List<GpuInfo>();
        if (CreateDXGIFactory1(IidFactory1, out nint factory) < 0 || factory == 0) return list;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(factory, EnumAdapters1Slot);
            for (uint i = 0; i < 16; i++)
            {
                nint adapter;
                int hr = enumAdapters(factory, i, &adapter);
                if (hr == NotFound || hr < 0 || adapter == 0) break;
                try
                {
                    var getDesc = (delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(adapter, GetDesc1Slot);
                    nint buffer = Marshal.AllocHGlobal(Marshal.SizeOf<AdapterDesc1>());
                    try
                    {
                        if (getDesc(adapter, buffer) < 0) continue;
                        var d = Marshal.PtrToStructure<AdapterDesc1>(buffer);
                        if ((d.Flags & SoftwareAdapterFlag) != 0) continue;
                        list.Add(new GpuInfo((d.Description ?? "").Trim(), d.VendorId));
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
        return list;
    }

    /// <summary>The card the player draws on: the first hardware adapter, or null.</summary>
    public static GpuInfo? Primary()
    {
        try { return Read().FirstOrDefault(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException) { return null; }
    }

    private static nint Slot(nint com, int slot) => (*(nint**)com)[slot];

    private static void Release(nint com) => ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(com, ReleaseSlot))(com);
}
