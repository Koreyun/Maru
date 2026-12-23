using System.Runtime.InteropServices;
using Couch.Core.Session;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// HDR state per screen, and the HDR off/on refresh. Ported from CouchNative.RefreshHdr in
/// prototype/CouchMode.ps1, keeping its raw request packets (type 9 = get advanced colour
/// info, 10 = set advanced colour state; the state word sits after the 20-byte header).
/// See docs/LESSONS.md: after a game on the TV, an HDR desk monitor comes back choppy until
/// HDR is switched off and on again. Used only when the RefreshHdrOnReturn setting is on.
/// </summary>
public sealed unsafe class WindowsHdr : IHdr
{
    private const int GetAdvancedColorInfo = 9, GetAdvancedColorInfoSize = 32;
    private const int SetAdvancedColorState = 10, SetAdvancedColorStateSize = 24;
    private const int GetTargetName = 2, GetTargetNameSize = 420;

    private readonly record struct Target(long Adapter, uint Id);

    private static List<Target>? ActiveTargets()
    {
        var flags = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        if (PInvoke.GetDisplayConfigBufferSizes(flags, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return null;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths + 2];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes + 2];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(flags, &numPaths, p, &numModes, m, null) != WIN32_ERROR.ERROR_SUCCESS) return null;
        }
        var list = new List<Target>();
        for (int i = 0; i < numPaths; i++)
        {
            var t = paths[i].targetInfo;
            long adapter = ((long)t.adapterId.HighPart << 32) | t.adapterId.LowPart;
            list.Add(new Target(adapter, t.id));
        }
        return list;
    }

    private static void Packet(byte* pk, int length, int type, Target t)
    {
        new Span<byte>(pk, length).Clear();
        *(int*)(pk + 0) = type;
        *(int*)(pk + 4) = length;
        *(long*)(pk + 8) = t.Adapter;
        *(uint*)(pk + 16) = t.Id;
    }

    private static int Get(byte* pk) => PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk);
    private static int Set(byte* pk) => PInvoke.DisplayConfigSetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk);

    /// <summary>The advanced colour bits: 1 = HDR supported, 2 = HDR on. -1 if unreadable.</summary>
    private static int ColorState(Target t)
    {
        byte* pk = stackalloc byte[64];
        Packet(pk, GetAdvancedColorInfoSize, GetAdvancedColorInfo, t);
        return Get(pk) == 0 ? *(int*)(pk + 20) : -1;
    }

    private const int GetSdrWhiteLevel = 11, GetSdrWhiteLevelSize = 24;

    /// <summary>The main screen's ordinary white in units of 80 nits (the "SDR content brightness" slider), or null.</summary>
    public static double? MainScreenSdrWhite()
    {
        var flags = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        if (PInvoke.GetDisplayConfigBufferSizes(flags, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return null;
        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths + 2];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes + 2];
        fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
        {
            if (PInvoke.QueryDisplayConfig(flags, &numPaths, p, &numModes, m, null) != WIN32_ERROR.ERROR_SUCCESS) return null;
        }
        byte* pk = stackalloc byte[64];
        for (int i = 0; i < numPaths; i++)
        {
            uint mode = paths[i].sourceInfo.Anonymous.modeInfoIdx;
            if (mode >= numModes) continue;
            var at = modes[mode].Anonymous.sourceMode.position;
            if (at.x != 0 || at.y != 0) continue;
            var t = paths[i].targetInfo;
            Packet(pk, GetSdrWhiteLevelSize, GetSdrWhiteLevel, new Target(((long)t.adapterId.HighPart << 32) | t.adapterId.LowPart, t.id));
            return Get(pk) == 0 && *(uint*)(pk + 20) is > 0 and var level ? level / 1000.0 : null;
        }
        return null;
    }

    private static string FriendlyName(Target t)
    {
        byte* pk = stackalloc byte[GetTargetNameSize];
        Packet(pk, GetTargetNameSize, GetTargetName, t);
        if (Get(pk) != 0) return "";
        return new string((char*)(pk + 36)).Trim();
    }

    public IReadOnlyList<HdrScreen> Read()
    {
        var targets = ActiveTargets() ?? [];
        return targets.Select(t =>
        {
            int state = ColorState(t);
            return new HdrScreen(t.Id, state > 0 && (state & 1) != 0, state > 0 && (state & 2) != 0, FriendlyName(t));
        }).ToList();
    }

    public string Refresh(int holdMilliseconds)
    {
        var all = ActiveTargets();
        if (all is null) return "could not read the screens";
        var hdrOn = all.Where(t => { int s = ColorState(t); return s >= 0 && (s & 2) != 0; }).ToList();
        if (hdrOn.Count == 0) return "no screen has HDR on";

        byte* pk = stackalloc byte[64];
        string result = "";
        foreach (var t in hdrOn)
        {
            Packet(pk, SetAdvancedColorStateSize, SetAdvancedColorState, t);
            *(int*)(pk + 20) = 0;
            result += "screen " + t.Id + " off=" + Set(pk);
        }
        Thread.Sleep(holdMilliseconds);
        foreach (var t in hdrOn)
        {
            int on = -1, state = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                Packet(pk, SetAdvancedColorStateSize, SetAdvancedColorState, t);
                *(int*)(pk + 20) = 1;
                on = Set(pk);
                Thread.Sleep(400);
                int s = ColorState(t);
                if (s >= 0) state = s;
                if ((state & 2) != 0) break;
            }
            result += "; screen " + t.Id + " on=" + on + " now " + ((state & 2) != 0 ? "on" : "OFF");
        }
        return result;
    }
}
