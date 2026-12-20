using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>
/// Real-time Dolby Digital (AC-3) for the front: 5.1 PCM in, an IEC 61937 bitstream out, ready for
/// an HDMI device opened exclusive with the Dolby Digital subtype. HDMI ARC carries no multichannel
/// PCM but does carry Dolby Digital 5.1, so this is how a soundbar behind a TV gets a discrete
/// centre and LFE.
/// The encoding is FFmpeg's (its ac3 encoder and spdif muxer), run as a separate ffmpeg.exe fed
/// through pipes: Maru links no codec. The output side drives it: each time the device asks for
/// N frames of bitstream, N frames of PCM go in, so the encoder's delay stays constant. Before the
/// first packets come out the device gets zeros (the receiver hears silence while it locks on).
/// </summary>
public sealed class DolbyDigitalEncoder : IDisposable
{
    /// <summary>KSDATAFORMAT_SUBTYPE_IEC61937_DOLBY_DIGITAL.</summary>
    public static readonly Guid Subtype = new("00000092-0000-0010-8000-00aa00389b71");

    private readonly Process _ff;
    private readonly Stream _in;
    private readonly Thread _reader;
    private readonly object _gate = new();
    private readonly Queue<byte[]> _chunks = new();
    private byte[]? _head;
    private int _headAt;
    private long _buffered;
    private byte[] _pcm = [];
    private volatile bool _closed;
    private volatile bool _ended; // ffmpeg closed its output: it has gone

    public long Starved { get; private set; }

    /// <summary>One IEC 61937 burst: an AC-3 frame of 1536 samples, as 1536 stereo 16-bit frames.</summary>
    public const int BurstBytes = 1536 * 4;

    /// <summary>
    /// The most bitstream kept waiting. ffmpeg takes a while to start and to fill its pipes; what
    /// came out late would otherwise stay as delay for good (the output asks for as much as goes
    /// in). Whole bursts beyond this are dropped, which costs 32 ms of sound each, only after a
    /// start. One burst covers the device's next read (2 measured 52 ms waiting, 4 starved reads at start only).
    /// </summary>
    public int MaxBufferedBursts { get; init; } = 1;

    public long DroppedBursts { get; private set; }

    /// <summary>
    /// Bitstream left waiting (bytes) right after the start's backlog was cut, or null before. It
    /// lands anywhere from one to two bursts, so the front's delay moved by up to 32 ms from one start
    /// to the next; the router tops its average up to 1.5 bursts with PCM delay. Set at the start's cut, else from the level 0.5 to 1.5 s in.
    /// </summary>
    public long? SettledBytes { get; private set; }
    private readonly System.Diagnostics.Stopwatch _reads = new();
    private long _levelSum, _levelCount;
    private long _consumed; // bytes taken from the bitstream, dropped or played

    /// <summary>Bytes of bitstream waiting (4 bytes a frame): the encoder's delay, once it runs.</summary>
    public long BufferedFrames { get { lock (_gate) return _buffered / 4; } }

    public DolbyDigitalEncoder(string ffmpegPath, int bitrateKbps = 640)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-fflags", "nobuffer", "-probesize", "32", "-analyzeduration", "0",
            "-blocksize", "4608", "-f", "f32le", "-ar", "48000", "-ac", "6", "-ch_layout", "5.1(side)", "-i", "pipe:0",
            "-c:a", "ac3", "-b:a", bitrateKbps + "k",
            "-flush_packets", "1", "-f", "spdif", "pipe:1",
        }) psi.ArgumentList.Add(a);
        _ff = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg did not start");
        _in = _ff.StandardInput.BaseStream;
        var outStream = _ff.StandardOutput.BaseStream;
        _reader = new Thread(() =>
        {
            var buf = new byte[6144];
            try
            {
                int n;
                while (!_closed && (n = outStream.Read(buf, 0, buf.Length)) > 0)
                    lock (_gate) { _chunks.Enqueue(buf.AsSpan(0, n).ToArray()); _buffered += n; }
            }
            catch (Exception) when (_closed) { }
            catch (IOException) { }
            _ended = true;
        }) { IsBackground = true, Name = "dolby digital out" };
        _reader.Start();
    }

    /// <summary>Feeds 6-channel float frames (FL FR C LFE SL SR).</summary>
    public void Write(ReadOnlySpan<float> frames)
    {
        if (_closed || _ended) return;
        var bytes = MemoryMarshal.AsBytes(frames);
        if (_pcm.Length < bytes.Length) _pcm = new byte[bytes.Length];
        bytes.CopyTo(_pcm);
        try { _in.Write(_pcm, 0, bytes.Length); _in.Flush(); }
        catch (IOException) { _closed = true; }
    }

    /// <summary>Fills the device's buffer with bitstream; zeros where none is ready yet.</summary>
    public void Read(Span<byte> dest)
    {
        int at = 0;
        lock (_gate)
        {
            while (at < dest.Length)
            {
                if (_head is null || _headAt >= _head.Length)
                {
                    if (!_chunks.TryDequeue(out _head)) { _head = null; break; }
                    _headAt = 0;
                }
                int n = Math.Min(dest.Length - at, _head.Length - _headAt);
                _head.AsSpan(_headAt, n).CopyTo(dest[at..]);
                _headAt += n; at += n; _buffered -= n; _consumed += n;
            }
            // Too much waiting: skip to a later burst boundary. The device's reads are not burst sized,
            // so the burst being played is cut short: the receiver mutes that one frame and locks
            // on again at the next. This happens after a start, not while playing.
            if (_buffered >= (MaxBufferedBursts + 1) * (long)BurstBytes)
            {
                long toBoundary = (BurstBytes - _consumed % BurstBytes) % BurstBytes;
                long excess = _buffered - toBoundary - MaxBufferedBursts * (long)BurstBytes;
                long bursts = Math.Max(0, excess / BurstBytes);
                Skip((int)(toBoundary + bursts * BurstBytes));
                DroppedBursts += bursts + (toBoundary > 0 ? 1 : 0);
                SettledBytes ??= _buffered;
            }
            // Most starts never need the cut, so the level is also
            // read as it plays: the average left waiting after each read, from 0.5 s to 1.5 s after the first.
            if (SettledBytes is null)
            {
                _reads.Start();
                double t = _reads.Elapsed.TotalSeconds;
                if (t >= 0.5) { _levelSum += _buffered; _levelCount++; }
                if (t >= 1.5 && _levelCount > 0) SettledBytes = _levelSum / _levelCount;
            }
        }
        if (at < dest.Length) { dest[at..].Clear(); Starved++; }
    }

    private void Skip(int bytes)
    {
        while (bytes > 0)
        {
            if (_head is null || _headAt >= _head.Length)
            {
                if (!_chunks.TryDequeue(out _head)) { _head = null; return; }
                _headAt = 0;
            }
            int n = Math.Min(bytes, _head.Length - _headAt);
            _headAt += n; bytes -= n; _buffered -= n; _consumed += n;
        }
    }

    /// <summary>False once ffmpeg has ended or takes no more sound: nothing comes out of it any more. Cheap: asked on every read.</summary>
    public bool Running => !_closed && !_ended;

    /// <summary>ffmpeg.exe: the FFmpegPath setting when given, else PATH, else winget's Gyan.FFmpeg.</summary>
    public static string? Find(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try { var p = Path.Combine(dir.Trim(), "ffmpeg.exe"); if (File.Exists(p)) return p; } catch (ArgumentException) { }
        }
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(winget))
            foreach (var d in Directory.EnumerateDirectories(winget, "Gyan.FFmpeg*"))
            {
                var hit = Directory.EnumerateFiles(d, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null) return hit;
            }
        return null;
    }

    public void Dispose()
    {
        _closed = true;
        try { _in.Close(); } catch { }
        try { if (!_ff.WaitForExit(500)) _ff.Kill(); } catch { }
        _ff.Dispose();
    }
}
