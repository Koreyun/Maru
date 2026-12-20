using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Performance;

/// <summary>Where a present was seen: the graphics API's own event, or the graphics kernel's (any API).</summary>
public enum PresentSource { Dxgi, D3D9, Kernel }

/// <summary>
/// Frames shown by each program, from Windows' own trace events (Platform.Windows
/// EtwPresentEvents; the events PresentMon reads). Needs the Performance Log Users group or an
/// administrator; Start says why it could not start.
/// </summary>
public interface IPresentEvents : IDisposable
{
    /// <summary>Starts listening; false with the reason when Windows refused.</summary>
    bool Start(out string problem);

    /// <summary>The presents seen since the last call, per process and source.</summary>
    IReadOnlyDictionary<(int Pid, PresentSource Source), int> Take();
}

/// <summary>
/// The FPS counter's rules: frames per second of the program in front, from the presents seen
/// since the last reading. A program counted by both its API's events and the kernel's is counted
/// once, by its API's (DXGI first, then Direct3D 9, then the kernel's for Vulkan and OpenGL). The
/// shown number is the average over the last readings (ShownOver), so it does not flicker.
/// </summary>
public sealed class FrameRateMeter
{
    /// <summary>How many one-second readings the shown number averages.</summary>
    public const int ShownOver = 2;

    private readonly Queue<(int Frames, double Seconds)> _recent = new();
    private int _pid;

    /// <summary>Frames per second of the program in front, or null when it shows none (a desktop app at rest, or a game whose presents are not seen).</summary>
    public int? Fps { get; private set; }

    /// <summary>The counter's text: "60 FPS", or "– FPS" when nothing is counted.</summary>
    public string Text => Fps is { } f ? $"{f} FPS" : "– FPS";

    /// <summary>A reading: the presents seen over <paramref name="seconds"/>, and the process in front.</summary>
    public void Add(IReadOnlyDictionary<(int Pid, PresentSource Source), int> presents, double seconds, int frontPid)
    {
        if (frontPid != _pid) { _recent.Clear(); _pid = frontPid; }
        if (seconds <= 0) return;
        int frames = Frames(presents, frontPid);
        _recent.Enqueue((frames, seconds));
        while (_recent.Count > ShownOver) _recent.Dequeue();
        int all = _recent.Sum(r => r.Frames);
        double time = _recent.Sum(r => r.Seconds);
        Fps = all > 0 ? (int)Math.Round(all / time) : null;
    }

    /// <summary>The frames of one process: its first source that saw any (DXGI, Direct3D 9, the kernel).</summary>
    public static int Frames(IReadOnlyDictionary<(int Pid, PresentSource Source), int> presents, int pid)
    {
        foreach (var source in new[] { PresentSource.Dxgi, PresentSource.D3D9, PresentSource.Kernel })
            if (presents.TryGetValue((pid, source), out int n) && n > 0) return n;
        return 0;
    }
}

/// <summary>
/// The FPS counter on or off (the quick menu's FPS counter row). Off by default and when Maru
/// starts; every change is logged and raised (the agent shows or hides the counter, and tells the shell).
/// </summary>
public sealed class FpsCounterState(ILogger log)
{
    public bool On { get; private set; }

    public event Action<bool>? Changed;

    public void Set(bool on, string why)
    {
        if (on == On) return;
        On = on;
        log.Line($"fps counter: {(on ? "on" : "off")} ({why})");
        Changed?.Invoke(on);
    }

    public void Toggle(string why) => Set(!On, why);
}
