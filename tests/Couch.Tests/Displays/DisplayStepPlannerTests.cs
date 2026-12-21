using Couch.Core.Displays;

namespace Couch.Tests.Displays;

/// <summary>
/// The native replacement for MultiMonitorTool's steps, on a copy of the owner's PC as Windows'
/// display settings list it: one graphics card, four outputs (sources) that can each feed any of
/// its three screens (targets), the LG and the AOC on, the TV plugged in but off.
/// </summary>
public class DisplayStepPlannerTests
{
    private const long Card = 0x1234;
    private const uint Lg = 10, Aoc = 11, Tv = 12, Empty = 13;

    private static string IdOf(uint target) => target switch { Lg => "GSM5CE9", Aoc => "AOC2590", Tv => "GSM84C5", _ => "" };

    /// <summary>Every source × target, as QDC_ALL_PATHS gives them; the active ones as given.</summary>
    private static List<DisplayPath> Pc(params (uint Source, uint Target, int X, int Y, int W, int H, int Hz, int Turn)[] on)
    {
        var list = new List<DisplayPath>();
        foreach (uint source in new uint[] { 0, 1, 2, 3 })
            foreach (uint target in new[] { Lg, Aoc, Tv, Empty })
            {
                var a = on.FirstOrDefault(o => o.Source == source && o.Target == target);
                bool active = a.Target == target && a.W > 0;
                string id = IdOf(target);
                list.Add(new DisplayPath(list.Count, Card, source, target, active, target != Empty,
                    id, id.Length > 0 ? $@"\\?\DISPLAY#{id}#5&1&0&UID{target}#{{e6f07b5f}}" : "", $@"\\.\DISPLAY{source + 1}",
                    a.X, a.Y, a.W, a.H, a.Hz, a.Turn));
            }
        return list;
    }

    private static List<DisplayPath> Desk() => Pc((0, Lg, 0, 0, 2560, 1440, 240, 0), (1, Aoc, -1080, 0, 1080, 1920, 144, 1));

    private static DisplayPath At(List<DisplayPath> pc, WantedPath w) => pc[w.Index];

    [Fact]
    public void Commands_are_read_in_multimonitortools_words()
    {
        var c = DisplayStepCommand.Parse("/disable GSM5CE9 AOC2590")!;
        Assert.Equal("disable", c.Verb);
        Assert.Equal(["GSM5CE9", "AOC2590"], c.Args);
        var save = DisplayStepCommand.Parse(@"/SaveConfig ""C:\Users\x\AppData\Local\Maru\desk layout.cfg""")!;
        Assert.Equal("saveconfig", save.Verb);
        Assert.Equal([@"C:\Users\x\AppData\Local\Maru\desk layout.cfg"], save.Args);
        Assert.Null(DisplayStepCommand.Parse("enable TV"));
        Assert.Null(DisplayStepCommand.Parse(""));
    }

    [Fact]
    public void Enable_keeps_the_desk_and_adds_the_tv_on_a_free_output()
    {
        var pc = Desk();
        var plan = DisplayStepPlanner.Enable(pc, ["GSM84C5"]);

        Assert.NotNull(plan.Paths);
        Assert.Equal(3, plan.Paths!.Count);
        var tv = plan.Paths.Single(w => At(pc, w).TargetId == Tv);
        Assert.Null(tv.Place); // Windows places it, as it remembers it
        Assert.Equal(2u, At(pc, tv).SourceId); // outputs 0 and 1 drive the desk
        // The desk monitors stay exactly where they are.
        Assert.Contains(plan.Paths, w => At(pc, w).TargetId == Lg && w.Place == new Placement(0, 0));
        Assert.Contains(plan.Paths, w => At(pc, w).TargetId == Aoc && w.Place == new Placement(-1080, 0));
    }

    [Fact]
    public void Enable_does_nothing_for_a_screen_that_is_on_or_not_plugged_in()
    {
        Assert.Null(DisplayStepPlanner.Enable(Desk(), ["GSM5CE9"]).Paths);
        var unplugged = Desk().Select(p => p.TargetId == Tv ? p with { Available = false } : p).ToList();
        var plan = DisplayStepPlanner.Enable(unplugged, ["GSM84C5"]);
        Assert.Null(plan.Paths);
        Assert.Contains("not connected", plan.Note);
    }

    [Fact]
    public void SetPrimary_moves_the_desktop_so_the_tv_sits_at_the_origin()
    {
        var pc = Pc((0, Lg, 0, 0, 2560, 1440, 240, 0), (1, Aoc, -1080, 0, 1080, 1920, 144, 1), (2, Tv, 2560, 0, 3840, 2160, 120, 0));
        var plan = DisplayStepPlanner.SetPrimary(pc, "GSM84C5");

        Assert.Equal(new Placement(0, 0), plan.Paths!.Single(w => At(pc, w).TargetId == Tv).Place);
        Assert.Equal(new Placement(-2560, 0), plan.Paths!.Single(w => At(pc, w).TargetId == Lg).Place);
        Assert.Equal(new Placement(-3640, 0), plan.Paths!.Single(w => At(pc, w).TargetId == Aoc).Place);
        // Already the main screen: nothing to do.
        Assert.Null(DisplayStepPlanner.SetPrimary(Desk(), "GSM5CE9").Paths);
    }

    [Fact]
    public void Disable_by_id_or_output_name_leaves_the_rest()
    {
        var pc = Pc((0, Lg, -2560, 0, 2560, 1440, 240, 0), (1, Aoc, -3640, 0, 1080, 1920, 144, 1), (2, Tv, 0, 0, 3840, 2160, 120, 0));
        var tvOnly = DisplayStepPlanner.Disable(pc, ["GSM5CE9", "AOC2590"]);
        var only = Assert.Single(tvOnly.Paths!);
        Assert.Equal(Tv, At(pc, only).TargetId);

        // The way back addresses the TV by its output name, as the prototype did.
        var desk = DisplayStepPlanner.Disable(pc, [@"\\.\DISPLAY3"]);
        Assert.Equal([Lg, Aoc], desk.Paths!.Select(w => At(pc, w).TargetId).Order());
        // Nobody sat at 0,0 any more: the desktop moves so the first kept screen is the main one.
        Assert.Equal(new Placement(0, 0), desk.Paths!.Single(w => At(pc, w).TargetId == Lg).Place);
        Assert.Equal(new Placement(-1080, 0), desk.Paths!.Single(w => At(pc, w).TargetId == Aoc).Place);
    }

    [Fact]
    public void Disable_never_switches_every_screen_off()
    {
        var plan = DisplayStepPlanner.Disable(Desk(), ["GSM5CE9", "AOC2590"]);
        Assert.Null(plan.Paths);
        Assert.Contains("refused", plan.Note);
    }

    [Fact]
    public void Save_then_load_brings_the_desk_back_from_tv_only()
    {
        var layout = DisplayStepPlanner.Save(Desk());
        Assert.Equal(["GSM5CE9", "AOC2590", "GSM84C5"], layout.Select(m => m.ShortId));
        Assert.False(layout[2].On); // the TV was plugged in but off

        var tvOnly = Pc((0, Tv, 0, 0, 3840, 2160, 120, 0));
        var plan = DisplayStepPlanner.Load(tvOnly, layout);

        Assert.Equal(2, plan.Paths!.Count); // the TV is not in it, so it goes off
        var lg = plan.Paths.Single(w => At(tvOnly, w).TargetId == Lg);
        var aoc = plan.Paths.Single(w => At(tvOnly, w).TargetId == Aoc);
        Assert.Equal(new Placement(0, 0, 2560, 1440, 240, 0), lg.Place);
        Assert.Equal(new Placement(-1080, 0, 1080, 1920, 144, 1), aoc.Place);
        Assert.Equal(0u, At(tvOnly, lg).SourceId);  // back on the output it was saved on
        Assert.Equal(1u, At(tvOnly, aoc).SourceId);
    }

    [Fact]
    public void A_layout_saved_by_multimonitortool_still_loads()
    {
        // desk-layout.cfg as MultiMonitorTool wrote it on the owner's PC (no DevicePath key).
        const string cfg = """
            [Monitor0]
            Name=\\.\DISPLAY1
            MonitorID=MONITOR\GSM5CE9\{4d36e96e-e325-11ce-bfc1-08002be10318}\0006
            SerialNumber=
            BitsPerPixel=32
            Width=2560
            Height=1440
            DisplayFlags=0
            DisplayFrequency=240
            DisplayOrientation=0
            PositionX=0
            PositionY=0
            [Monitor1]
            Name=\\.\DISPLAY2
            MonitorID=MONITOR\AOC2590\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001
            SerialNumber=
            BitsPerPixel=32
            Width=1080
            Height=1920
            DisplayFlags=0
            DisplayFrequency=144
            DisplayOrientation=1
            PositionX=-1080
            PositionY=0
            [Monitor2]
            Name=\\.\DISPLAY3
            MonitorID=MONITOR\GSM84C5\{4d36e96e-e325-11ce-bfc1-08002be10318}\0004
            SerialNumber=
            BitsPerPixel=0
            Width=0
            Height=0
            DisplayFlags=0
            DisplayFrequency=0
            DisplayOrientation=0
            PositionX=0
            PositionY=0
            """;
        var layout = MonitorLayoutFile.Parse(cfg);
        Assert.Equal(["GSM5CE9", "AOC2590", "GSM84C5"], layout.Select(m => m.ShortId));
        Assert.Equal(new LayoutMonitor(@"\\.\DISPLAY2", "AOC2590", "", 1080, 1920, 144, 1, -1080, 0), layout[1]);

        var tvOnly = Pc((2, Tv, 0, 0, 3840, 2160, 100, 0));
        var plan = DisplayStepPlanner.Load(tvOnly, layout);
        Assert.Equal([Lg, Aoc], plan.Paths!.Select(w => At(tvOnly, w).TargetId).Order());

        // And what Maru writes reads back the same.
        var again = MonitorLayoutFile.Parse(MonitorLayoutFile.Format(layout));
        Assert.Equal(layout, again);
    }

    [Fact]
    public void Loading_the_layout_that_is_already_there_changes_nothing()
    {
        var plan = DisplayStepPlanner.Load(Desk(), DisplayStepPlanner.Save(Desk()));
        Assert.Null(plan.Paths);
    }

    [Fact]
    public void A_layout_whose_screens_are_all_missing_is_refused()
    {
        var layout = new[] { new LayoutMonitor(@"\\.\DISPLAY1", "SAM0F0F", "", 1920, 1080, 60, 0, 0, 0) };
        var plan = DisplayStepPlanner.Load(Desk(), layout);
        Assert.Null(plan.Paths);
        Assert.Contains("refused", plan.Note);
    }

    [Fact]
    public void A_missing_screen_is_left_out_and_the_rest_moves_to_the_origin()
    {
        // tv-only.cfg with the TV and a screen that is gone; the TV saved off-origin.
        var layout = new[]
        {
            new LayoutMonitor(@"\\.\DISPLAY3", "GSM84C5", "", 3840, 2160, 100, 0, 100, 0),
            new LayoutMonitor(@"\\.\DISPLAY4", "SAM0F0F", "", 1920, 1080, 60, 0, 0, 0),
        };
        var pc = Desk();
        var plan = DisplayStepPlanner.Load(pc, layout);
        var tv = Assert.Single(plan.Paths!);
        Assert.Equal(Tv, At(pc, tv).TargetId);
        Assert.Equal(new Placement(0, 0, 3840, 2160, 100, 0), tv.Place);
        Assert.Contains("SAM0F0F is not connected", plan.Note);
    }
}
