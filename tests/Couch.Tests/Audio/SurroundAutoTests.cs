using Couch.Core.Audio.Surround;
using Couch.Core.Settings;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;
using Couch.Tests.Media;
using Xunit;

namespace Couch.Tests.Audio;

public class SurroundAutoTests
{
    private static readonly SurroundSetup Setup = new("LG TV", "", "Realtek", "CABLE Input", 0, 0, 322, true, "", 150);

    [Theory]
    [InlineData("5.1(side)", 6)]
    [InlineData("5.1", 6)]
    [InlineData("7.1", 8)]
    [InlineData("stereo", 2)]
    [InlineData("mono", 1)]
    [InlineData("quad", 4)]
    [InlineData("unknown6", 6)]
    [InlineData("fl-fr-fc-lfe-sl-sr", 6)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    [InlineData("nonsense", 0)]
    public void Channel_layouts_are_counted(string? layout, int channels) => Assert.Equal(channels, SurroundAuto.ChannelsOf(layout));

    [Fact]
    public void Delays_are_parsed_and_kept_in_range()
    {
        Assert.Equal([0, 0, 322], SurroundAuto.ParseDelays("0,0,322"));
        Assert.Equal([60, 0, 0], SurroundAuto.ParseDelays(" 60 "));
        Assert.Equal([0, 0, OutputTiming.MaxDelayMs], SurroundAuto.ParseDelays("-5,x,99999"));
        Assert.Equal([0, 0, 0], SurroundAuto.ParseDelays(null));
    }

    [Fact]
    public void Only_tracks_of_more_than_two_channels_decoded_by_the_pc_start_it()
    {
        Assert.Null(SurroundAuto.Decide(Setup, 6, passedThrough: false));
        Assert.Null(SurroundAuto.Decide(Setup, 8, passedThrough: false));
        Assert.NotNull(SurroundAuto.Decide(Setup, 2, passedThrough: false));
        Assert.NotNull(SurroundAuto.Decide(Setup, 0, passedThrough: false));
        Assert.NotNull(SurroundAuto.Decide(Setup, 6, passedThrough: true));
        Assert.NotNull(SurroundAuto.Decide(null, 6, passedThrough: false));
    }

    [Fact]
    public void With_upmix_stereo_films_stereo_and_mono_start_it_too_upmixed()
    {
        Assert.Null(SurroundAuto.Decide(Setup, 2, passedThrough: false, upmixStereo: true));
        Assert.Null(SurroundAuto.Decide(Setup, 1, passedThrough: false, upmixStereo: true));
        Assert.Contains("Upmix stereo films is off", SurroundAuto.Decide(Setup, 2, passedThrough: false)!);
        Assert.NotNull(SurroundAuto.Decide(Setup, 0, passedThrough: false, upmixStereo: true));
        Assert.NotNull(SurroundAuto.Decide(Setup, 2, passedThrough: true, upmixStereo: true));
        Assert.NotNull(SurroundAuto.Decide(null, 2, passedThrough: false, upmixStereo: true));
        Assert.True(SurroundAuto.Upmixed(2));
        Assert.True(SurroundAuto.Upmixed(1));
        Assert.False(SurroundAuto.Upmixed(6));
    }

    [Fact]
    public void It_is_off_unless_switched_on_with_a_front()
    {
        Assert.Null(SurroundAuto.From(TestPc.Settings));
        Assert.Null(SurroundAuto.From(TestPc.After(new CouchSettings { SurroundAuto = true })));
        var s = SurroundAuto.From(TestPc.After(new CouchSettings { SurroundAuto = true, SurroundFront = " LG TV ", SurroundRight = "Realtek", SurroundDelays = "60,0,382" }))!;
        Assert.Equal("LG TV", s.Front);
        Assert.Equal("", s.Left);
        Assert.Equal("CABLE Input", s.Virtual);
        Assert.Equal((60, 0, 382), (s.FrontDelayMs, s.LeftDelayMs, s.RightDelayMs));
        Assert.True(s.DolbyDigital);
        Assert.True(s.SteadyDolbyDigital);
        Assert.Equal(150, s.LipSyncMs);
    }

    // ---- the player ----

    private sealed class FakeSessions(bool works = true, string? virt = null, Func<bool>? movedFirst = null) : ISurroundSessions
    {
        public int Started;
        public readonly List<SurroundSetup> Setups = [];
        public ManualResetEventSlim? Hold; // a start waits for it (the real one takes about a second)
        public FakeSession? Last;
        public bool? WasMovedFirst;
        public string? FindVirtualDevice(SurroundSetup setup) => virt;
        public ISurroundSession? Start(SurroundSetup setup, out string why)
        {
            WasMovedFirst = movedFirst?.Invoke();
            Started++;
            Setups.Add(setup);
            Hold?.Wait(TimeSpan.FromSeconds(10));
            why = works ? "" : "no playback device matching 'LG TV'";
            return works ? Last = new FakeSession() : null;
        }
    }

    private sealed class FakeSession : ISurroundSession
    {
        public bool Disposed;
        public string VirtualDeviceId => "{0.0.0.00000000}.{cable}";
        public void Dispose() => Disposed = true;
    }

    private readonly List<string> _log = [];
    private readonly FakeMpv _mpv = new();

    private MpvPlayer Player(FakeSessions sessions) =>
        new(_mpv, new MpvPlayerOptions { Surround = Setup, SurroundSessions = sessions }, ListSink.Logger(_log), startEventThread: false);

    private static MpvEvent Channels(string? layout) => new(MpvEventId.PropertyChange, ReplyUserdata: 7) { PropertyName = "audio-params/channels", PropertyValue = layout };

    private static void WaitFor(Func<bool> done)
    {
        Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void A_5_1_track_moves_the_sound_to_the_router_and_stereo_moves_it_back()
    {
        var sessions = new FakeSessions();
        using var p = Player(sessions);
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.SetAudioDelay(TimeSpan.Zero);

        p.Handle(Channels("5.1(side)"));
        WaitFor(() => p.SurroundPlaying);
        // The delay is set just after the router counts as playing, on its own thread.
        WaitFor(() => { lock (_mpv.Calls) return _mpv.Calls.Contains("set audio-delay=-0.15"); });
        lock (_mpv.Calls)
        {
            Assert.Contains("set audio-device=wasapi/{0.0.0.00000000}.{cable}", _mpv.Calls);
            Assert.Contains("set audio-delay=-0.15", _mpv.Calls);
        }
        Assert.Equal(TimeSpan.Zero, p.AudioDelay);

        // mpv repeats the layout: no second router.
        p.Handle(Channels("5.1(side)"));
        Assert.Equal(1, sessions.Started);

        // The person moves the sound sync: the router's delay stays taken off.
        p.SetAudioDelay(TimeSpan.FromMilliseconds(100));
        Assert.Contains("set audio-delay=-0.05", _mpv.Calls);

        p.Handle(Channels("stereo"));
        Assert.False(p.SurroundPlaying);
        Assert.True(sessions.Last!.Disposed);
        Assert.Contains("set audio-device=auto", _mpv.Calls);
        Assert.Equal("set audio-delay=0.1", _mpv.Calls.Last(c => c.StartsWith("set audio-delay")));
    }

    [Fact]
    public void Back_to_the_5_1_track_while_the_router_is_still_starting_plays_in_surround()
    {
        var sessions = new FakeSessions { Hold = new ManualResetEventSlim() };
        using var p = Player(sessions);
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Channels("5.1(side)"));
        WaitFor(() => sessions.Started == 1);
        p.Handle(Channels("stereo"));
        p.Handle(Channels("5.1(side)"));
        sessions.Hold.Set();
        WaitFor(() => p.SurroundPlaying);
        Assert.Equal(2, sessions.Started);
        Assert.False(sessions.Last!.Disposed);
    }

    [Fact]
    public void The_next_episode_starts_with_the_channel_volumes_as_they_are_set_by_then()
    {
        var now = Setup;
        var sessions = new FakeSessions();
        using var p = new MpvPlayer(_mpv, new MpvPlayerOptions { SurroundSettings = () => now, SurroundSessions = sessions }, ListSink.Logger(_log), startEventThread: false);
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Channels("5.1"));
        WaitFor(() => p.SurroundPlaying);

        // The quick menu's sliders write the setting while the episode plays.
        now = Setup with { ChannelLevelsDb = [0, 0, 3, 0, 0, 0] };
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Eof });
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Channels("5.1"));
        WaitFor(() => p.SurroundPlaying);
        Assert.Equal(3, sessions.Setups[^1].Channels[2]);
    }

    [Fact]
    public void The_end_of_the_film_stops_it()
    {
        var sessions = new FakeSessions();
        using var p = Player(sessions);
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Channels("7.1"));
        WaitFor(() => p.SurroundPlaying);

        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Eof });
        Assert.False(p.SurroundPlaying);
        Assert.True(sessions.Last!.Disposed);
    }

    [Fact]
    public void Stereo_never_starts_it_and_a_router_that_cannot_start_leaves_the_sound_alone()
    {
        var off = new FakeSessions();
        using (var p = Player(off))
        {
            p.Handle(new MpvEvent(MpvEventId.FileLoaded));
            p.Handle(Channels("stereo"));
            Assert.Equal(0, off.Started);
        }

        var broken = new FakeSessions(works: false);
        using var q = Player(broken);
        q.Handle(new MpvEvent(MpvEventId.FileLoaded));
        q.Handle(Channels("5.1"));
        WaitFor(() => _log.Any(l => l.Contains("surround could not start")));
        Assert.False(q.SurroundPlaying);
        Assert.DoesNotContain(_mpv.Calls, c => c.StartsWith("set audio-device"));
    }

    [Fact]
    public void The_player_leaves_the_TVs_device_before_the_router_opens_it_and_comes_back_if_it_cannot()
    {
        // 2026-12-13: a Plex film opened after another kept its stereo, because the player's own
        // stream on the TV's device blocked the router's exclusive Dolby Digital open.
        const string cable = "{0.0.0.00000000}.{cable}";
        bool Moved() { lock (_mpv.Calls) return _mpv.Calls.Contains("set audio-device=wasapi/" + cable); }
        var works = new FakeSessions(virt: cable, movedFirst: Moved);
        using (var p = Player(works))
        {
            p.Handle(new MpvEvent(MpvEventId.FileLoaded));
            p.Handle(Channels("5.1(side)"));
            WaitFor(() => p.SurroundPlaying);
            Assert.True(works.WasMovedFirst);
            lock (_mpv.Calls) Assert.Single(_mpv.Calls, c => c.StartsWith("set audio-device")); // not moved a second time
        }

        lock (_mpv.Calls) _mpv.Calls.Clear();
        var broken = new FakeSessions(works: false, virt: cable, movedFirst: Moved);
        using var q = Player(broken);
        q.Handle(new MpvEvent(MpvEventId.FileLoaded));
        q.Handle(Channels("5.1"));
        WaitFor(() => _log.Any(l => l.Contains("surround could not start")));
        WaitFor(() => { lock (_mpv.Calls) return _mpv.Calls.Contains("set audio-device=auto"); });
        Assert.True(broken.WasMovedFirst);
        lock (_mpv.Calls) Assert.Equal("set audio-device=auto", _mpv.Calls.Last(c => c.StartsWith("set audio-device")));
    }
}
