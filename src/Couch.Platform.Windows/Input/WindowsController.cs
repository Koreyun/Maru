using Couch.Core.Session;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.UI.Input.XboxController;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The couch controller, read only. XInput slots as CouchNative.ControllerMask did, and the
/// HID device check that Test-Controller did with Get-PnpDevice -Class HIDClass -PresentOnly
/// (a device counts when its instance ID contains the hardware ID part and it is working).
/// A Bluetooth pad cannot be switched off by software, so nothing here writes.
/// </summary>
public sealed unsafe class WindowsController : IController
{
    public int ConnectedMask()
    {
        int mask = 0;
        for (uint i = 0; i < 4; i++)
        {
            if (PInvoke.XInputGetState(i, out XINPUT_STATE _) == 0) mask |= 1 << (int)i;
        }
        return mask;
    }

    public bool HidDevicePresent(string hardwareIdPart) =>
        HidDevices().Any(d => d.Working && d.InstanceId.Contains(hardwareIdPart, StringComparison.OrdinalIgnoreCase));

    public sealed record HidDevice(string InstanceId, bool Working);

    /// <summary>Every present HID device and whether Windows reports it as working.</summary>
    public static IReadOnlyList<HidDevice> HidDevices()
    {
        var list = new List<HidDevice>();
        Guid hidClass = PInvoke.GUID_DEVCLASS_HIDCLASS;
        using var set = PInvoke.SetupDiGetClassDevs(hidClass, null, default, SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_PRESENT);
        if (set.IsInvalid) return list;

        char* buffer = stackalloc char[512];
        for (uint i = 0; ; i++)
        {
            var info = new SP_DEVINFO_DATA { cbSize = (uint)sizeof(SP_DEVINFO_DATA) };
            if (!PInvoke.SetupDiEnumDeviceInfo(set, i, ref info)) break;
            if (!PInvoke.SetupDiGetDeviceInstanceId(set, info, new Span<char>(buffer, 512), out uint _)) continue;
            string id = new(buffer);
            CM_DEVNODE_STATUS_FLAGS status;
            CM_PROB problem;
            bool working = PInvoke.CM_Get_DevNode_Status(&status, &problem, info.DevInst, 0) == CONFIGRET.CR_SUCCESS
                           && problem == 0
                           && (status & CM_DEVNODE_STATUS_FLAGS.DN_STARTED) != 0;
            list.Add(new HidDevice(id, working));
        }
        return list;
    }
}
