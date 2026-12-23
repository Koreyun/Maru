namespace Couch.Tests.Session;

/// <summary>
/// Whole sessions from the prototype's own log ("big screen gaming (og)\logs\couchmode.log"),
/// replayed against the ported rules. The expected lines are copied from that log with the
/// timestamps and process IDs taken off; the port must write the same lines in the same order.
/// </summary>
public class RealLogSequenceTests : SessionTestBase
{
    // The prototype had no quiet couch (notifications, update hours, taskbar flashes): replayed without it.
    public RealLogSequenceTests() => W.Settings = TestPc.After(new Couch.Core.Settings.CouchSettings
    {
        DoNotDisturbInCouchMode = false,
        HoldUpdateRestartsInCouchMode = false,
        StopTaskbarFlashesInCouchMode = false,
        AutoHdrInCouchMode = false, // nor Auto HDR turned on (2026-12-13)
        // Nor the second look at the windows (WindowRecheckSeconds, 2026-11-19).
        WindowRecheckSeconds = 0,
        CouchChord = false, // nor View + Menu to start couch mode (2026-12-22)
    }, asWritten: nameof(Couch.Core.Settings.CouchSettings.AutoHdrInCouchMode));

    private void FiveDeskWindows() =>
        W.Desktop.Windows = ["1|1|0|0|100|100", "2|1|0|0|100|100", "3|1|0|0|100|100", "4|1|0|0|100|100", "5|1|0|0|100|100"];

    [Fact]
    public void Controller_on_at_an_idle_desk_enters_couch_like_2026_11_14_22_57_50()
    {
        HaveTvSnapshotFromThisBoot();
        FiveDeskWindows();
        var session = W.Session();
        var watcher = Watcher(session);

        // Desk idle 171 s, then the controller is switched on.
        W.Idle.Seconds = 171;
        watcher.Step();
        W.Controller.TurnOn();
        W.Idle.Seconds = 0; // picking it up wakes nothing on the desk, but be strict anyway
        watcher.Step();

        Assert.Equal(
        [
            "watch: controller on, desk idle 171 s -> couch",
            "tv: wake + HDMI 3",
            // Added 2026-12-08: which desk devices were saved (the prototype logged nothing here).
            "audio: desk sound remembered: Speakers (Realtek(R) Audio); communications: Speakers (Realtek(R) Audio)",
            "windows: remembered 5 window positions",
            "icons: none on the desktop", // added 2026-12-22 (RestoreIconsAndPointer)
            "display state (before couch): screens=2 trusted=True in use: " + DeskLine,
            "display: desk arrangement captured (408 bytes)",
            "display: one-step switch to the TV -> result 0 after 1 tries (0 = ok)",
            "display state (couch): screens=1 trusted=True in use: " + TvLine,
            "started the Maru shell",
            "audio -> HISENSE (NVIDIA High Definition Audio)",
        ], LogFrom("watch: controller on").Where(l => !l.StartsWith("couch: timings:"))); // a line Maru adds, the prototype had none
        Assert.True(State.Couch);
    }

    [Fact]
    public void Closing_the_frontend_returns_to_the_desk_like_2026_11_15_01_12_22()
    {
        HaveTvSnapshotFromThisBoot();
        FiveDeskWindows();
        var session = W.Session();
        var watcher = Watcher(session);
        W.Idle.Seconds = 171;
        watcher.Step();
        W.Controller.TurnOn();
        watcher.Step();
        Assert.True(State.Couch);

        // Hours of play; then the frontend is closed from its menu.
        W.Clock.Advance(TimeSpan.FromHours(2));
        watcher.Step();
        W.Frontend.Open = false;
        watcher.Step();                       // first miss: could be a blip
        Assert.True(State.Couch);
        watcher.Step();                       // second miss: closed

        Assert.Equal(
        [
            "watch: frontend closed -> desk",
            "tv: home screen",
            "display state (before desk): screens=1 trusted=True in use: " + TvLine,
            "display: restoring captured desk arrangement -> result 0 (0 = ok)",
            "display state (desk): screens=2 trusted=True in use: " + DeskLine,
            "leave: screens: nudged the mouse so every desk screen wakes with its signal back", // added 2026-11-20 (the AOC stayed dark)
            "hdr: refreshed -> screen 37120 off=0; screen 37120 on=0 now on  (0 = ok)",
            "windows: put 5 windows back where they were",
            "audio: restored previous device",
            // The one intended difference from the prototype (live test, 2026-11-15): the
            // communications device is put back explicitly instead of left to Windows.
            "audio: restored previous communications device",
        ], LogFrom("watch: frontend closed"));
        Assert.False(State.Couch);
    }

    [Fact]
    public void Manual_couch_then_both_watchers_see_the_frontend_close_and_only_one_leaves_like_2026_11_14_17_11()
    {
        // 15:15:58 "manual: couch" ran its own frontend watcher, while the background watcher
        // (pid 36160) was also running. At 17:11:03 the background watcher left; at 17:11:13
        // the manual run's watcher logged "frontend closed -> desk" and found nothing to do.
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        var background = Watcher(session);
        W.Idle.Seconds = 5;
        background.Step();

        string run = session.StartRun();
        session.Enter();

        // While the manual run's watcher waits, the background watcher keeps polling too.
        var t0 = W.Clock.UtcNow;
        bool inStep = false;
        W.Clock.OnSleep = now =>
        {
            if (inStep) return;
            if (now - t0 > TimeSpan.FromSeconds(30)) W.Frontend.Open = false;
            inStep = true;
            try { background.Step(); } finally { inStep = false; }
        };
        new Couch.Core.Session.FrontendWatcher(W.Settings, W.Ports, session, W.Log).Run(run);
        W.Clock.OnSleep = null;

        Assert.False(State.Couch);
        var tail = LogFrom("watch: frontend closed -> desk");
        Assert.Contains("frontend closed -> desk", tail);
        Assert.True(tail.IndexOf("frontend closed -> desk") > tail.IndexOf("audio: restored previous device"));
        // The desk was put back once, not twice.
        Assert.Single(W.Hardware(), h => h == "restore desk");
        Assert.Single(W.Hardware(), h => h == "tv home");
    }

    [Fact]
    public void Keyboard_use_with_the_controller_off_leaves_like_2026_11_14_01_32_17()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        var watcher = Watcher(session);
        session.Enter();
        W.Frontend.Open = true;

        W.Clock.Advance(TimeSpan.FromSeconds(98));
        W.Controller.TurnOff();
        W.Idle.Seconds = 1;
        watcher.Step();

        Assert.Equal(
        [
            "watch: keyboard/mouse used, controller off -> desk",
            "tv: home screen",
            "asked the Maru shell to close",
            "display state (before desk): screens=1 trusted=True in use: " + TvLine,
        ], LogFrom("watch: keyboard/mouse").Take(4));
    }

    [Fact]
    public void Controller_on_while_the_desk_is_in_use_is_ignored_like_2026_11_14_14_20_31()
    {
        var watcher = Watcher(W.Session());
        W.Idle.Seconds = 0;
        watcher.Step();
        W.Controller.TurnOn();
        watcher.Step();

        Assert.Equal(["watch: controller on, desk in use (idle 0 s) - ignored"], LogFrom("watch: controller"));
        Assert.False(State.Couch);
        Assert.Empty(W.Hardware());
    }

    [Fact]
    public void A_controller_that_is_not_ours_is_ignored_like_2026_11_14_02_10_01()
    {
        var watcher = Watcher(W.Session());
        watcher.Step();
        W.Controller.Mask = 2;   // an XInput pad appeared ...
        W.Controller.Hid = false; // ... but not the Xbox pad with VID_045E&PID_0B13
        watcher.Step();

        Assert.Equal(["watch: a controller appeared but it is not the couch controller"], LogFrom("watch: a controller"));
        Assert.False(State.Couch);
    }

    [Fact]
    public void Watch_start_line_matches_the_prototype()
    {
        Watcher(W.Session());
        Assert.Equal("watch: started, desk counts as idle after 20 s without keyboard/mouse", W.LogLines()[0]);
    }
}
