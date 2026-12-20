using System.Diagnostics;

namespace Couch.Core.Audio.Surround;

/// <summary>
/// A model that hears voices in a mix (Platform.Windows OnnxVoiceSeparator runs DeepFilterNet3):
/// one mono frame in, the voice it heard out, a fixed number of samples later.
/// Called on the audio thread, one frame at a time, in order.
/// </summary>
public interface IVoiceSeparator : IDisposable
{
    /// <summary>The only rate it works at.</summary>
    int SampleRate { get; }

    /// <summary>Samples per call.</summary>
    int FrameLength { get; }

    /// <summary>How many samples later the voice comes out than the sound it was heard in.</summary>
    int DelaySamples { get; }

    /// <summary>Hears one frame of <paramref name="mono"/> and writes the voice in it to <paramref name="voice"/> (both <see cref="FrameLength"/> long).</summary>
    void Separate(ReadOnlySpan<float> mono, Span<float> voice);
}

/// <summary>
/// Stereo on all five speakers with the voices pulled out (setting SurroundAiSplit): a model
/// hears the voices in what both sides share, they play from the centre and are taken out of the
/// front left and right; what is left (the music, the effects) goes through <see cref="StereoUpmix"/>
/// as before. The surrounds play only the room and width (left minus right, where a centred voice is
/// not): no voice to echo the centre's, and nothing the model made.
/// <para>
/// Everything plays <see cref="LatencySamples"/> later than it came in: one frame for the model to
/// gather, and the model's own delay. A picture shown with this sound is held back as long.
/// </para>
/// <para>
/// With no model, with the split switched off, or when the model turns out too slow for the audio
/// thread, it is <see cref="StereoUpmix"/> alone, just as late, so nothing jumps. Switching on and
/// off fades over one frame.
/// </para>
/// One frame in, one 5.1 frame out (FL FR C LFE SL SR); nothing is allocated once its buffers fit
/// the largest packet seen.
/// </summary>
public sealed class VoiceUpmix
{
    /// <summary>The voice's level in the centre against its level in each front speaker before.</summary>
    public const float VoiceLevel = 1.0f;

    /// <summary>The model's frame and delay when there is no model (DeepFilterNet3's), so the latency is the same either way.</summary>
    public const int DefaultFrame = 480, DefaultDelay = 1440;

    /// <summary>
    /// The share of a frame's time the model may take on average. Above it (after the first
    /// <see cref="WarmFrames"/>) the split stops for this run: the audio thread must keep up.
    /// </summary>
    public const double MostOfFrame = 0.6;

    /// <summary>Frames not counted against the model's speed: the first runs are slow.</summary>
    public const int WarmFrames = 50;

    private readonly StereoUpmix _upmix;
    private readonly IVoiceSeparator? _separator;
    private readonly Func<bool> _on;
    private readonly Action<string> _say;
    private readonly Func<long> _ticks;
    private readonly double _tickRate;
    private readonly int _frame, _delay, _mask;
    private readonly float[] _left, _right, _voice, _gain; // rings by absolute sample index; _gain: how much of the split is on
    private readonly float[] _mono, _heard;
    private float[] _rest = [], _centre = [], _asCame = [];
    private long _at; // absolute index of the next sample in
    private int _gathered;
    private float _mix; // how much of the voice is pulled out now, 0..1
    private double _cost;
    private long _frames;
    private bool _gaveUp;

    /// <param name="separator">The model, or null for none (then this is <see cref="StereoUpmix"/> alone, as late).</param>
    /// <param name="on">Whether the split is wanted now (read once a frame: the setting can change while it plays).</param>
    /// <param name="say">Tells the log when the split stops by itself.</param>
    /// <param name="ticks">A clock for the model's speed (tests give their own), in <paramref name="ticksPerSecond"/>.</param>
    public VoiceUpmix(int sampleRate, IVoiceSeparator? separator, Func<bool> on, Action<string> say, Func<long>? ticks = null, double ticksPerSecond = 0)
    {
        _upmix = new StereoUpmix(sampleRate);
        if (separator is not null && separator.SampleRate != sampleRate)
        {
            say($"surround: the voice split works at {separator.SampleRate} Hz and the sound is {sampleRate} Hz; spread without it");
            separator = null;
        }
        _separator = separator;
        _on = on;
        _say = say;
        _ticks = ticks ?? Stopwatch.GetTimestamp;
        _tickRate = ticks is null ? Stopwatch.Frequency : ticksPerSecond;
        _frame = separator?.FrameLength ?? DefaultFrame;
        _delay = separator?.DelaySamples ?? DefaultDelay;
        if (_frame <= 0 || _delay < 0) throw new ArgumentOutOfRangeException(nameof(separator), "the model's frame and delay");
        int size = 1;
        while (size < (_frame + _delay) * 4 + 4096) size <<= 1;
        _mask = size - 1;
        _left = new float[size];
        _right = new float[size];
        _voice = new float[size];
        _gain = new float[size];
        _mono = new float[_frame];
        _heard = new float[_frame];
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    /// <summary>How much later everything plays than it came in.</summary>
    public int LatencySamples => _frame + _delay;

    public TimeSpan Latency => TimeSpan.FromSeconds((double)LatencySamples / SampleRate);

    /// <summary>A model was given and has not given up.</summary>
    public bool CanSplit => _separator is not null && !_gaveUp;

    /// <summary>
    /// Mixes <paramref name="frames"/> frames: the source's first two channels are left and right
    /// (stereo played on a 5.1 device arrives that way); a mono source plays as both.
    /// </summary>
    public void Process(ReadOnlySpan<float> source, int sourceChannels, int frames, Span<float> dest)
    {
        if (_rest.Length < frames * 2) { _rest = new float[frames * 2]; _asCame = new float[frames * 2]; }
        if (_centre.Length < frames) _centre = new float[frames];
        int lag = LatencySamples;
        for (int f = 0; f < frames; f++)
        {
            float l = source[f * sourceChannels], r = sourceChannels > 1 ? source[f * sourceChannels + 1] : l;
            int i = (int)(_at & _mask);
            _left[i] = l;
            _right[i] = r;
            _mono[_gathered++] = (l + r) * 0.5f;
            if (_gathered == _frame)
            {
                Hear(_at + 1 - _frame);
                _gathered = 0;
            }
            long n = _at - lag;
            if (n < 0)
            {
                _rest[f * 2] = _rest[f * 2 + 1] = _centre[f] = _asCame[f * 2] = _asCame[f * 2 + 1] = 0;
            }
            else
            {
                int j = (int)(n & _mask);
                float v = _voice[j];
                _rest[f * 2] = _left[j] - v;
                _rest[f * 2 + 1] = _right[j] - v;
                // As it came, and only while the split is off: with the voice in the centre alone, any
                // voice on the side speakers is heard on its own, a quarter of a second after the
                // centre's (their delay), as the speakers out of step (2026-12-19, rc.59).
                float off = 1 - _gain[j];
                _asCame[f * 2] = off * _left[j];
                _asCame[f * 2 + 1] = off * _right[j];
                _centre[f] = VoiceLevel * v;
            }
            _at++;
        }
        // The surrounds play the room sound (left minus right: a centred voice is not in it, and taking
        // the voice from both sides leaves it as it was) and, only while the split is off, their own
        // side as it came. Never what is left after the voice is taken out: it carries the model's
        // slips (a light buzz on the side speakers, the owner 2026-12-19, rc.57), with no centre to hide them.
        _upmix.Process(_rest, 2, frames, dest, _asCame);
        for (int f = 0; f < frames; f++) dest[f * StereoUpmix.Channels + 2] += _centre[f];
    }

    /// <summary>The frame that started at <paramref name="start"/> is gathered: its voice goes into the ring, <see cref="_delay"/> earlier.</summary>
    private void Hear(long start)
    {
        float target = _separator is not null && !_gaveUp && _on() ? 1f : 0f;
        float from = _mix;
        _mix = target;
        long at = start - _delay;
        if (from == 0 && target == 0)
        {
            for (int k = 0; k < _frame; k++) _voice[(int)((at + k) & _mask)] = _gain[(int)((at + k) & _mask)] = 0;
            return;
        }
        long t0 = _ticks();
        try { _separator!.Separate(_mono, _heard); }
        catch (Exception ex)
        {
            GiveUp($"the voice split failed ({ex.Message})");
            _heard.AsSpan().Clear();
            _mix = 0; // nothing to fade out of: it is not called again
        }
        Count(_ticks() - t0);
        // Faded over the frame, so switching makes no click.
        for (int k = 0; k < _frame; k++)
        {
            float g = from + (target - from) * (k + 1) / _frame;
            _voice[(int)((at + k) & _mask)] = g * _heard[k];
            _gain[(int)((at + k) & _mask)] = g;
        }
    }

    private void Count(long spent)
    {
        if (_tickRate <= 0 || _gaveUp) return;
        double share = spent / _tickRate / ((double)_frame / SampleRate);
        if (++_frames <= WarmFrames) { _cost = share; return; }
        _cost += (share - _cost) * 0.02; // about the last 50 frames
        if (_cost > MostOfFrame) GiveUp($"the voice split is too slow here (it took {_cost:P0} of the time it may)");
    }

    private void GiveUp(string why)
    {
        if (_gaveUp) return;
        _gaveUp = true;
        _say($"surround: {why}; spread without it until the speakers start again");
    }
}
