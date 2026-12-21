using Couch.Platform.Windows.Displays;

namespace Couch.Tests.Displays;

/// <summary>
/// The graphics card warm-up runs on its own thread before the shell's crash handlers are in
/// place: nothing that goes wrong there may end the program (an unhandled exception on that
/// thread would end this test run too).
/// </summary>
public class GpuWarmUpTests
{
    [Fact]
    public void A_device_that_cannot_be_made_counts_as_none_and_ends_nothing()
    {
        using var finished = new ManualResetEventSlim();
        bool? made = null;
        GpuWarmUp.Start(() => throw new InvalidOperationException("driver mid-reset"), (_, m) => { made = m; finished.Set(); });

        Assert.True(finished.Wait(TimeSpan.FromSeconds(10)));
        Assert.False(made);
    }

    [Fact]
    public void A_failing_report_of_the_result_ends_nothing()
    {
        using var reported = new ManualResetEventSlim();
        GpuWarmUp.Start(() => true, (_, _) => { reported.Set(); throw new InvalidOperationException("the mark could not be set"); });

        Assert.True(reported.Wait(TimeSpan.FromSeconds(10)));
        Thread.Sleep(200); // the worker's end, where the exception would have gone unhandled
    }
}
