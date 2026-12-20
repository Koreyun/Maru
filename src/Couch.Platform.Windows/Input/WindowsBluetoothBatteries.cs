using System.Runtime.InteropServices;
using Couch.Core.Input;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// The charge Windows' Bluetooth settings show for each connected Bluetooth LE pad. A pad's HID
/// device is there only while it is connected; the figure sits on its Bluetooth device
/// (BTHLE\DEV_...), two parents up (looked at with an Xbox pad, 2026-12-16). Read only.
/// </summary>
public sealed unsafe class WindowsBluetoothBatteries : IBluetoothBatterySource
{
    private const int ParentsToTry = 4;
    private const int Success = 0; // CR_SUCCESS
    private const uint TypeByte = 3; // DEVPROP_TYPE_BYTE

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Group;
        public uint Id;
    }

    // The battery percent of a Bluetooth device; no Windows header names it.
    private static readonly PropertyKey BatteryPercent = new() { Group = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), Id = 2 };

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_Parent(uint* parent, uint device, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_DevNode_PropertyW(uint device, PropertyKey* key, uint* type, byte* buffer, uint* size, uint flags);

    public IReadOnlyList<BluetoothBattery> Read()
    {
        var found = new Dictionary<uint, BluetoothBattery>(); // by Bluetooth device: a pad can have several HID devices
        Guid hidClass = PInvoke.GUID_DEVCLASS_HIDCLASS;
        using var set = PInvoke.SetupDiGetClassDevs(hidClass, null, default, SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_PRESENT);
        if (set.IsInvalid) return [];

        char* buffer = stackalloc char[512];
        for (uint i = 0; ; i++)
        {
            var info = new SP_DEVINFO_DATA { cbSize = (uint)sizeof(SP_DEVINFO_DATA) };
            if (!PInvoke.SetupDiEnumDeviceInfo(set, i, ref info)) break;
            if (!PInvoke.SetupDiGetDeviceInstanceId(set, info, new Span<char>(buffer, 512), out uint _)) continue;
            if (PadFamilies.IdsOf(new string(buffer)) is not { } ids || PadFamilies.FromVendor(ids.Vendor) is null) continue;
            if (Charge(info.DevInst) is { } charge) found[charge.Device] = new BluetoothBattery(ids.Vendor, ids.Product, charge.Percent);
        }
        return [.. found.Values];
    }

    private static (uint Device, int Percent)? Charge(uint device)
    {
        for (int i = 0; i < ParentsToTry; i++)
        {
            uint parent;
            if (CM_Get_Parent(&parent, device, 0) != Success) return null;
            device = parent;
            var key = BatteryPercent;
            uint type = 0, size = 1;
            byte percent = 0;
            if (CM_Get_DevNode_PropertyW(device, &key, &type, &percent, &size, 0) == Success && type == TypeByte && percent <= 100)
                return (device, percent);
        }
        return null;
    }
}
