using Couch.Core.Audio.Surround;

namespace Couch.Tests.Audio;

/// <summary>The voice split around a stand-in model: no model is loaded and no sound is played.</summary>
public class VoiceUpmixTests
{
    private const int Rate = 48000, Frame = 480;

    /// <summary>Hears everything as voice and gives it back <see cref="DelaySamples"/> late, as a real model does.</summary>
    private sealed class AllVoice(int delay, int rate = Rate) : IVoiceSeparator
    {
        private readonly Queue<float> _line = new(Enumerable.Repeat(0f, delay));
        public int Calls;
        public Exception? Throw;
        public int SampleRate => rate;
        public int FrameLength => Frame;
        public int DelaySamples => delay;

        public void Separate(ReadOnlySpan<float> mono, Span<float> voice)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            for (int i = 0; i < Frame; i++)
            {
                _line.Enqueue(mono[i]);
                voice[i] = _line.Dequeue();
            }
        }

        public void Dispose() { }
    }

    private static float[] Tone(int frames, Func<int, (float L, float R)> at)
    {
        var s = new float[frames * 2];
        for (int i = 0; i < frames; i++) (s[i * 2], s[i * 2 + 1]) = at(i);
        return s;
    }

    private static float[] Run(VoiceUpmix up, float[] stereo, params int[] packets)
    {
        int frames = stereo.Length / 2, at = 0, p = 0;
        var dest = new float[frames * 6];
        while (at < frames)
        {
            int n = Math.Min(packets.Length == 0 ? frames : packets[p++ % packets.Length], frames - at);
            up.Process(stereo.AsSpan(at * 2, n * 2), 2, n, dest.AsSpan(at * 6, n * 6));
            at += n;
        }
        return dest;
    }

    [Fact]
    public void A_centred_voice_leaves_the_front_pair_for_the_centre_exactly_as_late_as_it_says()
    {
        const int delay = 960;
        var up = new VoiceUpmix(Rate, new AllVoice(delay), () => true, _ => { });
        Assert.Equal(Frame + delay, up.LatencySamples);
        Assert.Equal(30, up.Latency.TotalMilliseconds, 3);
        int frames = Rate / 2;
        var voice = Tone(frames, i => { float v = 0.5f * MathF.Sin(i * 0.05f); return (v, v); });
        var dest = Run(up, voice, 480);
        int lag = up.LatencySamples;
        for (int i = 0; i < lag; i++) Assert.True(Enumerable.Range(0, 6).All(c => dest[i * 6 + c] == 0), $"sound before the latency at {i}");
        // The first frame fades the split in; after it the voice is wholly in the centre.
        for (int i = lag + Frame; i < frames; i++)
        {
            Assert.Equal(0, dest[i * 6], 5);
            Assert.Equal(0, dest[i * 6 + 1], 5);
            Assert.Equal(voice[(i - lag) * 2] * VoiceUpmix.VoiceLevel, dest[i * 6 + 2], 5);
        }
    }

    [Fact]
    public void With_the_split_on_the_surrounds_play_only_the_room_sound_never_the_voice_or_the_model()
    {
        // A model that hears everything as voice: whatever it makes must not reach the side speakers,
        // and neither may a centred voice, which would echo the centre a quarter second later.
        var voice = Tone(Rate / 2, i => { float v = 0.5f * MathF.Sin(i * 0.05f); return (v, v); });
        var dest = Run(new VoiceUpmix(Rate, new AllVoice(1440), () => true, _ => { }), voice, 480);
        for (int i = 4800; i < voice.Length / 2; i++)
        {
            Assert.Equal(0, dest[i * 6 + 4], 4);
            Assert.Equal(0, dest[i * 6 + 5], 4);
        }

        // Width (left minus right) still reaches them, the same as without the model's say.
        var wide = Tone(Rate / 2, i => (MathF.Sin(i * 0.05f), -MathF.Sin(i * 0.05f)));
        var surround = Run(new VoiceUpmix(Rate, new AllVoice(1440), () => true, _ => { }), wide, 480);
        Assert.Contains(surround.Where((_, k) => k % 6 == 4 && k > 4800 * 6), v => Math.Abs(v) > 0.1f);
    }

    [Fact]
    public void Switched_off_it_is_the_plain_spread_just_as_late_and_the_model_rests()
    {
        var model = new AllVoice(960);
        var up = new VoiceUpmix(Rate, model, () => false, _ => { });
        int frames = Rate / 4;
        var song = Tone(frames, i => (MathF.Sin(i * 0.03f), 0.3f * MathF.Sin(i * 0.07f)));
        var dest = Run(up, song, 441);

        var plainSource = new float[(frames + up.LatencySamples) * 2];
        song.AsSpan().CopyTo(plainSource.AsSpan(up.LatencySamples * 2));
        var plain = new float[plainSource.Length * 3];
        new StereoUpmix(Rate).Process(plainSource, 2, plainSource.Length / 2, plain);
        for (int i = 0; i < frames * 6; i++) Assert.Equal(plain[i], dest[i], 6);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public void Packet_sizes_do_not_change_what_comes_out()
    {
        var song = Tone(Rate / 4, i => (MathF.Sin(i * 0.011f) + 0.2f * MathF.Sin(i * 0.3f), MathF.Sin(i * 0.013f)));
        var one = Run(new VoiceUpmix(Rate, new AllVoice(960), () => true, _ => { }), song);
        var many = Run(new VoiceUpmix(Rate, new AllVoice(960), () => true, _ => { }), song, 1, 479, 480, 481, 7, 2000);
        Assert.Equal(one, many);
    }

    [Fact]
    public void Turning_it_off_while_it_plays_fades_over_one_frame_and_keeps_the_timing()
    {
        bool on = true;
        var up = new VoiceUpmix(Rate, new AllVoice(960), () => on, _ => { });
        int frames = Rate / 2;
        var voice = Tone(frames, i => { float v = 0.5f * MathF.Sin(i * 0.05f); return (v, v); });
        var dest = new float[frames * 6];
        int half = frames / 2;
        up.Process(voice.AsSpan(0, half * 2), 2, half, dest);
        on = false;
        up.Process(voice.AsSpan(half * 2), 2, frames - half, dest.AsSpan(half * 6));
        // Long after the switch the voice is back in the front pair, where it was mixed.
        int i = frames - 10;
        Assert.Equal(voice[(i - up.LatencySamples) * 2], dest[i * 6], 5);
        // No jump bigger than the tone itself moves in a sample anywhere around the switch.
        float most = 0;
        for (int k = 1; k < frames; k++) most = Math.Max(most, Math.Abs(dest[k * 6] - dest[(k - 1) * 6]));
        Assert.True(most < 0.05f, $"a jump of {most}");
    }

    [Fact]
    public void A_model_that_fails_is_given_up_once_and_the_sound_goes_on_spread()
    {
        var said = new List<string>();
        var model = new AllVoice(960) { Throw = new InvalidOperationException("broken") };
        var up = new VoiceUpmix(Rate, model, () => true, said.Add);
        var dest = Run(up, Tone(Rate / 4, i => (MathF.Sin(i * 0.05f), MathF.Sin(i * 0.05f))), 480);
        Assert.Single(said);
        Assert.Contains("broken", said[0]);
        Assert.False(up.CanSplit);
        Assert.Equal(1, model.Calls);
        Assert.Contains(dest, v => v != 0);
    }

    [Fact]
    public void A_model_too_slow_for_the_audio_thread_is_given_up_after_its_warm_up()
    {
        var said = new List<string>();
        // Every call "takes" 8 ms of a 10 ms frame.
        var slow = new VoiceUpmix(Rate, new AllVoice(960), () => true, said.Add, Clock(8), 1000);
        Run(slow, Tone(Rate * 2, i => (MathF.Sin(i * 0.05f), 0)), 480);
        Assert.Single(said);
        Assert.Contains("too slow", said[0]);
        Assert.False(slow.CanSplit);

        said.Clear();
        var quick = new VoiceUpmix(Rate, new AllVoice(960), () => true, said.Add, Clock(2), 1000);
        Run(quick, Tone(Rate * 2, i => (MathF.Sin(i * 0.05f), 0)), 480);
        Assert.Empty(said);
        Assert.True(quick.CanSplit);
    }

    /// <summary>A clock in milliseconds where every second reading is <paramref name="ms"/> after the one before (start and end of a call).</summary>
    private static Func<long> Clock(int ms)
    {
        long now = 0;
        bool end = false;
        return () => { if (end) now += ms; end = !end; return now; };
    }

    [Fact]
    public void Without_a_model_or_at_another_rate_it_spreads_with_the_same_latency()
    {
        var said = new List<string>();
        var none = new VoiceUpmix(Rate, null, () => true, said.Add);
        Assert.Equal(VoiceUpmix.DefaultFrame + VoiceUpmix.DefaultDelay, none.LatencySamples);
        Assert.False(none.CanSplit);
        var other = new VoiceUpmix(44100, new AllVoice(960), () => true, said.Add);
        Assert.False(other.CanSplit);
        Assert.Single(said);
    }
}
