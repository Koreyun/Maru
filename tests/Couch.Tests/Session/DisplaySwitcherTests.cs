using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Tests.Session;

public class DisplaySwitcherTests : SessionTestBase
{
    private DisplaySwitcher Switcher => W.Session().Displays;

    [Fact]
    public void A_tv_capture_from_before_a_restart_is_not_used()
    {
        HaveTvSnapshotFromThisBoot();
        W.Clock.BootTimeUtc = W.Clock.BootTimeUtc.AddHours(30); // the PC restarted since
        StepsWork();

        Switcher.SetCouchDisplay(new CouchState());

        Assert.Contains("display: TV-only capture is from before a restart; using the step-by-step switch this time", W.LogLines());
        Assert.DoesNotContain("tv", W.Displays.Restored);
        Assert.Equal(["/SaveConfig", "/enable HEC002F", "/SetPrimary HEC002F", "/disable GSM5CE9 AOC2590", "/SaveConfig"],
            W.Steps.Runs.Select(r => r.Split(' ')[0] == "/SaveConfig" ? "/SaveConfig" : r));
        Assert.Equal("tv", W.Displays.Arrangement);
    }

    [Fact]
    public void Boot_time_wobble_within_two_minutes_still_counts_as_the_same_boot()
    {
        var boot = new DateTime(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc);
        Assert.True(DisplaySwitcher.SameBoot(boot, boot.AddSeconds(119)));
        Assert.True(DisplaySwitcher.SameBoot(boot, boot.AddSeconds(-120)));
        Assert.False(DisplaySwitcher.SameBoot(boot, boot.AddSeconds(121)));
    }

    [Fact]
    public void A_confirmed_step_by_step_switch_captures_the_tv_arrangement_for_next_time()
    {
        StepsWork();
        Switcher.SetCouchDisplay(new CouchState());

        Assert.Contains("display: TV-only arrangement captured (208 bytes)", W.LogLines());
        Assert.Equal(W.Clock.BootTimeUtc.Ticks.ToString(), W.Files.Files[W.Paths.TvSnapshotBoot]);

        // Next entry in the same boot: one step.
        W.Displays.Arrangement = "desk";
        W.Steps.Runs.Clear();
        Switcher.SetCouchDisplay(new CouchState());
        Assert.Contains("display: one-step switch to the TV -> result 0 after 1 tries (0 = ok)", W.LogLines());
        Assert.Single(W.Steps.Runs); // only the desk layout save
    }

    [Fact]
    public void If_the_tv_never_comes_on_the_desk_monitors_are_left_on()
    {
        // MultiMonitorTool runs but the TV does not appear (off at the wall, say).
        Switcher.SetCouchDisplay(new CouchState());

        Assert.Contains("display: the TV did not come on as a display; leaving the screens as they are", W.LogLines());
        Assert.DoesNotContain(W.Steps.Runs, r => r.StartsWith("/disable"));
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void A_tv_left_on_by_a_failed_hand_back_does_not_overwrite_the_saved_desk_layout()
    {
        HaveTvSnapshotFromThisBoot();
        W.Files.Files[W.Paths.DeskLayout] = "the desk, saved by an earlier session";
        W.Displays.Arrangement = "desk+tv";
        Switcher.SetCouchDisplay(new CouchState());

        Assert.Contains("display: TV was already on; keeping the previously saved desk layout", W.LogLines());
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("snapshot"));
        Assert.False(W.Files.FileExists(W.Paths.DeskSnapshot));
    }

    [Fact]
    public void The_first_session_with_the_tv_already_on_still_brings_the_desk_back()
    {
        // Nothing was ever saved, so "keeping the previously saved desk layout" kept nothing, and
        // the desk's monitors stayed off afterwards (bug hunt, 2026-12-17).
        StepsWork();
        W.Displays.Arrangement = "desk+tv";
        Switcher.SetCouchDisplay(new CouchState());
        Assert.Equal("tv", W.Displays.Arrangement);

        Switcher.RestoreDeskDisplay(new CouchState());
        Assert.False(Switcher.DeskCertainlyMissing());
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void The_tv_in_the_desk_layout_setting_always_saves_the_desk()
    {
        W.Settings = TestPc.After(new CouchSettings { TvInDeskLayout = true });
        HaveTvSnapshotFromThisBoot();
        W.Displays.Arrangement = "desk+tv";
        Switcher.SetCouchDisplay(new CouchState());
        Assert.Contains("display: desk arrangement captured (408 bytes)", W.LogLines());
    }

    [Fact]
    public void Without_multimonitortool_nothing_is_switched_as_in_the_prototype()
    {
        // Port first: the script returns when it cannot save the MultiMonitorTool desk layout,
        // even though the one-step path would not need it. Kept as is for now.
        HaveTvSnapshotFromThisBoot();
        W.Steps.Available = false;
        Switcher.SetCouchDisplay(new CouchState());

        Assert.Contains(W.LogLines(), l => l.StartsWith("display: step-by-step switching is not available"));
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void Desk_restore_falls_back_to_multimonitortool_and_switches_the_tv_off_by_output_name()
    {
        W.Displays.Arrangement = "tv";
        W.Files.Binary[W.Paths.DeskSnapshot] = System.Text.Encoding.ASCII.GetBytes("desk");
        W.Files.Files[W.Paths.DeskLayout] = "mmt config";
        W.Displays.RestoreResult = 87; // what Windows says for a capture from before a restart
        StepsWork();

        Switcher.RestoreDeskDisplay(new CouchState());

        var log = W.LogLines();
        Assert.Contains("display: restoring captured desk arrangement -> result 87 (0 = ok)", log);
        Assert.Contains("display: falling back to the saved desk layout, step by step", log);
        Assert.Contains(@"display: TV still on; main monitor is on \\.\DISPLAY1, TV on \\.\DISPLAY3", log);
        Assert.Contains(@"/disable \\.\DISPLAY3", W.Steps.Runs);
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void Desk_restore_that_cannot_be_confirmed_retries_once_and_says_so()
    {
        W.Displays.Arrangement = "desk+tv";
        W.Files.Files[W.Paths.DeskLayout] = "mmt config";
        // No snapshot, and MultiMonitorTool cannot switch the TV off.
        Switcher.RestoreDeskDisplay(new CouchState());

        var log = W.LogLines();
        Assert.Contains("display: no captured desk arrangement yet", log);
        Assert.Contains("display: 'TV off' not confirmed, trying once more", log);
        Assert.Contains("display: 'TV off' still not confirmed", log);
    }

    [Fact]
    public void An_untrusted_report_never_blocks_the_steps_after_it()
    {
        // A report that disagrees with the screen count: MultiMonitorTool is run blind.
        W.Displays.Arrangement = "nonsense";
        W.Settings = TestPc.Settings;
        var d = new UntrustedDisplays();
        var ports = W.Ports with { Displays = d };
        var switcher = W.Session(ports).Displays;

        switcher.RestoreDeskDisplay(new CouchState());

        Assert.Contains("/disable HEC002F", W.Steps.Runs);
    }

    [Theory]
    [InlineData("external", 8u)]
    [InlineData("clone", 2u)]
    public void Win_p_presets_save_and_restore_the_previous_preset(string mode, uint preset)
    {
        W.Settings = TestPc.After(new CouchSettings { CouchDisplay = mode });
        var s = new CouchState();
        Switcher.SetCouchDisplay(s);
        Assert.Equal(4, s.SavedTopology);
        Switcher.RestoreDeskDisplay(s);
        Assert.Equal([$"topology {preset}", "topology 4"], W.Hardware());
    }

    [Fact]
    public void An_unknown_previous_preset_falls_back_to_the_setting()
    {
        W.Settings = TestPc.After(new CouchSettings { CouchDisplay = "external", DeskDisplayFallback = "clone" });
        Switcher.RestoreDeskDisplay(new CouchState { SavedTopology = 0 });
        Assert.Equal(["topology 2"], W.Hardware());
    }

    [Fact]
    public void None_never_touches_the_displays()
    {
        W.Settings = TestPc.After(new CouchSettings { CouchDisplay = "none" });
        Switcher.SetCouchDisplay(new CouchState());
        Switcher.RestoreDeskDisplay(new CouchState());
        Assert.Empty(W.Hardware());
        Assert.Empty(W.Steps.Runs);
    }

    private sealed class UntrustedDisplays : IDisplays
    {
        public Couch.Core.Displays.DisplayReport Read() => new([], 2);
        public byte[]? Snapshot() => null;
        public int Restore(byte[] snapshot) => 87;
        public uint CurrentTopology() => 0;
        public int SetTopology(uint topology) => 0;
    }
}
