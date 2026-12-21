using Couch.Core.Displays;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Recovery;
using Couch.Tests.Session;

namespace Couch.Tests.Displays;

/// <summary>
/// P8's switch and every way back, with fake screens: the player closing, leaving couch mode, a
/// rollback and the recovery after a crash. Never a desk screen, nothing with the setting off,
/// and a dry run only logs.
/// </summary>
public class RefreshRateSwitcherTests : SessionTestBase
{
    private static readonly DisplayMode Tv60 = new(3840, 2160, RefreshRate.Whole(60));
    private static readonly DisplayMode Tv23 = new(3840, 2160, RefreshRate.Ntsc(24));
    private static readonly DisplayMode Tv25 = new(3840, 2160, RefreshRate.Whole(25));

    private bool _couch = true;

    public RefreshRateSwitcherTests() => W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = true });

    private FakeDisplayModes M => W.Modes;

    private string Marker => W.Paths.RefreshRate;

    private RefreshRateSwitcher Switcher(IDisplayModes? modes = null) =>
        new(() => W.Settings, () => modes ?? M, () => _couch, W.Files, () => Marker, W.Log, () => W.Clock.UtcNow);

    [Fact]
    public void A_marker_another_program_holds_is_kept_and_never_written_over()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");
        W.Files.FailNextReads = 1;
        Assert.False(s.Match(25, "Paddington").Changed); // its "own mode" would be Alien's rate
        W.Files.FailNextReads = 1;
        Assert.False(s.Restore("the film stopped"));
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Equal(Tv60, M.Tv.Current);
    }

    // ---- the switch ----

    [Fact]
    public void A_23_976_film_in_couch_mode_switches_only_the_TV_and_saves_its_own_mode_first()
    {
        var r = Switcher().Match(23.976, "Alien (1979)");

        Assert.True(r.Changed);
        Assert.Equal(Tv23, r.Mode);
        Assert.Equal("Matching the TV to 23.976 Hz", r.Note);
        Assert.Equal(Tv23, M.Tv.Current);
        Assert.Equal(["apply HEC002F 3840x2160 @ 23.976 Hz"], M.Changes);
        // The driver was asked first (CDS_TEST), then the switch.
        Assert.True(M.Calls.IndexOf("test HEC002F 3840x2160 @ 23.976 Hz") < M.Calls.IndexOf("apply HEC002F 3840x2160 @ 23.976 Hz"));
        var marker = RefreshRateMarker.Read(W.Files, Marker)!;
        Assert.Equal("HEC002F", marker.Monitor);
        Assert.Equal(Tv60, marker.Previous);
        Assert.Equal(RefreshRate.Ntsc(24), marker.Applied);
    }

    [Fact]
    public void The_switch_logs_the_state_before_the_action_and_the_state_after()
    {
        Switcher().Match(23.976, "Alien (1979)");
        var log = LogFrom("refresh rate: Alien (1979): 23.976 fps");
        Assert.Contains("TV HEC002F at 3840x2160 @ 60 Hz; rates at 3840x2160: 23.976, 24, 25, 29.97, 30, 50, 59.94, 60; Exact:", log[0]);
        Assert.Equal("refresh rate: before: TV HEC002F at 3840x2160 @ 60 Hz (its own mode: 3840x2160 @ 60 Hz); switching to 3840x2160 @ 23.976 Hz for Alien (1979)", log[1]);
        Assert.Equal("refresh rate: after: TV HEC002F at 3840x2160 @ 23.976 Hz (code 0, 0 = ok); 60 Hz comes back when the film stops", log[2]);
    }

    [Fact]
    public void Setting_off_means_nothing_happens()
    {
        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = false });
        var s = Switcher();

        Assert.False(s.Wanted(out string why));
        Assert.Contains("MatchRefreshRate is off", why);
        var r = s.Match(23.976, "Alien (1979)");

        Assert.False(r.Changed);
        Assert.Empty(M.Calls); // not even a list
        Assert.False(W.Files.FileExists(Marker));
        Assert.Contains("refresh rate: Alien (1979): MatchRefreshRate is off; the TV keeps its rate", W.LogLines());
    }

    [Fact]
    public void At_the_desk_nothing_happens()
    {
        _couch = false;
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.False(r.Changed);
        Assert.Empty(M.Calls);
        Assert.Contains(W.LogLines(), l => l.Contains("not in couch mode"));
    }

    [Fact]
    public void A_TV_that_is_not_in_use_is_left_alone()
    {
        M.Tv.InUse = false;
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.False(r.Changed);
        Assert.Empty(M.Changes);
        Assert.Contains(W.LogLines(), l => l.Contains("the TV (HEC002F) is not a screen in use"));
    }

    [Theory]
    [InlineData("GSM5CE9")] // the LG, the main desk screen
    [InlineData("AOC2590")] // the AOC in portrait
    public void A_desk_screen_is_never_touched_even_when_set_as_the_TV(string desk)
    {
        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = true, TvMonitorId = desk });
        var s = Switcher();

        Assert.False(s.Wanted(out string why));
        Assert.Contains("desk screen", why);
        Assert.False(s.Match(23.976, "Alien (1979)").Changed);
        // And a marker that names a desk screen is never restored on it either.
        RefreshRateMarker.For(desk, new(2560, 1440, RefreshRate.Whole(240)), RefreshRate.Ntsc(24), W.Clock.UtcNow).Write(W.Files, Marker);
        Assert.False(s.Restore("the film stopped"));

        Assert.Empty(M.Changes);
        Assert.Equal(new DisplayMode(2560, 1440, RefreshRate.Whole(240)), M.Screens["GSM5CE9"].Current);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void Only_the_TV_is_ever_asked_for_its_modes()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");
        s.Match(25, "Episode 2");
        s.Restore("the film stopped");
        Assert.All(M.Calls, c => Assert.Contains("HEC002F", c));
    }

    [Fact]
    public void A_film_already_at_the_TV_rate_changes_nothing()
    {
        var r = Switcher().Match(60, "A 60 fps game capture");
        Assert.False(r.Changed);
        Assert.Empty(M.Changes);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void The_driver_saying_no_leaves_the_TV_and_writes_nothing()
    {
        M.TestResult = -2; // DISP_CHANGE_BADMODE
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.False(r.Changed);
        Assert.Empty(M.Changes);
        Assert.False(W.Files.FileExists(Marker));
        Assert.Contains(W.LogLines(), l => l.Contains("would not accept") && l.Contains("test code -2"));
    }

    [Fact]
    public void A_failed_switch_removes_its_marker_and_the_film_plays_at_the_TV_rate()
    {
        M.Result = -1;
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.False(r.Changed);
        Assert.False(W.Files.FileExists(Marker));
        Assert.Equal(Tv60, M.Tv.Current);
    }

    [Fact]
    public void Without_a_marker_the_switch_is_not_made()
    {
        W.Files.FailWrites = true;
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.False(r.Changed);
        Assert.Empty(M.Changes);
    }

    [Fact]
    public void The_whitelist_setting_limits_the_rates_and_skips_entries_that_are_not_rates()
    {
        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = true, RefreshMatchWhitelist = ["24", "50", "fast"] });
        var r = Switcher().Match(23.976, "Alien (1979)");
        Assert.Equal(new DisplayMode(3840, 2160, RefreshRate.Whole(24)), r.Mode);
        Assert.Contains("refresh rate: 'fast' in RefreshMatchWhitelist is not a rate; skipped", W.LogLines());
    }

    [Fact]
    public void Multiples_follow_the_setting()
    {
        M.Tv.Modes.Clear();
        M.Tv.Modes.AddRange(FakeDisplayModes.Modes(3840, 2160, 50, 60));
        Assert.Equal(new DisplayMode(3840, 2160, RefreshRate.Whole(50)), Switcher().Match(25, "A 25 fps film").Mode);
        Switcher().Restore("the film stopped");

        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = true, RefreshMatchAllowMultiples = false });
        Assert.False(Switcher().Match(25, "A 25 fps film").Changed);
        Assert.Equal(Tv60, M.Tv.Current);
    }

    // ---- the way back ----

    [Fact]
    public void The_player_closing_puts_the_TV_own_rate_back_and_removes_the_marker()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");

        Assert.True(s.Restore("the film stopped"));

        Assert.Equal(Tv60, M.Tv.Current);
        Assert.Equal(["apply HEC002F 3840x2160 @ 23.976 Hz", "restore HEC002F 3840x2160 @ 60 Hz"], M.Changes);
        Assert.False(W.Files.FileExists(Marker));
        var log = LogFrom("refresh rate: before: TV HEC002F at 3840x2160 @ 23.976 Hz; putting back");
        Assert.Equal("refresh rate: before: TV HEC002F at 3840x2160 @ 23.976 Hz; putting back its own 3840x2160 @ 60 Hz (the film stopped)", log[0]);
        Assert.Equal("refresh rate: after: TV HEC002F at 3840x2160 @ 60 Hz (code 0, 0 = ok)", log[1]);
    }

    [Fact]
    public void Restore_is_safe_on_every_way_out_any_number_of_times()
    {
        var s = Switcher();
        Assert.False(s.Restore("the player closed")); // nothing was changed: nothing happens, nothing logged
        Assert.Empty(M.Calls);
        Assert.Empty(W.LogLines());

        s.Match(23.976, "Alien (1979)");
        s.Restore("the film stopped");
        s.Restore("the player closed");
        s.Restore("leaving couch mode");
        Assert.Single(M.Changes, c => c.StartsWith("restore"));
    }

    [Fact]
    public void A_next_episode_at_another_rate_switches_again_and_the_stop_puts_back_the_mode_from_before_the_first()
    {
        var s = Switcher();
        s.Match(23.976, "Episode 1");
        s.Match(25, "Episode 2");
        Assert.Equal(Tv25, M.Tv.Current);
        Assert.Equal(Tv60, RefreshRateMarker.Read(W.Files, Marker)!.Previous); // not 23.976

        s.Restore("the film stopped");
        Assert.Equal(Tv60, M.Tv.Current);
    }

    [Fact]
    public void A_next_episode_that_fits_no_rate_gets_the_TV_own_rate_not_the_last_film_rate()
    {
        var s = Switcher();
        s.Match(23.976, "Episode 1");
        s.Match(null, "Episode 2 (frame rate unknown)");
        Assert.Equal(Tv60, M.Tv.Current);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_TV_switched_off_meanwhile_needs_nothing_put_back()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");
        M.Tv.InUse = false;
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Single(M.Changes); // only the switch
        Assert.False(W.Files.FileExists(Marker));
        Assert.Contains(W.LogLines(), l => l.Contains("the switch was never saved"));
    }

    [Fact]
    public void A_failed_restore_keeps_the_marker_so_the_next_way_out_tries_again()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");
        M.Result = -1;
        Assert.False(s.Restore("the film stopped"));
        Assert.True(W.Files.FileExists(Marker));
        M.Result = 0;
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Equal(Tv60, M.Tv.Current);
    }

    [Fact]
    public void Restore_works_with_the_setting_off_and_at_the_desk()
    {
        var s = Switcher();
        s.Match(23.976, "Alien (1979)");
        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = false });
        _couch = false;
        Assert.True(s.Restore("the setting was switched off mid-film"));
        Assert.Equal(Tv60, M.Tv.Current);
    }

    [Fact]
    public void Leaving_couch_mode_puts_the_TV_rate_back_before_the_desk_arrangement()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        Switcher().Match(23.976, "Alien (1979)"); // the shell's player switched it, then the shell went away

        session.Leave(closeFrontend: true);

        Assert.Equal(Tv60, M.Tv.Current);
        Assert.False(W.Files.FileExists(Marker));
        var hw = W.Hardware();
        Assert.True(hw.IndexOf("modes restore HEC002F 3840x2160 @ 60 Hz") < hw.IndexOf("restore desk"), string.Join("\n", hw));
        Assert.Contains("refresh rate: before: TV HEC002F at 3840x2160 @ 23.976 Hz; putting back its own 3840x2160 @ 60 Hz (leaving couch mode)", W.LogLines());
    }

    [Fact]
    public void Leaving_couch_mode_without_a_film_switch_touches_no_mode()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Empty(M.Changes); // read (this TV has no 119.88 Hz mode for CouchTvRateForFilms), never changed
    }

    [Fact]
    public void After_a_crash_the_recovery_plan_names_the_refresh_rate_and_the_restore_puts_it_back()
    {
        HaveTvSnapshotFromThisBoot();
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        Switcher().Match(23.976, "Alien (1979)");
        // The agent and the shell are killed here, with the TV at 23.976. A new agent starts:
        var next = new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 };
        var check = RecoveryRule.Check(State, ownerAlive: false);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files);

        Assert.Equal("recovery: would restore the TV's refresh rate: 60 Hz at 3840x2160 on HEC002F (from refresh-rate.json; a film had switched it to 23.976 Hz)", plan[2]);
        Assert.StartsWith("recovery: would restore the screens:", plan[3]); // while the TV is still a screen

        Assert.True(next.RecoverDesk(check));
        Assert.Equal(Tv60, M.Tv.Current);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_crash_halfway_into_couch_mode_puts_a_leftover_rate_back_first()
    {
        Switcher().Match(23.976, "Alien (1979)"); // left from an earlier session
        new RollbackScenario(W).KilledAfterTheDisplaysStep();
        var check = RecoveryRule.Check(State, ownerAlive: false);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files);
        Assert.StartsWith("recovery: would restore the TV's refresh rate: 60 Hz", plan[0]);

        Assert.True(W.Session().RecoverDesk(check));
        Assert.Equal(Tv60, M.Tv.Current);
    }

    [Fact]
    public void No_marker_means_no_refresh_rate_line_in_the_plan()
    {
        HaveTvSnapshotFromThisBoot();
        new CouchSession(W.Settings, W.Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        var plan = RecoveryRule.Plan(RecoveryRule.Check(State, false), State, W.Settings, W.Paths, W.Files);
        Assert.DoesNotContain(plan, l => l.Contains("refresh rate"));
    }

    // ---- dry run ----

    [Fact]
    public void A_dry_run_logs_the_plan_and_changes_nothing()
    {
        var dry = new DryRun.DisplayModes(M, W.Log);
        var s = Switcher(dry);

        var r = s.Match(23.976, "Alien (1979)");
        s.Restore("the film stopped");

        Assert.Empty(M.Changes);
        Assert.Equal(Tv60, M.Tv.Current);
        Assert.Contains("test HEC002F 3840x2160 @ 23.976 Hz", M.Calls); // the driver's test-only check is read only
        Assert.Contains("dry-run: would switch screen HEC002F to 3840x2160 @ 23.976 Hz", W.LogLines());
        Assert.Contains(W.LogLines(), l => l.StartsWith("refresh rate: Alien (1979): 23.976 fps; TV HEC002F at 3840x2160 @ 60 Hz") && l.Contains("Exact: 23.976 Hz is the film's own rate"));
        Assert.Equal("Matching the TV to 23.976 Hz", r.Note);
        // The TV never changed, so the way back has nothing to put back (and says so).
        Assert.Contains(W.LogLines(), l => l.Contains("already at its own"));
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void The_dry_run_session_ports_never_change_a_mode()
    {
        var dry = DryRun.Wrap(W.Ports, W.Log);
        Assert.Equal(0, dry.DisplayModes.Apply("HEC002F", Tv23));
        Assert.Equal(0, dry.DisplayModes.Restore("HEC002F", Tv60));
        Assert.Empty(M.Changes);
        Assert.Equal(M.List("HEC002F"), dry.DisplayModes.List("HEC002F"));
        Assert.Equal(Tv60, dry.DisplayModes.Current("HEC002F"));
    }
}
