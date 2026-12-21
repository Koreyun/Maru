using Couch.Core.Displays;

namespace Couch.Tests.Displays;

public class DisplayReportTests
{
    private const string Class = @"{4d36e96e-e325-11ce-bfc1-08002be10318}";
    private static readonly string[] Desk = ["GSM5CE9", "AOC2590"];

    private static MonitorEntry M(string id, string instance, bool active, bool primary, string output, int flags = 3) =>
        new($@"MONITOR\{id}\{Class}\{instance}", active, primary, output, flags);

    // The desk as the prototype logged it on 2026-11-15 12:14:00, plus the ghost entries every
    // output keeps for monitors it once drove (here the TV, seen earlier on DISPLAY1 and DISPLAY3).
    private static DisplayReport DeskWithGhosts() => new(
    [
        M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1"),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY1", 0),
        M("AOC2590", "0001", true, false, @"\\.\DISPLAY2"),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY3", 0),
    ], ScreenCount: 2);

    [Fact]
    public void Ghost_monitors_are_not_counted_as_in_use()
    {
        var r = DeskWithGhosts();

        Assert.Equal(4, r.Monitors.Count);
        Assert.Equal(2, r.ActiveCount);
        Assert.True(r.Trusted);
        Assert.False(r.IsActive("HEC002F"));
        Assert.Equal("", r.OutputFor("HEC002F"));
        Assert.True(r.DeskActive(Desk, all: true));
    }

    [Fact]
    public void Main_display_and_output_are_found_by_short_id()
    {
        var r = DeskWithGhosts();

        Assert.True(r.IsPrimary("GSM5CE9"));
        Assert.False(r.IsPrimary("AOC2590"));
        Assert.Equal(@"\\.\DISPLAY2", r.OutputFor("AOC2590"));
        Assert.True(r.IsActive("gsm5ce9")); // -like is case-insensitive
    }

    [Fact]
    public void Couch_state_has_only_the_tv_in_use()
    {
        var r = new DisplayReport(
        [
            M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY1", 0),
            M("AOC2590", "0001", false, false, @"\\.\DISPLAY2", 0),
            M("HEC002F", "0000", true, true, @"\\.\DISPLAY3"),
        ], ScreenCount: 1);

        Assert.True(r.Trusted);
        Assert.True(r.IsActive("HEC002F"));
        Assert.True(r.IsPrimary("HEC002F"));
        Assert.False(r.DeskActive(Desk, all: false));
    }

    [Fact]
    public void A_monitor_flag_on_a_detached_output_does_not_count()
    {
        // The reader turns "output not attached" into Active = false even if the monitor's own
        // flag is set; this is the report it produces, and it must disagree with the screen count.
        var r = new DisplayReport([M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY1", 3)], ScreenCount: 1);
        Assert.False(r.IsActive("GSM5CE9"));
        Assert.False(r.Trusted);
    }

    [Fact]
    public void Report_is_not_trusted_when_it_disagrees_with_the_screen_count()
    {
        var tooMany = new DisplayReport(DeskWithGhosts().Monitors, ScreenCount: 1);
        var nothing = new DisplayReport([], ScreenCount: 0);

        Assert.False(tooMany.Trusted);
        Assert.False(nothing.Trusted); // zero active is never trusted, even when the counts agree
    }

    [Fact]
    public void Desk_active_all_needs_every_desk_monitor()
    {
        var r = new DisplayReport([M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1")], ScreenCount: 1);

        Assert.False(r.DeskActive(Desk, all: true));
        Assert.True(r.DeskActive(Desk, all: false));
    }

    [Fact]
    public void Short_id_matching_needs_the_whole_segment()
    {
        var r = new DisplayReport([M("GSM5CE91", "0006", true, true, @"\\.\DISPLAY1")], ScreenCount: 1);

        Assert.False(r.IsActive("GSM5CE9"));
        Assert.False(r.IsActive(""));
        Assert.Equal("GSM5CE91", r.Monitors[0].ShortId);
    }

    // Real captures from `couch-agent check displays` on the owner's PC, 2026-11-15.
    private static DisplayReport RealCouch() => new(
    [
        M("AOC2590", "0001", false, false, @"\\.\DISPLAY1", 2),
        M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY1", 2),
        M("AOC2590", "0001", false, false, @"\\.\DISPLAY2", 2),
        M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY2", 2),
        M("AOC2590", "0001", false, false, @"\\.\DISPLAY3", 2),
        M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY3", 2),
        M("HEC002F", "0000", true, true, @"\\.\DISPLAY3", 3),
        M("AOC2590", "0001", false, false, @"\\.\DISPLAY4", 2),
        M("GSM5CE9", "0006", false, false, @"\\.\DISPLAY4", 2),
    ], ScreenCount: 1);

    private static DisplayReport RealDesk() => new(
    [
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY1", 2),
        M("GSM5CE9", "0006", true, true, @"\\.\DISPLAY1", 3),
        M("AOC2590", "0001", true, false, @"\\.\DISPLAY2", 3),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY2", 2),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY3", 2),
        M("HEC002F", "0000", false, false, @"\\.\DISPLAY4", 2),
    ], ScreenCount: 2);

    [Fact]
    public void Real_couch_capture_nine_entries_one_screen()
    {
        var r = RealCouch();

        Assert.True(r.Trusted);
        Assert.Equal(1, r.ActiveCount);
        Assert.Equal(@"\\.\DISPLAY3", r.OutputFor("HEC002F"));
        Assert.True(r.IsPrimary("HEC002F"));
        Assert.False(r.DeskActive(Desk, all: false));
        // Same line the prototype logged as "display state (couch)" at 12:12:42.
        Assert.Equal(
            @"display state (couch): screens=1 trusted=True in use: MONITOR\HEC002F\{4d36e96e-e325-11ce-bfc1-08002be10318}\0000|1|1|\\.\DISPLAY3|3",
            r.StateLine("couch"));
    }

    [Fact]
    public void Real_desk_capture_tv_ghosts_on_every_output()
    {
        var r = RealDesk();

        Assert.True(r.Trusted);
        Assert.False(r.IsActive("HEC002F"));
        Assert.True(r.IsPrimary("GSM5CE9"));
        Assert.Equal(@"\\.\DISPLAY1", r.OutputFor("GSM5CE9"));
        Assert.Equal(@"\\.\DISPLAY2", r.OutputFor("AOC2590"));
        Assert.True(r.DeskActive(Desk, all: true));
        Assert.Equal(DeskWithGhosts().StateLine("desk"), r.StateLine("desk"));
    }

    [Fact]
    public void State_line_matches_the_prototype_log_format()
    {
        // Copied from couchmode.log, 2026-11-15 12:14:00.
        const string expected =
            @"display state (desk): screens=2 trusted=True in use: " +
            @"MONITOR\GSM5CE9\{4d36e96e-e325-11ce-bfc1-08002be10318}\0006|1|1|\\.\DISPLAY1|3  ;  " +
            @"MONITOR\AOC2590\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001|1|0|\\.\DISPLAY2|3";

        Assert.Equal(expected, DeskWithGhosts().StateLine("desk"));
    }
}
