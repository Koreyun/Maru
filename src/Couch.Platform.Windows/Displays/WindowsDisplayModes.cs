using System.Runtime.InteropServices;
using Couch.Core.Displays;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// One screen's modes through the classic display settings calls (EnumDisplaySettings,
/// ChangeDisplaySettingsEx), for matching the TV's refresh rate to a film (P8). The screen is
/// found by its short monitor ID among the monitors in use. Listing and the current mode only read.
/// <see cref="Test"/> asks the driver with CDS_TEST, which changes nothing. <see cref="Apply"/>
/// and <see cref="Restore"/> change only the refresh rate, never the size, and only for this
/// session (no CDS_UPDATEREGISTRY: Windows keeps the screen's saved rate, so a restart or the
/// screen being switched off and on again brings it back by itself). They run only when the agent
/// is --live; otherwise DryRun.DisplayModes stands in front of them.
/// Windows reports whole numbers: 23 means 23.976 Hz, 59 means 59.94 Hz (RefreshRate.FromWindows).
/// </summary>
public sealed unsafe class WindowsDisplayModes : IDisplayModes
{
    /// <summary>The screen is not in use (no output shows it).</summary>
    public const int NotInUse = -100;

    /// <summary>The mode asked for is another size than the screen shows: matching never changes the
    /// size.</summary>
    public const int OtherSize = -101;

    /// <summary>The screen's current mode could not be read.</summary>
    public const int Unreadable = -102;

    private const uint DmInterlaced = 0x2;          // DM_INTERLACED
    private const uint DmPelsWidth = 0x00080000;    // DM_PELSWIDTH
    private const uint DmPelsHeight = 0x00100000;   // DM_PELSHEIGHT
    private const uint DmDisplayFrequency = 0x00400000; // DM_DISPLAYFREQUENCY

    private readonly IDisplayReader _reader;

    public WindowsDisplayModes(IDisplayReader? reader = null) => _reader = reader ?? new WindowsDisplayReader();

    /// <summary>The output (\\.\DISPLAYn) that shows this monitor now, or null.</summary>
    public string? OutputFor(string monitorId)
    {
        string output = _reader.Read().OutputFor(monitorId);
        return output.Length == 0 ? null : output;
    }

    public IReadOnlyList<DisplayMode> List(string monitorId)
    {
        if (OutputFor(monitorId) is not { } output) return [];
        var current = CurrentSettings(output);
        var modes = new List<DisplayMode>();
        var seen = new HashSet<(uint, uint, uint)>();
        for (uint i = 0; i < 10_000; i++)
        {
            var dm = NewMode();
            if (!PInvoke.EnumDisplaySettings(output, (ENUM_DISPLAY_SETTINGS_MODE)i, ref dm)) break;
            if ((dm.Anonymous2.dmDisplayFlags & DmInterlaced) != 0) continue;
            // The colour depth the screen uses now; the same size and rate at another depth is the same choice.
            if (current is { } c && dm.dmBitsPerPel != c.dmBitsPerPel) continue;
            if (dm.dmDisplayFrequency <= 1 || !seen.Add((dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency))) continue;
            modes.Add(ToMode(dm));
        }
        return modes;
    }

    public DisplayMode? Current(string monitorId) =>
        OutputFor(monitorId) is { } output && CurrentSettings(output) is { } dm ? ToMode(dm) : null;

    /// <summary>The driver's answer to "would you show this mode?" (CDS_TEST): 0 = yes. Changes
    /// nothing.</summary>
    public int Test(string monitorId, DisplayMode mode) => Change(monitorId, mode, CDS_TYPE.CDS_TEST);

    public int Apply(string monitorId, DisplayMode mode) => Change(monitorId, mode, 0);

    public int Restore(string monitorId, DisplayMode previous) => Change(monitorId, previous, 0);

    /// <summary>The screen's current settings with only the refresh rate changed, through
    /// ChangeDisplaySettingsEx with these flags.</summary>
    private int Change(string monitorId, DisplayMode mode, CDS_TYPE flags)
    {
        if (OutputFor(monitorId) is not { } output) return NotInUse;
        if (CurrentSettings(output) is not { } dm) return Unreadable;
        if (dm.dmPelsWidth != mode.Width || dm.dmPelsHeight != mode.Height) return OtherSize;
        dm.dmDisplayFrequency = (uint)mode.Rate.WindowsHz;
        dm.dmFields = (DEVMODE_FIELD_FLAGS)(DmPelsWidth | DmPelsHeight | DmDisplayFrequency);
        fixed (char* name = output)
            return (int)PInvoke.ChangeDisplaySettingsEx(name, &dm, HWND.Null, flags, null);
    }

    private static DEVMODEW? CurrentSettings(string output)
    {
        var dm = NewMode();
        return PInvoke.EnumDisplaySettings(output, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref dm) ? dm : null;
    }

    private static DisplayMode ToMode(DEVMODEW dm) =>
        new((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, RefreshRate.FromWindows((int)dm.dmDisplayFrequency));

    private static DEVMODEW NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
}
