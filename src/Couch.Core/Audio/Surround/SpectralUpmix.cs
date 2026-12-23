namespace Couch.Core.Audio.Surround;

/// <summary>
/// Stereo on all five speakers the way an AV receiver's music modes do it (2026-12-19: "proper
/// live upmixing"): the sound is cut into short overlapping slices, and in each slice every band of
/// frequencies is placed by how the two sides compare there.
/// <list type="bullet">
/// <item>What both sides share, in step, is a sound with a place between the front speakers. A
/// sound in the middle (a voice, most often) moves to the centre speaker and out of the front left and
/// right; one panned to a side stays in front where it was.</item>
/// <item>What the sides do not share (the room, the reverb, the width of a wide mix), and what they
/// share in opposite step, is copied to the surround of its own side, 3 dB down. The front keeps it:
/// the song in front stays whole.</item>
/// <item>The bass (below <see cref="SteerFromHz"/>) stays in front as it was; the subwoofer plays the
/// shared bass as before.</item>
/// </list>
/// Each band's place changes smoothly, over neighbouring bands and over <see cref="TurnMs"/>. The first
/// version (rc.62) moved each band whole between front and surrounds slice by slice, and took the room
/// out of the front: on dense music the front's bands came and went, which sounded like low-quality,
/// watery sound (2026-12-22: "it sounds way better off"; UpmixMusicQualityTests measures it). A
/// centred voice is never copied to the surrounds, so a surround a little out of step does not echo it.
/// <para>
/// Everything plays <see cref="LatencySamples"/> later than it came in (one slice, 21 ms at 48 kHz).
/// Switched off, it is <see cref="StereoUpmix"/> just as late, so a held picture stays in step; switching
/// fades over a few milliseconds. One frame in, one 5.1 frame out (FL FR C LFE SL SR); nothing is
/// allocated once its buffers fit the largest packet seen. A few hundredths of a millisecond a slice.
/// </para>
/// <para>The method is the published frequency-domain upmix (Avendano and Jot, "A frequency-domain
/// approach to multichannel upmix", JAES 2004), written for Maru.</para>
/// </summary>
public sealed class SpectralUpmix
{
    /// <summary>The slice, in samples at 48 kHz (scaled with the rate): 21 ms, 47 Hz a band.</summary>
    public const int SliceAt48k = 1024;

    /// <summary>A new slice every quarter slice.</summary>
    public const int Overlap = 4;

    /// <summary>How long the two sides are compared over: long enough to tell a shared sound from a passing match, short enough to follow the music.</summary>
    public const double CompareMs = 80;

    /// <summary>Below this the sound stays in front as it came (bass has no direction, and its bands are too few to compare); full steering from <see cref="SteerFullHz"/>.</summary>
    public const double SteerFromHz = 150, SteerFullHz = 250;

    /// <summary>How alike two sides that share nothing still look over <see cref="CompareMs"/>; below it a band counts as not shared at all.</summary>
    public const float NotShared = 0.3f;

    /// <summary>How alike counts as fully shared.</summary>
    public const float Shared = 0.9f;

    /// <summary>The room's level in the surrounds against its level in the front (-3 dB): added around the song, not taken from it.</summary>
    public const float RoomLevel = 0.7f;

    /// <summary>How quickly a band's place may change: slow enough that nothing flutters, quick enough to follow a song.</summary>
    public const double TurnMs = 120;

    private readonly int _n, _hop, _bins, _lowBin, _fullBin;
    private readonly float _keep; // how much of the last comparison stays each slice
    private readonly float[] _window; // analysis and synthesis (the square root of a Hann)
    private readonly Fft _fft;
    private readonly float[] _inL, _inR; // the last slice of input, a ring
    private int _pos, _gathered;
    private readonly float[] _re, _im, _re2, _im2, _re3, _im3;
    private readonly float[] _pll, _prr, _plrRe, _plrIm; // the comparison, per band
    private readonly float[] _lr, _li, _rr, _ri; // this slice's left and right, per band
    private readonly float[] _centreRaw, _roomRaw, _centre, _room; // where each band wants to go, and the smoothed gains
    private readonly double[] _centreSum, _roomSum;
    private readonly float _turn; // how far a gain moves toward its wish each slice
    private readonly float[][] _acc, _ready; // overlap-add per output (FL FR C SL SR), and the part ready to play
    private int _read;
    private readonly StereoUpmix _plain;
    private readonly Func<bool> _on;
    private float _mix, _target;
    private readonly float[] _plainOut = new float[StereoUpmix.Channels];
    private readonly Biquad _subA, _subB;
    private readonly float[] _sub; // the subwoofer's bass, held back as long as the rest
    private int _subAt;

    /// <param name="on">Whether the upmix is wanted now (read once a slice; off: <see cref="StereoUpmix"/>, as late).</param>
    public SpectralUpmix(int sampleRate, Func<bool>? on = null)
    {
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        SampleRate = sampleRate;
        int n = 256;
        while (n < SliceAt48k * (double)sampleRate / 48000 * 0.75) n *= 2;
        _n = n;
        _hop = n / Overlap;
        _bins = n / 2 + 1;
        _lowBin = (int)Math.Floor(SteerFromHz * n / sampleRate);
        _fullBin = Math.Max(_lowBin + 1, (int)Math.Ceiling(SteerFullHz * n / sampleRate));
        _keep = (float)Math.Exp(-_hop / (CompareMs / 1000 * sampleRate));
        _window = new float[n];
        for (int i = 0; i < n; i++) _window[i] = (float)Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n));
        _fft = new Fft(n);
        _inL = new float[n];
        _inR = new float[n];
        _re = new float[n]; _im = new float[n];
        _re2 = new float[n]; _im2 = new float[n];
        _re3 = new float[n]; _im3 = new float[n];
        _pll = new float[_bins]; _prr = new float[_bins]; _plrRe = new float[_bins]; _plrIm = new float[_bins];
        _lr = new float[_bins]; _li = new float[_bins]; _rr = new float[_bins]; _ri = new float[_bins];
        _centreRaw = new float[_bins]; _roomRaw = new float[_bins]; _centre = new float[_bins]; _room = new float[_bins];
        _centreSum = new double[_bins + 1]; _roomSum = new double[_bins + 1];
        _turn = 1 - (float)Math.Exp(-_hop / (TurnMs / 1000 * sampleRate));
        _acc = new float[5][];
        _ready = new float[5][];
        for (int c = 0; c < 5; c++) { _acc[c] = new float[n]; _ready[c] = new float[_hop]; }
        _plain = new StereoUpmix(sampleRate);
        _on = on ?? (() => true);
        _mix = _target = _on() ? 1 : 0;
        _subA = Biquad.LowPass(sampleRate, 100);
        _subB = Biquad.LowPass(sampleRate, 100);
        _sub = new float[n];
    }

    public int SampleRate { get; }

    /// <summary>How many samples later everything plays than it came in.</summary>
    public int LatencySamples => _n;

    public TimeSpan Latency => TimeSpan.FromSeconds((double)LatencySamples / SampleRate);

    /// <summary>
    /// Mixes <paramref name="frames"/> frames: the source's first two channels are the song's left and
    /// right; a mono source plays as both.
    /// </summary>
    public void Process(ReadOnlySpan<float> source, int sourceChannels, int frames, Span<float> dest)
    {
        float step = 1f / _hop;
        for (int f = 0; f < frames; f++)
        {
            float l = source[f * sourceChannels], r = sourceChannels > 1 ? source[f * sourceChannels + 1] : l;
            // What leaves the ring now came in one slice ago: the plain spread plays it, as late.
            float oldL = _inL[_pos], oldR = _inR[_pos];
            _inL[_pos] = l;
            _inR[_pos] = r;
            if (++_pos == _n) _pos = 0;

            var o = dest.Slice(f * StereoUpmix.Channels, StereoUpmix.Channels);
            float sub = _sub[_subAt];
            _sub[_subAt] = StereoUpmix.Sub * _subB.Next(_subA.Next((l + r) * 0.5f));
            if (++_subAt == _n) _subAt = 0;

            if (_mix != _target) _mix = _target > _mix ? Math.Min(_target, _mix + step) : Math.Max(_target, _mix - step);
            float m = _mix;
            if (m < 1)
            {
                Span<float> pair = [oldL, oldR];
                _plain.Process(pair, 2, 1, _plainOut);
            }
            int k = _read;
            o[0] = m * _ready[0][k] + (1 - m) * _plainOut[0];
            o[1] = m * _ready[1][k] + (1 - m) * _plainOut[1];
            o[2] = m * _ready[2][k] + (1 - m) * _plainOut[2];
            o[3] = m * sub + (1 - m) * _plainOut[3];
            o[4] = m * _ready[3][k] + (1 - m) * _plainOut[4];
            o[5] = m * _ready[4][k] + (1 - m) * _plainOut[5];
            if (m < 1) Array.Clear(_plainOut);

            if (++_read == _hop) _read = 0;
            if (++_gathered == _hop)
            {
                _gathered = 0;
                _target = _on() ? 1 : 0;
                Slice();
            }
        }
    }

    /// <summary>One slice: compare the sides band by band, place each part, and add it to what plays next.</summary>
    private void Slice()
    {
        int n = _n;
        // Left as the real part and right as the imaginary part: one transform for both.
        for (int i = 0; i < n; i++)
        {
            int j = (_pos + i) % n; // oldest first
            _re[i] = _inL[j] * _window[i];
            _im[i] = _inR[j] * _window[i];
        }
        _fft.Run(_re, _im, inverse: false);

        // First, each band: left and right, the comparison, and where it wants to go.
        for (int b = 0; b < _bins; b++)
        {
            int nb = (n - b) % n;
            // Unpack: L = (Z[b] + conj Z[n-b]) / 2, R = (Z[b] - conj Z[n-b]) / 2i.
            float zr = _re[b], zi = _im[b], wr = _re[nb], wi = _im[nb];
            float lr = 0.5f * (zr + wr), li = 0.5f * (zi - wi);
            float rr = 0.5f * (zi + wi), ri = -0.5f * (zr - wr);
            _lr[b] = lr; _li[b] = li; _rr[b] = rr; _ri[b] = ri;

            float k = _keep, fresh = 1 - k;
            _pll[b] = k * _pll[b] + fresh * (lr * lr + li * li);
            _prr[b] = k * _prr[b] + fresh * (rr * rr + ri * ri);
            // L times the conjugate of R.
            _plrRe[b] = k * _plrRe[b] + fresh * (lr * rr + li * ri);
            _plrIm[b] = k * _plrIm[b] + fresh * (li * rr - lr * ri);

            float steer = b <= _lowBin ? 0 : b >= _fullBin ? 1 : (float)(b - _lowBin) / (_fullBin - _lowBin);
            float centre = 0, room = 0;
            if (steer > 0)
            {
                float both = MathF.Sqrt(_pll[b] * _prr[b]) + 1e-20f;
                float cross = MathF.Sqrt(_plrRe[b] * _plrRe[b] + _plrIm[b] * _plrIm[b]);
                float alike = Math.Min(1, cross / both);
                float inStep = cross > 1e-20f ? Math.Max(0, _plrRe[b] / cross) : 0;
                float sum = _pll[b] + _prr[b] + 1e-20f;
                float place = (_prr[b] - _pll[b]) / sum; // -1 left .. 1 right
                // Shared and in step: a placed sound. So is one on one side only (nothing on the
                // other to share with). Anything else: the room.
                float placed = Math.Max(alike * inStep, Math.Abs(place));
                float front = Math.Clamp((placed - NotShared) / (Shared - NotShared), 0, 1);
                centre = steer * Math.Clamp((alike * inStep - NotShared) / (Shared - NotShared), 0, 1) * Math.Max(0, 1 - Math.Abs(place));
                room = steer * MathF.Sqrt(1 - front * front);
            }
            _centreRaw[b] = centre;
            _roomRaw[b] = room;
        }

        // Then the wishes smoothed over neighbouring bands (about a sixth of an octave) and over time
        // (TurnMs), so no band jumps between the speakers from one slice to the next: those jumps
        // were holes coming and going in the front's sound, heard as watery, low-quality music.
        Smooth(_centreRaw, _centreSum, _centre);
        Smooth(_roomRaw, _roomSum, _room);
        Measure(_centreRaw, _centre, 0);
        Measure(_roomRaw, _room, 1);

        // Outputs as pairs for the way back: (FL, FR) in _re/_im, (C, SL) in _re2/_im2, (SR, -) in _re3/_im3.
        for (int b = 0; b < _bins; b++)
        {
            int nb = (n - b) % n;
            float lr = _lr[b], li = _li[b], rr = _rr[b], ri = _ri[b];
            float centre = _centre[b], room = _room[b] * RoomLevel;
            // The front keeps the song whole but for its middle: half of what both sides have, as much
            // as the place says, which the centre speaker plays instead.
            float cr = centre * 0.5f * (lr + rr), ci = centre * 0.5f * (li + ri);
            float flr = lr - cr, fli = li - ci, frr = rr - cr, fri = ri - ci;
            // From one speaker as loud as from two: the two added up in the room.
            const float Root2 = 1.41421356f;
            float ccr = Root2 * cr, cci = Root2 * ci;
            // The surrounds play a copy of the room alone: what the two sides do not share.
            float slr = room * lr, sli = room * li, srr = room * rr, sri = room * ri;

            // Two real signals in one inverse transform: Y = A + iB at b, conj(A) + i conj(B) at n - b.
            Pack(_re, _im, b, nb, flr, fli, frr, fri);
            Pack(_re2, _im2, b, nb, ccr, cci, slr, sli);
            Pack(_re3, _im3, b, nb, srr, sri, 0, 0);
        }
        _fft.Run(_re, _im, inverse: true);
        _fft.Run(_re2, _im2, inverse: true);
        _fft.Run(_re3, _im3, inverse: true);

        // The square roots of a Hann twice make a Hann; at a quarter-slice step they add to 2. And 1/n for the way back.
        float scale = 0.5f / n;
        for (int i = 0; i < n; i++)
        {
            float w = _window[i] * scale;
            _acc[0][i] += w * _re[i];
            _acc[1][i] += w * _im[i];
            _acc[2][i] += w * _re2[i];
            _acc[3][i] += w * _im2[i];
            _acc[4][i] += w * _re3[i];
        }
        // The oldest quarter is complete: it plays next. Then everything moves along a quarter.
        for (int c = 0; c < 5; c++)
        {
            var acc = _acc[c];
            Array.Copy(acc, 0, _ready[c], 0, _hop);
            Array.Copy(acc, _hop, acc, 0, n - _hop);
            Array.Clear(acc, n - _hop, _hop);
        }
    }

    private double _rawMoved, _smoothMoved;
    private long _moves;

    /// <summary>
    /// For tests: the average change, slice to slice, of each band's centre and room gains as wished
    /// (what rc.62 applied) and as applied now. Steadier gains are fewer holes coming and going.
    /// </summary>
    public (double Wished, double Applied) GainMovement => _moves == 0 ? (0, 0) : (_rawMoved / _moves, _smoothMoved / _moves);

    private readonly float[] _lastRaw = new float[2 * (SliceAt48k * 4 + 1)], _lastGain = new float[2 * (SliceAt48k * 4 + 1)];

    private void Measure(float[] raw, float[] gain, int slot)
    {
        int at = slot * _bins;
        for (int b = 0; b < _bins; b++)
        {
            _rawMoved += Math.Abs(raw[b] - _lastRaw[at + b]);
            _smoothMoved += Math.Abs(gain[b] - _lastGain[at + b]);
            _lastRaw[at + b] = raw[b];
            _lastGain[at + b] = gain[b];
        }
        _moves += _bins;
    }

    /// <summary>Averages each band's wish with its neighbours (wider up high, as hearing is), then moves the gain a step toward it.</summary>
    private void Smooth(float[] raw, double[] sum, float[] gain)
    {
        sum[0] = 0;
        for (int b = 0; b < _bins; b++) sum[b + 1] = sum[b] + raw[b];
        for (int b = 0; b < _bins; b++)
        {
            int half = Math.Max(1, b / 12);
            int lo = Math.Max(0, b - half), hi = Math.Min(_bins - 1, b + half);
            float target = (float)((sum[hi + 1] - sum[lo]) / (hi - lo + 1));
            gain[b] += _turn * (target - gain[b]);
        }
    }

    private static void Pack(float[] re, float[] im, int b, int nb, float ar, float ai, float br, float bi)
    {
        re[b] = ar - bi;
        im[b] = ai + br;
        if (nb != b)
        {
            re[nb] = ar + bi;
            im[nb] = -ai + br;
        }
    }

    /// <summary>A radix-2 complex transform of one fixed size, its tables made once.</summary>
    private sealed class Fft
    {
        private readonly int _n;
        private readonly int[] _reverse;
        private readonly float[] _cos, _sin;

        public Fft(int n)
        {
            _n = n;
            int bits = (int)Math.Log2(n);
            _reverse = new int[n];
            for (int i = 0; i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
                _reverse[i] = r;
            }
            _cos = new float[n / 2];
            _sin = new float[n / 2];
            for (int i = 0; i < n / 2; i++)
            {
                _cos[i] = (float)Math.Cos(2 * Math.PI * i / n);
                _sin[i] = (float)Math.Sin(2 * Math.PI * i / n);
            }
        }

        /// <summary>In place. The inverse is not divided by n.</summary>
        public void Run(float[] re, float[] im, bool inverse)
        {
            int n = _n;
            for (int i = 0; i < n; i++)
            {
                int j = _reverse[i];
                if (j > i)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }
            float sign = inverse ? 1 : -1;
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size >> 1, stride = n / size;
                for (int start = 0; start < n; start += size)
                {
                    for (int k = 0; k < half; k++)
                    {
                        float c = _cos[k * stride], s = sign * _sin[k * stride];
                        int a = start + k, b = a + half;
                        float tr = re[b] * c - im[b] * s;
                        float ti = re[b] * s + im[b] * c;
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                    }
                }
            }
        }
    }

    /// <summary>The subwoofer's low pass (the Audio EQ Cookbook's, Q 0.707), as StereoUpmix's.</summary>
    private sealed class Biquad
    {
        private readonly double _b0, _b1, _b2, _a1, _a2;
        private double _z1, _z2;

        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2) =>
            (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

        public static Biquad LowPass(int rate, double hz)
        {
            double w = 2 * Math.PI * Math.Min(hz, rate * 0.45) / rate;
            double cos = Math.Cos(w), alpha = Math.Sin(w) / Math.Sqrt(2);
            return new((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public float Next(float x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            if (Math.Abs(_z1) < 1e-20) _z1 = 0;
            if (Math.Abs(_z2) < 1e-20) _z2 = 0;
            return (float)y;
        }
    }
}
