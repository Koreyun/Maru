using System.Runtime.Versioning;
using Couch.Core.Audio.Surround;

namespace Couch.Platform.Windows.Audio.Surround;

/// <summary>
/// The Speaker sync page's sound, the voice (<see cref="SpokenLineSource"/>) or the metronome
/// (<see cref="Metronome"/>), changed while it plays so the router and its timing stay as they are.
/// Each is made the first time it is asked for: the metronome plays on a PC with no voice.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LineUpSource : ISurroundSource
{
    /// <summary>How loud a tick peaks before each speaker's own volume (short, so louder than the voice's level).</summary>
    public const float TickLevel = 0.35f;

    private SpokenLineSource? _voice;
    private volatile ISurroundSource _now;

    public LineUpSource(SurroundSyncSound sound) => _now = Make(sound);

    public int Channels => 6;
    public int SampleRate => 48000;
    public uint ChannelMask => SurroundLayout.FivePointOneSide;

    /// <summary>Throws when Windows has no voice to speak with; what played goes on.</summary>
    public void Play(SurroundSyncSound sound) => _now = Make(sound);

    public void Fill(Span<float> buf, int frames) => _now.Fill(buf, frames);

    private ISurroundSource Make(SurroundSyncSound sound) =>
        sound == SurroundSyncSound.Metronome ? new Ticks() : _voice ??= SpokenLineSource.Create();

    // On the front pair and both surrounds alike, as the voice is.
    private sealed class Ticks : ISurroundSource
    {
        private readonly float[] _beat = Metronome.Beat(48000);
        private long _n;
        public int Channels => 6;
        public int SampleRate => 48000;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;

        public void Fill(Span<float> buf, int frames)
        {
            for (int f = 0; f < frames; f++, _n++)
            {
                float v = TickLevel * _beat[_n % _beat.Length];
                for (int c = 0; c < 6; c++) buf[f * 6 + c] = c is 2 or 3 ? 0 : v;
            }
        }
    }
}
