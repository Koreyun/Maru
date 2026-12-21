using Couch.Core.Design;
using Couch.Core.Displays;
using Couch.Core.Idle;
using Couch.Core.Input;
using Couch.Core.Power;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Shell.Host;
using Couch.Shell.Pages.Home;
using Couch.Tests.Fakes;
using Couch.Tests.Shell.Ui;
using Couch.Tests.Tv;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;

namespace Couch.Tests.Session;

/// <summary>Round 3 of the bug hunt (2026-12-17): the sleep timer, the TV, the desk's screens and the small things around them.</summary>
public sealed class HuntRoundThreeTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 22, 0, 0, DateTimeKind.Utc);
    private readonly List<string> _log = [];

    // ---- the sleep timer ----

    private static PlayingNow Part(int n, TimeSpan left) => new($@"D:\Films\Heat pt{n}.mkv", $"Heat: Part {n} of 2", left) { Film = "film:7", MoreParts = n == 1 };

    [Fact]
    public void The_end_of_a_film_in_two_files_is_the_end_of_the_second()
    {
        var timer = new SleepTimer(ListSink.Logger(_log));
        timer.StartAtEnd(Part(1, TimeSpan.FromMinutes(40)));
        var last = timer.Tick(T0, Part(1, TimeSpan.FromSeconds(2)));
        Assert.Null(last.Note); // no countdown half way through
        Assert.False(timer.Tick(T0, Part(2, TimeSpan.FromMinutes(80))).Fire);
        Assert.True(timer.Running);
        Assert.NotNull(timer.Tick(T0, Part(2, TimeSpan.FromSeconds(2))).Note);
        Assert.True(timer.Tick(T0, null).Fire);
    }

    [Fact]
    public void Closing_the_first_part_near_its_end_is_stopping_the_film()
    {
        var timer = new SleepTimer(ListSink.Logger(_log));
        timer.StartAtEnd(Part(1, TimeSpan.FromMinutes(2)));
        var tick = timer.Tick(T0, null);
        Assert.False(tick.Fire);
        Assert.NotNull(tick.Cancelled);
    }

    [Fact]
    public void A_film_that_breaks_off_still_turns_everything_off_unless_it_plays_again()
    {
        var film = new PlayingNow("a.mkv", "Dune", TimeSpan.FromMinutes(40));
        var timer = new SleepTimer(ListSink.Logger(_log));
        Assert.False(timer.FilmFailed(T0)); // off
        timer.StartAtEnd(film);
        Assert.True(timer.FilmFailed(T0));
        Assert.False(timer.FilmFailed(T0)); // once
        Assert.NotNull(timer.Tick(T0.AddMinutes(9.5), null).Note);
        Assert.True(timer.Tick(T0.AddMinutes(SleepTimer.AfterFailureMinutes), null).Fire);

        timer.StartAtEnd(film);
        Assert.True(timer.FilmFailed(T0));
        timer.Tick(T0.AddMinutes(1), film);
        Assert.True(timer.AtEndOfPlaying);
        Assert.False(timer.Tick(T0.AddMinutes(11), film with { Left = TimeSpan.FromMinutes(30) }).Fire);
    }

    [Fact]
    public void A_timer_that_ran_out_while_the_pc_slept_turns_nothing_off() => Headless.Run(() =>
    {
        using var ui = new ShellUi();
        var now = T0;
        var power = new ShellPower(ui.Frame, ui.SendToAgent, () => true, Serilog.Core.Logger.None, () => now);
        power.Timer.StartMinutes(90, now);
        power.Tick();
        now = now.AddHours(10);
        power.Tick();
        Headless.Settle();
        Assert.False(power.Timer.Running);
        Assert.Empty(ui.Sent.OfType<Couch.Core.Ipc.PowerRequest>());
    });

    // ---- sound, presses, shortcuts ----

    [Fact]
    public void A_sound_device_that_has_worked_is_tried_again_and_one_that_never_has_is_given_up()
    {
        static TimeSpan At(double s) => TimeSpan.FromSeconds(s);
        var rule = new OutputOpenRule();
        rule.Opened();
        Assert.False(rule.Failed(At(10))); // a film holds it
        Assert.False(rule.MayOpen(At(11)));
        Assert.True(rule.MayOpen(At(13)));
        Assert.False(rule.Failed(At(13)));
        Assert.True(rule.MayOpen(At(9000)));

        var dead = new OutputOpenRule();
        Assert.True(dead.MayOpen(At(0)));
        Assert.True(dead.Failed(At(0)));
        Assert.False(dead.MayOpen(At(9000)));
    }

    [Fact]
    public void A_clock_put_back_after_the_screensaver_does_not_swallow_every_press()
    {
        var s = new ArtModeState(new ArtModeOptions(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10), 0.4, null), T0);
        Assert.Equal(ArtChange.Started, s.Tick(T0.AddMinutes(10), ArtModeWhere.OnAPage).Change);
        Assert.Equal(PressOutcome.Swallow, s.Press(T0.AddMinutes(11)));
        Assert.Equal(PressOutcome.Pass, s.Press(T0.AddMinutes(-60)));
    }

    [Fact]
    public void Ctrl_and_Pause_is_the_key_Windows_calls_Break()
    {
        Assert.Equal((0x03, "Ctrl+Alt+Pause"), (Hotkey.Parse("Ctrl+Alt+Pause").Hotkey!.Key, Hotkey.Parse("Ctrl+Alt+Pause").Hotkey!.ToString()));
        Assert.Equal(0x13, Hotkey.Parse("Win+Alt+Pause").Hotkey!.Key);
    }

    [Fact]
    public void A_library_timer_that_rings_early_is_set_again() => Headless.Run(() =>
    {
        // A clock at half speed: every ring comes early, as one a moment early does.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var keeper = new LibraryKeeper(new Couch.Core.Browse.RefreshTimings { Backstop = TimeSpan.FromMilliseconds(400) }, null, () => null, () => false,
            _ => { }, Serilog.Core.Logger.None, null, () => watch.Elapsed / 2);
        int looks = 0;
        keeper.Auto.Looked += (_, _) => looks++;
        keeper.Auto.CameForward("test");
        // A loop of its own, so real timers ring.
        var frame = new Avalonia.Threading.DispatcherFrame();
        var limit = DateTime.UtcNow.AddSeconds(15);
        _ = Task.Run(async () =>
        {
            while (Volatile.Read(ref looks) < 3 && DateTime.UtcNow < limit) await Task.Delay(20);
            frame.Continue = false;
        });
        Avalonia.Threading.Dispatcher.UIThread.PushFrame(frame);
        Assert.True(looks >= 3, $"{looks} look(s)");
    });

    // ---- the TV ----

    [Fact]
    public void A_home_screen_command_waits_for_the_wake_before_it_and_a_volume_press_does_not()
    {
        var adb = new AndroidTvTests.FakeAdb();
        var waking = new TaskCompletionSource();
        adb.Busy.Enqueue(waking.Task);
        var exe = new AdbExeTransport(adb, TimeSpan.Zero);
        exe.ShellInBackground("tv", "wake");
        exe.ShellInBackground("tv", "home");
        exe.ShellNow("tv", "volume");
        Assert.Equal(["wake", "volume"], adb.Background.Select(b => b[1][^1]));
        Assert.False(exe.WaitIdle(TimeSpan.FromMilliseconds(20)));
        waking.SetResult();
        Assert.True(exe.WaitIdle(TimeSpan.FromSeconds(10)));
        Assert.Equal(["wake", "volume", "home"], adb.Background.Select(b => b[1][^1]));
    }

    [Fact]
    public void A_TV_that_stays_a_screen_gets_its_own_rate_back_after_couch_mode()
    {
        var own = new DisplayMode(3840, 2160, RefreshRate.Whole(100));
        var w = new FakeWorld(TestPc.After(new CouchSettings { MatchRefreshRate = true, CouchDisplay = "none" }));
        w.Modes.Tv.Current = own;
        w.Modes.Tv.Modes.AddRange(FakeDisplayModes.Modes(3840, 2160, 100, 119, 120));
        var rate = new RefreshRateSwitcher(() => w.Settings, () => w.Modes, () => true, w.Files, () => w.Paths.RefreshRate, w.Log);
        Assert.True(rate.UseFilmFriendlyRate());
        rate.LeaveFilmFriendlyRate();
        Assert.Equal(own, w.Modes.Tv.Current);

        // Off again with the desk back: nothing is done to it, then or later.
        Assert.True(rate.UseFilmFriendlyRate());
        int before = w.Modes.Changes.Count();
        w.Modes.Tv.InUse = false;
        rate.LeaveFilmFriendlyRate();
        w.Modes.Tv.InUse = true;
        rate.LeaveFilmFriendlyRate();
        Assert.Equal(before, w.Modes.Changes.Count());
    }

    // ---- the desk's screens ----

    private static DisplayPath Screen(int index, uint target, string id, string path, bool active, int hz, bool? ntsc) =>
        new(index, 1, (uint)index, target, active, true, id, path, $@"\\.\DISPLAY{index + 1}", 0, 0, active ? 1920 : 0, active ? 1080 : 0, hz) { Ntsc = ntsc };

    [Fact]
    public void A_desk_screen_at_59_94_comes_back_at_59_94_not_60()
    {
        Assert.True(DisplayRate.IsNtsc(60000, 1001));
        Assert.True(DisplayRate.IsNtsc(119880, 1000));
        Assert.False(DisplayRate.IsNtsc(59951, 1000)); // many desk monitors' "60"
        Assert.False(DisplayRate.IsNtsc(239970, 1000));
        Assert.False(DisplayRate.IsNtsc(60, 1));
        Assert.Equal((60000u, 1001u), DisplayRate.Fraction(60, true));
        Assert.Equal((60u, 1u), DisplayRate.Fraction(60, null));

        var saved = MonitorLayoutFile.Parse(MonitorLayoutFile.Format(DisplayStepPlanner.Save([Screen(0, 1, "AAA1111", "a", true, 60, true)])));
        Assert.True(Assert.Single(saved).Ntsc);
        Assert.True(Assert.Single(DisplayStepPlanner.Load([Screen(0, 1, "AAA1111", "a", false, 0, null)], saved).Paths!).Place!.Ntsc);
        // On at 60: not "already as saved". A layout from before the rate was kept still is.
        Assert.NotNull(DisplayStepPlanner.Load([Screen(0, 1, "AAA1111", "a", true, 60, false)], saved).Paths);
        Assert.Null(DisplayStepPlanner.Load([Screen(0, 1, "AAA1111", "a", true, 60, true)], [saved[0] with { Ntsc = null }]).Paths);
    }

    [Fact]
    public void A_saved_screen_moved_to_another_plug_is_found_by_its_id()
    {
        var saved = DisplayStepPlanner.Save([Screen(0, 1, "TVV0001", @"\\?\DISPLAY#TVV0001#UID12", true, 60, false)]);
        DisplayPath[] now = [Screen(0, 2, "LGG0001", @"\\?\DISPLAY#LGG0001#UID1", true, 60, false), Screen(1, 9, "TVV0001", @"\\?\DISPLAY#TVV0001#UID99", false, 0, null)];
        var plan = DisplayStepPlanner.Load(now, saved);
        Assert.Equal(1, Assert.Single(plan.Paths!).Index);
        Assert.Contains("another plug", plan.Note);
    }

    // ---- what is said and sent ----

    [Fact]
    public void Send_logs_hides_a_paired_LG_TVs_address_and_network_card()
    {
        var redact = new Redactor("", null, null, [("192.168.1.60", "A1:B2:C3:D4:E5:F6")]);
        Assert.Equal("waking the TV at <tv-address>; Wake-on-LAN to <tv-mac> (<tv-mac>, <tv-mac>); 192.168.1.6 stays",
            redact.Text("waking the TV at 192.168.1.60; Wake-on-LAN to a1:b2:c3:d4:e5:f6 (A1-B2-C3-D4-E5-F6, a1b2c3d4e5f6); 192.168.1.6 stays"));
    }

    [Fact]
    public void The_privacy_text_names_Spotify()
    {
        Assert.Contains(PrivacyStatement.Lines, l => l.Contains("Spotify"));
        Assert.Contains(PrivacyStatement.AlsoOnline(TestPc.Settings), l => l.StartsWith("Spotify: only after you sign in."));
    }
}
