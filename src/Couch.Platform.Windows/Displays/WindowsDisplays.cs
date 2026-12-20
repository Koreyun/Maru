using System.Runtime.InteropServices;
using Couch.Core.Displays;
using Couch.Core.Session;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The whole screen arrangement in one step, through Windows' display configuration API.
/// Ported from CouchNative.SnapshotDisplays, RestoreDisplays, CurrentTopology and SetTopology
/// in prototype/CouchMode.ps1. The snapshot format is the script's: path count, mode count,
/// then the raw path and mode records, so captures stay byte-for-byte comparable.
/// </summary>
public sealed unsafe class WindowsDisplays : IDisplays
{
    private const QUERY_DISPLAY_CONFIG_FLAGS OnlyActivePaths = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
    private const QUERY_DISPLAY_CONFIG_FLAGS DatabaseCurrent = QUERY_DISPLAY_CONFIG_FLAGS.QDC_DATABASE_CURRENT;

    // apply | use supplied config | save to database | allow changes  (0x80 | 0x20 | 0x200 | 0x400)
    private const SET_DISPLAY_CONFIG_FLAGS RestoreFlags =
        SET_DISPLAY_CONFIG_FLAGS.SDC_APPLY | SET_DISPLAY_CONFIG_FLAGS.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
        SET_DISPLAY_CONFIG_FLAGS.SDC_SAVE_TO_DATABASE | SET_DISPLAY_CONFIG_FLAGS.SDC_ALLOW_CHANGES;

    // The script hard-coded these sizes; check them once so a layout change can never write junk.
    private static readonly int PathSize = sizeof(DISPLAYCONFIG_PATH_INFO);
    private static readonly int ModeSize = sizeof(DISPLAYCONFIG_MODE_INFO);

    private readonly WindowsDisplayReader _reader = new();

    public DisplayReport Read() => _reader.Read();

    public byte[]? Snapshot()
    {
        if (PathSize != 72 || ModeSize != 64) return null;
        if (PInvoke.GetDisplayConfigBufferSizes(OnlyActivePaths, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return null;
        if (numPaths == 0) return null;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths + 2];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes + 2];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(OnlyActivePaths, &numPaths, p, &numModes, m, null) != WIN32_ERROR.ERROR_SUCCESS) return null;
            int pathBytes = (int)numPaths * PathSize, modeBytes = (int)numModes * ModeSize;
            var data = new byte[8 + pathBytes + modeBytes];
            BitConverter.GetBytes(numPaths).CopyTo(data, 0);
            BitConverter.GetBytes(numModes).CopyTo(data, 4);
            Marshal.Copy((IntPtr)p, data, 8, pathBytes);
            if (modeBytes > 0) Marshal.Copy((IntPtr)m, data, 8 + pathBytes, modeBytes);
            return data;
        }
    }

    /// <summary>0 on success, else the Windows error (87 usually means a capture from before a restart).</summary>
    public int Restore(byte[] data)
    {
        if (data is null || data.Length < 8) return -1;
        uint numPaths = BitConverter.ToUInt32(data, 0), numModes = BitConverter.ToUInt32(data, 4);
        int pathBytes = (int)numPaths * PathSize, modeBytes = (int)numModes * ModeSize;
        if (numPaths == 0 || data.Length != 8 + pathBytes + modeBytes) return -2;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths];
        var modes = new DISPLAYCONFIG_MODE_INFO[Math.Max(numModes, 1)];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            Marshal.Copy(data, 8, (IntPtr)p, pathBytes);
            if (modeBytes > 0) Marshal.Copy(data, 8 + pathBytes, (IntPtr)m, modeBytes);
            return PInvoke.SetDisplayConfig(numPaths, p, numModes, numModes > 0 ? m : null, RestoreFlags);
        }
    }

    public uint CurrentTopology()
    {
        if (PInvoke.GetDisplayConfigBufferSizes(DatabaseCurrent, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return 0;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths + 1];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes + 1];
        DISPLAYCONFIG_TOPOLOGY_ID topology = 0;
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(DatabaseCurrent, &numPaths, p, &numModes, m, &topology) != WIN32_ERROR.ERROR_SUCCESS) return 0;
        }
        return (uint)topology;
    }

    /// <summary>Same as picking a Win+P preset. 0 on success.</summary>
    public int SetTopology(uint topology) =>
        PInvoke.SetDisplayConfig(0, null, 0, null, (SET_DISPLAY_CONFIG_FLAGS)topology | SET_DISPLAY_CONFIG_FLAGS.SDC_APPLY);
}
