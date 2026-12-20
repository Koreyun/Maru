using System.Runtime.InteropServices;
using Couch.Core.Displays;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// Lists every monitor on every output with EnumDisplayDevices and asks Windows how many
/// screens are part of the desktop (SM_CMONITORS). Read only: this class has no way to
/// change a display setting.
/// Ported from CouchNative.Displays() and MonitorCount() in prototype/CouchMode.ps1.
/// </summary>
public sealed class WindowsDisplayReader : IDisplayReader
{
    private const uint AttachedToDesktop = 0x1; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP (output) / DISPLAY_DEVICE_ACTIVE (monitor)
    private const uint PrimaryDevice = 0x4;     // DISPLAY_DEVICE_PRIMARY_DEVICE

    public DisplayReport Read()
    {
        var monitors = new List<MonitorEntry>();

        // Same limits as the script: up to 64 outputs, 16 monitors per output.
        for (uint i = 0; i < 64; i++)
        {
            var adapter = NewDevice();
            if (!PInvoke.EnumDisplayDevices(null, i, ref adapter, 0)) break;

            uint adapterFlags = (uint)adapter.StateFlags;
            bool attached = (adapterFlags & AttachedToDesktop) != 0;
            bool primary = (adapterFlags & PrimaryDevice) != 0;
            string adapterName = adapter.DeviceName.ToString();

            for (uint j = 0; j < 16; j++)
            {
                var monitor = NewDevice();
                if (!PInvoke.EnumDisplayDevices(adapterName, j, ref monitor, 0)) break;

                uint monitorFlags = (uint)monitor.StateFlags;
                // An output lists every monitor it ever drove; the monitor's own flag decides.
                bool active = attached && (monitorFlags & AttachedToDesktop) != 0;
                monitors.Add(new MonitorEntry(
                    monitor.DeviceID.ToString(),
                    active,
                    active && primary,
                    adapterName,
                    unchecked((int)monitorFlags)));
            }
        }

        int screens = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CMONITORS);
        return new DisplayReport(monitors, screens);
    }

    /// <summary>Position, size and refresh rate of every output that is part of the desktop. Read only.</summary>
    public static IReadOnlyList<string> Modes()
    {
        var list = new List<string>();
        for (uint i = 0; i < 64; i++)
        {
            var adapter = NewDevice();
            if (!PInvoke.EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if (((uint)adapter.StateFlags & AttachedToDesktop) == 0) continue;
            string name = adapter.DeviceName.ToString();
            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!PInvoke.EnumDisplaySettings(name, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref mode)) continue;
            var pos = mode.Anonymous1.Anonymous2.dmPosition;
            bool primary = ((uint)adapter.StateFlags & PrimaryDevice) != 0;
            list.Add($"{name} at {pos.x},{pos.y} {mode.dmPelsWidth}x{mode.dmPelsHeight} {mode.dmDisplayFrequency} Hz" +
                     $" orientation {mode.Anonymous1.Anonymous2.dmDisplayOrientation}{(primary ? " main" : "")}");
        }
        return list;
    }

    /// <summary>The left edge of every output that is part of the desktop (\\.\DISPLAY1 at -1440). Read only.</summary>
    public static IReadOnlyDictionary<string, int> Lefts()
    {
        var lefts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < 64; i++)
        {
            var adapter = NewDevice();
            if (!PInvoke.EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if (((uint)adapter.StateFlags & AttachedToDesktop) == 0) continue;
            string name = adapter.DeviceName.ToString();
            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!PInvoke.EnumDisplaySettings(name, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref mode)) continue;
            lefts[name] = mode.Anonymous1.Anonymous2.dmPosition.x;
        }
        return lefts;
    }

    private static DISPLAY_DEVICEW NewDevice() =>
        new() { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
}
