using Couch.Core.Displays;
using Couch.Platform.Windows.Displays;
using Xunit.Abstractions;

namespace Couch.Tests.Platform;

/// <summary>
/// P8's Windows side on this PC, READ ONLY: the LG's modes are listed (EnumDisplaySettings) and
/// logged, and the rule's choice for a 23.976 film is worked out. Nothing is ever applied: no
/// test calls Apply or Restore. With MARU_TEST_CDS=1 the graphics driver is also asked, with the
/// test-only flag (CDS_TEST), whether it would accept the LG's own mode and that choice; CDS_TEST
/// changes nothing. On a PC without the LG (or not on Windows) there is nothing to list.
/// </summary>
public class WindowsDisplayModesTests(ITestOutputHelper output)
{
    private const string Lg = "GSM5CE9";

    [Fact]
    public void Lists_the_LG_modes_read_only_and_logs_them()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var modes = new WindowsDisplayModes();
        var current = modes.Current(Lg);
        if (current is null)
        {
            output.WriteLine($"the LG ({Lg}) is not a screen in use here; nothing to list");
            return;
        }
        var list = modes.List(Lg);
        output.WriteLine($"LG {Lg} on {modes.OutputFor(Lg)}: now {current} (Windows says {current.Rate.WindowsHz})");
        output.WriteLine($"{list.Count} modes (progressive, at the current colour depth):");
        foreach (var size in list.GroupBy(m => (m.Width, m.Height)).OrderByDescending(g => g.Key.Width * g.Key.Height))
            output.WriteLine($"  {size.Key.Width}x{size.Key.Height}: {string.Join(", ", size.Select(m => m.Rate.Label).Distinct())} Hz");

        Assert.NotEmpty(list);
        Assert.Contains(list, m => m.SameSize(current) && m.Rate.SameAs(current.Rate));
        Assert.All(list, m => Assert.True(m.Width > 0 && m.Height > 0 && m.Rate.Hz > 1));

        foreach (double fps in (double[])[23.976, 24, 25, 29.97, 50, 59.94])
        {
            var choice = RefreshRateMatch.Choose(fps, current, list);
            output.WriteLine($"  a {fps} fps film would get: {choice.Mode?.ToString() ?? "no change"} ({choice.Kind}: {choice.Reason})");
        }

        if (Environment.GetEnvironmentVariable("MARU_TEST_CDS") == "1")
        {
            // The driver's test-only answer (CDS_TEST): nothing is changed.
            int own = modes.Test(Lg, current);
            output.WriteLine($"CDS_TEST {current}: {own} (0 = the driver would accept it)");
            Assert.Equal(0, own);
            if (RefreshRateMatch.Choose(23.976, current, list).Mode is { } film)
                output.WriteLine($"CDS_TEST {film}: {modes.Test(Lg, film)} (0 = the driver would accept it)");
        }

        // Read only: the LG shows exactly what it showed before.
        Assert.Equal(current, modes.Current(Lg));
    }

    [Fact]
    public void A_screen_that_is_not_in_use_has_no_modes_and_cannot_be_changed()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var modes = new WindowsDisplayModes();
        Assert.Empty(modes.List("NOSUCH1"));
        Assert.Null(modes.Current("NOSUCH1"));
        Assert.Equal(WindowsDisplayModes.NotInUse, modes.Test("NOSUCH1", new DisplayMode(3840, 2160, RefreshRate.Whole(60))));
    }
}
