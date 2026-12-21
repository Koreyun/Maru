using Couch.Core.Design;

namespace Couch.Tests.Design;

public class FrameStatsTests
{
    [Fact]
    public void Percentiles_use_the_nearest_rank()
    {
        var s = FrameStats.Of(Enumerable.Range(1, 100).Select(i => (double)i));
        Assert.Equal(100, s.Count);
        Assert.Equal(50, s.P50);
        Assert.Equal(95, s.P95);
        Assert.Equal(99, s.P99);
        Assert.Equal(100, s.Max);
    }

    [Theory]
    [InlineData(4.2, 0)]
    [InlineData(16.6, 0)]
    [InlineData(20, 0)] // late, but 20 / 16.7 rounds to one frame: nothing skipped
    [InlineData(33.3, 1)]
    [InlineData(40, 1)]
    [InlineData(51, 2)]
    [InlineData(100, 5)]
    public void A_long_frame_misses_the_frames_it_covered(double ms, int missed) =>
        Assert.Equal(missed, FrameStats.MissedFrames(ms));

    [Fact]
    public void Counts_frames_over_budget_and_the_dropped_ones()
    {
        var s = FrameStats.Of([4.2, 4.2, 17, 33.4, 70]);
        Assert.Equal(3, s.OverBudget);
        Assert.Equal(0 + 1 + 3, s.Dropped);
    }

    [Fact]
    public void Nothing_measured_is_empty()
    {
        Assert.Equal(FrameStats.Empty, FrameStats.Of([]));
        Assert.Equal("no frames", FrameStats.Empty.ToString());
    }
}
