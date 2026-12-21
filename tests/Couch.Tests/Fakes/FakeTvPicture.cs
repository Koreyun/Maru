using Couch.Core.Displays;

namespace Couch.Tests.Fakes;

/// <summary>
/// The screens' picture for item 10's tests: the owner's LG (GSM5CE9, HDR on) and AOC (AOC2590) at
/// the desk and the Hisense (HEC002F, 4K at 60 Hz, HDR off) on the TV. SetMode and SetHdr change
/// the fake screen and record a "hw:" line in the FakeWorld journal when given, so a test can prove
/// what was touched and in which order.
/// </summary>
public sealed class FakeTvPicture : ITvPicture
{
    private readonly FakeWorld? _world;

    public FakeTvPicture(FakeWorld? world = null)
    {
        _world = world;
        Screens["GSM5CE9"] = new Screen(new(2560, 1440, RefreshRate.Whole(240)), FakeDisplayModes.Modes(2560, 1440, 60, 120, 240), new HdrState(true, true));
        Screens["AOC2590"] = new Screen(new(1080, 1920, RefreshRate.Whole(60)), FakeDisplayModes.Modes(1080, 1920, 60), new HdrState(false, false));
        Screens["HEC002F"] = new Screen(new(3840, 2160, RefreshRate.Whole(60)),
            [.. FakeDisplayModes.Modes(3840, 2160, 23, 24, 50, 59, 60), .. FakeDisplayModes.Modes(1920, 1080, 60, 120), .. FakeDisplayModes.Modes(2560, 1440, 60, 120)],
            new HdrState(true, false));
    }

    public sealed class Screen(DisplayMode current, List<DisplayMode> modes, HdrState hdr)
    {
        public DisplayMode Current { get; set; } = current;
        public List<DisplayMode> Modes { get; } = modes;
        public HdrState Hdr { get; set; } = hdr;
        public bool InUse { get; set; } = true;
    }

    public Dictionary<string, Screen> Screens { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];

    /// <summary>What the next SetMode returns (0 = done).</summary>
    public int ModeResult { get; set; }

    /// <summary>What the next SetHdr returns (0 = done).</summary>
    public int HdrResult { get; set; }

    public int TestResult { get; set; }

    /// <summary>Calls that would change a screen, never reads.</summary>
    public IEnumerable<string> Changes => Calls.Where(c => c.StartsWith("mode") || c.StartsWith("hdr"));

    public Screen Tv => Screens["HEC002F"];

    public IReadOnlyList<DisplayMode> Modes(string monitorId) => Screens.TryGetValue(monitorId, out var s) && s.InUse ? s.Modes : [];

    public DisplayMode? Mode(string monitorId) => Screens.TryGetValue(monitorId, out var s) && s.InUse ? s.Current : null;

    public int TestMode(string monitorId, DisplayMode mode)
    {
        Calls.Add($"test {monitorId} {mode}");
        return TestResult;
    }

    public int SetMode(string monitorId, DisplayMode mode)
    {
        Calls.Add($"mode {monitorId} {mode}");
        _world?.Note($"hw: picture mode {monitorId} {mode}");
        if (ModeResult == 0 && Screens.TryGetValue(monitorId, out var s) && s.InUse) s.Current = mode;
        return ModeResult;
    }

    public HdrState? Hdr(string monitorId) => Screens.TryGetValue(monitorId, out var s) && s.InUse ? s.Hdr : null;

    public int SetHdr(string monitorId, bool on)
    {
        Calls.Add($"hdr {monitorId} {(on ? "on" : "off")}");
        _world?.Note($"hw: picture hdr {monitorId} {(on ? "on" : "off")}");
        if (HdrResult == 0 && Screens.TryGetValue(monitorId, out var s) && s.InUse) s.Hdr = s.Hdr with { On = on };
        return HdrResult;
    }
}
