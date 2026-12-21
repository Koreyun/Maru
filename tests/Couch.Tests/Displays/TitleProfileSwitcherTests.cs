using Couch.Core.Displays;
using Couch.Core.Profiles;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Recovery;
using Couch.Tests.Session;

namespace Couch.Tests.Displays;

/// <summary>
/// Item 10: a title's own picture and sound, applied before it starts and put back on every way
/// out (the title ending, leaving couch mode, a rollback, the recovery after a crash), in order:
/// mode, HDR, sound on the way in; sound, HDR, mode on the way back. Never a desk screen; nothing
/// at the desk or with the setting off; a dry run only logs.
/// </summary>
public class TitleProfileSwitcherTests : SessionTestBase
{
    private static readonly DisplayMode Tv4k60 = new(3840, 2160, RefreshRate.Whole(60));
    private static readonly DisplayMode Tv1080p120 = new(1920, 1080, RefreshRate.Whole(120));
    private static readonly DisplayMode Tv4k24 = new(3840, 2160, RefreshRate.Whole(24));

    private static readonly TitleProfile Full = new()
    {
        Width = 1920, Height = 1080, Rate = "120", Hdr = true,
        AudioDeviceId = FakeAudio.Headset, AudioDeviceName = "Headset (USB Audio)",
    };

    private readonly FakeTvPicture P;
    private bool _couch = true;

    public TitleProfileSwitcherTests()
    {
        P = new FakeTvPicture(W);
        W.Displays.Arrangement = "tv"; // couch mode: the TV is the screen, its sound device is there
        W.Audio.Default = FakeAudio.Hisense;
    }

    private string Marker => W.Paths.TitleProfile;

    private TitleProfileSwitcher Switcher(ITvPicture? picture = null) =>
        new(() => W.Settings, () => picture ?? P, () => W.Audio, () => _couch, W.Files, () => Marker, W.Log, () => W.Clock.UtcNow);

    private SessionPorts Ports => W.Ports with { TvPicture = P };

    // ---- applying ----

    [Fact]
    public void A_profile_changes_the_TV_mode_then_HDR_then_the_sound_after_saving_how_they_were()
    {
        var r = Switcher().Apply("game:steam:1", "Forza Horizon 5", Full);

        Assert.True(r.Changed);
        Assert.True(r.ModeChanged);
        Assert.Equal(Tv1080p120, P.Tv.Current);
        Assert.True(P.Tv.Hdr.On);
        Assert.Equal(FakeAudio.Headset, W.Audio.Default);
        Assert.Equal(["picture mode HEC002F 1920x1080 @ 120 Hz", "picture hdr HEC002F on", "audio default " + FakeAudio.Headset], W.Hardware());
        var m = TitleProfileMarker.Read(W.Files, Marker)!;
        Assert.Equal("HEC002F", m.Monitor);
        Assert.Equal(Tv4k60, m.Previous);
        Assert.False(m.HdrWasOn);
        Assert.Equal(FakeAudio.Hisense, m.AudioId);
        Assert.True(m.ModeChanged && m.HdrChanged && m.AudioChanged);
    }

    [Fact]
    public void Each_change_logs_the_state_before_the_action_and_the_state_after()
    {
        Switcher().Apply("game:steam:1", "Forza Horizon 5", Full);
        var log = LogFrom("title profile: Forza Horizon 5 (game:steam:1)");
        Assert.Contains("TV HEC002F at 3840x2160 @ 60 Hz, HDR off; mode: 3840x2160 @ 60 Hz -> 1920x1080 @ 120 Hz; HDR: HDR off -> on", log[0]);
        Assert.Equal("title profile: before: TV HEC002F at 3840x2160 @ 60 Hz; switching to 1920x1080 @ 120 Hz for Forza Horizon 5", log[1]);
        Assert.Equal("title profile: after: TV HEC002F at 1920x1080 @ 120 Hz (code 0, 0 = ok)", log[2]);
        Assert.Equal("title profile: before: TV HEC002F HDR off; switching HDR on for Forza Horizon 5", log[3]);
        Assert.Equal("title profile: after: TV HEC002F HDR on (code 0, 0 = ok)", log[4]);
        Assert.StartsWith("title profile: before: sound on " + FakeAudio.Hisense, log[5]);
        Assert.Equal("title profile: after: sound on " + FakeAudio.Headset, log[6]);
    }

    [Fact]
    public void A_resolution_alone_keeps_the_TV_rate_and_a_rate_alone_keeps_its_size()
    {
        Switcher().Apply("game:a", "A", new TitleProfile { Width = 2560, Height = 1440 });
        Assert.Equal(new DisplayMode(2560, 1440, RefreshRate.Whole(60)), P.Tv.Current);
        Switcher().Restore("A ended");
        Switcher().Apply("film:1", "B", new TitleProfile { Rate = "24" });
        Assert.Equal(Tv4k24, P.Tv.Current);
    }

    [Fact]
    public void A_mode_the_TV_does_not_have_or_the_driver_refuses_is_left_alone()
    {
        var r = Switcher().Apply("game:a", "A", new TitleProfile { Width = 1280, Height = 720 });
        Assert.False(r.Changed);
        Assert.Empty(P.Changes);
        Assert.False(W.Files.FileExists(Marker));
        Assert.Contains(W.LogLines(), l => l.Contains("the TV has no 1280x720 mode"));

        P.TestResult = -2;
        Switcher().Apply("game:a", "A", new TitleProfile { Width = 1920, Height = 1080, Rate = "120" });
        Assert.Empty(P.Changes);
        Assert.Contains(W.LogLines(), l => l.Contains("would not accept 1920x1080 @ 120 Hz"));
    }

    [Fact]
    public void Nothing_happens_at_the_desk_or_with_the_setting_off_or_without_a_profile()
    {
        _couch = false;
        Assert.False(Switcher().Apply("game:a", "A", Full).Changed);
        _couch = true;
        W.Settings = TestPc.After(new CouchSettings { ApplyTitleProfiles = false });
        Assert.False(Switcher().Apply("game:a", "A", Full).Changed);
        W.Settings = TestPc.Settings;
        Assert.False(Switcher().Apply("game:a", "A", null).Changed);
        Assert.False(Switcher().Apply("game:a", "A", TitleProfile.Empty).Changed);
        Assert.Empty(P.Calls);
        Assert.Empty(W.Hardware());
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_desk_screen_is_never_touched_even_when_it_is_named_as_the_TV()
    {
        W.Settings = TestPc.After(new CouchSettings { TvMonitorId = "GSM5CE9" });
        Assert.False(Switcher().Apply("game:a", "A", Full).Changed);
        Assert.Empty(P.Calls);
        Assert.Contains(W.LogLines(), l => l.Contains("a desk screen is never changed"));
    }

    [Fact]
    public void A_marker_naming_a_desk_screen_is_removed_without_touching_it()
    {
        new TitleProfileMarker { Monitor = "GSM5CE9", Key = "game:a", Title = "A", Width = 2560, Height = 1440, Numerator = 60, Denominator = 1, ModeChanged = true, HdrChanged = true, HdrWasOn = false }
            .Write(W.Files, Marker);
        Assert.False(Switcher().Restore("leaving couch mode"));
        Assert.Empty(P.Changes);
        Assert.Equal(new DisplayMode(2560, 1440, RefreshRate.Whole(240)), P.Screens["GSM5CE9"].Current);
        Assert.True(P.Screens["GSM5CE9"].Hdr.On);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void Only_the_TV_is_changed_and_the_desk_screens_never_appear_in_any_call()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        s.Restore("A ended");
        Assert.All(P.Calls, c => Assert.Contains("HEC002F", c));
    }

    [Fact]
    public void A_sound_device_that_is_not_connected_is_found_by_name_or_left_alone()
    {
        var r = Switcher().Apply("game:a", "A", new TitleProfile { AudioDeviceId = "{gone}", AudioDeviceName = "Headset (USB Audio)" });
        Assert.True(r.Changed);
        Assert.Equal(FakeAudio.Headset, W.Audio.Default);
        Switcher().Restore("A ended");

        var r2 = Switcher().Apply("game:b", "B", new TitleProfile { AudioDeviceId = "{gone}", AudioDeviceName = "Receiver" });
        Assert.False(r2.Changed);
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
    }

    // ---- putting back ----

    [Fact]
    public void Ending_the_title_puts_back_the_sound_then_HDR_then_the_mode_and_removes_the_marker()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        W.Journal.Clear();

        Assert.True(s.Restore("A ended"));

        Assert.Equal(["audio default " + FakeAudio.Hisense, "picture hdr HEC002F off", "picture mode HEC002F 3840x2160 @ 60 Hz"], W.Hardware());
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.False(P.Tv.Hdr.On);
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void Restore_is_safe_on_every_way_out_any_number_of_times()
    {
        var s = Switcher();
        Assert.True(s.Restore("nothing applied"));
        s.Apply("game:a", "A", Full);
        Assert.True(s.Restore("A ended"));
        int calls = P.Calls.Count;
        Assert.True(s.Restore("leaving couch mode"));
        Assert.True(s.Restore("the shell started"));
        Assert.Equal(calls, P.Calls.Count);
    }

    [Fact]
    public void A_failed_restore_keeps_the_marker_so_the_next_way_out_tries_again()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        P.ModeResult = -1;
        Assert.False(s.Restore("A ended"));
        Assert.True(W.Files.FileExists(Marker));
        P.ModeResult = 0;
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void Restore_works_with_the_setting_off_and_at_the_desk()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        W.Settings = TestPc.After(new CouchSettings { ApplyTitleProfiles = false });
        _couch = false;
        Assert.True(s.Restore("the setting was switched off mid-game"));
        Assert.Equal(Tv4k60, P.Tv.Current);
    }

    [Fact]
    public void The_next_episode_of_the_same_show_keeps_the_state_from_before_the_first()
    {
        var s = Switcher();
        s.Apply("show:3", "Severance", new TitleProfile { Rate = "24", Hdr = true });
        s.Apply("show:3", "Severance", new TitleProfile { Rate = "24", Hdr = true });
        var m = TitleProfileMarker.Read(W.Files, Marker)!;
        Assert.Equal(Tv4k60, m.Previous);
        Assert.False(m.HdrWasOn);
        s.Restore("the player stopped");
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.False(P.Tv.Hdr.On);
    }

    [Fact]
    public void Another_title_puts_the_first_one_back_before_its_own_and_one_without_a_profile_too()
    {
        var s = Switcher();
        s.Apply("game:a", "A", new TitleProfile { Hdr = true });
        s.Apply("game:b", "B", new TitleProfile { Width = 1920, Height = 1080, Rate = "120" });
        Assert.False(P.Tv.Hdr.On); // A's HDR went back before B's mode
        Assert.Equal(Tv1080p120, P.Tv.Current);
        Assert.Equal("game:b", TitleProfileMarker.Read(W.Files, Marker)!.Key);

        s.Apply("game:c", "C", null);
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_TV_switched_off_meanwhile_needs_no_mode_put_back()
    {
        var s = Switcher();
        s.Apply("game:a", "A", new TitleProfile { Rate = "24" });
        P.Tv.InUse = false;
        Assert.True(s.Restore("A ended"));
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void HDR_that_Windows_remembers_for_the_TV_is_put_back_once_the_TV_is_in_use_again()
    {
        var s = Switcher();
        W.Audio.Default = FakeAudio.Hisense;
        s.Apply("game:a", "A", new TitleProfile { Rate = "24", Hdr = true, AudioDeviceId = FakeAudio.Headset });
        P.Tv.InUse = false;
        Assert.False(s.Restore("A ended"));
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        var left = TitleProfileMarker.Read(W.Files, Marker)!;
        Assert.True(left is { HdrChanged: true, AudioChanged: false, ModeChanged: false }); // only what is still to do

        P.Tv.InUse = true;
        W.Audio.Default = FakeAudio.Headset; // chosen since: not ours to change
        Assert.True(s.Restore("leaving couch mode"));
        Assert.False(P.Tv.Hdr.On);
        Assert.Equal(FakeAudio.Headset, W.Audio.Default);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_part_already_put_back_is_not_put_back_again_by_the_next_way_out()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        P.ModeResult = -1;
        Assert.False(s.Restore("A ended"));
        W.Audio.Default = FakeAudio.DeskSpeakers; // the desk's since
        P.ModeResult = 0;
        Assert.True(s.Restore("a film at the desk"));
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
    }

    [Fact]
    public void After_leaving_couch_mode_a_titles_sound_never_moves_the_desks_again()
    {
        W.Displays.Arrangement = "desk";
        W.Audio.Default = FakeAudio.DeskSpeakers;
        W.Settings = TestPc.After(new CouchSettings { CouchAudioDevice = "HISENSE" });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session(Ports);
        session.Enter();
        Switcher().Apply("game:a", "A", new TitleProfile { AudioDeviceId = FakeAudio.Headset });
        W.Audio.Absent.Add(FakeAudio.Hisense); // the TV switched off with its own remote
        session.Leave(closeFrontend: true);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);

        W.Audio.Absent.Clear();
        W.Displays.Arrangement = "desk+tv"; // on again, beside the desk
        Switcher().Restore("a film at the desk ended");
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
    }

    [Fact]
    public void A_marker_another_program_holds_is_kept_for_the_next_way_out()
    {
        var s = Switcher();
        s.Apply("game:a", "A", Full);
        W.Files.FailNextReads = 1;
        Assert.False(s.Restore("A ended"));
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);

        // Nor is a new title's change made over one not read: its own "before" would be the last title's.
        s.Apply("game:a", "A", Full);
        W.Files.FailNextReads = 1;
        Assert.False(s.Apply("game:b", "B", new TitleProfile { Rate = "24" }).Changed);
        Assert.True(s.Restore("leaving couch mode"));
        Assert.Equal(Tv4k60, P.Tv.Current);
    }

    // ---- leaving couch mode, rollback, crash ----

    [Fact]
    public void Leaving_couch_mode_puts_the_title_back_after_the_film_rate_and_before_the_desk_and_its_sound()
    {
        W.Displays.Arrangement = "desk";
        W.Audio.Default = FakeAudio.DeskSpeakers;
        W.Settings = TestPc.After(new CouchSettings { MatchRefreshRate = true, CouchAudioDevice = "HISENSE" });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session(Ports);
        session.Enter();
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Switcher().Apply("film:1", "Alien", new TitleProfile { Hdr = true, AudioDeviceId = FakeAudio.Headset });
        new RefreshRateSwitcher(() => W.Settings, () => W.Modes, () => true, W.Files, () => W.Paths.RefreshRate, W.Log).Match(23.976, "Alien");
        W.Journal.Clear();

        session.Leave(closeFrontend: true);

        var hw = W.Hardware();
        int rate = hw.IndexOf("modes restore HEC002F 3840x2160 @ 60 Hz");
        int sound = hw.IndexOf("audio default " + FakeAudio.Hisense);
        int hdr = hw.IndexOf("picture hdr HEC002F off");
        int desk = hw.IndexOf("restore desk");
        int deskSound = hw.IndexOf("audio default " + FakeAudio.DeskSpeakers);
        Assert.True(rate >= 0 && rate < sound && sound < hdr && hdr < desk && desk < deskSound, string.Join("\n", hw));
        Assert.False(W.Files.FileExists(Marker));
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
    }

    [Fact]
    public void Leaving_couch_mode_without_a_profile_touches_no_picture()
    {
        W.Displays.Arrangement = "desk";
        HaveTvSnapshotFromThisBoot();
        var session = W.Session(Ports);
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Empty(P.Changes);
    }

    [Fact]
    public void After_a_crash_the_recovery_plan_names_the_title_profile_and_the_restore_puts_it_back()
    {
        W.Displays.Arrangement = "desk";
        HaveTvSnapshotFromThisBoot();
        new CouchSession(W.Settings, Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        Switcher().Apply("game:a", "Forza Horizon 5", new TitleProfile { Width = 1920, Height = 1080, Rate = "120", Hdr = true });
        // The agent and the shell are killed here, the TV at 1080p 120 Hz with HDR on. A new agent starts:
        var check = RecoveryRule.Check(State, ownerAlive: false);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files).ToList();
        int title = plan.FindIndex(l => l.StartsWith("recovery: would restore the TV's picture and sound from before Forza Horizon 5"));
        int screens = plan.FindIndex(l => l.StartsWith("recovery: would restore the screens:"));
        Assert.True(title >= 0 && title < screens, string.Join("\n", plan));
        Assert.Contains("3840x2160 @ 60 Hz, HDR off on HEC002F (from title-profile.json)", plan[title]);

        var next = new CouchSession(W.Settings, Ports, W.Paths, W.State, W.Log) { ProcessId = 5000 };
        Assert.True(next.RecoverDesk(check));
        Assert.Equal(Tv4k60, P.Tv.Current);
        Assert.False(P.Tv.Hdr.On);
        Assert.False(W.Files.FileExists(Marker));
    }

    [Fact]
    public void A_crash_halfway_into_couch_mode_puts_a_leftover_profile_back_first()
    {
        W.Displays.Arrangement = "desk";
        Switcher().Apply("game:a", "A", new TitleProfile { Rate = "24" }); // left from an earlier session
        new RollbackScenario(W).KilledAfterTheDisplaysStep();
        var check = RecoveryRule.Check(State, ownerAlive: false);
        var plan = RecoveryRule.Plan(check, State, W.Settings, W.Paths, W.Files);
        Assert.StartsWith("recovery: would restore the TV's picture and sound from before A", plan[0]);

        Assert.True(W.Session(Ports).RecoverDesk(check));
        Assert.Equal(Tv4k60, P.Tv.Current);
    }

    [Fact]
    public void No_marker_means_no_title_line_in_the_plan()
    {
        W.Displays.Arrangement = "desk";
        HaveTvSnapshotFromThisBoot();
        new CouchSession(W.Settings, Ports, W.Paths, W.State, W.Log) { ProcessId = 4242 }.Enter();
        var plan = RecoveryRule.Plan(RecoveryRule.Check(State, false), State, W.Settings, W.Paths, W.Files);
        Assert.DoesNotContain(plan, l => l.Contains("own profile"));
    }

    // ---- dry run ----

    [Fact]
    public void A_dry_run_logs_what_it_would_do_and_changes_no_mode_or_HDR()
    {
        var dry = new DryRun.TvPicture(P, W.Log);
        var audio = new DryRun.Audio(W.Audio, W.Log);
        var s = new TitleProfileSwitcher(() => W.Settings, () => dry, () => audio, () => true, W.Files, () => Marker, W.Log);
        s.Apply("game:a", "A", Full);
        s.Restore("A ended");
        Assert.Empty(P.Changes);
        Assert.Empty(W.Hardware());
        Assert.Contains(W.LogLines(), l => l == "dry-run: would switch screen HEC002F to 1920x1080 @ 120 Hz");
        Assert.Contains(W.LogLines(), l => l == "dry-run: would switch HDR on on screen HEC002F");
    }

    [Fact]
    public void The_dry_run_session_ports_wrap_the_TV_picture()
    {
        var ports = DryRun.Wrap(Ports, W.Log);
        Assert.IsType<DryRun.TvPicture>(ports.TvPicture);
        ports.TvPicture.SetMode("HEC002F", Tv4k24);
        ports.TvPicture.SetHdr("HEC002F", true);
        Assert.Empty(P.Changes);
    }

    // ---- the rules ----

    [Fact]
    public void A_film_profile_with_a_size_or_rate_overrides_the_refresh_rate_match_and_one_with_only_HDR_or_sound_does_not()
    {
        Assert.True(TitleProfileRules.OverridesRefreshMatch(new TitleProfile { Rate = "24" }));
        Assert.True(TitleProfileRules.OverridesRefreshMatch(new TitleProfile { Width = 1920, Height = 1080 }));
        Assert.False(TitleProfileRules.OverridesRefreshMatch(new TitleProfile { Hdr = true }));
        Assert.False(TitleProfileRules.OverridesRefreshMatch(new TitleProfile { AudioDeviceId = "x" }));
        Assert.False(TitleProfileRules.OverridesRefreshMatch(null));
    }

    [Fact]
    public void The_sheet_lists_sizes_biggest_first_and_rates_lowest_first()
    {
        Assert.Equal([(3840, 2160), (2560, 1440), (1920, 1080)], TitleProfileRules.Sizes(P.Tv.Modes));
        Assert.Equal(["120", "60"], TitleProfileRules.Rates(P.Tv.Modes, 1920, 1080).Reverse().Select(r => r.Label));
        Assert.Equal("1920 x 1080, 120 Hz, HDR on, sound: Headset (USB Audio)", Full.Describe());
        Assert.Equal("as the TV is", TitleProfile.Empty.Describe());
    }

    [Fact]
    public void The_profile_survives_a_trip_through_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Full);
        Assert.DoesNotContain("IsEmpty", json);
        Assert.Equal(Full, System.Text.Json.JsonSerializer.Deserialize<TitleProfile>(json));
    }
}
