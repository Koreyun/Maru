using System.Diagnostics;
using Couch.Core.Audio.Surround;

namespace Couch.Tests.Audio;

public class SpectralUpmixTests
{
    private const int Rate = 48000;

    private static float[] Tone(int frames, Func<int, (float L, float R)> at)
    {
        var s = new float[frames * 2];
        for (int i = 0; i < frames; i++) (s[i * 2], s[i * 2 + 1]) = at(i);
        return s;
    }

    private static float[] Run(SpectralUpmix up, float[] stereo, params int[] packets)
    {
        int frames = stereo.Length / 2;
        var dest = new float[frames * 6];
        int at = 0, p = 0;
        while (at < frames)
        {
            int n = Math.Min(packets[p++ % packets.Length], frames - at);
            up.Process(stereo.AsSpan(at * 2, n * 2), 2, n, dest.AsSpan(at * 6, n * 6));
            at += n;
        }
        return dest;
    }

    /// <summary>Power of one output channel over frames [from, to).</summary>
    private static double Power(float[] dest, int ch, int from, int to)
    {
        double sum = 0;
        for (int i = from; i < to; i++) sum += dest[i * 6 + ch] * dest[i * 6 + ch];
        return sum / (to - from);
    }

    private static (float L, float R) Noise(Random rng) => ((float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1));

    [Fact]
    public void It_is_one_slice_late_21_ms_at_48_kHz()
    {
        var up = new SpectralUpmix(Rate);
        Assert.Equal(1024, up.LatencySamples);
        Assert.Equal(21.3, up.Latency.TotalMilliseconds, 1);
    }

    [Fact]
    public void A_voice_in_the_middle_plays_from_the_centre_alone()
    {
        var voice = Tone(Rate, i => { float v = 0.5f * MathF.Sin(i * 2 * MathF.PI * 440 / Rate); return (v, v); });
        var dest = Run(new SpectralUpmix(Rate), voice, 480);
        int from = Rate / 4, to = Rate;
        double centre = Power(dest, 2, from, to);
        Assert.True(centre > 0.2, $"centre {centre}");
        Assert.True(Power(dest, 0, from, to) < centre * 0.01, "front left still has it");
        Assert.True(Power(dest, 1, from, to) < centre * 0.01, "front right still has it");
        Assert.True(Power(dest, 4, from, to) < centre * 0.01, "surround left has it: an echo");
        Assert.True(Power(dest, 5, from, to) < centre * 0.01, "surround right has it: an echo");
        // As loud from one speaker as from two: 2 x 0.125 in front before.
        Assert.Equal(0.25, centre, 0.03);
    }

    [Fact]
    public void A_sound_panned_hard_left_stays_in_the_front_left()
    {
        var left = Tone(Rate, i => (0.5f * MathF.Sin(i * 2 * MathF.PI * 1000 / Rate), 0));
        var dest = Run(new SpectralUpmix(Rate), left, 512);
        int from = Rate / 4, to = Rate;
        double fl = Power(dest, 0, from, to);
        Assert.Equal(0.125, fl, 0.02);
        foreach (int ch in new[] { 1, 2, 4, 5 }) Assert.True(Power(dest, ch, from, to) < fl * 0.02, $"channel {ch}");
    }

    [Fact]
    public void Sound_the_sides_do_not_share_is_copied_to_the_surrounds_and_kept_in_front()
    {
        var rng = new Random(7);
        var room = Tone(Rate, _ => Noise(rng));
        var dest = Run(new SpectralUpmix(Rate), room, 441);
        int from = Rate / 4, to = Rate;
        double front = Power(dest, 0, from, to) + Power(dest, 1, from, to), back = Power(dest, 4, from, to) + Power(dest, 5, from, to);
        // The front keeps the song whole (about as loud as it came); the surrounds play the room 3 dB down.
        Assert.Equal(2.0 / 3, front, 0.08);
        Assert.True(back > front * 0.3 && back < front * 0.6, $"front {front}, back {back}");
        Assert.True(Power(dest, 2, from, to) < back * 0.2, "the centre took the room");
    }

    [Fact]
    public void Sound_in_opposite_step_is_copied_behind()
    {
        var wide = Tone(Rate, i => { float v = 0.5f * MathF.Sin(i * 2 * MathF.PI * 700 / Rate); return (v, -v); });
        var dest = Run(new SpectralUpmix(Rate), wide, 480);
        int from = Rate / 4, to = Rate;
        double back = Power(dest, 4, from, to) + Power(dest, 5, from, to);
        Assert.True(back > 0.1, $"back {back}");
        Assert.True(Power(dest, 2, from, to) < back * 0.01);
    }

    [Fact]
    public void Bass_stays_in_front_as_it_came_and_the_subwoofer_plays_it()
    {
        var bass = Tone(Rate, i => { float v = 0.5f * MathF.Sin(i * 2 * MathF.PI * 60 / Rate); return (v, v); });
        var dest = Run(new SpectralUpmix(Rate), bass, 480);
        int from = Rate / 4, to = Rate;
        Assert.Equal(0.125, Power(dest, 0, from, to), 0.02);
        Assert.Equal(0.125, Power(dest, 1, from, to), 0.02);
        Assert.True(Power(dest, 3, from, to) > 0.001);
        Assert.True(Power(dest, 4, from, to) < 0.001);
    }

    [Fact]
    public void A_click_comes_out_exactly_one_slice_later_on_every_path()
    {
        var click = new float[Rate / 2 * 2];
        click[4000 * 2] = click[4000 * 2 + 1] = 1;
        var on = Run(new SpectralUpmix(Rate), click, 480);
        int peak = Enumerable.Range(0, Rate / 2).MaxBy(i => Math.Abs(on[i * 6 + 2]));
        Assert.Equal(4000 + 1024, peak);

        var off = Run(new SpectralUpmix(Rate, () => false), click, 480);
        int peakOff = Enumerable.Range(0, Rate / 2).MaxBy(i => Math.Abs(off[i * 6]));
        Assert.Equal(4000 + 1024, peakOff);
    }

    [Fact]
    public void Packet_sizes_change_nothing()
    {
        var rng = new Random(3);
        var song = Tone(Rate / 2, i => { var (a, b) = Noise(rng); float v = MathF.Sin(i * 0.03f); return (0.3f * a + v, 0.3f * b + 0.6f * v); });
        var one = Run(new SpectralUpmix(Rate), song, 480);
        var other = Run(new SpectralUpmix(Rate), song, 1, 7, 1000, 333, 64);
        for (int i = 0; i < one.Length; i++) Assert.Equal(one[i], other[i], 5);
    }

    [Fact]
    public void Switched_off_it_is_the_plain_spread_just_as_late()
    {
        var rng = new Random(5);
        var song = Tone(Rate / 2, _ => Noise(rng));
        var off = Run(new SpectralUpmix(Rate, () => false), song, 480);
        var late = new float[song.Length + 1024 * 2];
        Array.Copy(song, 0, late, 1024 * 2, song.Length);
        var plain = new float[late.Length / 2 * 6];
        new StereoUpmix(Rate).Process(late, 2, late.Length / 2, plain);
        for (int i = 0; i < song.Length / 2 * 6; i++) Assert.Equal(plain[i], off[i], 5);
    }

    [Fact]
    public void Switching_fades_over_a_quarter_slice_without_a_jump()
    {
        bool on = true;
        var tone = Tone(Rate, i => { float v = 0.5f * MathF.Sin(i * 2 * MathF.PI * 440 / Rate); return (v, v); });
        var up = new SpectralUpmix(Rate, () => on);
        var dest = new float[tone.Length / 2 * 6];
        int half = Rate / 2;
        up.Process(tone.AsSpan(0, half * 2), 2, half, dest.AsSpan(0, half * 6));
        on = false;
        up.Process(tone.AsSpan(half * 2), 2, half, dest.AsSpan(half * 6));
        float biggest = 0;
        for (int i = 1; i < Rate; i++) biggest = Math.Max(biggest, Math.Abs(dest[i * 6 + 2] - dest[(i - 1) * 6 + 2]));
        Assert.True(biggest < 0.1f, $"centre jumped {biggest}");
        Assert.True(Power(dest, 0, Rate - 4800, Rate) > 0.1, "off: the front plays the song again");
    }

    [Fact]
    public void It_is_quick_enough_for_the_audio_thread()
    {
        var rng = new Random(1);
        var song = Tone(Rate * 2, _ => Noise(rng));
        var up = new SpectralUpmix(Rate);
        var dest = new float[song.Length / 2 * 6];
        up.Process(song.AsSpan(0, 9600), 2, 4800, dest); // warm up
        var clock = Stopwatch.StartNew();
        up.Process(song, 2, song.Length / 2, dest);
        // Two seconds of sound; a slice every 5.3 ms. Far below real time even on a slow test machine.
        Assert.True(clock.Elapsed.TotalMilliseconds < 400, $"{clock.Elapsed.TotalMilliseconds:0} ms for 2 s");
    }

    [Fact]
    public void Silence_stays_silent_and_other_rates_work()
    {
        foreach (int rate in new[] { 44100, 48000, 96000 })
        {
            var up = new SpectralUpmix(rate);
            var dest = Run(up, new float[rate * 2], 480);
            Assert.All(dest, v => Assert.Equal(0, v));
        }
        Assert.Equal(1024, new SpectralUpmix(44100).LatencySamples);
        Assert.Equal(2048, new SpectralUpmix(96000).LatencySamples);
    }
}
