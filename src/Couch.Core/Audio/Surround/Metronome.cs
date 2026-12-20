namespace Couch.Core.Audio.Surround;

/// <summary>What plays while the speakers are lined up: a voice (best for volume) or a metronome (best for timing).</summary>
public enum SurroundSyncSound { Voice, Metronome }

/// <summary>
/// The metronome's beat: one short, sharp tick and silence until the next. A few milliseconds
/// between two speakers are heard as a double tick, one tick when they are in step. Every tick is
/// the same, a second apart: a speaker would have to be half a second out to pass for the wrong beat.
/// </summary>
public static class Metronome
{
    public const int BeatMs = 1000;
    public const int TickMs = 12;

    /// <summary>One beat of mono sound at this rate, peaking near full scale.</summary>
    public static float[] Beat(int rate)
    {
        var beat = new float[rate * BeatMs / 1000];
        int tick = rate * TickMs / 1000;
        int fade = Math.Max(1, rate / 1000); // the last millisecond runs out to nothing, so the end makes no click of its own
        for (int i = 0; i < tick; i++)
        {
            double t = i / (double)rate;
            double v = Math.Exp(-t / 0.0025) * (0.65 * Math.Sin(2 * Math.PI * 2000 * t) + 0.35 * Math.Sin(2 * Math.PI * 3400 * t));
            beat[i] = (float)(v * Math.Min(1, (tick - i) / (double)fade));
        }
        return beat;
    }
}
