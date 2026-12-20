using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// This user's Windows Push Notifications service (WpnUserService_&lt;id&gt;, one per signed-in
/// user), stopped and started again so it reads the notification switches anew. Its security
/// lets an interactive user stop and start it (SERVICE_STOP and SERVICE_START for IU), so no
/// elevation is needed. The instance is the one running in this process's Windows session.
/// </summary>
internal static class NotificationService
{
    private const string Prefix = "WpnUserService_";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SlowStop = TimeSpan.FromMinutes(3);
    private static volatile string? _own;

    /// <summary>Restarts it and says what happened (before, done, after). Throws when it cannot.</summary>
    public static string Restart()
    {
        // Stopped, it has no process to tell whose it is: the name found before is still right.
        string name = _own = FindOwn() ?? _own ?? throw new InvalidOperationException("this user's notification service (WpnUserService_*) was not found");
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "the service manager could not be opened");
        try
        {
            IntPtr svc = OpenService(scm, name, ServiceStop | ServiceStart | ServiceQueryStatus);
            if (svc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), $"{name} could not be opened to restart it");
            try
            {
                var clock = Stopwatch.StartNew();
                int before = State(svc);
                if (before != Stopped)
                {
                    if (!ControlService(svc, ControlStop, out _))
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != ErrorServiceNotActive) throw new Win32Exception(e, $"{name} did not stop");
                    }
                    try { WaitFor(svc, Stopped, name); }
                    catch (TimeoutException)
                    {
                        // It will stop, only later (a busy PC). Nobody else starts it again, and the
                        // desk would have no notifications until the next sign-in.
                        _ = Task.Run(() => StartOnceStopped(name));
                        throw;
                    }
                }
                if (!StartService(svc, 0, IntPtr.Zero))
                {
                    int e = Marshal.GetLastWin32Error();
                    if (e != ErrorServiceAlreadyRunning) throw new Win32Exception(e, $"{name} did not start again");
                }
                WaitFor(svc, Running, name);
                return $"restarted {name} so it reads the switches now (before: {Describe(before)}; after: {Describe(State(svc))}; {clock.ElapsedMilliseconds} ms)";
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private static void StartOnceStopped(string name)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return;
        IntPtr svc = OpenService(scm, name, ServiceStart | ServiceQueryStatus);
        try
        {
            if (svc == IntPtr.Zero) return;
            var until = DateTime.UtcNow + SlowStop;
            while (State(svc) != Stopped && DateTime.UtcNow < until) Thread.Sleep(250);
            StartService(svc, 0, IntPtr.Zero); // running already: refused, and right
        }
        finally
        {
            if (svc != IntPtr.Zero) CloseServiceHandle(svc);
            CloseServiceHandle(scm);
        }
    }

    /// <summary>The WpnUserService_ instance whose process runs in this Windows session (null: none found).</summary>
    private static string? FindOwn()
    {
        uint mine = (uint)Process.GetCurrentProcess().SessionId;
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null) return null;
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return null;
        try
        {
            foreach (var name in services.GetSubKeyNames().Where(n => n.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)))
            {
                IntPtr svc = OpenService(scm, name, ServiceQueryStatus);
                if (svc == IntPtr.Zero) continue;
                try
                {
                    if (QueryStatus(svc) is { ProcessId: > 0 } st && ProcessIdToSessionId(st.ProcessId, out uint session) && session == mine) return name;
                }
                finally { CloseServiceHandle(svc); }
            }
        }
        finally { CloseServiceHandle(scm); }
        return null;
    }

    private static void WaitFor(IntPtr svc, int state, string name)
    {
        var until = DateTime.UtcNow + Wait;
        while (State(svc) != state)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"{name} did not reach {Describe(state)} within {Wait.TotalSeconds:0} s (now {Describe(State(svc))})");
            Thread.Sleep(100);
        }
    }

    private static int State(IntPtr svc) => QueryStatus(svc)?.CurrentState ?? 0;

    private static ServiceStatusProcess? QueryStatus(IntPtr svc)
    {
        int size = Marshal.SizeOf<ServiceStatusProcess>();
        return QueryServiceStatusEx(svc, ScStatusProcessInfo, out var st, size, out _) ? st : null;
    }

    private static string Describe(int state) => state switch
    {
        Stopped => "stopped",
        2 => "starting",
        3 => "stopping",
        Running => "running",
        _ => $"state {state}",
    };

    private const int ScManagerConnect = 0x0001;
    private const int ServiceQueryStatus = 0x0004, ServiceStart = 0x0010, ServiceStop = 0x0020;
    private const int ControlStop = 1, ScStatusProcessInfo = 0;
    private const int Stopped = 1, Running = 4;
    private const int ErrorServiceNotActive = 1062, ErrorServiceAlreadyRunning = 1056;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
        public uint ProcessId;
        public int ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
    private static extern IntPtr OpenSCManager(string? machine, string? database, int access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
    private static extern IntPtr OpenService(IntPtr scm, string name, int access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr svc, int control, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "StartServiceW")]
    private static extern bool StartService(IntPtr svc, int argc, IntPtr argv);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr svc, int level, out ServiceStatusProcess status, int size, out int needed);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
}
