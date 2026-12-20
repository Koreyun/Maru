using System.Runtime.InteropServices;
using Couch.Core.QuickMenu;

namespace Couch.Platform.Windows.Audio;

/// <summary>
/// The quick menu's volume: the master volume and mute of the default playback device
/// (multimedia role, the one WindowsAudio reads), through Core Audio's IAudioEndpointVolume.
/// Changes only the level and mute of that device; never which device is the default.
/// Each call looks the device up again, so a device switch (the TV's sound) is followed.
/// </summary>
public sealed class WindowsVolume : ISystemVolume
{
    private const int Render = 0;          // EDataFlow.eRender
    private const int RoleMultimedia = 1;  // ERole.eMultimedia
    private const uint ClsctxAll = 0x17;   // CLSCTX_ALL

    private static readonly Guid AudioEndpointVolumeId = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public VolumeLevel? Read() => With(v =>
    {
        Marshal.ThrowExceptionForHR(v.GetMasterVolumeLevelScalar(out float level));
        Marshal.ThrowExceptionForHR(v.GetMute(out int muted));
        return (VolumeLevel?)new VolumeLevel(level, muted != 0);
    }, null);

    public void SetLevel(float scalar) => With(v =>
    {
        var context = Guid.Empty;
        Marshal.ThrowExceptionForHR(v.SetMasterVolumeLevelScalar(Math.Clamp(scalar, 0f, 1f), ref context));
        return true;
    }, false);

    public void SetMuted(bool muted) => With(v =>
    {
        var context = Guid.Empty;
        Marshal.ThrowExceptionForHR(v.SetMute(muted ? 1 : 0, ref context));
        return true;
    }, false);

    private static T With<T>(Func<IAudioEndpointVolume, T> use, T none)
    {
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(Render, RoleMultimedia, out var device) != 0 || device is null) return none;
            try
            {
                var iid = AudioEndpointVolumeId;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out object face));
                var volume = (IAudioEndpointVolume)face;
                try { return use(volume); }
                finally { Marshal.ReleaseComObject(volume); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    // Same declarations as WindowsAudio's (kept private there); only the slots used here matter,
    // the ones before them keep the vtable order.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object face);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute(int mute, ref Guid eventContext);
        [PreserveSig] int GetMute(out int mute);
    }
}
