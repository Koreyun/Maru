namespace Couch.Core.Audio.Surround;

/// <summary>
/// Acoustic latency measurement: a sweep (chirp) is played through one speaker, a microphone
/// records the room, and cross-correlation finds where the sweep sits in the recording. A sweep
/// correlates to one sharp peak even in a noisy room and through a small speaker that loses the
/// bass, which a click does not.
///
/// The time is measured against the device's own loopback (what Windows' audio engine sent),
/// both on the QPC clock WASAPI stamps packets with, so it is what the room hears: the device's
/// driver, its radio or cable, and its speaker. The microphone's own input delay is in every
/// figure alike, so differences between speakers are exact and absolute figures read a few ms high.
/// </summary>
public static class ChirpTiming
{
    /// <summary>A sine sweep from <paramref name="fromHz"/> to <paramref name="toHz"/>, exponential, with 5 ms fades.</summary>
    public static float[] Chirp(int sampleRate, double seconds = 0.1, double fromHz = 400, double toHz = 6000, double level = 1)
    {
        int n = (int)(sampleRate * seconds);
        var s = new float[n];
        double k = Math.Log(toHz / fromHz);
        int fade = Math.Max(1, sampleRate / 200);
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sampleRate;
            double phase = 2 * Math.PI * fromHz * seconds / k * (Math.Exp(t / seconds * k) - 1);
            double env = Math.Min(1, Math.Min((double)i / fade, (double)(n - 1 - i) / fade));
            s[i] = (float)(level * env * Math.Sin(phase));
        }
        return s;
    }

    /// <summary>Where the best match of <paramref name="reference"/> starts in <paramref name="signal"/>.</summary>
    /// <returns>
    /// The start index (or -1), and a score: the peak's normalized correlation (0 to 1) against
    /// the median of the others, so near 1 / small ratio means no clear sweep was heard.
    /// </returns>
    public static (int Index, double Peak, double Clarity) FindOnset(ReadOnlySpan<float> signal, ReadOnlySpan<float> reference, int from, int to)
    {
        from = Math.Max(0, from);
        to = Math.Min(to, signal.Length - reference.Length);
        if (to <= from) return (-1, 0, 0);
        double refEnergy = 0;
        foreach (var v in reference) refEnergy += v * v;
        if (refEnergy <= 0) return (-1, 0, 0);

        var scores = new double[to - from];
        // Running energy of the signal window, for the normalization.
        double win = 0;
        for (int i = from; i < from + reference.Length; i++) win += signal[i] * signal[i];
        int best = -1; double bestScore = 0;
        for (int lag = from; lag < to; lag++)
        {
            if (lag > from)
            {
                float outV = signal[lag - 1], inV = signal[lag + reference.Length - 1];
                win += inV * inV - outV * outV;
            }
            double dot = Dot(signal.Slice(lag, reference.Length), reference);
            double score = win > 1e-12 ? Math.Abs(dot) / Math.Sqrt(win * refEnergy) : 0;
            scores[lag - from] = score;
            if (score > bestScore) { bestScore = score; best = lag; }
        }
        Array.Sort(scores);
        double median = scores[scores.Length / 2];
        return (best, bestScore, bestScore <= 0 ? 0 : median > 0 ? bestScore / median : double.PositiveInfinity);
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int n = a.Length, i = 0, w = System.Numerics.Vector<float>.Count;
        var acc = System.Numerics.Vector<float>.Zero;
        for (; i <= n - w; i += w) acc += new System.Numerics.Vector<float>(a.Slice(i, w)) * new System.Numerics.Vector<float>(b.Slice(i, w));
        float sum = System.Numerics.Vector.Sum(acc);
        for (; i < n; i++) sum += a[i] * b[i];
        return sum;
    }
}
