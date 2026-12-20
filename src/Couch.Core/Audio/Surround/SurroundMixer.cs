namespace Couch.Core.Audio.Surround;

/// <summary>The three physical places sound leaves from.</summary>
public enum SurroundOutput { Front = 0, Left = 1, Right = 2 }

/// <summary>One physical output's own settings: its level, and whether it plays at all.</summary>
public sealed record OutputTrim(double GainDb = 0, bool Muted = false);

/// <summary>
/// How the six buses become the three outputs. Defaults are the spec's starting matrix:
/// HDMI_L = FL + 0.707 C + LFE_GAIN x LFE, HDMI_R likewise, each surround output carries its
/// surround channel on every one of its speakers.
/// </summary>
public sealed record SurroundMix
{
    /// <summary>The centre into each front side: 0.707 (-3 dB) keeps its power when it becomes a phantom centre.</summary>
    public double CentreGain { get; init; } = 0.707;

    /// <summary>LFE into each front side. The soundbar's own crossover sends it on to its subwoofer.</summary>
    public double LfeGain { get; init; } = 0.5;

    /// <summary>
    /// Applied to every output alike, so the front sum (up to 1 + 0.707 + LFE) has room before
    /// it clips and the surrounds stay balanced against it. Anything still over full scale is
    /// soft-limited (see <see cref="SurroundMixer.SoftClip"/>), never wrapped.
    /// </summary>
    public double HeadroomDb { get; init; } = -6;

    /// <summary>
    /// Discrete centre and LFE: only when the front output itself has at least six channels
    /// (multichannel PCM reaches the soundbar, which plain HDMI ARC usually cannot carry). Off,
    /// the centre is a phantom centre; never reported as discrete in that case.
    /// </summary>
    public bool DiscreteFront { get; init; }

    /// <summary>Corrects a room wired the other way round: the left surround bus goes to the right output and back.</summary>
    public bool SwapSurrounds { get; init; }

    /// <summary>
    /// The one channel of the left and of the right output that plays, when both are the same
    /// stereo device (one pair of speakers, one each side of the couch). Null: every channel plays.
    /// </summary>
    public int? LeftOnly { get; init; }
    public int? RightOnly { get; init; }

    /// <summary>
    /// Each channel's own volume in dB, by <see cref="SurroundBus"/> (front left, front right, centre,
    /// LFE, surround left, surround right): the quick menu's sliders while surround plays. Missing
    /// entries are 0.
    /// </summary>
    public IReadOnlyList<double> ChannelDb { get; init; } = [];

    /// <summary>
    /// The TV remote's volume carried to the surround speakers' own outputs (the soundbar follows the
    /// remote by itself): dB, and muted with the TV. A surround folded into the front is left alone.
    /// </summary>
    public double FollowDb { get; init; }
    public bool FollowMuted { get; init; }

    public OutputTrim Front { get; init; } = new();
    public OutputTrim Left { get; init; } = new();
    public OutputTrim Right { get; init; } = new();

    public OutputTrim Trim(SurroundOutput o) => o switch { SurroundOutput.Left => Left, SurroundOutput.Right => Right, _ => Front };
}

/// <summary>
/// The router's arithmetic, kept out of the audio threads' code so it can be tested: one block of
/// interleaved float source frames in, one block per output out.
///
/// An output that is not there (a Bluetooth speaker that dropped) is folded into the front pair
/// with the ITU downmix (Lo = L + 0.707 C + 0.707 Ls), so a surround channel is never silently
/// lost; the caller says which outputs are there with <see cref="SetAvailable"/>.
/// </summary>
public sealed class SurroundMixer
{
    private const float Minus3dB = 0.70710677f;

    private readonly SurroundLayout _source;
    private readonly int[] _outChannels;
    private float[][][] _gains = []; // [output][out channel][bus]
    private readonly float[] _bus = new float[6];
    private readonly bool[] _available = [true, true, true];

    public SurroundMix Mix { get; private set; }

    /// <summary>Peak of each output since the last <see cref="TakePeaks"/> (after gains, before the clip).</summary>
    private readonly float[] _peaks = new float[3];
    private readonly float[] _busPeaks = new float[6];

    public SurroundMixer(SurroundLayout source, SurroundMix mix, int frontChannels, int leftChannels, int rightChannels)
    {
        _source = source;
        _outChannels = [frontChannels, leftChannels, rightChannels];
        if (_outChannels.Any(c => c < 1)) throw new ArgumentOutOfRangeException(nameof(frontChannels), "every output needs at least one channel");
        Mix = mix;
        Build();
    }

    public int OutputChannels(SurroundOutput o) => _outChannels[(int)o];

    /// <summary>True when the front output carries a real centre and LFE (not a phantom centre).</summary>
    public bool FrontIsDiscrete => Mix.DiscreteFront && _outChannels[0] >= 6;

    public void SetMix(SurroundMix mix) { Mix = mix; Build(); }

    /// <summary>An output came back as another kind of device (a headset profile with one channel, a front without Dolby Digital).</summary>
    public void SetOutputChannels(SurroundOutput o, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        if (_outChannels[(int)o] == channels) return;
        _outChannels[(int)o] = channels;
        Build();
    }

    public void SetAvailable(SurroundOutput o, bool available)
    {
        if (_available[(int)o] == available) return;
        _available[(int)o] = available;
        Build();
    }

    public bool IsAvailable(SurroundOutput o) => _available[(int)o];

    /// <summary>The gain from a bus to one channel of one output (for tests and the diagnostics page).</summary>
    public float Gain(SurroundOutput o, int channel, SurroundBus bus) => _gains[(int)o][channel][(int)bus];

    private void Build()
    {
        var m = Mix;
        float headroom = (float)Math.Pow(10, m.HeadroomDb / 20);
        var g = new float[3][][];
        for (int o = 0; o < 3; o++)
        {
            g[o] = new float[_outChannels[o]][];
            for (int c = 0; c < _outChannels[o]; c++) g[o][c] = new float[6];
        }

        int sl = (int)(m.SwapSurrounds ? SurroundBus.SurroundRight : SurroundBus.SurroundLeft);
        int sr = (int)(m.SwapSurrounds ? SurroundBus.SurroundLeft : SurroundBus.SurroundRight);

        // Front.
        var front = g[0];
        float cg = (float)m.CentreGain, lg = (float)m.LfeGain;
        if (FrontIsDiscrete)
        {
            // Speaker order of a 5.1 device: FL FR C LFE then the surround pair (left unused here).
            front[0][0] = 1; front[1][1] = 1; front[2][2] = 1; front[3][3] = 1;
        }
        else if (front.Length == 1)
        {
            front[0][0] = front[0][1] = Minus3dB;
            front[0][2] = cg; front[0][3] = lg;
        }
        else
        {
            front[0][0] = 1; front[0][2] = cg; front[0][3] = lg;
            front[1][1] = 1; front[1][2] = cg; front[1][3] = lg;
        }

        // Surrounds: every speaker of the output gets its one channel; if it is not there,
        // its channel folds into the front on its own side.
        AddSurround(g, SurroundOutput.Left, sl, 0, m.LeftOnly);
        AddSurround(g, SurroundOutput.Right, sr, 1, m.RightOnly);

        // Each channel's own volume, wherever it lands (its speaker, or folded into the front).
        for (int b = 0; b < 6 && b < m.ChannelDb.Count; b++)
        {
            if (m.ChannelDb[b] == 0) continue;
            float kb = (float)Math.Pow(10, m.ChannelDb[b] / 20);
            for (int o = 0; o < 3; o++) foreach (var row in g[o]) row[b] *= kb;
        }

        for (int o = 0; o < 3; o++)
        {
            var t = m.Trim((SurroundOutput)o);
            double follow = o == 0 ? 0 : m.FollowDb;
            float k = t.Muted || (o != 0 && m.FollowMuted) ? 0 : headroom * (float)Math.Pow(10, (t.GainDb + follow) / 20);
            foreach (var row in g[o]) for (int b = 0; b < 6; b++) row[b] *= k;
        }
        _gains = g;
    }

    private void AddSurround(float[][][] g, SurroundOutput o, int bus, int frontSide, int? only)
    {
        if (_available[(int)o])
        {
            // One side of a shared pair; a device with no such channel (mono) plays it whole.
            if (only is { } c && c < g[(int)o].Length) { g[(int)o][c][bus] = 1; return; }
            foreach (var row in g[(int)o]) row[bus] = 1;
            return;
        }
        var front = g[0];
        if (front.Length == 1) front[0][bus] += Minus3dB * Minus3dB;
        // A discrete 5.1 front (Dolby Digital to a soundbar) has surround slots of its own: the
        // channel goes there whole, and the soundbar folds it in as its own decoder does.
        else if (FrontIsDiscrete) front[4 + frontSide][bus] += 1;
        else front[frontSide][bus] += Minus3dB;
    }

    /// <summary>
    /// Mixes <paramref name="frames"/> frames of interleaved source into each output's interleaved
    /// buffer (each must hold frames x its channel count). An output that is not available gets silence.
    /// </summary>
    public void Process(ReadOnlySpan<float> source, int frames, Span<float> front, Span<float> left, Span<float> right)
    {
        int inCh = _source.Channels;
        var toBus = _source.ToBus;
        var g = _gains;
        for (int f = 0; f < frames; f++)
        {
            Array.Clear(_bus);
            int s = f * inCh;
            for (int c = 0; c < inCh; c++)
            {
                float v = source[s + c];
                var row = toBus[c];
                for (int b = 0; b < 6; b++) if (row[b] != 0) _bus[b] += row[b] * v;
            }
            for (int b = 0; b < 6; b++) { float a = Math.Abs(_bus[b]); if (a > _busPeaks[b]) _busPeaks[b] = a; }
            Write(g[0], front, f, 0);
            Write(g[1], left, f, 1);
            Write(g[2], right, f, 2);
        }
    }

    private void Write(float[][] gains, Span<float> dest, int frame, int o)
    {
        int n = gains.Length;
        int at = frame * n;
        bool on = _available[o];
        for (int c = 0; c < n; c++)
        {
            float v = 0;
            if (on)
            {
                var row = gains[c];
                for (int b = 0; b < 6; b++) v += row[b] * _bus[b];
                float a = Math.Abs(v);
                if (a > _peaks[o]) _peaks[o] = a;
            }
            dest[at + c] = SoftClip(v);
        }
    }

    /// <summary>Unchanged up to 0.9 of full scale, then bent smoothly so it never passes 1.</summary>
    public static float SoftClip(float v)
    {
        const float knee = 0.9f, room = 1 - knee;
        float a = Math.Abs(v);
        if (a <= knee) return v;
        float bent = knee + room * MathF.Tanh((a - knee) / room);
        return v < 0 ? -bent : bent;
    }

    /// <summary>Peaks since the last call: the three outputs, then the six buses (for level meters).</summary>
    public (float[] Outputs, float[] Buses) TakePeaks()
    {
        var r = ((float[])_peaks.Clone(), (float[])_busPeaks.Clone());
        Array.Clear(_peaks);
        Array.Clear(_busPeaks);
        return r;
    }
}
