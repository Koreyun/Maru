using Couch.Core.Audio.Surround;

namespace Couch.Tests.Audio;

/// <summary>The music split, by its numbers: no sound is played.</summary>
public class StereoUpmixTests
{
    private const int Rate = 48000;

    /// <summary>Each channel's level (RMS) for a tone given to left and right, after the filters have settled.</summary>
    private static double[] Levels(double hz, float left, float right, int rate = Rate)
    {
        int n = rate;
        var source = new float[n * 2];
        for (int i = 0; i < n; i++)
        {
            float v = (float)Math.Sin(2 * Math.PI * hz * i / rate);
            (source[i * 2], source[i * 2 + 1]) = (v * left, v * right);
        }
        var dest = new float[n * 6];
        new StereoUpmix(rate).Process(source, 2, n, dest);
        return [.. Enumerable.Range(0, 6).Select(c => Math.Sqrt(Enumerable.Range(n / 2, n / 2).Average(i => (double)dest[i * 6 + c] * dest[i * 6 + c])) * Math.Sqrt(2))];
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void The_front_is_the_song_as_it_was(int rate)
    {
        var source = new float[rate / 10 * 2];
        for (int i = 0; i < source.Length; i++) source[i] = (float)Math.Sin(i * 0.37);
        var dest = new float[source.Length * 3];
        new StereoUpmix(rate).Process(source, 2, source.Length / 2, dest);
        for (int i = 0; i < source.Length / 2; i++)
        {
            Assert.Equal(source[i * 2], dest[i * 6]);
            Assert.Equal(source[i * 2 + 1], dest[i * 6 + 1]);
        }
    }

    [Fact]
    public void A_voice_in_the_middle_is_in_the_centre_and_only_a_little_at_the_sides()
    {
        var v = Levels(1000, 1, 1);
        Assert.InRange(v[2], 0.45, 0.52);
        Assert.InRange(v[4], 0.3, 0.37);
        Assert.Equal(v[4], v[5], 3);
        Assert.True(v[3] < 0.01);
    }

    [Fact]
    public void What_differs_between_the_sides_goes_to_the_surrounds_and_not_to_the_centre()
    {
        var v = Levels(1000, 1, -1);
        Assert.True(v[2] < 0.001);
        Assert.InRange(v[4], 0.95, 1.1);
        Assert.InRange(v[5], 0.95, 1.1);
    }

    [Fact]
    public void A_sound_on_the_left_is_louder_behind_on_the_left()
    {
        var v = Levels(1000, 1, 0);
        Assert.True(v[4] > v[5] * 1.5);
    }

    [Fact]
    public void Bass_goes_to_the_subwoofer_and_stays_out_of_the_centre_and_the_surrounds()
    {
        var v = Levels(40, 1, 1);
        Assert.InRange(v[3], 0.17, 0.21);
        Assert.True(v[2] < 0.05);
        Assert.True(v[4] < 0.05);
    }

    [Fact]
    public void The_surrounds_play_a_moment_later_the_rest_at_once()
    {
        var source = new float[4800 * 2];
        source[0] = source[1] = 1;
        var dest = new float[4800 * 6];
        new StereoUpmix(Rate).Process(source, 2, 4800, dest);
        int First(int c) => Enumerable.Range(0, 4800).First(i => Math.Abs(dest[i * 6 + c]) > 1e-9);
        Assert.Equal(0, First(0));
        Assert.Equal(0, First(2));
        Assert.Equal(576, First(4)); // 12 ms
        Assert.Equal(576, First(5));
    }

    [Fact]
    public void Blocks_of_any_size_give_the_same_sound_and_extra_channels_are_not_read()
    {
        var random = new Random(3);
        var stereo = new float[2000 * 2];
        for (int i = 0; i < stereo.Length; i++) stereo[i] = (float)random.NextDouble() - 0.5f;
        var whole = new float[2000 * 6];
        new StereoUpmix(Rate).Process(stereo, 2, 2000, whole);

        // The same song on a 5.1 device, with noise in the channels a stereo app never fills.
        var six = new float[2000 * 6];
        for (int i = 0; i < 2000; i++) (six[i * 6], six[i * 6 + 1], six[i * 6 + 4]) = (stereo[i * 2], stereo[i * 2 + 1], 9);
        var parts = new float[2000 * 6];
        var mix = new StereoUpmix(Rate);
        for (int at = 0; at < 2000; at += 137)
        {
            int n = Math.Min(137, 2000 - at);
            mix.Process(six.AsSpan(at * 6, n * 6), 6, n, parts.AsSpan(at * 6, n * 6));
        }
        Assert.Equal(whole, parts);
    }

    [Fact]
    public void Silence_stays_silence_and_a_full_scale_song_never_goes_past_full_scale_at_the_speakers()
    {
        var quiet = new float[6 * 1000];
        new StereoUpmix(Rate).Process(new float[2000], 2, 1000, quiet);
        Assert.All(quiet, v => Assert.Equal(0, v));

        var loud = new float[48000 * 2];
        for (int i = 0; i < loud.Length; i++) loud[i] = (i / 2 / 24) % 2 == 0 ? 1 : -1;
        var spread = new float[48000 * 6];
        new StereoUpmix(Rate).Process(loud, 2, 48000, spread);
        var mixer = new SurroundMixer(SurroundLayout.From(6, StereoUpmix.Mask), new SurroundMix { DiscreteFront = true }, 6, 2, 2);
        float[] front = new float[48000 * 6], left = new float[96000], right = new float[96000];
        mixer.Process(spread, 48000, front, left, right);
        Assert.All(front.Concat(left).Concat(right), v => Assert.InRange(v, -1f, 1f));
        Assert.Contains(left, v => v != 0);
    }
}
