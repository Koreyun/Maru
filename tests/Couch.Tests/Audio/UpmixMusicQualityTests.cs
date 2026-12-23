using System.Numerics;
using Couch.Core.Audio.Surround;
using Xunit.Abstractions;

namespace Couch.Tests.Audio;

/// <summary>
/// The upmix judged on dense music, by numbers instead of by ear (2026-12-22: "it sounds way better
/// off"). A band-by-band upmix that moves each band between the speakers from slice to slice leaves holes
/// that come and go in the front's sound, heard as watery, "low bitrate" music. Measured here: how much
/// each band of the front left's sound swings against the song's own left, slice to slice.
/// </summary>
public class UpmixMusicQualityTests(ITestOutputHelper output)
{
    private const int Rate = 48000;

    /// <summary>
    /// A dense, wide song: chords of many harmonic notes panned across the stage, a centred voice-like
    /// line, and a different room on each side (two unlike reverbs), as a real mix has.
    /// </summary>
    public static float[] DenseSong(int seconds, int seed = 11)
    {
        int n = Rate * seconds;
        var dry = new float[n * 2];
        var rng = new Random(seed);
        for (int note = 0; note < 90; note++)
        {
            int start = rng.Next(0, n - Rate / 2), length = rng.Next(Rate / 4, Rate * 2);
            double f0 = 110 * Math.Pow(2, rng.Next(0, 36) / 12.0);
            float pan = (float)(rng.NextDouble() * 2 - 1), gl = MathF.Sqrt((1 - pan) / 2), gr = MathF.Sqrt((1 + pan) / 2);
            for (int i = 0; i < length && start + i < n; i++)
            {
                double t = i / (double)Rate, env = Math.Exp(-3 * t) * Math.Min(1, i / 200.0);
                double v = 0;
                for (int h = 1; h <= 8; h++) v += Math.Sin(2 * Math.PI * f0 * h * t) / h;
                float s = (float)(0.04 * env * v);
                dry[(start + i) * 2] += gl * s;
                dry[(start + i) * 2 + 1] += gr * s;
            }
        }
        // A centred, moving line (a singer).
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate, f = 220 * (1 + 0.5 * Math.Sin(2 * Math.PI * 0.3 * t));
            float v = (float)(0.08 * Math.Sin(2 * Math.PI * f * t + 3 * Math.Sin(2 * Math.PI * 5 * t)));
            dry[i * 2] += v;
            dry[i * 2 + 1] += v;
        }
        // Two unlike rooms: comb-and-allpass reverbs with different delays on each side.
        var wet = new float[n * 2];
        for (int side = 0; side < 2; side++)
        {
            int[] combs = side == 0 ? [1557, 1617, 1491, 1422] : [1277, 1356, 1188, 1116];
            foreach (int d in combs)
            {
                var buf = new float[d];
                int at = 0;
                for (int i = 0; i < n; i++)
                {
                    float x = (dry[i * 2] + dry[i * 2 + 1]) * 0.5f, y = buf[at];
                    buf[at] = x + 0.8f * y;
                    if (++at == d) at = 0;
                    wet[i * 2 + side] += 0.12f * y;
                }
            }
        }
        var song = new float[n * 2];
        for (int i = 0; i < song.Length; i++) song[i] = dry[i] + wet[i];
        return song;
    }

    /// <summary>
    /// How much the front left swings against the song's left, band by band (dB): for each band with
    /// sound, the spread over time of 20 log10 |out| / |in|, averaged over the bands.
    /// </summary>
    public static double Swing(float[] dest, int ch, float[] song, int latency)
    {
        const int N = 2048, Hop = 512;
        int frames = song.Length / 2;
        var win = Enumerable.Range(0, N).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N)).ToArray();
        int bins = N / 2, from = 4, to = 18000 * N / Rate;
        var sum = new double[bins]; var sq = new double[bins]; var count = new int[bins];
        var a = new Complex[N]; var b = new Complex[N];
        for (int start = Rate; start + N + latency < frames; start += Hop)
        {
            for (int i = 0; i < N; i++)
            {
                a[i] = song[(start + i) * 2] * win[i];
                b[i] = dest[(start + latency + i) * 6 + ch] * win[i];
            }
            Fft(a); Fft(b);
            for (int k = from; k < to; k++)
            {
                double mi = a[k].Magnitude, mo = b[k].Magnitude;
                if (mi < 1e-3) continue;
                double r = 20 * Math.Log10(Math.Max(mo, 1e-6) / mi);
                sum[k] += r; sq[k] += r * r; count[k]++;
            }
        }
        double total = 0; int used = 0;
        for (int k = from; k < to; k++)
        {
            if (count[k] < 20) continue;
            double m = sum[k] / count[k];
            total += Math.Sqrt(Math.Max(0, sq[k] / count[k] - m * m));
            used++;
        }
        return total / used;
    }

    /// <summary>
    /// A steady wide mix: a sound placed a little left of the middle and an unlike room on each side, the
    /// same all the way through. Nothing in it moves, so any swing in the front is the upmix's own.
    /// </summary>
    public static float[] SteadyMix(int seconds, int seed = 5)
    {
        var rng = new Random(seed);
        int n = Rate * seconds;
        var s = new float[n * 2];
        float pl = 0.8f, pr = 0.6f;
        for (int i = 0; i < n; i++)
        {
            float src = (float)(rng.NextDouble() * 2 - 1) * 0.3f;
            s[i * 2] = pl * src + 0.15f * (float)(rng.NextDouble() * 2 - 1);
            s[i * 2 + 1] = pr * src + 0.15f * (float)(rng.NextDouble() * 2 - 1);
        }
        return s;
    }

    private static void Fft(Complex[] x)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var w = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                Complex u = 1;
                for (int k = 0; k < len / 2; k++)
                {
                    var t = x[i + k + len / 2] * u;
                    x[i + k + len / 2] = x[i + k] - t;
                    x[i + k] += t;
                    u *= w;
                }
            }
        }
    }

    private static float[] Run(SpectralUpmix up, float[] song)
    {
        var dest = new float[song.Length / 2 * 6];
        for (int at = 0; at < song.Length / 2; at += 480)
        {
            int k = Math.Min(480, song.Length / 2 - at);
            up.Process(song.AsSpan(at * 2, k * 2), 2, k, dest.AsSpan(at * 6, k * 6));
        }
        return dest;
    }

    [Fact]
    public void A_steady_mix_comes_out_of_the_front_steady()
    {
        var song = SteadyMix(6);
        var up = new SpectralUpmix(Rate);
        var dest = Run(up, song);
        double front = Swing(dest, 0, song, up.LatencySamples), back = Swing(dest, 4, song, up.LatencySamples);
        var (wished, applied) = up.GainMovement;
        output.WriteLine($"steady mix swing: front left {front:0.00} dB, surround left {back:0.00} dB; gains move {applied:0.0000} a slice, wished {wished:0.0000}");
        // rc.62 applied each band's wish as it came; now the gains move a small part of that.
        Assert.True(applied < wished / 4, $"gains move {applied:0.0000} a slice against wishes of {wished:0.0000}");
        Assert.True(back < 1.0, $"the surrounds swing {back:0.00} dB on a mix that does not move");
    }

    [Fact]
    public void The_front_keeps_dense_music_whole_without_bands_coming_and_going()
    {
        var song = DenseSong(6);
        var up = new SpectralUpmix(Rate);
        var dest = Run(up, song);
        double swing = Swing(dest, 0, song, up.LatencySamples);
        var plain = new float[song.Length / 2 * 6];
        new StereoUpmix(Rate).Process(song, 2, song.Length / 2, plain);
        double reference = Swing(plain, 0, song, 0);
        output.WriteLine($"front left swing: upmix {swing:0.00} dB, the plain spread (front untouched) {reference:0.00} dB");
        double peak = 0;
        for (int i = 0; i < dest.Length; i++) peak = Math.Max(peak, Math.Abs(dest[i]));
        output.WriteLine($"peak of any upmix output {peak:0.00}");
        // Front left with the centre added back as two speakers would: the song's left exactly, if the
        // centre is only moved and nothing else changes.
        var phantom = new float[dest.Length];
        for (int i = 0; i < dest.Length / 6; i++) phantom[i * 6] = dest[i * 6] + 0.70710678f * dest[i * 6 + 2];
        double whole = Swing(phantom, 0, song, up.LatencySamples);
        var (wished, applied) = up.GainMovement;
        output.WriteLine($"front left plus centre swing {whole:0.00} dB; gains move {applied:0.0000} a slice, wished {wished:0.0000}");
        // Nothing taken from the front but what the centre plays instead: the two together are the song.
        Assert.True(whole < 0.05, $"front and centre together swing {whole:0.00} dB");
        Assert.True(applied < wished / 4);
        Assert.True(peak < 0.9, "an output reached the limiter");
    }
}
