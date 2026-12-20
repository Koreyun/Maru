using Couch.Core.Input;
using Windows.Win32;
using Windows.Win32.UI.Input.XboxController;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The pads in XInput's four slots, for the status: each connected slot's battery from
/// XInputGetBatteryInformation (the pad itself, not a headset). Read only. A Bluetooth Xbox pad
/// may say nothing here; PadRoster then takes its battery from Windows.Gaming.Input.
/// </summary>
public sealed class XInputPads : IPadSource
{
    private const int Slots = 4;

    public static string IdOf(uint slot) => "xinput:" + slot;

    public IReadOnlyList<PadInfo> ReadPads()
    {
        var list = new List<PadInfo>();
        for (uint i = 0; i < Slots; i++)
        {
            if (PInvoke.XInputGetState(i, out XINPUT_STATE _) != 0) continue;
            var (link, battery) = PInvoke.XInputGetBatteryInformation(i, BATTERY_DEVTYPE.BATTERY_DEVTYPE_GAMEPAD, out XINPUT_BATTERY_INFORMATION info) == 0
                ? PadBatteryRules.FromXInput((byte)info.BatteryType, (byte)info.BatteryLevel)
                : (PadLink.Unknown, PadBattery.Unknown);
            list.Add(new PadInfo(IdOf(i), PadSource.XInput, PadFamily.Xbox, PadFamilies.NameOf(PadFamily.Xbox, 0), link, battery, XInputSlot: (int)i));
        }
        return list;
    }
}
