using System.Runtime.InteropServices;

namespace Couch.Media.Playback.Mpv;

/// <summary>
/// A minimal binding to libmpv's client API (mpv/client.h, API version 2): only the calls
/// Couch uses. Written here rather than taken from NuGet: Mpv.NET was last released in 2019,
/// and HanumanInstitute.LibMpv (0.10.1, May 2026) is maintained but pre-1.0 and much larger
/// than the dozen calls needed; it remains an option for the Shell's render-API hosting.
///
/// The DLL is not in the repository. It is looked for, in order:
///   1. the configured path (MpvPlayerOptions.LibraryPath), if any;
///   2. %LOCALAPPDATA%\Maru\mpv\libmpv-2.dll (MARU_DATA_ROOT stands in for %LOCALAPPDATA% in test copies),
///      where "Install video player" puts it (Couch.Core.Install.VideoPlayerInstaller: the pinned
///      shinchiro mpv-dev-x86_64 build, checked by SHA-256), or the person copies it by hand;
///   3. libmpv-2.dll next to the Maru program (a package built with -BundleLibMpv).
/// mpv and these builds are GPL, which suits Maru (GPL-3.0-or-later).
/// </summary>
public sealed class LibMpv : IMpv
{
    public const string FileName = "libmpv-2.dll";

    private static readonly object LoadGate = new();
    private static Native? _native;

    private readonly Native _api;
    private IntPtr _handle;

    private LibMpv(Native api, IntPtr handle)
    {
        _api = api;
        _handle = handle;
    }

    /// <summary>The folder that stands for %LOCALAPPDATA% (MARU_DATA_ROOT in isolated test copies).</summary>
    public static string LocalRoot() =>
        Couch.Core.IO.DataRoot.Resolve(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Where the DLL is looked for, in order.</summary>

    public static IReadOnlyList<string> Candidates(string? configuredPath, string localAppData, string programFolder)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string p = Environment.ExpandEnvironmentVariables(configuredPath.Trim());
            // A folder is fine too.
            list.Add(p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(p, FileName));
        }
        list.Add(Path.Combine(Couch.Core.Support.VideoPlayerGuide.Folder(localAppData), FileName));
        list.Add(Path.Combine(programFolder, FileName));
        return list;
    }

    /// <summary>Loads libmpv (once per process) and makes a new mpv instance.</summary>
    /// <exception cref="MpvException">The DLL was not found, or is too old.</exception>
    public static LibMpv Create(string? configuredPath = null)
    {
        Native api;
        lock (LoadGate)
        {
            api = _native ??= Load(Candidates(configuredPath, LocalRoot(), AppContext.BaseDirectory));
        }
        IntPtr handle = api.Create();
        if (handle == IntPtr.Zero) throw new MpvException("mpv_create failed (out of memory?)");
        return new LibMpv(api, handle);
    }

    private static Native Load(IReadOnlyList<string> candidates)
    {
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            var lib = NativeLibrary.Load(path);
            var api = new Native(lib, path);
            ulong version = api.ClientApiVersion();
            if (version >> 16 < 2)
                throw new MpvException($"{path} has mpv client API {version >> 16}.{version & 0xFFFF}; Maru needs 2.0 or later");
            return api;
        }
        throw new MpvException($"{FileName} was not found. Looked in: {string.Join("; ", candidates)}. " +
                               $"Copy libmpv-2.dll from a libmpv Windows build to {candidates[^2]}.");
    }

    public string LibraryPath => _api.Path;

    /// <summary>
    /// mpv's software renderer on this instance (render API "sw": frames drawn into memory, no
    /// window). Set vo=libmpv before Initialize, make this after it, and dispose it before this
    /// instance.
    /// </summary>
    public MpvSoftwareRender CreateSoftwareRender() => new(_api.Library, Live());

    public void SetOption(string name, string value) => Check(_api.SetOptionString(Live(), name, value), $"set option {name}");

    public void Initialize() => Check(_api.Initialize(Live()), "initialize");

    public void Command(params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            Check(_api.Command(Live(), ptrs), $"command {args.FirstOrDefault()}");
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    public void SetProperty(string name, string value) => Check(_api.SetPropertyString(Live(), name, value), $"set {name}");

    public string? GetProperty(string name)
    {
        IntPtr p = _api.GetPropertyString(Live(), name);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { _api.Free(p); }
    }

    public void ObserveProperty(ulong id, string name, MpvFormat format) =>
        Check(_api.ObserveProperty(Live(), id, name, (int)format), $"observe {name}");

    public void RequestLogMessages(string minLevel) => Check(_api.RequestLogMessages(Live(), minLevel), "request log messages");

    public MpvEvent WaitEvent(double timeoutSeconds)
    {
        IntPtr p = _api.WaitEvent(Live(), timeoutSeconds);
        return p == IntPtr.Zero ? new MpvEvent(MpvEventId.None) : ReadEvent(p);
    }

    public void Wakeup()
    {
        if (_handle != IntPtr.Zero) _api.Wakeup(_handle);
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (h != IntPtr.Zero) _api.TerminateDestroy(h);
    }

    private IntPtr Live() => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(LibMpv));

    private void Check(int code, string what)
    {
        if (code < 0) throw new MpvException($"mpv {what}: {Marshal.PtrToStringUTF8(_api.ErrorString(code))} ({code})", code);
    }

    // ---- reading mpv's structs ----

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEndFile
    {
        public int Reason;
        public int Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeLogMessage
    {
        public IntPtr Prefix;
        public IntPtr Level;
        public IntPtr Text;
    }

    private static MpvEvent ReadEvent(IntPtr p)
    {
        var e = Marshal.PtrToStructure<NativeEvent>(p);
        var ev = new MpvEvent((MpvEventId)e.EventId, e.Error, e.ReplyUserdata);
        if (e.Data == IntPtr.Zero) return ev;

        switch (ev.Id)
        {
            case MpvEventId.PropertyChange:
            case MpvEventId.GetPropertyReply:
            {
                var prop = Marshal.PtrToStructure<NativeProperty>(e.Data);
                object? value = prop.Data == IntPtr.Zero ? null : (MpvFormat)prop.Format switch
                {
                    MpvFormat.Double => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(prop.Data)),
                    MpvFormat.Flag => Marshal.ReadInt32(prop.Data) != 0,
                    MpvFormat.Int64 => Marshal.ReadInt64(prop.Data),
                    MpvFormat.String or MpvFormat.OsdString => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.Data)),
                    _ => null,
                };
                return ev with { PropertyName = Marshal.PtrToStringUTF8(prop.Name), PropertyValue = value };
            }
            case MpvEventId.EndFile:
            {
                var end = Marshal.PtrToStructure<NativeEndFile>(e.Data);
                return ev with { EndReason = (MpvEndFileReason)end.Reason, EndError = end.Error };
            }
            case MpvEventId.LogMessage:
            {
                var log = Marshal.PtrToStructure<NativeLogMessage>(e.Data);
                return ev with
                {
                    LogLevel = Marshal.PtrToStringUTF8(log.Level),
                    LogText = $"{Marshal.PtrToStringUTF8(log.Prefix)}: {Marshal.PtrToStringUTF8(log.Text)?.TrimEnd()}",
                };
            }
            default:
                return ev;
        }
    }

    // ---- the exports ----

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong ClientApiVersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CreateFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitializeFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TerminateDestroyFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetOptionStringFn(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CommandFn(IntPtr ctx, IntPtr[] args);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetPropertyStringFn(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetPropertyStringFn(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ObservePropertyFn(IntPtr ctx, ulong replyUserdata, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int RequestLogMessagesFn(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr WaitEventFn(IntPtr ctx, double timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void WakeupFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeFn(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr ErrorStringFn(int error);

    private sealed class Native(IntPtr lib, string path)
    {
        public string Path { get; } = path;
        public IntPtr Library { get; } = lib;
        public readonly ClientApiVersionFn ClientApiVersion = Get<ClientApiVersionFn>(lib, "mpv_client_api_version");
        public readonly CreateFn Create = Get<CreateFn>(lib, "mpv_create");
        public readonly InitializeFn Initialize = Get<InitializeFn>(lib, "mpv_initialize");
        public readonly TerminateDestroyFn TerminateDestroy = Get<TerminateDestroyFn>(lib, "mpv_terminate_destroy");
        public readonly SetOptionStringFn SetOptionString = Get<SetOptionStringFn>(lib, "mpv_set_option_string");
        public readonly CommandFn Command = Get<CommandFn>(lib, "mpv_command");
        public readonly SetPropertyStringFn SetPropertyString = Get<SetPropertyStringFn>(lib, "mpv_set_property_string");
        public readonly GetPropertyStringFn GetPropertyString = Get<GetPropertyStringFn>(lib, "mpv_get_property_string");
        public readonly ObservePropertyFn ObserveProperty = Get<ObservePropertyFn>(lib, "mpv_observe_property");
        public readonly RequestLogMessagesFn RequestLogMessages = Get<RequestLogMessagesFn>(lib, "mpv_request_log_messages");
        public readonly WaitEventFn WaitEvent = Get<WaitEventFn>(lib, "mpv_wait_event");
        public readonly WakeupFn Wakeup = Get<WakeupFn>(lib, "mpv_wakeup");
        public readonly FreeFn Free = Get<FreeFn>(lib, "mpv_free");
        public readonly ErrorStringFn ErrorString = Get<ErrorStringFn>(lib, "mpv_error_string");

        private static T Get<T>(IntPtr lib, string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
    }
}
