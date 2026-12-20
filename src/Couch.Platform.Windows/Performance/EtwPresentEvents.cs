using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Couch.Core.Performance;

namespace Couch.Platform.Windows.Performance;

/// <summary>
/// Presents per program from Windows' trace events (ETW), the ones PresentMon reads: DXGI's
/// Present_Start (Direct3D 10 to 12), Direct3D 9's Present_Start, and the graphics kernel's present
/// events for everything else (Vulkan, OpenGL). A real-time session of its own, "Maru FPS counter";
/// one left by a Maru that crashed is stopped first. Needs the Performance Log Users group or an
/// administrator (Start says so). Events arrive on a thread of their own; only counters are kept.
/// </summary>
public sealed unsafe class EtwPresentEvents : IPresentEvents
{
    public const string SessionName = "Maru FPS counter";

    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const ushort DxgiPresentStart = 42, D3D9PresentStart = 1;
    private const ushort KernelPresentInfo = 184, KernelPresentHistoryStart = 215;

    // The callback is a static function: it finds the one listening instance here.
    private static EtwPresentEvents? _current;

    private readonly object _gate = new();
    private Dictionary<(int, PresentSource), int> _counts = [];
    private Dictionary<int, (int Info, int History)> _kernel = [];
    private ulong _session, _trace;
    private nint _properties;
    private Thread? _thread;

    public bool Start(out string problem)
    {
        problem = "";
        if (_thread is not null) return true;
        int size = sizeof(EventTraceProperties) + 2 * 256;
        _properties = Marshal.AllocHGlobal(size);
        Stop(SessionName); // one left by a Maru that crashed
        var props = Properties(size);
        uint error = StartTraceW(out _session, SessionName, props);
        if (error != 0)
        {
            problem = error == 5
                ? "Windows refused (access denied): the account needs the Performance Log Users group"
                : $"Windows refused (error {error})";
            Free();
            return false;
        }
        foreach (var provider in new[] { Dxgi, D3D9, DxgKrnl })
        {
            var guid = provider;
            uint e = EnableTraceEx2(_session, &guid, 1, 4, ulong.MaxValue, 0, 0, 0);
            if (e != 0) problem += (problem.Length > 0 ? "; " : "") + $"provider {guid} not enabled (error {e})";
        }

        var logfile = new EventTraceLogfile
        {
            LoggerName = Marshal.StringToHGlobalUni(SessionName),
            ProcessTraceMode = 0x100 | 0x10000000, // real time, event records
            EventRecordCallback = (nint)(delegate* unmanaged<EventRecord*, void>)&OnEvent,
        };
        _current = this;
        _trace = OpenTraceW(&logfile);
        Marshal.FreeHGlobal(logfile.LoggerName);
        if (_trace == ulong.MaxValue)
        {
            problem = $"the session could not be opened (error {Marshal.GetLastPInvokeError()})";
            Stop(SessionName);
            Free();
            return false;
        }
        _thread = new Thread(() =>
        {
            ulong handle = _trace;
            ProcessTrace(&handle, 1, 0, 0); // returns when the session stops
        }) { IsBackground = true, Name = "fps counter events" };
        _thread.Start();
        return true;
    }

    public IReadOnlyDictionary<(int Pid, PresentSource Source), int> Take()
    {
        Dictionary<(int, PresentSource), int> counts;
        Dictionary<int, (int Info, int History)> kernel;
        lock (_gate)
        {
            counts = _counts;
            kernel = _kernel;
            _counts = [];
            _kernel = [];
        }
        // The kernel's two present events can both fire for one frame: the larger count, not the sum.
        foreach (var (pid, k) in kernel) counts[(pid, PresentSource.Kernel)] = Math.Max(k.Info, k.History);
        return counts;
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* r)
    {
        var self = _current;
        if (self is null) return;
        var h = r->Header;
        int pid = (int)h.ProcessId;
        ushort id = h.Id;
        lock (self._gate)
        {
            if (h.ProviderId == Dxgi) { if (id == DxgiPresentStart) Add(self._counts, (pid, PresentSource.Dxgi)); }
            else if (h.ProviderId == D3D9) { if (id == D3D9PresentStart) Add(self._counts, (pid, PresentSource.D3D9)); }
            else if (h.ProviderId == DxgKrnl && id is KernelPresentInfo or KernelPresentHistoryStart)
            {
                self._kernel.TryGetValue(pid, out var k);
                self._kernel[pid] = id == KernelPresentInfo ? (k.Info + 1, k.History) : (k.Info, k.History + 1);
            }
        }
    }

    private static void Add(Dictionary<(int, PresentSource), int> d, (int, PresentSource) key) =>
        d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

    public void Dispose()
    {
        Stop(SessionName);
        if (_trace != 0 && _trace != ulong.MaxValue) CloseTrace(_trace);
        _trace = 0;
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        if (_current == this) _current = null;
        Free();
    }

    private EventTraceProperties* Properties(int size)
    {
        new Span<byte>((void*)_properties, size).Clear();
        var p = (EventTraceProperties*)_properties;
        p->Wnode.BufferSize = (uint)size;
        p->Wnode.Flags = 0x00020000; // WNODE_FLAG_TRACED_GUID
        p->Wnode.ClientContext = 1;  // QueryPerformanceCounter time stamps
        p->LogFileMode = 0x00000100; // EVENT_TRACE_REAL_TIME_MODE
        p->FlushTimer = 1;
        p->LoggerNameOffset = (uint)sizeof(EventTraceProperties);
        return p;
    }

    private void Stop(string name)
    {
        if (_properties == 0) return;
        int size = sizeof(EventTraceProperties) + 2 * 256;
        ControlTraceW(0, name, Properties(size), 1); // EVENT_TRACE_CONTROL_STOP; an error just means none was running
    }

    private void Free()
    {
        if (_properties != 0) Marshal.FreeHGlobal(_properties);
        _properties = 0;
    }

    // ---- Windows' structures (x64) ----

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public nint LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTrace
    {
        public fixed long Header[6]; // EVENT_TRACE_HEADER, 48 bytes
        public uint InstanceId, ParentInstanceId;
        public Guid ParentGuid;
        public nint MofData;
        public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceLogfile
    {
        public nint LogFileName, LoggerName;
        public long CurrentTime;
        public uint BuffersRead, ProcessTraceMode;
        public EventTrace CurrentEvent;
        public fixed long LogfileHeader[35]; // TRACE_LOGFILE_HEADER, 280 bytes
        public nint BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public nint EventRecordCallback;
        public uint IsKernelTrace;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public ushort Id;
        public byte Version, Channel, Level, Opcode;
        public ushort Task;
        public ulong Keyword;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public EventHeader Header;
        // ETW_BUFFER_CONTEXT, extended data and user data follow; only the header is read.
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong handle, string name, EventTraceProperties* properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong handle, string name, EventTraceProperties* properties, uint control);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint control, byte level, ulong matchAny, ulong matchAll, uint timeout, nint parameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(EventTraceLogfile* logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong* handles, uint count, nint start, nint end);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong handle);

    /// <summary>The structures' sizes as Windows has them on x64 (checked by a test).</summary>
    public static (int Properties, int Logfile, int Header) Sizes() =>
        (sizeof(EventTraceProperties), sizeof(EventTraceLogfile), sizeof(EventHeader));
}
