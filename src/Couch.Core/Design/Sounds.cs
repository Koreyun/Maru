namespace Couch.Core.Design;

/// <summary>The whole sound set. No screen plays anything else.</summary>
public enum UiSound
{
    /// <summary>Focus moved to another control.</summary>
    Move,

    /// <summary>A control was activated (A).</summary>
    Select,

    /// <summary>Went back or closed something (B).</summary>
    Back,

    /// <summary>The action is not possible here (a setup step that is not finished, a game that cannot start).</summary>
    Error,

    /// <summary>Focus could not move further (an edge): a soft, short, low tap, quieter than Error.</summary>
    Bump,
}

/// <summary>
/// Plays the sound set. Defined here so Shell and Core never call Windows; the Windows
/// implementation lives in Couch.Platform.Windows, tests use a fake.
/// </summary>
public interface ISoundPlayer
{
    void Play(UiSound sound);

    /// <summary>Starts the looping ambient loading tone (fading in), if it is not already playing.</summary>
    void StartAmbient();

    /// <summary>Stops the ambient tone.</summary>
    void StopAmbient();
}

/// <summary>Plays nothing: for screenshots, tests and when sounds are switched off.</summary>
public sealed class SilentSoundPlayer : ISoundPlayer
{
    public static readonly SilentSoundPlayer Instance = new();
    public void Play(UiSound sound) { }
    public void StartAmbient() { }
    public void StopAmbient() { }
}

/// <summary>
/// Makes every sound of the set from code. The interface sounds are soft, short, tactile clicks:
/// a tiny bright tick (a fast-decaying high sine with a breath of filtered noise) over a short
/// warm body note. Nothing recorded, nothing copied.
/// </summary>
public static class SoundSynth
{
    public const int SampleRate = 44100;

    /// <summary>No interface sound peaks above this fraction of full scale (-6 dBFS).</summary>
    public const double UiPeak = 0.5;

    /// <summary>No interface sound is longer than this.</summary>
    public static readonly TimeSpan UiMaxLength = TimeSpan.FromMilliseconds(250);

    /// <summary>The ambient tone fades in over this long and out over that long (from the prototype).</summary>
    public static readonly TimeSpan AmbientFadeIn = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan AmbientFadeOut = TimeSpan.FromSeconds(0.6);
    public const double AmbientSeconds = 8.0;

    /// <summary>One layer of a click: a sine that decays exponentially, plus optional filtered noise.</summary>
    private sealed record Layer(double StartMs, double Hz, double Gain, double DecayMs, double Noise);

    private sealed record Spec(double Peak, IReadOnlyList<Layer> Layers);

    private static Spec SpecOf(UiSound sound) => sound switch
    {
        // A light, high tick: the most frequent sound, so the quietest.
        UiSound.Move => new(0.30, [new(0, 2400, 0.45, 2.5, 0.35), new(0, 1100, 0.55, 5, 0)]),
        // A firmer click with a warm body and a second, fainter tick just after.
        UiSound.Select => new(0.50, [new(0, 1900, 0.5, 3, 0.4), new(0, 560, 1.0, 14, 0), new(28, 2600, 0.22, 2.5, 0.2)]),
        // A softer, lower click: the same family, going down.
        UiSound.Back => new(0.42, [new(0, 1300, 0.4, 3, 0.3), new(0, 400, 1.0, 12, 0)]),
        // Two muted low knocks.
        UiSound.Error => new(0.50, [new(0, 190, 1.0, 16, 0.15), new(0, 900, 0.25, 3, 0.2), new(115, 170, 1.0, 16, 0.15), new(115, 800, 0.25, 3, 0.2)]),
        // One soft low tap with a little air: felt more than heard, so holding against an edge never nags.
        UiSound.Bump => new(0.22, [new(0, 320, 1.0, 9, 0.12), new(0, 1500, 0.18, 2, 0.15)]),
        _ => new(0, []),
    };

    /// <summary>One interface sound as mono samples (-1 to 1). Starts and ends silent so it never clicks on its own edges.</summary>
    public static float[] Render(UiSound sound)
    {
        var spec = SpecOf(sound);
        double endMs = spec.Layers.Max(l => l.StartMs + l.DecayMs * 7);
        int count = (int)Math.Ceiling(endMs / 1000.0 * SampleRate);
        var buffer = new double[count];
        uint seed = 0x2545F491u + (uint)sound * 7919u; // fixed: the same sound every time
        foreach (var layer in spec.Layers)
        {
            int start = (int)(layer.StartMs / 1000.0 * SampleRate);
            double lowpass = 0;
            for (int i = 0; start + i < count; i++)
            {
                double ms = i * 1000.0 / SampleRate;
                double env = Math.Min(1, ms / 0.6) * Math.Exp(-ms / layer.DecayMs);
                double v = Math.Sin(2 * Math.PI * layer.Hz * i / SampleRate);
                if (layer.Noise > 0)
                {
                    seed = seed * 1664525u + 1013904223u;
                    double white = (seed >> 8) / 8388608.0 - 1.0;
                    lowpass += 0.35 * (white - lowpass);
                    v += layer.Noise * lowpass * Math.Exp(-ms / 1.5);
                }
                buffer[start + i] += layer.Gain * env * v;
            }
        }
        // Fade the last 5 ms to silence.
        int fade = Math.Min(count, SampleRate / 200);
        for (int i = 0; i < fade; i++) buffer[count - 1 - i] *= i / (double)fade;
        double peak = buffer.Max(Math.Abs);
        double scale = peak > 0 ? spec.Peak / peak : 0;
        var result = new float[count];
        for (int i = 0; i < count; i++) result[i] = (float)(buffer[i] * scale);
        return result;
    }

    /// <summary>
    /// The ambient loading tone, ported unchanged from the prototype's curtain: eight seconds of a
    /// soft, slowly shifting chord (A, E and B over a low A). Every pitch and swell fits the eight
    /// seconds a whole number of times, so it loops without a click. Stereo, interleaved L R.
    /// </summary>
    public static float[] RenderAmbient()
    {
        int n = (int)(SampleRate * AmbientSeconds);
        double[] freq = [55.0, 110.0, 110.25, 164.75, 165.0, 220.0, 220.375, 329.625, 440.125, 493.875];
        double[] amp = [0.22, 0.50, 0.34, 0.30, 0.24, 0.22, 0.17, 0.13, 0.06, 0.05];
        int[] swell = [1, 2, 1, 3, 2, 1, 3, 2, 3, 1];
        double[] phase = [0.0, 1.3, 2.1, 0.7, 4.0, 5.2, 3.3, 0.2, 2.9, 1.1];
        var raw = new double[n * 2];
        double peak = 0.0001;
        const double twoPi = Math.PI * 2.0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)SampleRate;
            double l = 0.0, r = 0.0;
            for (int p = 0; p < freq.Length; p++)
            {
                double s = Math.Sin(twoPi * freq[p] * t);
                double w = twoPi * swell[p] * t / AmbientSeconds + phase[p];
                l += amp[p] * (0.72 + 0.28 * Math.Sin(w)) * s;
                r += amp[p] * (0.72 + 0.28 * Math.Sin(w + 1.1)) * s;
            }
            raw[i * 2] = l;
            raw[i * 2 + 1] = r;
            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        var result = new float[n * 2];
        double scale = 0.5 / peak; // the prototype's level: half of full scale
        for (int i = 0; i < raw.Length; i++) result[i] = (float)(raw[i] * scale);
        return result;
    }

    /// <summary>16-bit PCM WAV file bytes for the samples (interleaved when stereo).</summary>
    public static byte[] ToWav(float[] samples, int channels)
    {
        int frames = samples.Length / channels;
        int dataBytes = frames * channels * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)channels);
        bw.Write(SampleRate);
        bw.Write(SampleRate * channels * 2);
        bw.Write((short)(channels * 2));
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (var s in samples) bw.Write((short)Math.Clamp(s * 32767.0, -32767, 32767));
        bw.Flush();
        return ms.ToArray();
    }
}
