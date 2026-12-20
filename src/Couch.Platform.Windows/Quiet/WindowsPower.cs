using System.ComponentModel;
using System.Runtime.InteropServices;
using Couch.Core.Session;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// The PC's power (IPower), as Start, Power does it. Each call first enables the shutdown privilege
/// (SeShutdownPrivilege) in this process's token, which SetSuspendState and ExitWindowsEx require:
///   Sleep: SetSuspendState(FALSE, FALSE, FALSE) (powrprof.h): sleep, not hibernate, wake events kept.
///   Shut down: ExitWindowsEx(EWX_SHUTDOWN | EWX_POWEROFF | EWX_HYBRID_SHUTDOWN, planned) (winuser.h),
///     the same fast-startup shut down as the Start menu; never EWX_FORCE, so programs may ask to save.
///   Restart: ExitWindowsEx(EWX_REBOOT, planned).
/// Only ever wrapped in DryRun outside a --live agent; never called by tests.
/// </summary>
public sealed class WindowsPower : IPower
{
    private const uint EwxShutdown = 0x1, EwxReboot = 0x2, EwxPowerOff = 0x8, EwxHybridShutdown = 0x400000;
    // SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_MINOR_OTHER | SHTDN_REASON_FLAG_PLANNED
    private const uint ReasonPlanned = 0x80000000;

    public void Sleep()
    {
        EnableShutdownPrivilege();
        if (SetSuspendState(false, false, false) == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetSuspendState refused");
    }

    public void ShutDown() => Exit(EwxShutdown | EwxPowerOff | EwxHybridShutdown);

    public void Restart() => Exit(EwxReboot);

    private static void Exit(uint flags)
    {
        EnableShutdownPrivilege();
        if (!ExitWindowsEx(flags, ReasonPlanned)) throw new Win32Exception(Marshal.GetLastWin32Error(), "ExitWindowsEx refused");
    }

    private static void EnableShutdownPrivilege()
    {
        const uint AdjustPrivileges = 0x20, Query = 0x8, Enabled = 0x2;
        if (!OpenProcessToken(GetCurrentProcess(), AdjustPrivileges | Query, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken failed");
        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "LookupPrivilegeValue failed");
            var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = Enabled };
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AdjustTokenPrivileges failed");
            int last = Marshal.GetLastWin32Error();
            if (last == 1300) throw new Win32Exception(last, "this account may not shut the PC down (SeShutdownPrivilege not held)");
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern byte SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(nint token, bool disableAll, ref TokenPrivileges state, uint length, nint previous, nint returnLength);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
