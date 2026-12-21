using System.Diagnostics;
using Couch.Core.Audio.Surround;
using Couch.Platform.Windows.Audio.Surround;
using Serilog.Core;

namespace Couch.Tests.Audio;

/// <summary>The real voice split model, run on numbers only: nothing is played.</summary>
public class OnnxVoiceSeparatorTests
{
    private static string Models => Path.Combine(Repo.Root, "src", "Couch.Platform.Windows", "Models");

    [Fact]
    public void The_shipped_model_loads_keeps_up_with_the_sound_and_matches_its_numbers()
    {
        using var model = OnnxVoiceSeparator.TryLoad(Logger.None, out string why, Models);
        Assert.True(model is not null, why);
        Assert.Equal(48000, model.SampleRate);
        Assert.Equal(480, model.FrameLength);
        Assert.Equal(VoiceUpmix.DefaultDelay, model.DelaySamples); // the same latency with or without it

        // Two seconds of a voice-like buzz (a 140 Hz pulse with its harmonics) under steady hiss.
        var rng = new Random(1);
        var input = new float[480];
        var voice = new float[480];
        double heard = 0;
        var took = new List<double>();
        for (int f = 0; f < 200; f++)
        {
            for (int i = 0; i < 480; i++)
            {
                double t = (f * 480 + i) / 48000.0;
                double buzz = 0;
                for (int h = 1; h <= 12; h++) buzz += Math.Sin(2 * Math.PI * 140 * h * t) / h;
                input[i] = (float)(0.1 * buzz * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 3 * t)) + 0.02 * (rng.NextDouble() - 0.5));
            }
            long t0 = Stopwatch.GetTimestamp();
            model.Separate(input, voice);
            took.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            Assert.All(voice, v => Assert.True(float.IsFinite(v) && Math.Abs(v) < 2));
            if (f >= 50) heard += voice.Sum(v => (double)v * v);
        }
        took.Sort();
        // Well inside the 10 ms a frame lasts, even on a slow run of the tests.
        Assert.True(took[took.Count / 2] < 6, $"a call takes {took[took.Count / 2]:0.00} ms");
        Assert.True(heard > 0, "the model gave back nothing at all");
    }
}
