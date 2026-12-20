using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using Couch.Core.Audio.Surround;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>
/// The Speaker sync page's sound: a few lines spoken by one of Windows' own voices, looped, on the
/// front pair and both surrounds alike (not the centre: the soundbar's left and right sit nearer
/// the surrounds' height). A voice out of step sounds like an echo; the metronome
/// (<see cref="LineUpSource"/>) is sharper for timing, the voice for how loud each speaker is. Spoken by the PC itself, so no recording ships with Maru.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SpokenLineSource : ISurroundSource
{
    /// <summary>What the voice says, over and over.</summary>
    public const string Words =
        "This is Maru, lining up your speakers. " +
        "When every speaker is in step, this voice comes from one place. " +
        "If it sounds like an echo, one speaker is late. Change its delay a little at a time.";

    /// <summary>How loud the line plays before each speaker's own volume.</summary>
    public const double Level = 0.25;

    private readonly float[] _mono;
    private long _n;

    private SpokenLineSource(float[] mono) => _mono = mono;

    public int Channels => 6;
    public int SampleRate => 48000;
    public uint ChannelMask => SurroundLayout.FivePointOneSide;

    public void Fill(Span<float> buf, int frames)
    {
        for (int f = 0; f < frames; f++, _n++)
        {
            float v = (float)(Level * _mono[_n % _mono.Length]);
            for (int c = 0; c < 6; c++) buf[f * 6 + c] = c is 2 or 3 ? 0 : v;
        }
    }

    /// <summary>Speaks <see cref="Words"/> into memory (48 kHz mono) with a short pause after; throws when Windows has no voice.</summary>
    public static SpokenLineSource Create()
    {
        using var synth = new SpeechSynthesizer();
        if (synth.GetInstalledVoices().All(v => !v.Enabled)) throw new InvalidOperationException("Windows has no voice installed to speak with");
        using var pcm = new MemoryStream();
        synth.SetOutputToAudioStream(pcm, new SpeechAudioFormatInfo(48000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Rate = -1;
        synth.Speak(Words);
        synth.SetOutputToNull();
        var bytes = pcm.ToArray();
        int pause = 48000 * 3 / 4;
        var mono = new float[bytes.Length / 2 + pause];
        for (int i = 0; i < bytes.Length / 2; i++) mono[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        if (bytes.Length < 48000) throw new InvalidOperationException("Windows' voice said nothing");
        return new SpokenLineSource(mono);
    }
}
