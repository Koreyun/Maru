using Couch.Core.Audio.Surround;
using Couch.Platform.Windows.Audio.Surround;

namespace Couch.Tests.Audio;

/// <summary>
/// The router's parts that need no sound device (bug hunt, 2026-12-17). Opening, losing and getting
/// back real devices is checked by hand: nothing here plays.
/// </summary>
public class SurroundRouterHuntTests
{
    private static SurroundLayout Source() => SurroundLayout.From(6, 0x3F);

    [Fact]
    public void A_speaker_back_with_another_channel_count_is_mixed_for_it()
    {
        var mixer = new SurroundMixer(Source(), new SurroundMix { HeadroomDb = 0 }, 2, 2, 2);
        mixer.SetOutputChannels(SurroundOutput.Right, 1); // a headset profile: one channel
        Assert.Equal(1, mixer.OutputChannels(SurroundOutput.Right));
        Assert.Equal(1, mixer.Gain(SurroundOutput.Right, 0, SurroundBus.SurroundRight));
        var right = new float[4];
        mixer.Process(new float[] { 0, 0, 0, 0, 0, 0.5f }, 1, new float[2], new float[2], right);
        Assert.Equal([0.5f, 0, 0, 0], right);
    }

    [Fact]
    public void A_front_back_as_plain_stereo_gets_the_centre_and_the_bass_again()
    {
        var mixer = new SurroundMixer(Source(), new SurroundMix { HeadroomDb = 0, DiscreteFront = true }, 6, 2, 2);
        Assert.True(mixer.FrontIsDiscrete);
        mixer.SetOutputChannels(SurroundOutput.Front, 2);
        Assert.False(mixer.FrontIsDiscrete);
        Assert.Equal(0.707f, mixer.Gain(SurroundOutput.Front, 0, SurroundBus.Centre), 3);
    }

    [Fact]
    public void An_encoder_that_ended_says_so()
    {
        // Any program that ends at once will do for ffmpeg.
        using var encoder = new DolbyDigitalEncoder(Path.Combine(Environment.SystemDirectory, "where.exe"));
        for (int i = 0; i < 500 && encoder.Running; i++) Thread.Sleep(10);
        Assert.False(encoder.Running);
        encoder.Write(new float[6]); // and is not written to with an error
    }
}
