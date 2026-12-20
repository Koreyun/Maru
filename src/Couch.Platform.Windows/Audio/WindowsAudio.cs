using System.Runtime.InteropServices;
using Couch.Core.Session;

namespace Couch.Platform.Windows.Audio;

/// <summary>
/// Sound devices through Windows Core Audio, replacing the AudioDeviceCmdlets module the
/// prototype used (Get-AudioDevice -List / -Playback, Set-AudioDevice -ID). Device IDs are the
/// same strings ("{0.0.0.00000000}.{guid}"), so the prototype's saved IDs mean the same here.
///
/// Reading the default uses the multimedia role, as Get-AudioDevice -Playback does. Setting a
/// default uses the undocumented but long-stable IPolicyConfig interface, which is also what
/// AudioDeviceCmdlets and the Windows sound panel use; it sets the console and multimedia roles
/// and leaves the communications device alone; that role has its own calls, used to put the desk's\r\n/// communications device back after Windows moved it to the TV.
/// </summary>
public sealed class WindowsAudio : IAudio
{
    private const int Render = 0;          // EDataFlow.eRender
    private const int RoleConsole = 0, RoleMultimedia = 1, RoleCommunications = 2;
    private const uint StateActive = 1;    // DEVICE_STATE_ACTIVE
    private const uint ReadAccess = 0;     // STGM_READ

    private static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    public string? DefaultPlaybackId() => DefaultId(RoleMultimedia);

    /// <summary>Default playback device per role: 0 console, 1 multimedia, 2 communications.</summary>
    public string? DefaultId(int role)
    {
        var enumerator = NewEnumerator();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(Render, role, out var device) != 0 || device is null) return null;
            try { return device.GetId(out var id) == 0 ? id : null; }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public IReadOnlyList<AudioDevice> PlaybackDevices()
    {
        var list = new List<AudioDevice>();
        var enumerator = NewEnumerator();
        try
        {
            if (enumerator.EnumAudioEndpoints(Render, StateActive, out var collection) != 0 || collection is null) return list;
            try
            {
                collection.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device is null) continue;
                    try
                    {
                        if (device.GetId(out var id) != 0 || id is null) continue;
                        list.Add(new AudioDevice(id, ReadName(device)));
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(collection); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return list;
    }

    public void SetDefault(string id)
    {
        // Same check as Set-AudioDevice: only an enabled device can become the default.
        if (!PlaybackDevices().Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("No enabled AudioDevice found with that ID");

        var policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"))!)!;
        try
        {
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, RoleConsole));
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, RoleMultimedia));
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    public string? DefaultCommunicationsId() => DefaultId(RoleCommunications);

    public void SetDefaultCommunications(string id)
    {
        if (!PlaybackDevices().Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("No enabled AudioDevice found with that ID");
        var policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"))!)!;
        try { Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, RoleCommunications)); }
        finally { Marshal.ReleaseComObject(policy); }
    }

    private static IMMDeviceEnumerator NewEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;

    private static string ReadName(IMMDevice device)
    {
        if (device.OpenPropertyStore(ReadAccess, out var store) != 0 || store is null) return "";
        try
        {
            var key = FriendlyName;
            var pv = new PropVariant();
            if (store.GetValue(ref key, out pv) != 0) return "";
            try { return pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.pointer) ?? "" : ""; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object face);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    // Windows 7 and later. Only SetDefaultEndpoint is used; the slots before it keep the vtable order.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
    }
}
