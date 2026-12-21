using Couch.Core.Performance;
using Couch.Tests.Fakes;

namespace Couch.Tests.Performance;

public class FrameRateTests
{
    private static Dictionary<(int Pid, PresentSource Source), int> P(params (int Pid, PresentSource Source, int N)[] rows) =>
        rows.ToDictionary(r => (r.Pid, r.Source), r => r.N);

    [Fact]
    public void The_program_in_front_is_counted_and_others_are_not()
    {
        var m = new FrameRateMeter();
        m.Add(P((10, PresentSource.Dxgi, 60), (20, PresentSource.Dxgi, 144)), 1.0, frontPid: 10);
        Assert.Equal(60, m.Fps);
        Assert.Equal("60 FPS", m.Text);
    }

    [Fact]
    public void A_program_seen_by_its_api_and_the_kernel_is_counted_once()
    {
        Assert.Equal(60, FrameRateMeter.Frames(P((10, PresentSource.Dxgi, 60), (10, PresentSource.Kernel, 60)), 10));
        Assert.Equal(30, FrameRateMeter.Frames(P((10, PresentSource.D3D9, 30), (10, PresentSource.Kernel, 31)), 10));
        Assert.Equal(90, FrameRateMeter.Frames(P((10, PresentSource.Kernel, 90)), 10)); // Vulkan or OpenGL
    }

    [Fact]
    public void The_shown_number_averages_the_last_two_readings_and_starts_again_for_a_new_program()
    {
        var m = new FrameRateMeter();
        m.Add(P((10, PresentSource.Dxgi, 50)), 1.0, 10);
        m.Add(P((10, PresentSource.Dxgi, 70)), 1.0, 10);
        Assert.Equal(60, m.Fps);
        m.Add(P((10, PresentSource.Dxgi, 70)), 1.0, 10);
        Assert.Equal(70, m.Fps);           // only the last two
        m.Add(P((20, PresentSource.Dxgi, 30)), 1.0, 20);
        Assert.Equal(30, m.Fps);           // another program in front: its own numbers only
    }

    [Fact]
    public void Nothing_counted_shows_a_dash()
    {
        var m = new FrameRateMeter();
        m.Add(P(), 1.0, 10);
        Assert.Null(m.Fps);
        Assert.Equal("– FPS", m.Text);
    }

    /// <summary>EVENT_TRACE_PROPERTIES, EVENT_TRACE_LOGFILEW and EVENT_HEADER as Windows lays them out on x64.</summary>
    [Fact]
    public void The_trace_structures_have_windows_sizes() =>
        Assert.Equal((120, 448, 80), Couch.Platform.Windows.Performance.EtwPresentEvents.Sizes());

    [Fact]
    public void The_state_logs_and_raises_each_change_once()
    {
        var log = new List<string>();
        var s = new FpsCounterState(ListSink.Logger(log));
        var seen = new List<bool>();
        s.Changed += seen.Add;
        s.Toggle("the quick menu");
        s.Set(true, "again");
        s.Toggle("the quick menu");
        Assert.Equal([true, false], seen);
        Assert.Equal(["fps counter: on (the quick menu)", "fps counter: off (the quick menu)"], log);
    }
}
