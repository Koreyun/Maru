using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.Logging;
using Couch.Media.Playback.Mpv;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Media.Previews;

/// <summary>
/// Frames for the shelf's ambient preview, at
/// DesignTokens.Preview.FrameWidth x FrameHeight, 32-bit BGRx. The source fills its own buffer on
/// its own thread and says so (<see cref="FrameReady"/>); the shell copies the newest frame out
/// when it has a moment (<see cref="CopyFrame"/>). A frame the shell has not taken yet is not
/// overwritten: when the interface thread is busy, frames are dropped, never queued.
/// </summary>
public interface IPreviewSource : IDisposable
{
    int Width { get; }
    int Height { get; }

    /// <summary>A new frame is waiting (on the source's thread).</summary>
    event Action? FrameReady;

    /// <summary>Starts playing the file, looped; muted unless <paramref name="sound"/>.</summary>
    void Start(string path, bool sound);

    /// <summary>Copies the waiting frame into <paramref name="destination"/>; false when there is none.</summary>
    bool CopyFrame(IntPtr destination, int destinationStride);

    /// <summary>Frames made and frames taken so far (the nav profile reports them).</summary>
    (int Made, int Taken) Counts { get; }
}

/// <summary>Frame buffers and the hand-over rule shared by the sources.</summary>
public abstract class PreviewSourceBase : IPreviewSource
{
    private readonly object _gate = new();
    private readonly byte[] _bytes;
    private readonly GCHandle _pin;
    private readonly IntPtr _buffer;
    private bool _waiting, _disposed;
    private int _made, _taken;

    protected PreviewSourceBase(int width = T.Preview.FrameWidth, int height = T.Preview.FrameHeight)
    {
        Width = width;
        Height = height;
        Stride = width * 4;
        // One managed buffer, pinned for mpv to draw into: copied out without unsafe code.
        _bytes = new byte[Stride * height];
        _pin = GCHandle.Alloc(_bytes, GCHandleType.Pinned);
        _buffer = _pin.AddrOfPinnedObject();
    }

    public int Width { get; }
    public int Height { get; }
    protected int Stride { get; }

    public event Action? FrameReady;

    public abstract void Start(string path, bool sound);

    public (int Made, int Taken) Counts { get { lock (_gate) return (_made, _taken); } }

    /// <summary>The source's turn: true when the shell has taken the last frame, so a new one may be drawn into <paramref name="buffer"/>.</summary>
    protected bool TryBeginFrame(out IntPtr buffer)
    {
        lock (_gate)
        {
            buffer = _buffer;
            return !_disposed && !_waiting;
        }
    }

    /// <summary>The same buffer as TryBeginFrame's, as bytes (the synthetic source draws into it).</summary>
    protected Span<byte> FrameBytes => _bytes;

    /// <summary>The frame drawn in TryBeginFrame's buffer is complete.</summary>
    protected void EndFrame()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _waiting = true;
            _made++;
        }
        FrameReady?.Invoke();
    }

    public bool CopyFrame(IntPtr destination, int destinationStride)
    {
        lock (_gate)
        {
            if (!_waiting || _disposed) return false;
            if (destinationStride == Stride) Marshal.Copy(_bytes, 0, destination, _bytes.Length);
            else
            {
                int row = Math.Min(Stride, destinationStride);
                for (int y = 0; y < Height; y++) Marshal.Copy(_bytes, y * Stride, destination + y * destinationStride, row);
            }
            _waiting = false;
            _taken++;
            return true;
        }
    }

    protected abstract void Stop();

    /// <summary>Set by <see cref="Stop"/> when a render thread could not be stopped: the frame is never freed.</summary>
    protected bool KeepFramePinned { get; set; }

    public void Dispose()
    {
        Stop();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            FrameReady = null;
        }
        // A render thread that did not stop may still be writing into the frame: it stays pinned
        // (a small leak) rather than freed under mpv.
        if (!KeepFramePinned) _pin.Free();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// A preview played by a second, small mpv (the trickplay pattern: its own instance, never the
/// film player's), rendered in software into memory (MpvSoftwareRender) so the shell can lay it
/// under the shelf's scrims. Decoded in software on two threads (the graphics card's decoder
/// stays free for a film), looped, and silent unless Preview sound is on: no sound device at
/// all (ao=null), mute and volume 0 besides.
/// </summary>
public sealed class MpvPreviewSource(Func<LibMpv> mpvFactory, ILogger log) : PreviewSourceBase
{
    /// <summary>The preview mpv's options. Sound: see <see cref="SoundOptions"/>.</summary>
    public static IReadOnlyList<(string Name, string Value)> Options { get; } =
    [
        ("vo", "libmpv"), ("config", "no"), ("terminal", "no"), ("input-default-bindings", "no"), ("input-vo-keyboard", "no"),
        ("osc", "no"), ("load-scripts", "no"), ("ytdl", "no"), ("sub-auto", "no"), ("sid", "no"), ("audio-file-auto", "no"),
        ("loop-file", "inf"), ("keep-open", "no"), ("idle", "yes"), ("hwdec", "no"), ("vd-lavc-threads", "2"),
        ("osd-level", "0"), ("cache", "no"), ("demuxer-max-bytes", "8MiB"),
    ];

    /// <summary>Silent (the default): no sound device, nothing decoded; or, with Preview sound on, the default device at the volume Windows has.</summary>
    public static IReadOnlyList<(string Name, string Value)> SoundOptions(bool sound) => sound
        ? [("aid", "auto"), ("mute", "no")]
        : [("ao", "null"), ("aid", "no"), ("mute", "yes"), ("volume", "0")];

    private LibMpv? _mpv;
    private MpvSoftwareRender? _render;
    private Thread? _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop;

    public override void Start(string path, bool sound)
    {
        var watch = Stopwatch.StartNew();
        _mpv = mpvFactory();
        foreach (var (name, value) in Options.Concat(SoundOptions(sound))) _mpv.SetOption(name, value);
        _mpv.Initialize();
        _render = _mpv.CreateSoftwareRender();
        _render.Updated += () => { try { _wake.Set(); } catch (ObjectDisposedException) { } };
        _mpv.Command("loadfile", path, "replace");
        _thread = new Thread(Run) { IsBackground = true, Name = "shelf preview", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        log.Line($"preview: playing {Path.GetFileName(path)} {(sound ? "with sound (Preview sound)" : "muted (ao=null)")}, {Width} x {Height}, started in {watch.ElapsedMilliseconds} ms");
    }

    private readonly LastOneOut _cleanup = new();

    private void Run()
    {
        try { RunFrames(); }
        finally
        {
            // Stop gave up waiting for this thread: it cleans up after itself.
            if (_cleanup.ThreadEnded()) DisposeNative();
        }
    }

    private void RunFrames()
    {
        var gap = TimeSpan.FromSeconds(1.0 / T.Preview.MaxFramesPerSecond);
        var last = Stopwatch.StartNew();
        while (!_stop)
        {
            _wake.WaitOne(gap);
            if (_stop || _render is not { } render) break;
            try
            {
                if (!render.FrameWaiting()) continue;
                // Never faster than MaxFramesPerSecond, and never over a frame the shell has not taken.
                if (last.Elapsed < gap * 0.9 || !TryBeginFrame(out var buffer)) continue;
                render.Render(buffer, Width, Height, Stride);
                last.Restart();
                EndFrame();
            }
            catch (MpvException ex)
            {
                log.Warn("preview: rendering stopped: " + ex.Message);
                break;
            }
        }
    }

    protected override void Stop()
    {
        _stop = true;
        try { _wake.Set(); } catch (ObjectDisposedException) { }
        // GiveUp is false when the thread ended just as the wait ran out: then
        // nothing will dispose mpv but this, so it is done here as after a normal stop.
        if (_thread is { } thread && !thread.Join(TimeSpan.FromSeconds(2)) && _cleanup.GiveUp())
        {
            // Still inside a render: disposing mpv and freeing the frame under it would crash the
            // shell (native memory written after it was freed). The thread disposes them when it
            // ends; the frame stays pinned.
            KeepFramePinned = true;
            log.Warn("preview: the render thread did not stop within 2 s; it closes its mpv when it ends");
            return;
        }
        DisposeNative();
    }

    private void DisposeNative()
    {
        _render?.Dispose();
        _render = null;
        _mpv?.Dispose();
        _mpv = null;
        _wake.Dispose();
    }
}

/// <summary>
/// Who cleans up after a worker thread that Stop may stop waiting for: exactly one of the two.
/// The thread calls <see cref="ThreadEnded"/> as it ends, Stop calls <see cref="GiveUp"/> when its
/// wait runs out. Whichever comes second learns it, so a thread that ends just as the wait runs
/// out is neither cleaned up twice nor left with its mpv never disposed.
/// </summary>
internal sealed class LastOneOut
{
    private const int Running = 0, Ended = 1, GivenUp = 2;
    private int _state;

    /// <summary>The thread is ending. True when Stop has given up on it, so the thread cleans up.</summary>
    public bool ThreadEnded() => Interlocked.CompareExchange(ref _state, Ended, Running) == GivenUp;

    /// <summary>
    /// Stop stops waiting. True when the thread is still running (it will clean up); false when it has already ended (Stop cleans up).
    /// Also true when an earlier Stop gave up already (a second Dispose): the thread cleans up, and
    /// a second Stop disposing mpv under a render still running would crash the shell.
    /// </summary>
    public bool GiveUp() => Interlocked.CompareExchange(ref _state, GivenUp, Running) is Running or GivenUp;
}

/// <summary>
/// Frames made in memory: a slow drift of colour bands at the preview's size and frame rate. The
/// navigation profile uses it to measure what a playing preview costs the interface (the copy,
/// the upload and the drawing under the scrims) on a PC without libmpv, and tests use it so no
/// test ever decodes or plays anything.
/// </summary>
public sealed class SyntheticPreviewSource : PreviewSourceBase
{
    private Timer? _timer;
    private int _frame;

    public override void Start(string path, bool sound)
    {
        var gap = TimeSpan.FromSeconds(1.0 / T.Preview.MaxFramesPerSecond);
        _timer = new Timer(_ => Draw(), null, TimeSpan.Zero, gap);
    }

    private void Draw()
    {
        if (!TryBeginFrame(out _)) return;
        int f = Interlocked.Increment(ref _frame);
        var p = MemoryMarshal.Cast<byte, uint>(FrameBytes);
        for (int y = 0; y < Height; y++)
        {
            uint row = (uint)((y + f * 2) % 256);
            for (int x = 0; x < Width; x++)
            {
                uint band = (uint)((x + f * 3) / 40 % 2 == 0 ? 0x30 : 0x60);
                p[y * (Stride / 4) + x] = 0xFF000000u | (band << 16) | (row / 2 << 8) | (0x80 - row / 4);
            }
        }
        EndFrame();
    }

    protected override void Stop()
    {
        var done = new ManualResetEvent(false);
        if (_timer is { } t && t.Dispose(done)) done.WaitOne(TimeSpan.FromSeconds(1));
        _timer = null;
        done.Dispose();
    }
}
