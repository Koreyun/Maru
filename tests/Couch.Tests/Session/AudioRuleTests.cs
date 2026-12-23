using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// Sound, from the live test on 2026-11-15: Windows moves every role, communications too, to
/// the TV the moment it becomes a display, and moves a lost role somewhere of its choosing when
/// the TV goes. The desk must come back exactly anyway.
/// </summary>
public class AudioRuleTests : SessionTestBase
{
    [Fact]
    public void The_communications_device_is_put_back_explicitly_not_left_to_windows()
    {
        HaveTvSnapshotFromThisBoot();
        W.Audio.Comms = FakeAudio.Headset;           // calls go to the headset at the desk
        W.Audio.WindowsFallback = FakeAudio.DeskSpeakers; // Windows would pick the speakers instead
        var session = W.Session();

        session.Enter();
        // By name, so a device that is gone at the end can be told (2026-12-01).
        Assert.Contains("audio: desk sound remembered: Speakers (Realtek(R) Audio); communications: Headset (USB Audio)", W.LogLines());
        Assert.Equal(FakeAudio.Hisense, W.Audio.Comms); // Windows moved it to the TV
        session.Leave(true);

        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(FakeAudio.Headset, W.Audio.Comms);
        Assert.Contains("audio: restored previous communications device", W.LogLines());
        Assert.Equal("", State.SavedCommsAudioId);
    }

    [Fact]
    public void Sound_that_cannot_be_read_on_entering_still_comes_back_to_the_last_desk_device()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        session.Leave(true);
        W.Audio.WindowsFallback = FakeAudio.Headset; // where Windows would leave it
        W.Audio.FailNextReads = 1;
        session.Enter();
        session.Leave(true);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
    }

    [Fact]
    public void State_another_program_holds_is_never_saved_back_as_at_the_desk()
    {
        W.State.Save(new CouchState { Couch = true, SavedAudioId = "desk" });
        W.Files.FailNextReads = 1;
        W.Session().StartRun();
        Assert.True(State is { Couch: true, SavedAudioId: "desk" });

        // A process that has read nothing yet: it has no older copy, so it leaves the file alone.
        var fresh = new CouchSession(W.Settings, W.Ports, W.Paths, new JsonStateStore(W.Files, W.Paths.State, W.Log), W.Log);
        W.Files.FailNextReads = 1;
        fresh.StartRun();
        Assert.True(State is { Couch: true, SavedAudioId: "desk" });
    }

    [Fact]
    public void A_session_started_with_the_tv_already_the_default_keeps_the_last_desk_device()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();                 // a normal session first: the desk devices are learnt
        session.Leave(true);
        Assert.Equal(FakeAudio.DeskSpeakers, State.LastDeskAudioId);

        // Later the TV is on as a display and its sound is the default when couch mode starts.
        W.Displays.Arrangement = "desk+tv";
        W.Audio.Default = FakeAudio.Hisense;
        W.Audio.Comms = FakeAudio.Hisense;
        session.Enter();

        Assert.Equal(FakeAudio.DeskSpeakers, State.SavedAudioId);
        Assert.Equal(FakeAudio.DeskSpeakers, State.SavedCommsAudioId);
        Assert.Contains("audio: the couch device is already the default device; will restore the last desk device instead", W.LogLines());

        session.Leave(true);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("audio error"));
    }

    [Fact]
    public void A_desk_monitor_of_the_tvs_make_is_not_taken_for_the_tv()
    {
        // The owner's log, 2026-12-19 to 12-23: CouchAudioDevice "LG", the desk's sound on "LG ULTRAGEAR+",
        // and every leave tried speakers unplugged long ago for 10 s.
        const string monitor = "{0.0.0.00000000}.{33333333-4444-5555-6666-777777777777}";
        W.Settings = TestPc.After(new CouchSettings { CouchAudioDevice = "NVIDIA" }); // in both names, as "LG" was
        HaveTvSnapshotFromThisBoot();
        W.Audio.More.Add(new(monitor, "LG ULTRAGEAR+ (NVIDIA High Definition Audio)"));
        W.Audio.Default = monitor;
        W.Audio.Comms = FakeAudio.Headset;
        var s = State;
        s.LastDeskAudioId = "{0.0.0.00000000}.{unplugged-long-ago}";
        W.State.Save(s);
        var session = W.Session();

        session.Enter();
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Assert.Equal(monitor, State.SavedAudioId);
        Assert.Equal(monitor, State.LastDeskAudioId);
        Assert.Equal(FakeAudio.Headset, State.SavedCommsAudioId);

        session.Leave(true);
        Assert.Equal(monitor, W.Audio.Default);
        Assert.Equal(FakeAudio.Headset, W.Audio.Comms);
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("audio error") || l.Contains("did not come back"));
    }

    [Fact]
    public void With_no_desk_device_known_the_desk_audio_device_setting_is_used()
    {
        W.Settings = TestPc.After(new CouchSettings { DeskAudioDevice = "Headset" });
        HaveTvSnapshotFromThisBoot();
        W.Displays.Arrangement = "desk+tv";
        W.Audio.Default = FakeAudio.Hisense;
        W.Audio.Comms = FakeAudio.Hisense;
        var session = W.Session();

        session.Enter();

        Assert.Equal(FakeAudio.Headset, State.SavedAudioId);
        Assert.Contains("audio: the couch device is already the default device; will restore Headset (USB Audio) (DeskAudioDevice)", W.LogLines());
    }

    [Fact]
    public void With_nothing_known_the_tv_is_not_recorded_and_sound_is_left_alone_on_leaving()
    {
        HaveTvSnapshotFromThisBoot();
        // The TV was already on, so no desk capture: the way back is the desk layout an earlier session saved.
        StepsWork();
        W.Files.Files[W.Paths.DeskLayout] = "saved by an earlier session";
        W.Displays.Arrangement = "desk+tv";
        W.Audio.Default = FakeAudio.Hisense;
        var session = W.Session();

        session.Enter();
        Assert.Equal("", State.SavedAudioId);
        Assert.Contains(W.LogLines(), l => l.Contains("no desk device is known"));

        session.Leave(true);
        Assert.DoesNotContain(W.Hardware(), h => h.StartsWith("audio default {0.0.0.00000000}.{6dfe"));
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("audio error"));
    }

    [Fact]
    public void The_prototypes_bug_is_gone_it_no_longer_saves_the_tv_and_fails_on_return()
    {
        // couchmode.log 2026-11-15 13:56:20: "audio error: No enabled AudioDevice found with that ID"
        // after a session that began with the TV already on.
        HaveTvSnapshotFromThisBoot();
        // The TV was already on, so no desk capture: the way back is the desk layout an earlier session saved.
        StepsWork();
        W.Files.Files[W.Paths.DeskLayout] = "saved by an earlier session";
        var s = State;
        s.LastDeskAudioId = FakeAudio.DeskSpeakers;
        W.State.Save(s);
        W.Displays.Arrangement = "desk+tv";
        W.Audio.Default = FakeAudio.Hisense;
        var session = W.Session();

        session.Enter();
        Assert.NotEqual(FakeAudio.Hisense, State.SavedAudioId);
        session.Leave(true);
        Assert.DoesNotContain("audio error: No enabled AudioDevice found with that ID", W.LogLines());
    }

    [Fact]
    public void A_desk_device_that_appears_a_few_seconds_after_the_screens_is_still_put_back()
    {
        // 2026-11-19: "audio error (communications): No enabled AudioDevice found with that ID" right
        // after leaving: the LG's HDMI sound came a few seconds after the desk screens.
        W.Audio.Absent.Add(FakeAudio.Headset);
        var start = W.Clock.UtcNow;
        W.Clock.OnSleep = now => { if (now >= start.AddSeconds(3)) W.Audio.Absent.Clear(); };
        var sw = new AudioSwitcher(W.Audio, W.Clock, W.Log);
        sw.RestoreCommunications(FakeAudio.Headset, waitSeconds: 10);
        Assert.Equal(FakeAudio.Headset, W.Audio.Comms);
        Assert.Contains(W.LogLines(), l => l.Contains("restored previous communications device") && l.Contains("after"));

        // Never there: given up after the wait, logged, nothing else changed.
        W.Audio.Absent.Add(FakeAudio.Headset);
        W.Clock.OnSleep = null;
        sw.Restore(FakeAudio.Headset, waitSeconds: 4);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Contains("audio error: No enabled AudioDevice found with that ID", W.LogLines());
        Assert.Contains("audio: the previous device did not come back within 4 s (DeskAudioWaitSeconds)", W.LogLines());
    }

    [Fact]
    public void A_couch_sound_name_that_matches_nothing_stops_waiting_once_the_devices_settle()
    {
        // Every couch start from 2026-12-01 to 12-08: CouchAudioDevice "HISENSe" with the LG TV,
        // "audio: no playback device matching 'HISENSe'" 16 s after the screens switched, and the
        // loading screen stayed over a ready Maru until then.
        W.Displays.Arrangement = "desk+tv";
        var sw = new AudioSwitcher(W.Audio, W.Clock, W.Log);
        var start = W.Clock.UtcNow;
        sw.SwitchTo("LG TV", 15, settleSeconds: 6);
        Assert.Equal(TimeSpan.FromSeconds(6), W.Clock.UtcNow - start);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Contains(W.LogLines(), l => l.StartsWith("audio: no playback device matching 'LG TV' (the sound devices had not changed for 6 s")
                                           && l.EndsWith("there are: Speakers (Realtek(R) Audio), Headset (USB Audio), HISENSE (NVIDIA High Definition Audio)"));

        // Off: the whole wait, as before.
        start = W.Clock.UtcNow;
        sw.SwitchTo("LG TV", 15, settleSeconds: 0);
        Assert.True(W.Clock.UtcNow - start >= TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void The_tv_sound_that_appears_after_the_screens_is_still_found_with_the_settle_on()
    {
        // November: the HISENSE device came 1 to 4 s after the screens switched.
        W.Displays.Arrangement = "desk";
        var start = W.Clock.UtcNow;
        W.Clock.OnSleep = now => { if (now >= start.AddSeconds(4)) W.Displays.Arrangement = "desk+tv"; };
        new AudioSwitcher(W.Audio, W.Clock, W.Log).SwitchTo("HISENSE", 15, settleSeconds: 6);
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default);
        Assert.Contains("audio -> HISENSE (NVIDIA High Definition Audio)", W.LogLines());
    }
}
