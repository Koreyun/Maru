namespace Couch.Media.Playback.Mpv;

/// <summary>mpv_format from client.h.</summary>
public enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
}

/// <summary>mpv_event_id from client.h (the ones Couch uses, plus their neighbours).</summary>
public enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25,
}

/// <summary>mpv_end_file_reason from client.h.</summary>
public enum MpvEndFileReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5,
}

/// <summary>An mpv event, copied out of mpv's memory so it can outlive the next mpv_wait_event.</summary>
public sealed record MpvEvent(MpvEventId Id, int Error = 0, ulong ReplyUserdata = 0)
{
    /// <summary>For PropertyChange: the property's name.</summary>
    public string? PropertyName { get; init; }

    /// <summary>For PropertyChange: double, bool, long or string by format; null when unavailable or MpvFormat.None.</summary>
    public object? PropertyValue { get; init; }

    /// <summary>For EndFile.</summary>
    public MpvEndFileReason? EndReason { get; init; }

    /// <summary>For EndFile with reason Error: mpv's error code.</summary>
    public int EndError { get; init; }

    /// <summary>For LogMessage: "prefix: text".</summary>
    public string? LogText { get; init; }

    public string? LogLevel { get; init; }
}

/// <summary>
/// One mpv instance (one mpv_handle). The native implementation is <see cref="LibMpv"/>; tests
/// use a fake. mpv's client API may be called from any thread.
/// Dispose = mpv_terminate_destroy.
/// </summary>
public interface IMpv : IDisposable
{
    /// <summary>mpv_set_option_string; before Initialize.</summary>
    void SetOption(string name, string value);

    void Initialize();

    /// <summary>mpv_command with the arguments as separate strings (paths with spaces are safe).</summary>
    void Command(params string[] args);

    void SetProperty(string name, string value);

    /// <summary>mpv_get_property_string; null when the property is unavailable.</summary>
    string? GetProperty(string name);

    void ObserveProperty(ulong id, string name, MpvFormat format);

    /// <summary>mpv_request_log_messages: "no", "fatal", "error", "warn", "info", "v", "debug".</summary>
    void RequestLogMessages(string minLevel);

    /// <summary>mpv_wait_event. A negative timeout waits until there is an event.</summary>
    MpvEvent WaitEvent(double timeoutSeconds);

    /// <summary>mpv_wakeup: makes a waiting WaitEvent return.</summary>
    void Wakeup();
}

public sealed class MpvException(string message, int code = 0) : Exception(message)
{
    public int Code { get; } = code;
}
