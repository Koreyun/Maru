using Couch.Core.Audio.Surround;

namespace Couch.Tests.Audio;

/// <summary>The surround router's arithmetic: channel order from the mask, the mix, the fallbacks, delay and drift.</summary>
public class SurroundLayoutTests
{
    [Fact]
    public void Side_and_back_five_one_both_reach_the_surround_buses()
    {
        foreach (uint mask in new[] { SurroundLayout.FivePointOneSide, SurroundLayout.FivePointOneBack })
        {
            var l = SurroundLayout.From(6, mask);
            Assert.True(l.HasSurround);
            Assert.Equal(1, l.ToBus[0][(int)SurroundBus.FrontLeft]);
            Assert.Equal(1, l.ToBus[2][(int)SurroundBus.Centre]);
            Assert.Equal(1, l.ToBus[3][(int)SurroundBus.Lfe]);
            Assert.Equal(1, l.ToBus[4][(int)SurroundBus.SurroundLeft]);
            Assert.Equal(1, l.ToBus[5][(int)SurroundBus.SurroundRight]);
            Assert.Empty(l.Unrouted());
        }
    }

    [Fact]
    public void Channel_order_follows_the_mask_not_a_fixed_order()
    {
        // FL FR SL SR only (a quad source with side bits): channel 2 is side left, not the centre.
        var l = SurroundLayout.From(4, SurroundLayout.FrontLeft | SurroundLayout.FrontRight | SurroundLayout.SideLeft | SurroundLayout.SideRight);
        Assert.Equal(1, l.ToBus[2][(int)SurroundBus.SurroundLeft]);
        Assert.Equal(0, l.ToBus[2][(int)SurroundBus.Centre]);
    }

    [Fact]
    public void Seven_one_folds_side_and_back_together_at_minus_3_dB()
    {
        var l = SurroundLayout.From(8, SurroundLayout.SevenPointOne);
        // Order: FL FR C LFE BL BR SL SR.
        Assert.Equal(0.7071, l.ToBus[4][(int)SurroundBus.SurroundLeft], 3);
        Assert.Equal(0.7071, l.ToBus[6][(int)SurroundBus.SurroundLeft], 3);
        Assert.Equal(0.7071, l.ToBus[7][(int)SurroundBus.SurroundRight], 3);
    }

    [Fact]
    public void No_mask_takes_windows_default_and_stereo_has_no_surround()
    {
        Assert.Equal(SurroundLayout.FivePointOneBack, SurroundLayout.From(6, 0).Mask);
        var stereo = SurroundLayout.From(2, 0);
        Assert.False(stereo.HasSurround);
        Assert.Equal("stereo", stereo.Describe());
    }
}

public class SurroundMixerTests
{
    private static readonly SurroundLayout FiveOne = SurroundLayout.From(6, SurroundLayout.FivePointOneSide);
    private static readonly SurroundMix NoHeadroom = new() { HeadroomDb = 0 };

    private static (float[] F, float[] L, float[] R) One(SurroundMixer m, params float[] frame)
    {
        var f = new float[m.OutputChannels(SurroundOutput.Front)];
        var l = new float[m.OutputChannels(SurroundOutput.Left)];
        var r = new float[m.OutputChannels(SurroundOutput.Right)];
        m.Process(frame, 1, f, l, r);
        return (f, l, r);
    }

    [Fact]
    public void Each_channel_lands_only_where_the_spec_says()
    {
        var m = new SurroundMixer(FiveOne, NoHeadroom, 2, 1, 2); // mono Bluetooth on the left
        var sl = One(m, 0, 0, 0, 0, 0.5f, 0);
        Assert.Equal([0f, 0f], sl.F);
        Assert.Equal([0.5f], sl.L);
        Assert.Equal([0f, 0f], sl.R);

        var sr = One(m, 0, 0, 0, 0, 0, 0.5f);
        Assert.Equal([0.5f, 0.5f], sr.R); // both desk speakers
        Assert.Equal([0f], sr.L);

        var c = One(m, 0, 0, 0.5f, 0, 0, 0);
        Assert.Equal(0.3535, c.F[0], 3);
        Assert.Equal(0.3535, c.F[1], 3);
        Assert.Equal([0f, 0f], c.R);

        var lfe = One(m, 0, 0, 0, 0.4f, 0, 0);
        Assert.Equal(0.2, lfe.F[0], 3); // default LFE gain 0.5
        Assert.Equal(0.2, lfe.F[1], 3);
    }

    [Fact]
    public void Centre_and_lfe_gains_are_settings()
    {
        var m = new SurroundMixer(FiveOne, NoHeadroom with { CentreGain = 0.5, LfeGain = 0 }, 2, 2, 2);
        Assert.Equal(0.5f, m.Gain(SurroundOutput.Front, 0, SurroundBus.Centre));
        Assert.Equal(0f, m.Gain(SurroundOutput.Front, 1, SurroundBus.Lfe));
    }

    [Fact]
    public void The_metronome_is_one_sharp_tick_a_second_then_silence()
    {
        var beat = Metronome.Beat(48000);
        Assert.Equal(48000, beat.Length);
        int tick = 48000 * Metronome.TickMs / 1000;
        Assert.InRange(beat.Max(Math.Abs), 0.5f, 1f);
        Assert.InRange(Array.FindIndex(beat, v => Math.Abs(v) > 0.4f), 0, 48); // within its first millisecond
        Assert.All(beat[tick..], v => Assert.Equal(0f, v));
        Assert.True(Math.Abs(beat[tick - 1]) < 0.001f); // runs out, no second click at its end
    }

    [Fact]
    public void One_pair_plays_both_surrounds_a_side_each_and_swaps()
    {
        // the owner's desk pair beside the couch (2026-12-16), its right speaker on his left.
        var setup = SurroundAuto.Setup(new Couch.Core.Settings.CouchSettings
        {
            SurroundFront = "TV", SurroundLeft = "Realtek", SurroundRight = "Realtek", SurroundSwapPair = true,
        })!;
        Assert.Null(setup.Mix.LeftOnly); // two devices until they turn out to be one

        var m = new SurroundMixer(FiveOne, (setup with { OnePair = true }).Mix with { HeadroomDb = 0 }, 2, 2, 2);
        Assert.Equal(0f, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft));
        Assert.Equal(1f, m.Gain(SurroundOutput.Left, 1, SurroundBus.SurroundLeft));
        Assert.Equal(1f, m.Gain(SurroundOutput.Right, 0, SurroundBus.SurroundRight));
        Assert.Equal(0f, m.Gain(SurroundOutput.Right, 1, SurroundBus.SurroundRight));

        m.SetMix((setup with { OnePair = true, SwapPair = false }).Mix with { HeadroomDb = 0 });
        Assert.Equal(1f, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft));
        Assert.Equal(0f, m.Gain(SurroundOutput.Left, 1, SurroundBus.SurroundLeft));
        Assert.Equal(1f, m.Gain(SurroundOutput.Right, 1, SurroundBus.SurroundRight));

        // A mono device has no second side: it plays the channel whole.
        var mono = new SurroundMixer(FiveOne, (setup with { OnePair = true }).Mix with { HeadroomDb = 0 }, 2, 1, 1);
        Assert.Equal(1f, mono.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft));
    }

    [Fact]
    public void Each_channel_has_its_own_volume_wherever_it_lands()
    {
        // The quick menu's sliders (2026-12-13): centre +6 dB, left surround -6 dB, the rest as they were.
        var mix = NoHeadroom with { ChannelDb = [0, 0, 6, 0, -6, 0] };
        var m = new SurroundMixer(FiveOne, mix, 2, 2, 2);
        Assert.Equal(0.707 * 1.995, m.Gain(SurroundOutput.Front, 0, SurroundBus.Centre), 2);
        Assert.Equal(0.501, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft), 3);
        Assert.Equal(1f, m.Gain(SurroundOutput.Front, 0, SurroundBus.FrontLeft));
        Assert.Equal(1f, m.Gain(SurroundOutput.Right, 0, SurroundBus.SurroundRight));

        // With no left speaker the left surround folds into the front, still 6 dB down.
        m.SetAvailable(SurroundOutput.Left, false);
        Assert.Equal(0.707 * 0.501, m.Gain(SurroundOutput.Front, 0, SurroundBus.SurroundLeft), 3);
    }

    [Fact]
    public void Headroom_applies_to_every_output_alike_and_nothing_passes_full_scale()
    {
        var m = new SurroundMixer(FiveOne, new SurroundMix(), 2, 2, 2); // -6 dB
        Assert.Equal(0.501, m.Gain(SurroundOutput.Front, 0, SurroundBus.FrontLeft), 3);
        Assert.Equal(0.501, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft), 3);

        var loud = One(new SurroundMixer(FiveOne, NoHeadroom, 2, 2, 2), 1, 1, 1, 1, 1, 1);
        Assert.All(loud.F, v => Assert.InRange(v, -1f, 1f));
        Assert.Equal(0.5f, SurroundMixer.SoftClip(0.5f));
        Assert.True(SurroundMixer.SoftClip(-5f) >= -1f);
    }

    [Fact]
    public void A_lost_surround_folds_into_its_front_side_and_comes_back()
    {
        var m = new SurroundMixer(FiveOne, NoHeadroom, 2, 2, 2);
        m.SetAvailable(SurroundOutput.Left, false);
        var lost = One(m, 0, 0, 0, 0, 0.5f, 0);
        Assert.Equal(0.3535, lost.F[0], 3); // ITU downmix: Lo = L + 0.707 Ls
        Assert.Equal(0f, lost.F[1]);
        Assert.Equal([0f, 0f], lost.L); // nothing sent to the missing device

        m.SetAvailable(SurroundOutput.Left, true);
        var back = One(m, 0, 0, 0, 0, 0.5f, 0);
        Assert.Equal([0f, 0f], back.F);
        Assert.Equal([0.5f, 0.5f], back.L);
    }

    [Fact]
    public void Swap_mute_and_trim_correct_the_room()
    {
        var swapped = One(new SurroundMixer(FiveOne, NoHeadroom with { SwapSurrounds = true }, 2, 2, 2), 0, 0, 0, 0, 0.5f, 0);
        Assert.Equal([0.5f, 0.5f], swapped.R);
        Assert.Equal([0f, 0f], swapped.L);

        var muted = One(new SurroundMixer(FiveOne, NoHeadroom with { Right = new OutputTrim(Muted: true) }, 2, 2, 2), 0, 0, 0, 0, 0, 0.5f);
        Assert.Equal([0f, 0f], muted.R);

        var trimmed = new SurroundMixer(FiveOne, NoHeadroom with { Left = new OutputTrim(GainDb: -6.0206) }, 2, 2, 2);
        Assert.Equal(0.5, trimmed.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft), 3);
    }

    [Fact]
    public void Stereo_stays_stereo()
    {
        var m = new SurroundMixer(SurroundLayout.From(2, 0), NoHeadroom, 2, 2, 2);
        var o = One(m, 0.3f, -0.2f);
        Assert.Equal([0.3f, -0.2f], o.F);
        Assert.Equal([0f, 0f], o.L);
        Assert.Equal([0f, 0f], o.R);
    }

    [Fact]
    public void A_lost_surround_goes_to_a_discrete_fronts_own_surround_slot()
    {
        var m = new SurroundMixer(FiveOne, NoHeadroom with { DiscreteFront = true }, 6, 2, 2);
        m.SetAvailable(SurroundOutput.Right, false);
        var o = One(m, 0, 0, 0, 0, 0, 0.5f);
        Assert.Equal([0f, 0f, 0f, 0f, 0f, 0.5f], o.F);
    }

    [Fact]
    public void Discrete_front_only_when_the_front_has_six_channels()
    {
        var phantom = new SurroundMixer(FiveOne, NoHeadroom with { DiscreteFront = true }, 2, 2, 2);
        Assert.False(phantom.FrontIsDiscrete);

        var m = new SurroundMixer(FiveOne, NoHeadroom with { DiscreteFront = true }, 6, 2, 2);
        Assert.True(m.FrontIsDiscrete);
        var c = One(m, 0, 0, 0.5f, 0.25f, 0, 0);
        Assert.Equal([0f, 0f, 0.5f, 0.25f, 0f, 0f], c.F);
    }
}

public class DelayRingTests
{
    [Fact]
    public void It_waits_for_its_delay_then_plays_in_order()
    {
        var ring = new DelayRing(1, 1000, targetFrames: 100);
        var src = Enumerable.Range(1, 300).Select(i => (float)i).ToArray();
        var out1 = new float[50];

        ring.Write(src.AsSpan(0, 60), 60);
        Assert.Equal(0, ring.Read(out1, 50, 0.05)); // 60 < 100: still silence
        Assert.All(out1, v => Assert.Equal(0f, v));

        ring.Write(src.AsSpan(60, 60), 60);
        Assert.Equal(50, ring.Read(out1, 50, 0.05));
        Assert.Equal(1f, out1[0]);
        Assert.Equal(50f, out1[49], 1);
    }

    [Fact]
    public void A_longer_delay_adds_exactly_the_difference_and_a_shorter_skips_it()
    {
        var ring = new DelayRing(1, 1000, 100);
        ring.Write(new float[200], 200);
        ring.SetTarget(50);
        Assert.Equal(50, ring.Fill, 0);
        ring.SetTarget(150);
        Assert.False(ring.Primed);
    }

    [Fact]
    public void Running_dry_plays_silence_and_counts_an_underrun()
    {
        var ring = new DelayRing(2, 1000, 10);
        ring.Write(Enumerable.Repeat(0.5f, 40).ToArray(), 20);
        var dest = new float[60];
        int real = ring.Read(dest, 30, 0.03);
        Assert.InRange(real, 18, 20);
        Assert.Equal(0f, dest[^1]);
        Assert.Equal(1, ring.Underruns);
        Assert.False(ring.Primed);
    }

    [Fact]
    public void Drift_control_holds_the_delay_when_the_output_clock_is_fast()
    {
        // The source writes 48000 frames a second; the output asks for 0.02 % more (a fast clock).
        const int rate = 48000, target = 4800; // 100 ms
        var ring = new DelayRing(1, rate, target);
        var block = new float[480];
        var read = new float[481];
        double owed = 0;
        for (int i = 0; i < 6000; i++) // 60 s in 10 ms steps
        {
            ring.Write(block, 480);
            owed += 480 * 1.0002;
            int n = (int)owed;
            owed -= n;
            ring.Read(read, n, 0.01);
        }
        Assert.InRange(ring.Fill, target - 480, target + 480); // within 10 ms of the delay
        Assert.Equal(0, ring.Underruns);
        Assert.InRange(ring.Drift.Ratio, 0.999, 1.0); // it learned to read slower than its own clock asks
    }

    [Fact]
    public void Another_output_rate_is_resampled()
    {
        var ring = new DelayRing(1, 48000, 0, outputRate: 44100);
        Assert.Equal(48000.0 / 44100, ring.NominalStep, 6);
    }
}

public class SurroundPlanTests
{
    [Fact]
    public void Aligned_delays_match_the_spec_example()
    {
        // Soundbar 80 ms, Home Mini (left) 200 ms, desk speakers (right) 15 ms.
        Assert.Equal((120, 0, 185), SurroundPlan.AlignedDelays(80, 200, 15));
    }

    [Fact]
    public void Gaming_never_adds_latency_unless_chosen()
    {
        Assert.False(SurroundPlan.UsesRouter(SurroundProfile.TvGaming, GamingSurround.LowLatencyStereo));
        Assert.False(SurroundPlan.Aligns(SurroundProfile.TvGaming, GamingSurround.UncompensatedSurround));
        Assert.True(SurroundPlan.UsesSurrounds(SurroundProfile.TvGaming, GamingSurround.UncompensatedSurround));
        Assert.False(SurroundPlan.UsesRouter(SurroundProfile.TvStereo, GamingSurround.SynchronizedSurround));
        Assert.True(SurroundPlan.Aligns(SurroundProfile.TvCinema, GamingSurround.LowLatencyStereo));
        Assert.NotNull(SurroundPlan.GamingWarning(120));
        Assert.Null(SurroundPlan.GamingWarning(20));
    }

    [Fact]
    public void Estimated_total_is_the_slowest_playing_output()
    {
        var f = new OutputTiming(80, 120); var l = new OutputTiming(200, 0); var r = new OutputTiming(15, 185);
        Assert.Equal(230, SurroundPlan.EstimatedTotalMs(30, f, l, r, surrounds: true));
        Assert.Equal(230, SurroundPlan.EstimatedTotalMs(30, f, l, r, surrounds: false));
        Assert.Equal(110, SurroundPlan.EstimatedTotalMs(30, new OutputTiming(80), l, r, surrounds: false));
    }
}

public class ChirpTimingTests
{
    [Fact]
    public void A_quiet_sweep_is_found_in_noise_at_the_right_sample()
    {
        const int rate = 44100;
        var chirp = ChirpTiming.Chirp(rate);
        var rnd = new Random(7);
        var room = new float[rate]; // 1 s of noise louder than the sweep
        for (int i = 0; i < room.Length; i++) room[i] = (float)(rnd.NextDouble() - 0.5) * 0.6f;
        int at = 12_345;
        for (int i = 0; i < chirp.Length; i++) room[at + i] += 0.1f * chirp[i];

        var (index, _, clarity) = ChirpTiming.FindOnset(room, chirp, 0, room.Length);
        Assert.InRange(index, at - 1, at + 1);
        Assert.True(clarity > 5, $"clarity {clarity}");
    }

    [Fact]
    public void Silence_gives_no_clear_peak()
    {
        var chirp = ChirpTiming.Chirp(48000);
        var (_, _, clarity) = ChirpTiming.FindOnset(new float[48000], chirp, 0, 48000);
        Assert.Equal(0, clarity);
    }
}
