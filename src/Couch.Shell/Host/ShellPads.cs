using System;
using Couch.Core.Input;

namespace Couch.Shell.Host;

/// <summary>
/// The pads' status as the shell shows it (Home's corner, the quick menu, Settings › Controller)
/// and the family the button glyphs follow. ShellHost fills it from PadMonitor on the interface
/// thread; screenshots and tests set it directly. <see cref="Changed"/> is raised on the
/// interface thread.
/// </summary>
public static class ShellPads
{
    private static PadSnapshot _current = PadSnapshot.Empty;

    public static PadSnapshot Current => _current;

    public static event Action? Changed;

    /// <summary>One Xbox pad over Bluetooth at 80 % (the gallery's and the screenshots' usual look).</summary>
    public static PadSnapshot SampleOne { get; } = new(
        [new PadInfo("xinput:0", PadSource.XInput, PadFamily.Xbox, "Xbox controller", PadLink.Wireless, new PadBattery(BatteryLevel.Full, 80), XInputSlot: 0) { Player = 1 }],
        PadFamily.Xbox);

    /// <summary>Three pads: an Xbox pad at 80 %, a DualSense running low, a wired Switch Pro Controller.</summary>
    public static PadSnapshot SampleThree { get; } = new(
        [
            new PadInfo("xinput:0", PadSource.XInput, PadFamily.Xbox, "Xbox controller", PadLink.Wireless, new PadBattery(BatteryLevel.Full, 80), XInputSlot: 0) { Player = 1 },
            new PadInfo("wgi:ds", PadSource.GamingInput, PadFamily.PlayStation, "DualSense", PadLink.Wireless, new PadBattery(BatteryLevel.Low, 15), VendorId: PadFamilies.Sony, ProductId: 0x0CE6) { Player = 2 },
            new PadInfo("wgi:pro", PadSource.GamingInput, PadFamily.Switch, "Switch Pro Controller", PadLink.Wired, PadBattery.Unknown, VendorId: PadFamilies.Nintendo, ProductId: 0x2009) { Player = 3 },
        ],
        PadFamily.Xbox);

    /// <summary>A new status: the glyphs follow its family and every view is told.</summary>
    public static void Set(PadSnapshot pads)
    {
        _current = pads;
        bool family = Design.Controls.CouchButtonGlyph.Family != pads.Family;
        Design.Controls.CouchButtonGlyph.Family = pads.Family;
        Design.Controls.CouchHintBar.PadConnected = pads.Pads.Count > 0;
        if (family) Design.Controls.CouchHintBar.FamilyChanged();
        Changed?.Invoke();
    }
}
