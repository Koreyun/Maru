namespace Couch.Core.Design;

/// <summary>
/// The values the sound mixer works with. Levels follow the agent's loading screen (gain =
/// volume / 100, as its waveOutSetVolume scale), so 100 % is each sound as SoundSynth made it.
/// </summary>
public static class SoundMix
{
    /// <summary>The mixer always gives stereo, interleaved L R, at SoundSynth.SampleRate.</summary>
    public const int Channels = 2;

    /// <summary>At most this many interface sounds at once; a new one past it replaces the oldest.</summary>
    public const int MaxVoices = 8;

    /// <summary>Above this level the mix is bent smoothly towards full scale instead of clipping.</summary>
    public const double LimiterKnee = 0.8;

    /// <summary>The limiter never goes above this (about -0.2 dBFS).</summary>
    public const double LimiterCeiling = 0.98;

    /// <summary>A change of volume glides over this long, so a step never clicks.</summary>
    public static readonly TimeSpan GainGlide = TimeSpan.FromMilliseconds(20);

    /// <summary>The output closes the sound device after this long with nothing to play, and opens it again on the next sound.</summary>
    public static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(30);

    /// <summary>The output hands sound to Windows in buffers this long, this many at a time (the latency is about their sum).</summary>
    public static readonly TimeSpan BufferLength = TimeSpan.FromMilliseconds(10);
    public const int BufferCount = 4;

    /// <summary>The gain for a volume setting of 0 to 100 (0 is silent).</summary>
    public static double GainFor(int volumePercent) => Math.Clamp(volumePercent, 0, 100) / 100.0;

    /// <summary>The soft limiter: unchanged up to the knee, then bent smoothly towards the ceiling, never past it.</summary>
    public static float Limit(double x)
    {
        double a = Math.Abs(x);
        if (a <= LimiterKnee) return (float)x;
        double room = LimiterCeiling - LimiterKnee;
        double bent = LimiterKnee + room * Math.Tanh((a - LimiterKnee) / room);
        return (float)(Math.Sign(x) * bent);
    }

    /// <summary>Frames (one sample per channel) in a length of time.</summary>
    public static int Frames(TimeSpan time) => (int)Math.Round(time.TotalSeconds * SoundSynth.SampleRate);

    /// <summary>16-bit PCM for the output, from mixed samples (-1 to 1).</summary>
    public static void ToPcm16(ReadOnlySpan<float> samples, Span<short> pcm)
    {
        for (int i = 0; i < samples.Length; i++)
            pcm[i] = (short)Math.Clamp(Math.Round(samples[i] * 32767.0), -32767, 32767);
    }
}

/// <summary>Something that fills sound buffers on demand: the mixer, for an output.</summary>
public interface IAudioSource
{
    /// <summary>
    /// Fills the buffer (stereo, interleaved, SoundSynth.SampleRate) and says whether anything
    /// is still playing. False means the buffer is silence and nothing is waiting.
    /// </summary>
    bool Read(Span<float> buffer);
}

/// <summary>
/// Where the mixer's sound goes. The Windows one (Couch.Platform.Windows.Sound.WaveOutAudioOutput)
/// opens the default sound device when there is something to play and closes it again after
/// SoundMix.IdleClose of silence; tests use a fake that pulls buffers by hand.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Starts pulling from the source if it is not already. Cheap to call for every sound.</summary>
    void EnsureRunning(IAudioSource source);
}

/// <summary>Decides when an output has been silent long enough to close the sound device.</summary>
public sealed class OutputIdleTimer(TimeSpan closeAfter)
{
    private readonly int _limit = SoundMix.Frames(closeAfter);
    private int _silent;

    /// <summary>After each buffer: true when the output should close now.</summary>
    public bool Update(bool active, int frames)
    {
        _silent = active ? 0 : _silent + frames;
        return _silent >= _limit;
    }

    public void Reset() => _silent = 0;
}

/// <summary>
/// What a sound device that will not open means. One that has never opened is given up: the plain
/// player takes over. One that has is only taken for now (a film passing its sound to the receiver
/// holds it for itself): sounds are dropped and it is tried again, at most every
/// <see cref="RetryAfter"/>. One failure used to switch the mixer off until Maru restarted.
/// </summary>
public sealed class OutputOpenRule
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(3);

    private bool _opened;
    private TimeSpan? _failedAt;

    public bool GivenUp { get; private set; }

    public bool MayOpen(TimeSpan now) => !GivenUp && (_failedAt is not { } at || now - at >= RetryAfter);

    public void Opened()
    {
        _opened = true;
        _failedAt = null;
    }

    /// <summary>True when the device is given up.</summary>
    public bool Failed(TimeSpan now)
    {
        _failedAt = now;
        return GivenUp = !_opened;
    }
}

/// <summary>
/// Mixes the sound set: any number of short interface sounds over each other and over the
/// looping ambient tone, with a gain for each, a smooth fade for the ambient tone, gliding
/// volume changes and a soft limiter so a pile of sounds never clips. Pure arithmetic; one
/// thread plays, another reads. Out: stereo, interleaved L R, at SoundSynth.SampleRate.
/// </summary>
public sealed class SoundMixer : IAudioSource
{
    private readonly object _gate = new();
    private readonly List<Voice> _voices = [];
    private readonly Glide _uiGain = new(1), _ambientGain = new(1);
    private float[]? _loop;
    private int _loopFrame;
    private double _fade;      // 0 silent .. 1 full, before the curve
    private double _fadeStep;  // per frame; negative while fading out, 0 when steady

    private sealed class Voice(float[] mono, float gain)
    {
        public readonly float[] Mono = mono;
        public readonly float Gain = gain;
        public int Frame;
    }

    /// <summary>Interface sounds' gain (0 to 1); changes glide over SoundMix.GainGlide.</summary>
    public double UiGain
    {
        get { lock (_gate) return _uiGain.Target; }
        set { lock (_gate) _uiGain.Target = Math.Clamp(value, 0, 1); }
    }

    /// <summary>The ambient tone's gain (0 to 1), on top of its fade; changes glide too.</summary>
    public double AmbientGain
    {
        get { lock (_gate) return _ambientGain.Target; }
        set { lock (_gate) _ambientGain.Target = Math.Clamp(value, 0, 1); }
    }

    public int VoiceCount { get { lock (_gate) return _voices.Count; } }

    /// <summary>True from StartAmbient until its fade-out has finished.</summary>
    public bool AmbientPlaying { get { lock (_gate) return _loop is not null; } }

    /// <summary>The ambient fade's current level (0 to 1, after the curve).</summary>
    public double AmbientLevel { get { lock (_gate) return FadeCurve(_fade); } }

    /// <summary>Adds a mono sound; it plays on both channels from the next buffer.</summary>
    public void Play(float[] mono, double gain = 1)
    {
        if (mono.Length == 0) return;
        lock (_gate)
        {
            if (_voices.Count >= SoundMix.MaxVoices) _voices.RemoveAt(0);
            _voices.Add(new Voice(mono, (float)Math.Clamp(gain, 0, 1)));
        }
    }

    /// <summary>Starts the stereo loop fading in (or turns a fade-out back into a fade-in, from where it is).</summary>
    public void StartAmbient(float[] stereoLoop, TimeSpan fadeIn)
    {
        if (stereoLoop.Length < SoundMix.Channels) return;
        lock (_gate)
        {
            if (_loop is null) { _loop = stereoLoop; _loopFrame = 0; _fade = 0; }
            _fadeStep = 1.0 / Math.Max(1, SoundMix.Frames(fadeIn));
        }
    }

    /// <summary>Fades the loop out from wherever its fade is; it stops when silent.</summary>
    public void StopAmbient(TimeSpan fadeOut)
    {
        lock (_gate)
        {
            if (_loop is null) return;
            _fadeStep = -1.0 / Math.Max(1, SoundMix.Frames(fadeOut));
        }
    }

    public bool Read(Span<float> buffer)
    {
        int frames = buffer.Length / SoundMix.Channels;
        lock (_gate)
        {
            for (int f = 0; f < frames; f++)
            {
                double l = 0, r = 0;
                double ui = _uiGain.Next();
                for (int v = 0; v < _voices.Count; v++)
                {
                    var voice = _voices[v];
                    double s = voice.Mono[voice.Frame++] * voice.Gain * ui;
                    l += s;
                    r += s;
                }
                double amb = _ambientGain.Next();
                if (_loop is { } loop)
                {
                    double g = FadeCurve(_fade) * amb;
                    l += loop[_loopFrame * 2] * g;
                    r += loop[_loopFrame * 2 + 1] * g;
                    _loopFrame = (_loopFrame + 1) % (loop.Length / 2);
                    if (_fadeStep != 0)
                    {
                        _fade = Math.Clamp(_fade + _fadeStep, 0, 1);
                        if (_fade >= 1 && _fadeStep > 0) _fadeStep = 0;
                        else if (_fade <= 0 && _fadeStep < 0) { _loop = null; _fadeStep = 0; }
                    }
                }
                buffer[f * 2] = SoundMix.Limit(l);
                buffer[f * 2 + 1] = SoundMix.Limit(r);
                _voices.RemoveAll(x => x.Frame >= x.Mono.Length);
            }
            buffer[(frames * 2)..].Clear();
            return _voices.Count > 0 || _loop is not null;
        }
    }

    /// <summary>The fade's shape: smooth at both ends (the design system's EaseInOut), so it never starts or stops abruptly.</summary>
    public static double FadeCurve(double t) => DesignTokens.Motion.Evaluate(DesignTokens.Easing.EaseInOut, t);

    /// <summary>A gain that moves towards its target by at most full scale per SoundMix.GainGlide.</summary>
    private sealed class Glide(double start)
    {
        private static readonly double Step = 1.0 / Math.Max(1, SoundMix.Frames(SoundMix.GainGlide));
        private double _now = start;
        public double Target = start;

        public double Next()
        {
            if (_now < Target) _now = Math.Min(Target, _now + Step);
            else if (_now > Target) _now = Math.Max(Target, _now - Step);
            return _now;
        }
    }
}

/// <summary>
/// The shell's sound player: every interface sound through one SoundMixer, so clicks overlap
/// each other and the ambient tone (the old PlaySound player could only play one at a time).
/// Levels come from the settings (UiSounds, UiSoundVolume, SplashSoundVolume). It never
/// changes the sound device or any Windows volume; sound goes to the default device.
/// </summary>
public sealed class MixingSoundPlayer : ISoundPlayer, IDisposable
{
    private static readonly Lazy<float[]>[] UiSounds = Enum.GetValues<UiSound>()
        .Select(s => new Lazy<float[]>(() => SoundSynth.Render(s)))
        .ToArray();
    private static readonly Lazy<float[]> AmbientLoop = new(SoundSynth.RenderAmbient);

    private readonly IAudioOutput _output;

    public MixingSoundPlayer(IAudioOutput output) => _output = output;

    public SoundMixer Mixer { get; } = new();

    /// <summary>Interface sounds on or off (the ambient tone has its own volume).</summary>
    public bool UiSoundsOn { get; private set; } = true;

    /// <summary>Applies the sound settings; volumes are 0 to 100.</summary>
    public void SetLevels(bool uiSoundsOn, int uiVolume, int ambientVolume)
    {
        UiSoundsOn = uiSoundsOn;
        Mixer.UiGain = SoundMix.GainFor(uiVolume);
        Mixer.AmbientGain = SoundMix.GainFor(ambientVolume);
    }

    public void Play(UiSound sound)
    {
        if (!UiSoundsOn || Mixer.UiGain <= 0) return;
        Mixer.Play(UiSounds[(int)sound].Value);
        _output.EnsureRunning(Mixer);
    }

    public void StartAmbient()
    {
        if (Mixer.AmbientGain <= 0) return;
        Mixer.StartAmbient(AmbientLoop.Value, SoundSynth.AmbientFadeIn);
        _output.EnsureRunning(Mixer);
    }

    public void StopAmbient() => Mixer.StopAmbient(SoundSynth.AmbientFadeOut);

    public void Dispose() => _output.Dispose();
}
