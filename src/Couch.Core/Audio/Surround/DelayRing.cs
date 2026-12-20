namespace Couch.Core.Audio.Surround;

/// <summary>
/// One output's buffer between the capture of the virtual device and that output's own clock.
///
/// It holds <see cref="TargetFrames"/> frames on average, which is the output's added delay
/// (plus a little for the capture's 10 ms packets). The two clocks never agree exactly (the HDMI,
/// the jack and the Bluetooth radio each run their own), so a fixed buffer would slowly empty or
/// fill and the outputs drift apart: the reader plays at <see cref="DriftControl"/>'s ratio
/// (slightly faster when it holds too much, slower when too little) with linear interpolation,
/// which keeps the fill, and so the delay, where it was set.
///
/// When it runs dry (nothing playing: WASAPI loopback sends no packets while the virtual device
/// is silent) it plays silence and fills back to the target before it plays again, so an output
/// never comes back early against the others. Single writer, single reader; one lock.
/// </summary>
public sealed class DelayRing
{
    private readonly object _gate = new();
    private readonly float[] _buf;
    private readonly int _capacity;
    private long _write; // frames written, total
    private double _read; // frames read, total, fractional
    private bool _primed;

    public int Channels { get; }
    public int SampleRate { get; }
    public int TargetFrames { get; private set; }
    public DriftControl Drift { get; }

    public long Underruns { get; private set; }
    public long Overruns { get; private set; }

    /// <summary>Source frames per output frame when the output runs at another rate (44.1 against 48 kHz).</summary>
    public double NominalStep { get; }

    /// <param name="sampleRate">The source's rate: the ring holds source frames, and targets count them.</param>
    /// <param name="outputRate">The output's rate; 0 for the same as the source.</param>
    public DelayRing(int channels, int sampleRate, int targetFrames, int outputRate = 0, double maxSeconds = 2.5)
    {
        Channels = channels;
        SampleRate = sampleRate;
        NominalStep = outputRate > 0 ? (double)sampleRate / outputRate : 1;
        _capacity = Math.Max(1024, (int)(sampleRate * maxSeconds));
        _buf = new float[_capacity * channels];
        Drift = new DriftControl(sampleRate);
        SetTarget(targetFrames);
    }

    public double Fill { get { lock (_gate) return _write - _read; } }

    public bool Primed { get { lock (_gate) return _primed; } }

    /// <summary>
    /// A new delay. Longer: silence until the ring holds the new amount (exactly the difference
    /// is added). Shorter: the extra frames are skipped now. Either way the outputs stay in step.
    /// </summary>
    public void SetTarget(int frames)
    {
        frames = Math.Clamp(frames, 0, _capacity - 1024);
        lock (_gate)
        {
            TargetFrames = frames;
            double fill = _write - _read;
            if (fill > frames + 1) _read = _write - frames;
            else if (fill < frames - 1) _primed = false;
            Drift.Reset();
        }
    }

    public void Write(ReadOnlySpan<float> interleaved, int frames)
    {
        lock (_gate)
        {
            for (int f = 0; f < frames; f++)
            {
                int at = (int)(_write % _capacity) * Channels;
                interleaved.Slice(f * Channels, Channels).CopyTo(_buf.AsSpan(at, Channels));
                _write++;
            }
            // Over capacity (the reader stalled: a device that froze): keep the newest.
            if (_write - _read > _capacity - 2)
            {
                _read = _write - TargetFrames;
                Overruns++;
                Drift.Reset();
            }
        }
    }

    /// <summary>Fills <paramref name="dest"/> with <paramref name="frames"/> frames. Returns the frames that were real sound.</summary>
    public int Read(Span<float> dest, int frames, double elapsedSeconds)
    {
        lock (_gate)
        {
            double fill = _write - _read;
            if (!_primed)
            {
                if (fill >= TargetFrames && fill >= 2) { _primed = true; Drift.Reset(); }
                else { dest[..(frames * Channels)].Clear(); return 0; }
            }

            double step = NominalStep * Drift.Update(fill, TargetFrames, elapsedSeconds);
            int real = 0;
            for (int f = 0; f < frames; f++)
            {
                long i = (long)Math.Floor(_read);
                if (i + 1 >= _write)
                {
                    // Dry: silence for the rest, and fill back to the target before playing again.
                    dest[(f * Channels)..(frames * Channels)].Clear();
                    _primed = false;
                    Underruns++;
                    break;
                }
                float t = (float)(_read - i);
                int a = (int)(i % _capacity) * Channels, b = (int)((i + 1) % _capacity) * Channels;
                for (int c = 0; c < Channels; c++)
                    dest[f * Channels + c] = _buf[a + c] + (_buf[b + c] - _buf[a + c]) * t;
                _read += step;
                real++;
            }
            return real;
        }
    }
}

/// <summary>
/// Keeps a ring's fill at its target by nudging the playback rate: a PI controller on the
/// smoothed fill (capture arrives in 10 ms packets, so the raw fill is a saw tooth), limited to
/// +/- 0.5 %, far beyond real clock differences (around 0.01 %) and far below a pitch anyone hears.
/// </summary>
public sealed class DriftControl(int sampleRate)
{
    public const double MaxCorrection = 0.005;
    private const double Kp = 0.05, Ki = 0.004, SmoothSeconds = 1.0;

    private double _avg = double.NaN;
    private double _integral;

    public double Ratio { get; private set; } = 1;

    /// <summary>Smoothed fill minus target, in milliseconds (diagnostics).</summary>
    public double ErrorMs { get; private set; }

    public void Reset() { _avg = double.NaN; _integral = 0; Ratio = 1; }

    public double Update(double fill, int target, double elapsedSeconds)
    {
        if (elapsedSeconds <= 0) elapsedSeconds = 0.01;
        double a = Math.Min(1, elapsedSeconds / SmoothSeconds);
        _avg = double.IsNaN(_avg) ? fill : _avg + (fill - _avg) * a;
        double err = (_avg - target) / sampleRate; // seconds
        ErrorMs = err * 1000;
        _integral = Math.Clamp(_integral + err * elapsedSeconds, -MaxCorrection / Ki, MaxCorrection / Ki);
        Ratio = 1 + Math.Clamp(Kp * err + Ki * _integral, -MaxCorrection, MaxCorrection);
        return Ratio;
    }
}
