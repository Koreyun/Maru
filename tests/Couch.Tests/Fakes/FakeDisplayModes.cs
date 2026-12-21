using Couch.Core.Displays;

namespace Couch.Tests.Fakes;

/// <summary>
/// Screens with mode lists, for P8's tests: the owner's LG (GSM5CE9) and AOC (AOC2590) at the desk
/// and the Hisense (HEC002F) on the TV. Apply and Restore change the fake screen and record a
/// "hw:" line (in the FakeWorld journal when given), so a test can prove what was touched.
/// </summary>
public sealed class FakeDisplayModes : IDisplayModes
{
    private readonly FakeWorld? _world;

    public FakeDisplayModes(FakeWorld? world = null)
    {
        _world = world;
        Screens["GSM5CE9"] = new Screen(new(2560, 1440, RefreshRate.Whole(240)), Modes(2560, 1440, 60, 120, 144, 240));
        Screens["AOC2590"] = new Screen(new(1080, 1920, RefreshRate.Whole(60)), Modes(1080, 1920, 60, 75));
        Screens["HEC002F"] = new Screen(new(3840, 2160, RefreshRate.Whole(60)), Modes(3840, 2160, 23, 24, 25, 29, 30, 50, 59, 60));
    }

    public sealed class Screen(DisplayMode current, List<DisplayMode> modes)
    {
        public DisplayMode Current { get; set; } = current;
        public List<DisplayMode> Modes { get; } = modes;
        public bool InUse { get; set; } = true;
    }

    public Dictionary<string, Screen> Screens { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];

    /// <summary>What the next Apply or Restore returns (0 = done).</summary>
    public int Result { get; set; }

    /// <summary>What Test (the driver's CDS_TEST) returns.</summary>
    public int TestResult { get; set; }

    /// <summary>Calls that would change a screen (Apply and Restore), never reads.</summary>
    public IEnumerable<string> Changes => Calls.Where(c => c.StartsWith("apply") || c.StartsWith("restore"));

    public static List<DisplayMode> Modes(int w, int h, params int[] windowsHz) =>
        windowsHz.Select(hz => new DisplayMode(w, h, RefreshRate.FromWindows(hz))).ToList();

    public Screen Tv => Screens["HEC002F"];

    public IReadOnlyList<DisplayMode> List(string monitorId)
    {
        Calls.Add($"list {monitorId}");
        return Screens.TryGetValue(monitorId, out var s) && s.InUse ? s.Modes : [];
    }

    public DisplayMode? Current(string monitorId) =>
        Screens.TryGetValue(monitorId, out var s) && s.InUse ? s.Current : null;

    public int Test(string monitorId, DisplayMode mode)
    {
        Calls.Add($"test {monitorId} {mode}");
        return TestResult;
    }

    public int Apply(string monitorId, DisplayMode mode) => Change("apply", monitorId, mode);

    public int Restore(string monitorId, DisplayMode previous) => Change("restore", monitorId, previous);

    private int Change(string what, string monitorId, DisplayMode mode)
    {
        Calls.Add($"{what} {monitorId} {mode}");
        _world?.Note($"hw: modes {what} {monitorId} {mode}");
        if (Result == 0 && Screens.TryGetValue(monitorId, out var s) && s.InUse) s.Current = mode;
        return Result;
    }
}
