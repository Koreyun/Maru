namespace Couch.Core.Audio.Surround;

/// <summary>
/// Stereo music on all five speakers and the subwoofer. The front left and right play the song as it
/// was mixed; the rest is added around it:
/// the centre plays what both sides share in the voice's range; the surrounds play what differs between
/// the sides (the room, the reverb, the wide instruments), a moment later, so the song still comes from
/// the front, with a little of their own side under it so a mono song does not fall silent there; the
/// subwoofer plays the shared bass.
/// One frame in, one 5.1 frame out (FL FR C LFE SL SR), nothing allocated: it runs on the audio thread.
/// </summary>
public sealed class StereoUpmix
{
    public const int Channels = 6;
    public const uint Mask = SurroundLayout.FivePointOneSide;

    /// <summary>How much later the surrounds play: below an echo, enough for the ear to place the song in front.</summary>
    public const double SurroundDelayMs = 12;

    /// <summary>The added channels' levels against the song in front.</summary>
    public const float Centre = 0.5f, Ambience = 0.7f, OwnSide = 0.35f;

    /// <summary>A decoder plays the subwoofer's channel 10 dB louder than the rest, so it is sent well below.</summary>
    public const float Sub = 0.2f;

    private readonly Biquad _voiceLow, _voiceHigh, _subA, _subB, _leftLow, _leftHigh, _rightLow, _rightHigh;
    private readonly float[] _left, _right;
    private int _at;

    public StereoUpmix(int sampleRate)
    {
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _voiceLow = Biquad.HighPass(sampleRate, 150);
        _voiceHigh = Biquad.LowPass(sampleRate, 7000);
        _subA = Biquad.LowPass(sampleRate, 100);
        _subB = Biquad.LowPass(sampleRate, 100);
        _leftLow = Biquad.HighPass(sampleRate, 200);
        _rightLow = Biquad.HighPass(sampleRate, 200);
        _leftHigh = Biquad.LowPass(sampleRate, 9000);
        _rightHigh = Biquad.LowPass(sampleRate, 9000);
        int delay = Math.Max(1, (int)Math.Round(sampleRate * SurroundDelayMs / 1000));
        _left = new float[delay];
        _right = new float[delay];
    }

    /// <summary>
    /// Mixes <paramref name="frames"/> frames: the source's first two channels are the song's left and
    /// right (stereo played on a 5.1 device arrives that way); a mono source plays as both.
    /// </summary>
    /// <param name="ownSide">Where the surrounds take their own side from, stereo, when not from
    /// <paramref name="source"/> (<see cref="VoiceUpmix"/> gives the sound as it came, so nothing the
    /// model got wrong reaches the surrounds); empty: from the source.</param>
    public void Process(ReadOnlySpan<float> source, int sourceChannels, int frames, Span<float> dest, ReadOnlySpan<float> ownSide = default)
    {
        bool own = !ownSide.IsEmpty;
        for (int f = 0; f < frames; f++)
        {
            float l = source[f * sourceChannels], r = sourceChannels > 1 ? source[f * sourceChannels + 1] : l;
            float mid = (l + r) * 0.5f, side = (l - r) * 0.5f;
            float ownL = own ? ownSide[f * 2] : l, ownR = own ? ownSide[f * 2 + 1] : r;
            float pastL = _left[_at], pastR = _right[_at];
            _left[_at] = Ambience * side + OwnSide * ownL;
            _right[_at] = -Ambience * side + OwnSide * ownR;
            if (++_at == _left.Length) _at = 0;

            var o = dest.Slice(f * Channels, Channels);
            o[0] = l;
            o[1] = r;
            o[2] = Centre * _voiceHigh.Next(_voiceLow.Next(mid));
            o[3] = Sub * _subB.Next(_subA.Next(mid));
            o[4] = _leftHigh.Next(_leftLow.Next(pastL));
            o[5] = _rightHigh.Next(_rightLow.Next(pastR));
        }
    }

    /// <summary>A second-order filter (the Audio EQ Cookbook's low and high pass, Q 0.707).</summary>
    private sealed class Biquad
    {
        private readonly double _b0, _b1, _b2, _a1, _a2;
        private double _z1, _z2;

        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2) =>
            (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

        private static (double Cos, double Alpha) At(int rate, double hz)
        {
            double w = 2 * Math.PI * Math.Min(hz, rate * 0.45) / rate;
            return (Math.Cos(w), Math.Sin(w) / Math.Sqrt(2));
        }

        public static Biquad LowPass(int rate, double hz)
        {
            var (cos, alpha) = At(rate, hz);
            return new((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public static Biquad HighPass(int rate, double hz)
        {
            var (cos, alpha) = At(rate, hz);
            return new((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public float Next(float x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            // A silent song would leave numbers too small to calculate quickly.
            if (Math.Abs(_z1) < 1e-20) _z1 = 0;
            if (Math.Abs(_z2) < 1e-20) _z2 = 0;
            return (float)y;
        }
    }
}
