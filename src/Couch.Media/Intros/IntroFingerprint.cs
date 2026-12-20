namespace Couch.Media.Intros;

/// <summary>
/// The sound of an episode's first minutes as one 16-bit print per tenth of a second, so the same
/// opening song in two episodes gives the same run of prints wherever it starts. Each print is
/// the shape of the spectrum (17 bands between 300 Hz and 3 kHz, where music and voices are) and
/// how it changed since the last tenth: bit m is set when band m gained on band m+1. Loudness and
/// the sound track's mix cancel out, so the same song still matches under a different volume.
/// The method is the one audio fingerprinting has used since Haitsma and Kalker (2002), and the
/// one Jellyfin's intro skipper and Plex rely on through Chromaprint; this is our own small take,
/// since no ffmpeg or Chromaprint ships with Maru.
/// </summary>
public static class IntroFingerprint
{
    /// <summary>The sound is read at this rate, mono (the player's own mpv resamples it).</summary>
    public const int SampleRate = 8000;

    /// <summary>One print every this many samples: 10 a second.</summary>
    public const int Hop = 800;

    /// <summary>Each print looks at this many samples (a quarter of a second).</summary>
    public const int Window = 2048;

    public const int Bands = 17;

    public const double PrintsPerSecond = (double)SampleRate / Hop;

    private const double LowHz = 300, HighHz = 3000;

    private static readonly double[] Hann = Enumerable.Range(0, Window).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1))).ToArray();

    // The FFT bins each band adds up (log-spaced edges, as the ear hears pitch).
    private static readonly (int From, int To)[] BandBins = MakeBands();

    private static (int, int)[] MakeBands()
    {
        var bands = new (int, int)[Bands];
        double binHz = (double)SampleRate / Window;
        for (int b = 0; b < Bands; b++)
        {
            double lo = LowHz * Math.Pow(HighHz / LowHz, (double)b / Bands);
            double hi = LowHz * Math.Pow(HighHz / LowHz, (double)(b + 1) / Bands);
            bands[b] = ((int)Math.Ceiling(lo / binHz), (int)Math.Ceiling(hi / binHz));
        }
        return bands;
    }

    /// <summary>The time a print stands for.</summary>
    public static TimeSpan TimeOf(int print) => TimeSpan.FromSeconds(print / PrintsPerSecond);

    /// <summary>The print at a time.</summary>
    public static int PrintAt(TimeSpan time) => (int)Math.Round(time.TotalSeconds * PrintsPerSecond);

    /// <summary>The prints of mono 16-bit sound at <see cref="SampleRate"/>; the first is 0 (it has nothing before it).</summary>
    public static ushort[] Compute(ReadOnlySpan<short> samples)
    {
        if (samples.Length < Window) return [];
        int count = 1 + (samples.Length - Window) / Hop;
        var prints = new ushort[count];
        var re = new double[Window];
        var im = new double[Window];
        var energy = new double[Bands];
        var lastDiff = new double[Bands - 1];
        for (int n = 0; n < count; n++)
        {
            int at = n * Hop;
            for (int i = 0; i < Window; i++) { re[i] = samples[at + i] * Hann[i]; im[i] = 0; }
            Fft(re, im);
            for (int b = 0; b < Bands; b++)
            {
                double sum = 0;
                for (int k = BandBins[b].From; k < BandBins[b].To; k++) sum += re[k] * re[k] + im[k] * im[k];
                energy[b] = sum;
            }
            ushort print = 0;
            for (int m = 0; m < Bands - 1; m++)
            {
                double diff = energy[m] - energy[m + 1];
                if (n > 0 && diff - lastDiff[m] > 0) print |= (ushort)(1 << m);
                lastDiff[m] = diff;
            }
            prints[n] = print;
        }
        return prints;
    }

    /// <summary>In-place radix-2 FFT (the length is a power of two).</summary>
    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2 * Math.PI / len;
            double wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}
