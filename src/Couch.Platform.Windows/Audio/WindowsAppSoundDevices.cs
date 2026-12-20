using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.Audio;
using Couch.Core.Logging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Serilog;

namespace Couch.Platform.Windows.Audio;

/// <summary>
/// The sound device Windows keeps for one app: the same switch as in Windows' Volume mixer. Windows has
/// no documented call for it; this is the interface its own Settings uses, as EarTrumpet (MIT) worked it
/// out (Interop/MMDeviceAPI/IAudioPolicyConfigFactory.cs). It is asked for by its exact id, so a Windows
/// without it says so and nothing is changed. Only ever used for one app at a time: the call beside these
/// that clears every app's device is never made.
/// </summary>
public sealed unsafe class WindowsAppSoundDevices(ILogger log) : IAppSoundDevices
{
    private const string FactoryClass = "Windows.Media.Internal.AudioPolicyConfig";
    // Windows 10 21H2 and later (Windows 11 too), then the versions before.
    private static readonly Guid[] Factories = [new("ab3d4648-e242-459f-b02f-541c70306324"), new("2a59116d-6c4f-45e0-a74f-707e3fef9258")];

    // IUnknown (3), IInspectable (3), then 19 calls that are not used here.
    private const int SetSlot = 25, GetSlot = 26;

    private const string Prefix = @"\\?\SWD#MMDEVAPI#", RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const int Render = 0;
    private static readonly int[] Roles = [1, 0]; // multimedia, console: what Windows' own switch sets
    private bool _told;

    public (int Process, long StartTicks) Self
    {
        get { using var p = Process.GetCurrentProcess(); return (p.Id, p.StartTime.Ticks); }
    }

    public bool Alive(int process, long startTicks)
    {
        try { using var p = Process.GetProcessById(process); return p.StartTime.Ticks == startTicks; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // there, but not to be looked at: leave it be
    }

    public IReadOnlyList<int> Processes(string app)
    {
        var all = Process.GetProcessesByName(app);
        var ids = all.Select(p => p.Id).ToArray();
        foreach (var p in all) p.Dispose();
        return ids;
    }

    public bool Playing(string app)
    {
        var ids = Processes(app);
        if (ids.Count == 0) return false;
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        using var s = sessions[i];
                        if (s.State == AudioSessionState.AudioSessionStateActive && ids.Contains((int)s.GetProcessID)) return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { Once($"sound: the apps that play could not be read ({ex.Message})"); }
        return false;
    }

    public string? Get(int process)
    {
        string? device = null;
        bool ok = With(factory =>
        {
            nint text;
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint, int, int, nint*, int>)Slot(factory, GetSlot))(factory, (uint)process, Render, Roles[0], &text);
            if (hr < 0) return hr;
            device = Short(Text(text));
            WindowsDeleteString(text);
            return hr;
        }, "read");
        return ok ? device ?? "" : null;
    }

    public bool Set(int process, string deviceId) => With(factory =>
    {
        string full = deviceId.Length == 0 ? "" : Prefix + deviceId + RenderSuffix;
        nint text = 0; // none: Windows' default device
        if (full.Length > 0) Marshal.ThrowExceptionForHR(WindowsCreateString(full, full.Length, out text));
        try
        {
            foreach (int role in Roles)
            {
                int hr = ((delegate* unmanaged[Stdcall]<nint, uint, int, int, nint, int>)Slot(factory, SetSlot))(factory, (uint)process, Render, role, text);
                if (hr < 0) return hr;
            }
            return 0;
        }
        finally { if (text != 0) WindowsDeleteString(text); }
    }, "changed");

    /// <summary>The endpoint's own id out of the long name this interface uses.</summary>
    public static string Short(string device)
    {
        if (device.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) device = device[Prefix.Length..];
        return device.EndsWith(RenderSuffix, StringComparison.OrdinalIgnoreCase) ? device[..^RenderSuffix.Length] : device;
    }

    private bool With(Func<nint, int> act, string what)
    {
        nint factory = 0, name = 0;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(FactoryClass, FactoryClass.Length, out name));
            int hr = 0;
            foreach (var id in Factories)
            {
                hr = RoGetActivationFactory(name, in id, out factory);
                if (hr >= 0) break;
                factory = 0;
            }
            if (factory != 0) hr = act(factory);
            if (hr >= 0) return true;
            Once($"sound: an app's own sound device could not be {what} (0x{hr:X8})");
            return false;
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            Once($"sound: an app's own sound device could not be {what} ({ex.Message})");
            return false;
        }
        finally
        {
            if (factory != 0) Marshal.Release(factory);
            if (name != 0) WindowsDeleteString(name);
        }
    }

    private static nint Slot(nint obj, int slot) => (*(nint**)obj)[slot];

    private static string Text(nint hstring)
    {
        if (hstring == 0) return "";
        char* chars = WindowsGetStringRawBuffer(hstring, out uint length);
        return new string(chars, 0, (int)length);
    }

    // Asked every few seconds: the reason once.
    private void Once(string line)
    {
        if (_told) return;
        _told = true;
        log.Warn(line);
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, int length, out nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern char* WindowsGetStringRawBuffer(nint hstring, out uint length);
}
