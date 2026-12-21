using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

public class SessionRuleTests : SessionTestBase
{
    // ---- zero compromises to the desk ----

    [Fact]
    public void After_a_round_trip_the_desk_is_exactly_as_before()
    {
        HaveTvSnapshotFromThisBoot();
        var windowsBefore = W.Desktop.Windows;
        var session = W.Session();

        session.Enter();
        Assert.Equal("tv", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Assert.Equal(0, W.Desktop.MinAnimate);

        session.Leave(closeFrontend: true);

        Assert.Equal("desk", W.Displays.Arrangement);        // screens
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default); // sound device
        Assert.Equal(1, W.Desktop.MinAnimate);                 // window animations
        Assert.Equal(windowsBefore, Assert.Single(W.Desktop.RestoredWindows)); // window positions
        Assert.Single(W.Hdr.Refreshes);                        // HDR refreshed once, 1200 ms hold
        Assert.Equal(1200, W.Hdr.Refreshes[0]);
        var s = State;
        Assert.False(s.Couch);
        Assert.Equal("", s.SavedAudioId);
        Assert.Equal(-1, s.SavedMinAnimate);
    }

    [Fact]
    public void A_leave_step_that_throws_does_not_skip_the_rest()
    {
        // Bug hunt 2026-11-17: an exception from closing the frontend skipped the screens, sound,
        // animations and the save, so the desk stayed half in couch mode.
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        W.Frontend.CloseThrows = true;

        session.Leave(closeFrontend: true);

        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(1, W.Desktop.MinAnimate);
        Assert.False(State.Couch);
        Assert.Contains(W.LogLines(), l => l.Contains("leave: frontend: Win32Exception"));
    }

    [Fact]
    public void Entering_after_an_entry_left_halfway_undoes_it_first()
    {
        // Bug hunt 2026-11-17: Enter cleared the old steps and saved the animation value again
        // from the half-switched desk (0), so leaving later kept window animations off.
        HaveTvSnapshotFromThisBoot();
        var s = State;
        s.Entering = true;
        s.EnterSteps = [EnterStep.Animations];
        s.SavedMinAnimate = 1;
        W.State.Save(s);
        W.Desktop.MinAnimate = 0; // the dead entry had switched them off

        var session = W.Session();
        session.Enter();
        Assert.Equal(1, State.SavedMinAnimate);
        session.Leave(true);

        Assert.Equal(1, W.Desktop.MinAnimate);
    }

    [Fact]
    public void A_failed_window_capture_never_restores_an_earlier_sessions_positions()
    {
        // Bug hunt 2026-11-17: windows.txt from an earlier session stayed on disk, so a capture
        // that failed this time left Leave moving windows to where they stood back then.
        HaveTvSnapshotFromThisBoot();
        W.Files.Files[W.Paths.Windows] = "111|1|0|0|10|10";
        W.Desktop.SaveWindowsThrows = true;
        var session = W.Session();

        session.Enter();
        session.Leave(true);

        Assert.Empty(W.Desktop.RestoredWindows);
    }

    [Fact]
    public void Animations_that_were_already_off_stay_off()
    {
        W.Desktop.MinAnimate = 0;
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(true);
        Assert.Equal(0, W.Desktop.MinAnimate);
    }

    [Fact]
    public void Hdr_refresh_is_a_setting_that_can_be_switched_off()
    {
        W.Settings = TestPc.After(new CouchSettings { RefreshHdrOnReturn = false });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(true);
        Assert.Empty(W.Hdr.Refreshes);
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("hdr:"));
    }

    [Fact]
    public void The_tv_sound_device_appearing_late_is_waited_for()
    {
        HaveTvSnapshotFromThisBoot();
        // The TV only becomes a display (and gets its sound device) a few seconds in.
        W.Displays.FailRestoresFirst = 2;
        W.Session().Enter();
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Assert.Contains("display: one-step switch to the TV -> result 0 after 3 tries (0 = ok)", W.LogLines());
    }

    [Fact]
    public void A_missing_tv_sound_device_is_logged_and_does_not_stop_the_session()
    {
        W.Settings = TestPc.After(new CouchSettings { CouchAudioDevice = "LG TV" });
        HaveTvSnapshotFromThisBoot();
        Assert.True(W.Session().Enter());
        Assert.Contains(W.LogLines(), l => l.StartsWith("audio: no playback device matching 'LG TV'"));
        Assert.True(State.Couch);
    }

    [Fact]
    public void A_sound_device_that_is_gone_on_return_is_logged_like_the_prototype()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        var s = State;
        s.SavedAudioId = "{0.0.0.00000000}.{gone}";
        W.State.Save(s);
        session.Leave(true);
        Assert.Contains("audio error: No enabled AudioDevice found with that ID", W.LogLines());
        Assert.False(State.Couch);
    }

    // ---- entering ----

    [Fact]
    public void Entering_twice_does_nothing_the_second_time_but_opens_the_frontend_if_closed()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        Assert.True(session.Enter());
        int restores = W.Displays.Restored.Count;
        W.Frontend.Open = false;

        Assert.False(session.Enter());
        Assert.Equal(restores, W.Displays.Restored.Count);
        Assert.Equal(2, W.Frontend.Starts);
    }

    [Fact]
    public void Entering_while_the_frontend_is_open_says_so()
    {
        HaveTvSnapshotFromThisBoot();
        W.Frontend.Open = true;
        W.Session().Enter();
        Assert.Contains("couch frontend already open", W.LogLines()); // Frontend = couch is the default
        Assert.Equal(0, W.Frontend.Starts);
    }

    [Fact]
    public void The_loading_screen_covers_the_switch_and_comes_off_when_the_frontend_is_up()
    {
        HaveTvSnapshotFromThisBoot();
        W.Session().Enter();
        var hw = W.Hardware();
        int show = hw.IndexOf("curtain show STARTING");
        int restore = hw.IndexOf("restore tv");
        int start = hw.IndexOf("frontend start");
        int hide = hw.IndexOf("curtain hide");
        Assert.True(show >= 0 && show < restore && restore < start && start < hide, string.Join("\n", hw));
        Assert.Contains("curtain audio changed", hw);
    }

    [Fact]
    public void No_loading_screen_when_it_is_switched_off()
    {
        W.Settings = TestPc.After(new CouchSettings { ShowSplash = false });
        HaveTvSnapshotFromThisBoot();
        W.Session().Enter();
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("curtain show"));
    }

    [Fact]
    public void Tv_control_off_sends_nothing_to_the_tv()
    {
        W.Settings = TestPc.After(new CouchSettings { TvControl = false });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(true);
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("tv"));
    }

    [Theory]
    [InlineData("home", "tv home")]
    [InlineData("sleep", "tv sleep")]
    [InlineData("none", null)]
    public void Tv_on_exit_does_what_the_setting_says(string onExit, string? expected)
    {
        W.Settings = TestPc.After(new CouchSettings { TvOnExit = onExit });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(true);
        var tvCalls = W.Hardware().Where(h => h.StartsWith("tv") && h != "tv wake").ToList();
        if (expected is null) Assert.Empty(tvCalls); else Assert.Equal([expected], tvCalls);
    }

    [Fact]
    public void Leaving_when_not_in_couch_mode_does_nothing_but_tidy_the_loading_screen()
    {
        Assert.False(W.Session().Leave(true));
        Assert.Equal(["curtain end"], W.Hardware());
    }

    [Fact]
    public void Leave_by_frontend_closing_does_not_close_it_again()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: false);
        Assert.Equal(0, W.Frontend.Closes);
    }

    // ---- the lock ----

    [Fact]
    public void The_lock_prevents_a_double_entry_from_two_callers_at_once()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        using var firstInside = new ManualResetEventSlim();
        using var letFirstFinish = new ManualResetEventSlim();
        int shows = 0;
        W.Curtain.OnShow = _ =>
        {
            if (Interlocked.Increment(ref shows) == 1)
            {
                firstInside.Set();
                letFirstFinish.Wait(TimeSpan.FromSeconds(10));
            }
        };

        bool firstEntered = false, secondEntered = true;
        var first = new Thread(() => firstEntered = session.Enter());
        first.Start();
        Assert.True(firstInside.Wait(TimeSpan.FromSeconds(10)));

        var second = new Thread(() => secondEntered = session.Enter());
        second.Start();
        // The second caller is held at the lock while the first is mid-switch.
        Assert.False(second.Join(TimeSpan.FromMilliseconds(300)));

        letFirstFinish.Set();
        Assert.True(first.Join(TimeSpan.FromSeconds(10)));
        Assert.True(second.Join(TimeSpan.FromSeconds(10)));

        Assert.True(firstEntered);
        Assert.False(secondEntered);
        Assert.Single(W.Displays.Restored, r => r == "tv");
        Assert.Single(W.Hardware(), h => h == "tv wake");
    }

    [Fact]
    public void A_lock_that_is_never_released_is_waited_for_then_ignored_as_in_the_prototype()
    {
        var stuck = new InProcessSessionLock(W.Log);
        _ = stuck.Acquire(TimeSpan.Zero);          // held by someone that died
        using var again = stuck.Acquire(TimeSpan.FromMilliseconds(10));
        Assert.Contains(W.LogLines(), l => l.StartsWith("lock: still held"));
    }

    // ---- state.json ----

    [Fact]
    public void State_file_from_the_prototype_reads_field_for_field()
    {
        // %LOCALAPPDATA%\CouchMode\state.json on 2026-11-15 (couch mode active).
        W.Files.Files[W.Paths.State] = """
            {
                "Couch":  true,
                "SavedTopology":  0,
                "SavedAudioId":  "{0.0.0.00000000}.{6dfe37c9-e066-4b07-a927-cb03516ea721}",
                "RunId":  "968cea6f-00d9-431e-a58d-0880ff01e5b2",
                "LastRunTicks":  639303597075438170,
                "SavedMinAnimate":  0,
                "CouchSinceTicks":  639303597107803656
            }
            """;
        var s = State;
        Assert.True(s.Couch);
        Assert.Equal(FakeAudio.DeskSpeakers, s.SavedAudioId);
        Assert.Equal(0, s.SavedMinAnimate);
        Assert.Equal(639303597107803656, s.CouchSinceTicks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("""{ "Couch": "yes", "SavedMinAnimate": 1 }""")]
    public void A_bad_state_file_means_a_fresh_state(string json)
    {
        W.Files.Files[W.Paths.State] = json;
        var s = State;
        Assert.False(s.Couch);
        if (json.Contains("SavedMinAnimate")) Assert.Equal(1, s.SavedMinAnimate); // good fields still count
        else Assert.Equal(-1, s.SavedMinAnimate);
    }

    // ---- dry run ----

    [Fact]
    public void A_dry_run_changes_nothing_and_says_what_it_would_have_done()
    {
        HaveTvSnapshotFromThisBoot();
        var dry = DryRun.Wrap(W.Ports, W.Log);
        var session = W.Session(dry);

        session.Enter();
        session.Leave(true);

        // Only reads reached the fake hardware.
        Assert.All(W.Hardware(), h => Assert.StartsWith("snapshot", h));
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(1, W.Desktop.MinAnimate);
        Assert.Equal(0, W.Frontend.Starts);
        var log = W.LogLines();
        Assert.Contains(log, l => l.StartsWith("dry-run: would wake the TV"));
        Assert.Contains(log, l => l.StartsWith("dry-run: would apply a captured screen arrangement"));
        Assert.Contains(log, l => l.StartsWith("dry-run: would start the frontend"));
        Assert.Contains(log, l => l.StartsWith("dry-run: would switch HDR off"));
    }

    [Fact]
    public void A_window_that_shrinks_after_it_was_put_back_is_put_back_again_like_2026_11_19()
    {
        // Claude's window restore rect went 10,0,1090,675 -> 5,0,365,225 (a third: the TV's 300 %),
        // and Spotify came back minimized, a moment after Maru had put them back.
        HaveTvSnapshotFromThisBoot();
        W.Desktop.Windows = ["101|3|10|0|1090|675", "202|1|0|305|816|944", "303|1|5|5|100|100"];
        var session = W.Session();
        session.Enter();
        W.Desktop.Windows = ["101|3|5|0|365|225", "202|2|0|204|272|417", "303|1|5|5|100|100"];
        session.Leave(true);

        Assert.Equal(2, W.Desktop.RestoredWindows.Count);
        Assert.Equal(["101|3|10|0|1090|675", "202|1|0|305|816|944"], W.Desktop.RestoredWindows[1]);
        Assert.Contains(W.LogLines(), l => l.StartsWith("windows: 2 moved again within 3 s", StringComparison.Ordinal));
    }

    [Fact]
    public void A_window_that_stays_moved_after_the_recheck_is_named_in_the_log()
    {
        // December's logs said "1 still not as saved" and nothing more, so the window could not be traced.
        HaveTvSnapshotFromThisBoot();
        W.Desktop.Windows = ["101|3|10|0|1090|675", "303|1|5|5|100|100"];
        var session = W.Session();
        session.Enter();
        W.Desktop.Windows = ["101|3|5|0|365|225", "303|1|5|5|100|100"]; // it will not move back
        session.Leave(true);

        Assert.Contains("windows: still not as saved: saved 101|3|10|0|1090|675, now 101|3|5|0|365|225", W.LogLines());
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("saved 303|", StringComparison.Ordinal));
    }
}
