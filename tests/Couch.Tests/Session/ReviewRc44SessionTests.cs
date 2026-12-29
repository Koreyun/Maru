using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tests.Recovery;

namespace Couch.Tests.Session;

/// <summary>
/// The desk-safety findings of the outside review of rc.44 (GPT, 2026-12-13), each reproduced
/// on the fake PC before it was fixed.
/// </summary>
public class ReviewRc44SessionTests : SessionTestBase
{
    /// <summary>Every way back ends without an error, yet the TV stays the only screen.</summary>
    private void NoWayBackToTheDesk()
    {
        W.Displays.RestoreResult = 5;  // the desk capture is refused
        W.Steps.Available = false;       // and step-by-step switching is not available
    }

    [Fact]
    public void A_leave_that_leaves_the_TV_the_only_screen_keeps_the_state_couch()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        NoWayBackToTheDesk();

        Assert.Throws<DeskNotBackException>(() => session.Leave(closeFrontend: true));

        Assert.Equal("tv", W.Displays.Arrangement);
        Assert.True(State.Couch); // so Desk mode and the next start's recovery try again
        Assert.Equal(1, W.Desktop.MinAnimate); // the rest was still put back
        Assert.Contains(W.LogLines(), l => l.StartsWith("display state (desk not back): screens=1 trusted=True"));
        Assert.True(RecoveryRule.Check(State, ownerAlive: false).Needed);

        // The way back works again: Desk mode now brings the desk back and the state says desk.
        W.Displays.RestoreResult = 0;
        W.Steps.Available = true;
        Assert.True(session.Leave(closeFrontend: true));
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.False(State.Couch);
    }

    [Fact]
    public void With_KeepCouchWhenDeskNotBack_off_the_state_says_desk_as_before()
    {
        W.Settings = TestPc.After(new CouchSettings { KeepCouchWhenDeskNotBack = false });
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        NoWayBackToTheDesk();

        Assert.True(session.Leave(closeFrontend: true));
        Assert.False(State.Couch);
    }

    [Fact]
    public void An_untrusted_screen_report_never_counts_as_the_desk_missing()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        NoWayBackToTheDesk();
        var untrusted = W.Session(W.Ports with { Displays = new UntrustedDisplays(W.Displays) });

        Assert.True(untrusted.Leave(closeFrontend: true));
        Assert.False(State.Couch);
    }

    [Fact]
    public void Undoing_an_entry_that_leaves_the_TV_the_only_screen_keeps_the_displays_step()
    {
        new RollbackScenario(W).KilledAfterTheDisplaysStep();
        NoWayBackToTheDesk();

        Assert.True(W.Session().Leave(closeFrontend: true));

        var s = State;
        Assert.False(s.Couch);
        Assert.True(s.Entering);
        Assert.Equal([EnterStep.Displays], s.EnterSteps);
        Assert.Equal(RecoveryKind.LeftEntering, RecoveryRule.Check(s, ownerAlive: false).Kind);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default); // the other steps were undone

        // Next time it works: only the screens are undone, and the state says desk.
        W.Displays.RestoreResult = 0;
        W.Steps.Available = true;
        Assert.True(W.Session().Leave(closeFrontend: true));
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.False(State.Entering);
    }

    // ---- the desk's sound with "Sound in couch mode" empty ----

    [Fact]
    public void With_no_couch_sound_device_the_desk_sound_still_comes_back()
    {
        // The headset was the default; Windows gives the TV every role when it becomes a screen
        // and falls back to the speakers when it goes. Nothing was remembered, so the headset was lost.
        W.Settings = TestPc.After(new CouchSettings { CouchAudioDevice = "" }, nameof(CouchSettings.CouchAudioDevice));
        W.Audio.Default = FakeAudio.Headset;
        W.Audio.Comms = FakeAudio.Headset;
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();

        session.Enter();
        Assert.Equal(FakeAudio.Hisense, W.Audio.Default); // Windows' own move, not Maru's
        session.Leave(closeFrontend: true);

        Assert.Equal(FakeAudio.Headset, W.Audio.Default);
        Assert.Equal(FakeAudio.Headset, W.Audio.Comms);
        Assert.DoesNotContain(W.LogLines(), l => l.StartsWith("audio -> "));
    }

    // ---- the TV that never comes on as a screen ----

    /// <summary>The step-by-step switch, with a TV that never shows up as a screen.</summary>
    private void TvNeverComesOn() =>
        W.Steps.Effect = args =>
        {
            if (args.StartsWith("/LoadConfig") && args.Contains("desk-layout")) W.Displays.Arrangement = "desk";
        };

    [Fact]
    public void When_the_TV_never_comes_on_the_desk_is_left_as_it_was()
    {
        TvNeverComesOn();
        var windowsBefore = W.Desktop.Windows;
        var session = W.Session();

        Assert.False(session.Enter());

        Assert.Equal("desk", W.Displays.Arrangement);
        var s = State;
        Assert.False(s.Couch);
        Assert.False(s.Entering);
        Assert.Equal(1, W.Desktop.MinAnimate);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.False(W.Frontend.Open);
        Assert.Contains(W.LogLines(), l => l.Contains("the TV did not come on as a display; staying at the desk (StayAtDeskWhenTvMissing)"));
    }

    [Fact]
    public void With_StayAtDeskWhenTvMissing_off_couch_mode_opens_on_the_desk_as_the_prototype_did()
    {
        W.Settings = TestPc.After(new CouchSettings { StayAtDeskWhenTvMissing = false });
        TvNeverComesOn();
        var session = W.Session();

        Assert.True(session.Enter());

        Assert.True(State.Couch);
        Assert.Equal("desk", W.Displays.Arrangement);
    }

    [Fact]
    public void When_Windows_refuses_the_TV_and_every_screen_goes_dark_the_desk_comes_back()
    {
        // 2026-12-29: result 31 six times, no screen in use, Windows still counting two. Couch mode
        // went on with every screen dark.
        HaveTvSnapshotFromThisBoot();
        var dark = new RefusesTheTv(W.Displays);
        var session = W.Session(W.Ports with { Displays = dark });

        Assert.False(session.Enter());

        Assert.False(dark.Dark);
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.False(State.Couch);
        Assert.False(State.Entering);
        Assert.Equal(1, W.Desktop.MinAnimate);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.DoesNotContain(W.Steps.Runs, a => a.StartsWith("/disable") || a.StartsWith("/SetPrimary"));
        Assert.Contains(W.LogLines(), l => l.Contains("Windows refused the TV and no screen is on"));
    }

    /// <summary>Error 31 for the TV-only arrangement, which leaves no screen in use; the desk's own still works.</summary>
    private sealed class RefusesTheTv(FakeDisplays inner) : IDisplays
    {
        public bool Dark { get; private set; }
        public Couch.Core.Displays.DisplayReport Read()
        {
            var r = inner.Read();
            return Dark ? r with { Monitors = r.Monitors.Select(m => m with { Active = false, Primary = false }).ToList() } : r;
        }
        public byte[]? Snapshot() => inner.Snapshot();
        public int Restore(byte[] snapshot)
        {
            Dark = System.Text.Encoding.ASCII.GetString(snapshot).Trim() == "tv";
            return Dark ? 31 : inner.Restore(snapshot);
        }
        public uint CurrentTopology() => inner.CurrentTopology();
        public int SetTopology(uint preset) => inner.SetTopology(preset);
    }

    /// <summary>Windows' screen report that does not agree with its own screen count.</summary>
    private sealed class UntrustedDisplays(FakeDisplays inner) : IDisplays
    {
        public Couch.Core.Displays.DisplayReport Read() => inner.Read() with { ScreenCount = 99 };
        public byte[]? Snapshot() => inner.Snapshot();
        public int Restore(byte[] snapshot) => inner.Restore(snapshot);
        public uint CurrentTopology() => inner.CurrentTopology();
        public int SetTopology(uint preset) => inner.SetTopology(preset);
    }
}
