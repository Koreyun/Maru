using System.ComponentModel;
using System.Runtime.InteropServices;
using Couch.Core.Session;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// Holds Windows' screen-off time (IScreenAwake) with a power request (PowerSetRequest,
/// PowerRequestDisplayRequired, winbase.h). Unlike SetThreadExecutionState it belongs to the process,
/// not to the thread that asked, and "powercfg /requests" shows it with its reason.
/// </summary>
public sealed class WindowsScreenAwake : IScreenAwake
{
    private const int DisplayRequired = 0;
    private const uint SimpleReason = 0x1; // POWER_REQUEST_CONTEXT_SIMPLE_STRING

    private readonly object _gate = new();
    private nint _request;

    public void Hold(bool on)
    {
        lock (_gate)
        {
            if (_request == 0)
            {
                if (!on) return;
                var why = new ReasonContext { Flags = SimpleReason, Reason = "TV mode is on" };
                nint made = PowerCreateRequest(ref why);
                if (made is 0 or -1) throw new Win32Exception(Marshal.GetLastWin32Error(), "PowerCreateRequest refused");
                _request = made;
            }
            if (!(on ? PowerSetRequest(_request, DisplayRequired) : PowerClearRequest(_request, DisplayRequired)))
                throw new Win32Exception(Marshal.GetLastWin32Error(), on ? "PowerSetRequest refused" : "PowerClearRequest refused");
        }
    }

    /// <summary>REASON_CONTEXT; its union is as large as the Detailed form (module, id, count, strings).</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version; // POWER_REQUEST_CONTEXT_VERSION, 0
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
        public uint UnusedId, UnusedCount;
        public nint UnusedStrings;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(nint request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(nint request, int type);
}
