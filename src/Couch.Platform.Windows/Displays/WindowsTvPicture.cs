using System.Runtime.InteropServices;
using Couch.Core.Displays;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The TV's picture for a title's own profile: its modes and
/// mode through the classic display settings calls, as WindowsDisplayModes reads them, but a
/// change may include the size; and its HDR through the display configuration's advanced colour
/// packets, as WindowsHdr reads and sets them (type 9 = get, 10 = set). The screen is found by its
/// short monitor ID: for modes among the monitors in use; for HDR by the target's device path, which
/// carries the same ID
/// (\\?\DISPLAY#HEC002F#...). A mode is shown for this session only (no CDS_UPDATEREGISTRY), so a
/// restart, or the TV switched off and on, brings its saved mode back by itself. Changes run only
/// when the agent is --live; otherwise DryRun.TvPicture stands in front of them.
/// </summary>
public sealed unsafe class WindowsTvPicture : ITvPicture
{
    private const uint DmInterlaced = 0x2;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const int GetAdvancedColorInfo = 9, GetAdvancedColorInfoSize = 32;
    private const int SetAdvancedColorState = 10, SetAdvancedColorStateSize = 24;
    private const int GetTargetName = 2, GetTargetNameSize = 420;

    private readonly WindowsDisplayModes _modes;
    private readonly IDisplayReader _reader;

    public WindowsTvPicture(IDisplayReader? reader = null)
    {
        _reader = reader ?? new WindowsDisplayReader();
        _modes = new WindowsDisplayModes(_reader);
    }

    public IReadOnlyList<DisplayMode> Modes(string monitorId) => _modes.List(monitorId);

    public DisplayMode? Mode(string monitorId) => _modes.Current(monitorId);

    public int TestMode(string monitorId, DisplayMode mode) => Change(monitorId, mode, CDS_TYPE.CDS_TEST);

    public int SetMode(string monitorId, DisplayMode mode) => Change(monitorId, mode, 0);

    public HdrState? Hdr(string monitorId)
    {
        if (Target(monitorId) is not { } t) return null;
        int state = ColorState(t);
        return state < 0 ? null : new HdrState((state & 1) != 0, (state & 2) != 0);
    }

    public int SetHdr(string monitorId, bool on)
    {
        if (Target(monitorId) is not { } t) return WindowsDisplayModes.NotInUse;
        byte* pk = stackalloc byte[64];
        Packet(pk, SetAdvancedColorStateSize, SetAdvancedColorState, t);
        *(int*)(pk + 20) = on ? 1 : 0;
        return PInvoke.DisplayConfigSetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk);
    }

    private int Change(string monitorId, DisplayMode mode, CDS_TYPE flags)
    {
        string output = _reader.Read().OutputFor(monitorId);
        if (output.Length == 0) return WindowsDisplayModes.NotInUse;
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!PInvoke.EnumDisplaySettings(output, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref dm)) return WindowsDisplayModes.Unreadable;
        dm.dmPelsWidth = (uint)mode.Width;
        dm.dmPelsHeight = (uint)mode.Height;
        dm.dmDisplayFrequency = (uint)mode.Rate.WindowsHz;
        dm.Anonymous2.dmDisplayFlags &= ~DmInterlaced;
        dm.dmFields = (DEVMODE_FIELD_FLAGS)(DmPelsWidth | DmPelsHeight | DmDisplayFrequency);
        fixed (char* name = output)
            return (int)PInvoke.ChangeDisplaySettingsEx(name, &dm, HWND.Null, flags, null);
    }

    private readonly record struct DisplayTarget(long Adapter, uint Id);

    /// <summary>The active display path whose monitor's device path names this monitor, or null.</summary>
    private static DisplayTarget? Target(string monitorId)
    {
        if (monitorId.Length == 0) return null;
        var flags = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        if (PInvoke.GetDisplayConfigBufferSizes(flags, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return null;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths + 2];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes + 2];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(flags, &numPaths, p, &numModes, m, null) != WIN32_ERROR.ERROR_SUCCESS) return null;
        }
        string wanted = "#" + monitorId + "#";
        for (int i = 0; i < numPaths; i++)
        {
            var ti = paths[i].targetInfo;
            var t = new DisplayTarget(((long)ti.adapterId.HighPart << 32) | ti.adapterId.LowPart, ti.id);
            if (DevicePath(t).Contains(wanted, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return null;
    }

    private static void Packet(byte* pk, int length, int type, DisplayTarget t)
    {
        new Span<byte>(pk, length).Clear();
        *(int*)(pk + 0) = type;
        *(int*)(pk + 4) = length;
        *(long*)(pk + 8) = t.Adapter;
        *(uint*)(pk + 16) = t.Id;
    }

    /// <summary>The advanced colour bits: 1 = HDR supported, 2 = HDR on. -1 if unreadable.</summary>
    private static int ColorState(DisplayTarget t)
    {
        byte* pk = stackalloc byte[64];
        Packet(pk, GetAdvancedColorInfoSize, GetAdvancedColorInfo, t);
        return PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk) == 0 ? *(int*)(pk + 20) : -1;
    }

    /// <summary>The monitor's device path (DISPLAYCONFIG_TARGET_DEVICE_NAME.monitorDevicePath, after
    /// the 64-character friendly name).</summary>
    private static string DevicePath(DisplayTarget t)
    {
        byte* pk = stackalloc byte[GetTargetNameSize];
        Packet(pk, GetTargetNameSize, GetTargetName, t);
        if (PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk) != 0) return "";
        return new string((char*)(pk + 164));
    }
}
