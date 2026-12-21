using Couch.Core.Design;

namespace Couch.Tests.Design;

/// <summary>An output that never touches a sound device: the test pulls buffers itself.</summary>
internal sealed class FakeAudioOutput : IAudioOutput
{
    public IAudioSource? Source { get; private set; }
    public int Starts { get; private set; }
    public bool Disposed { get; private set; }

    public void EnsureRunning(IAudioSource source)
    {
        if (Source is null) Starts++;
        Source = source;
    }

    /// <summary>Pulls this many frames, as the real output would; returns them interleaved.</summary>
    public float[] Pull(int frames, out bool active)
    {
        var buffer = new float[frames * SoundMix.Channels];
        active = Source?.Read(buffer) ?? false;
        if (!active) Source = null; // the real output closes after a while of this
        return buffer;
    }

    public void Dispose() => Disposed = true;
}

public class SoundMixerTests
{
    private static float[] Constant(float value, int frames) => Enumerable.Repeat(value, frames).ToArray();

    private static float[] Read(SoundMixer mixer, int frames)
    {
        var b = new float[frames * 2];
        mixer.Read(b);
        return b;
    }

    /// <summary>A mixer whose gains have already glided to where they are set.</summary>
    private static SoundMixer Settled(double ui = 1, double ambient = 1)
    {
        var m = new SoundMixer { UiGain = ui, AmbientGain = ambient };
        Read(m, SoundMix.Frames(SoundMix.GainGlide) + 1);
        return m;
    }

    [Fact]
    public void A_mono_sound_plays_on_both_channels_at_its_level()
    {
        var m = Settled();
        m.Play(Constant(0.25f, 100));
        var b = Read(m, 10);
        Assert.All(b, s => Assert.Equal(0.25f, s, 5));
    }

    [Fact]
    public void Sounds_overlap_instead_of_cutting_each_other_off()
    {
        var m = Settled();
        m.Play(Constant(0.2f, 100));
        Read(m, 50);
        m.Play(Constant(0.3f, 100));
        var b = Read(m, 10);
        Assert.Equal(0.5f, b[0], 5);
        Assert.Equal(2, m.VoiceCount);
    }

    [Fact]
    public void A_sound_ends_by_itself_and_the_mixer_then_says_it_is_idle()
    {
        var m = Settled();
        m.Play(Constant(0.2f, 30));
        var b = new float[40 * 2];
        bool active = m.Read(b);
        Assert.False(active);
        Assert.Equal(0.2f, b[29 * 2], 5);
        Assert.Equal(0f, b[30 * 2]);
        Assert.Equal(0, m.VoiceCount);
    }

    [Fact]
    public void Gain_scales_interface_sounds()
    {
        var m = Settled(ui: 0.5);
        m.Play(Constant(0.4f, 100));
        Assert.Equal(0.2f, Read(m, 1)[0], 5);
    }

    [Fact]
    public void A_volume_change_glides_instead_of_jumping()
    {
        var m = Settled(ui: 1);
        m.Play(Constant(0.5f, 10_000));
        m.UiGain = 0;
        var b = Read(m, SoundMix.Frames(SoundMix.GainGlide) + 10);
        double biggestStep = 0;
        for (int f = 1; f < b.Length / 2; f++) biggestStep = Math.Max(biggestStep, Math.Abs(b[f * 2] - b[(f - 1) * 2]));
        Assert.True(biggestStep < 0.01, $"step of {biggestStep}");
        Assert.Equal(0f, b[^2], 5);
    }

    [Fact]
    public void A_pile_of_loud_sounds_never_reaches_full_scale()
    {
        var m = Settled();
        for (int i = 0; i < SoundMix.MaxVoices; i++) m.Play(Constant(0.5f, 100));
        var b = Read(m, 50);
        Assert.All(b, s => Assert.InRange(s, -1f, 0.9999f));
        Assert.True(b[0] > SoundMix.LimiterKnee, "loud, just never clipped");
    }

    [Fact]
    public void The_limiter_leaves_normal_levels_alone_and_bends_smoothly_above_the_knee()
    {
        Assert.Equal(0.5f, SoundMix.Limit(0.5));
        Assert.Equal(-0.7f, SoundMix.Limit(-0.7), 6);
        Assert.Equal((float)SoundMix.LimiterKnee, SoundMix.Limit(SoundMix.LimiterKnee), 6);
        double previous = 0;
        for (double x = 0; x <= 10; x += 0.01)
        {
            double y = SoundMix.Limit(x);
            Assert.True(y >= previous, "never goes backwards");
            Assert.True(y < 1, "never reaches full scale");
            previous = y;
        }
        Assert.Equal(-SoundMix.Limit(3), SoundMix.Limit(-3));
    }

    [Fact]
    public void Past_the_voice_limit_the_oldest_sound_gives_way()
    {
        var m = Settled();
        for (int i = 0; i < SoundMix.MaxVoices + 3; i++) m.Play(Constant(0.01f, 1000));
        Assert.Equal(SoundMix.MaxVoices, m.VoiceCount);
    }

    [Fact]
    public void The_ambient_tone_fades_in_smoothly_to_full()
    {
        var m = Settled();
        var loop = new float[200]; // 100 stereo frames of a constant level
        Array.Fill(loop, 0.4f);
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(100));
        int fadeFrames = SoundMix.Frames(TimeSpan.FromMilliseconds(100));
        var b = Read(m, fadeFrames + 50);
        Assert.True(b[0] < 0.001f, "starts silent");
        for (int f = 1; f < fadeFrames; f++) Assert.True(b[f * 2] >= b[(f - 1) * 2] - 1e-6, "never dips while fading in");
        Assert.Equal(0.4f, b[(fadeFrames + 10) * 2], 4);
        Assert.Equal(1.0, m.AmbientLevel, 6);
    }

    [Fact]
    public void The_ambient_tone_fades_out_and_then_stops()
    {
        var m = Settled();
        var loop = new float[200];
        Array.Fill(loop, 0.4f);
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(10));
        Read(m, 1000);
        m.StopAmbient(TimeSpan.FromMilliseconds(50));
        int fadeFrames = SoundMix.Frames(TimeSpan.FromMilliseconds(50));
        var b = new float[(fadeFrames + 20) * 2];
        bool active = m.Read(b);
        for (int f = 1; f < fadeFrames; f++) Assert.True(b[f * 2] <= b[(f - 1) * 2] + 1e-6, "never rises while fading out");
        Assert.Equal(0f, b[^2]);
        Assert.False(active);
        Assert.False(m.AmbientPlaying);
    }

    [Fact]
    public void Starting_again_during_a_fade_out_turns_it_round_without_a_jump()
    {
        var m = Settled();
        var loop = new float[200];
        Array.Fill(loop, 0.4f);
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(10));
        Read(m, 1000);
        m.StopAmbient(TimeSpan.FromMilliseconds(100));
        var before = Read(m, SoundMix.Frames(TimeSpan.FromMilliseconds(50)));
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(100));
        var after = Read(m, 10);
        Assert.InRange(after[0], before[^2] - 0.01f, before[^2] + 0.01f);
        Assert.True(after[^2] >= after[0]);
    }

    [Fact]
    public void Interface_sounds_play_over_the_ambient_tone()
    {
        var m = Settled();
        var loop = new float[200];
        Array.Fill(loop, 0.3f);
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(1));
        Read(m, 500);
        m.Play(Constant(0.2f, 100));
        Assert.Equal(0.5f, Read(m, 1)[0], 3);
        Assert.True(m.AmbientPlaying);
    }

    [Fact]
    public void The_real_ambient_loop_wraps_without_a_click()
    {
        var m = Settled();
        var loop = SoundSynth.RenderAmbient();
        m.StartAmbient(loop, TimeSpan.FromMilliseconds(1));
        int frames = loop.Length / 2;
        Read(m, frames - 5);
        var b = Read(m, 10);
        double biggest = 0;
        for (int f = 1; f < 10; f++) biggest = Math.Max(biggest, Math.Abs(b[f * 2] - b[(f - 1) * 2]));
        Assert.True(biggest < 0.05, $"jump of {biggest} at the loop point");
    }

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(35, 0.35)]
    [InlineData(100, 1.0)]
    [InlineData(250, 1.0)]
    [InlineData(-5, 0.0)]
    public void Volume_settings_map_to_gain_like_the_loading_screen(int volume, double gain)
    {
        Assert.Equal(gain, SoundMix.GainFor(volume), 6);
    }

    [Fact]
    public void Pcm_conversion_rounds_and_clamps()
    {
        var pcm = new short[4];
        SoundMix.ToPcm16([0f, 0.5f, 1.5f, -2f], pcm);
        Assert.Equal(new short[] { 0, 16384, 32767, -32767 }, pcm);
    }

    [Fact]
    public void The_idle_timer_closes_only_after_enough_silence()
    {
        var timer = new OutputIdleTimer(TimeSpan.FromMilliseconds(100));
        int frames = SoundMix.Frames(TimeSpan.FromMilliseconds(10));
        for (int i = 0; i < 9; i++) Assert.False(timer.Update(false, frames));
        Assert.False(timer.Update(true, frames));
        for (int i = 0; i < 9; i++) Assert.False(timer.Update(false, frames));
        Assert.True(timer.Update(false, frames));
    }
}

public class MixingSoundPlayerTests
{
    [Fact]
    public void Playing_a_sound_starts_the_output_and_mixes_it()
    {
        var output = new FakeAudioOutput();
        var player = new MixingSoundPlayer(output);
        player.SetLevels(true, 100, 100);
        player.Play(UiSound.Select);
        Assert.Equal(1, output.Starts);
        var b = output.Pull(SoundSynth.SampleRate / 10, out bool active);
        Assert.Contains(b, s => Math.Abs(s) > 0.01f);
        Assert.False(active); // Select is shorter than 100 ms
    }

    [Fact]
    public void Two_clicks_at_once_are_both_heard()
    {
        var output = new FakeAudioOutput();
        var player = new MixingSoundPlayer(output);
        player.SetLevels(true, 100, 100);
        player.Play(UiSound.Move);
        player.Play(UiSound.Move);
        Assert.Equal(2, player.Mixer.VoiceCount);
    }

    [Fact]
    public void Switched_off_or_at_zero_nothing_is_played_or_opened()
    {
        var output = new FakeAudioOutput();
        var player = new MixingSoundPlayer(output);
        player.SetLevels(false, 80, 0);
        player.Play(UiSound.Move);
        player.StartAmbient();
        player.SetLevels(true, 0, 0);
        player.Play(UiSound.Select);
        Assert.Equal(0, output.Starts);
        Assert.Equal(0, player.Mixer.VoiceCount);
        Assert.False(player.Mixer.AmbientPlaying);
    }

    [Fact]
    public void The_ambient_tone_keeps_playing_under_interface_sounds()
    {
        var output = new FakeAudioOutput();
        var player = new MixingSoundPlayer(output);
        player.SetLevels(true, 50, 35);
        player.StartAmbient();
        player.Play(UiSound.Back);
        output.Pull(SoundSynth.SampleRate / 5, out bool active);
        Assert.True(active);
        Assert.True(player.Mixer.AmbientPlaying);
        player.StopAmbient();
        output.Pull(SoundSynth.SampleRate, out active);
        Assert.False(active);
    }

    [Fact]
    public void Disposing_the_player_closes_its_output()
    {
        var output = new FakeAudioOutput();
        new MixingSoundPlayer(output).Dispose();
        Assert.True(output.Disposed);
    }
}
