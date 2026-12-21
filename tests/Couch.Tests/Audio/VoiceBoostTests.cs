using Couch.Core.Audio;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Audio;

/// <summary>
/// Voice boost (Couch.Core.Audio.VoiceBoost): the filter built for each channel layout, and the
/// player that rebuilds it when a file or track brings other channels.
/// </summary>
public sealed class VoiceBoostTests
{
    private const string Tail = "equalizer=f=2000:t=o:w=2:g=3,alimiter=limit=0.95:level=0";

    // ---- the filter per layout ----

    [Fact]
    public void A_surround_track_lifts_the_centre_and_lowers_the_rest_keeping_its_channels()
    {
        Assert.Equal("pan=FL+FR+FC+LFE+SL+SR|FL=0.71*FL|FR=0.71*FR|FC=1.41*FC|LFE=0.71*LFE|SL=0.71*SL|SR=0.71*SR," + Tail, VoiceBoost.Graph("5.1(side)"));
        Assert.Equal("pan=FL+FR+FC+LFE+BL+BR+SL+SR|FL=0.71*FL|FR=0.71*FR|FC=1.41*FC|LFE=0.71*LFE|BL=0.71*BL|BR=0.71*BR|SL=0.71*SL|SR=0.71*SR," + Tail, VoiceBoost.Graph("7.1"));
        Assert.Equal(VoiceBoost.Shape.Centre, VoiceBoost.ShapeFor("5.1"));
    }

    [Fact]
    public void Stereo_halves_the_width_and_mono_gets_the_presence_lift_only()
    {
        Assert.Equal("extrastereo=m=0.5," + Tail, VoiceBoost.Graph("stereo"));
        Assert.Equal(Tail, VoiceBoost.Graph("mono"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("quad")]          // no centre: nothing to lift
    [InlineData("2.1")]
    [InlineData("22.2")]          // not in the table
    [InlineData("fl-fr-na-lfe")]  // a channel mpv cannot name
    public void A_layout_without_a_known_centre_gets_the_general_form_which_keeps_any_layout(string? layout)
    {
        Assert.Equal(Tail, VoiceBoost.Graph(layout));
        Assert.Equal(VoiceBoost.Shape.General, VoiceBoost.ShapeFor(layout));
    }

    [Fact]
    public void Mpvs_own_channel_lists_are_read_too()
    {
        Assert.Equal(["FL", "FR", "FC", "LFE", "SL", "SR"], VoiceBoost.Channels("fl-fr-fc-lfe-sl-sr"));
        Assert.StartsWith("pan=FL+FR+FC+LFE+SL+SR|", VoiceBoost.Graph("fl-fr-fc-lfe-sl-sr"));
        Assert.Equal("extrastereo=m=0.5," + Tail, VoiceBoost.Graph("fl-fr"));
    }

    [Fact]
    public void The_af_entry_is_named_and_comes_before_night_mode()
    {
        var o = new MpvPlayerOptions();
        Assert.Equal("@maru-voice:lavfi=[" + Tail + "]", VoiceBoost.Filter(null));
        Assert.Equal("@maru-voice:lavfi=[extrastereo=m=0.5," + Tail + "]," + MpvPlayerOptions.DefaultNightModeFilter, o.AudioFilters(true, true, "stereo"));
        Assert.Equal(MpvPlayerOptions.DefaultNightModeFilter, o.AudioFilters(false, true, "stereo"));
        Assert.Equal("", o.AudioFilters(false, false, "5.1"));
    }

    // ---- the player ----

    private readonly List<string> _log = [];
    private readonly FakeMpv _mpv = new();

    private MpvPlayer Player(MpvPlayerOptions? options = null) =>
        new(_mpv, options ?? new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);

    // audio-params/channels is observed with reply id 7.
    private static MpvEvent Channels(string? layout) => new(MpvEventId.PropertyChange, ReplyUserdata: 7) { PropertyName = "audio-params/channels", PropertyValue = layout };

    private List<string> AfSets() => _mpv.Calls.Where(c => c.StartsWith("set af=")).ToList();

    [Fact]
    public void The_setting_starts_mpv_with_the_general_form_and_the_tracks_channels_then_shape_it()
    {
        using var p = Player(new MpvPlayerOptions { VoiceBoost = true, NightMode = true });
        Assert.Contains("option af=" + VoiceBoost.Filter(null) + "," + MpvPlayerOptions.DefaultNightModeFilter, _mpv.Calls);
        Assert.Contains("observe 7 audio-params/channels String", _mpv.Calls);
        Assert.True(p.VoiceBoost);
        Assert.True(p.NightMode);

        p.Handle(Channels("5.1(side)"));
        Assert.Equal(["set af=" + VoiceBoost.Filter("5.1(side)") + "," + MpvPlayerOptions.DefaultNightModeFilter], AfSets());
        Assert.Contains(_log, l => l.Contains("voice boost for this track: centre channel up"));

        // The same channels again (mpv repeats it): nothing rebuilt.
        p.Handle(Channels("5.1(side)"));
        Assert.Single(AfSets());
    }

    [Fact]
    public void Switching_it_on_and_off_keeps_night_mode()
    {
        using var p = Player();
        p.Handle(Channels("stereo")); // off: nothing set
        Assert.Empty(AfSets());
        Assert.True(p.SetNightMode(true));
        Assert.True(p.SetVoiceBoost(true));
        Assert.Equal("set af=" + VoiceBoost.Filter("stereo") + "," + MpvPlayerOptions.DefaultNightModeFilter, _mpv.Calls[^1]);
        Assert.True(p.SetVoiceBoost(false));
        Assert.Equal("set af=" + MpvPlayerOptions.DefaultNightModeFilter, _mpv.Calls[^1]);
        Assert.False(p.VoiceBoost);
        Assert.True(p.NightMode);
        Assert.Contains(_log, l => l.Contains("player: voice boost on: stereo width halved"));
    }

    [Fact]
    public void A_new_file_or_track_goes_back_to_the_general_form_before_its_channels_are_known()
    {
        using var p = Player(new MpvPlayerOptions { VoiceBoost = true });
        p.Handle(Channels("5.1"));
        _mpv.Calls.Clear();

        // A stereo commentary under a 5.1 film: never the 5.1 pan on stereo sound (mpv would reopen the device).
        p.SelectAudio(2);
        Assert.Equal(["set af=" + VoiceBoost.Filter(null), "set aid=2"], _mpv.Calls.Where(c => c.StartsWith("set af") || c.StartsWith("set aid")));
        p.Handle(Channels("stereo"));
        Assert.Equal("set af=" + VoiceBoost.Filter("stereo"), AfSets()[^1]);

        // Stereo's filter would fold a 5.1 file to stereo: a new file resets it too.
        _mpv.Calls.Clear();
        p.Open(@"D:\Films\Next.mkv");
        Assert.Equal(["set af=" + VoiceBoost.Filter(null)], AfSets());
        p.Handle(Channels("7.1"));
        Assert.Equal("set af=" + VoiceBoost.Filter("7.1"), AfSets()[^1]);

        // Mono's filter is the general form already: nothing to reset.
        p.Handle(Channels("mono"));
        _mpv.Calls.Clear();
        p.Open(@"D:\Films\After.mkv");
        Assert.Empty(AfSets());
    }

    [Fact]
    public void Off_it_never_touches_af_when_files_and_tracks_change()
    {
        using var p = Player();
        p.Handle(Channels("5.1"));
        p.SelectAudio(2);
        p.Open(@"D:\Films\Next.mkv");
        Assert.Empty(AfSets());
    }

    [Fact]
    public void A_refused_filter_leaves_it_off()
    {
        var mpv = new RefusingMpv();
        using var p = new MpvPlayer(mpv, new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);
        Assert.False(p.SetVoiceBoost(true));
        Assert.False(p.VoiceBoost);
        Assert.Contains(_log, l => l.Contains("voice boost on") && l.Contains("could not be applied"));
    }

    private sealed class RefusingMpv : IMpv
    {
        public void SetOption(string name, string value) { }
        public void Initialize() { }
        public void Command(params string[] args) { }
        public void SetProperty(string name, string value)
        {
            if (name == "af") throw new MpvException("af refused", -7);
        }
        public string? GetProperty(string name) => null;
        public void ObserveProperty(ulong id, string name, MpvFormat format) { }
        public void RequestLogMessages(string minLevel) { }
        public MpvEvent WaitEvent(double timeoutSeconds) => new(MpvEventId.None);
        public void Wakeup() { }
        public void Dispose() { }
    }

    [Fact]
    public void Sound_passed_through_to_a_receiver_is_reported_so_the_switches_can_say_so()
    {
        var plan = new PassthroughPlan([PassthroughCodec.TrueHd], false, "test");
        using var p = Player(new MpvPlayerOptions().WithPassthrough(plan));
        _mpv.Properties["audio-out-params/format"] = "spdif-truehd";
        p.Handle(new MpvEvent(MpvEventId.AudioReconfig));
        Assert.True(p.SoundPassedThrough);
        _mpv.Properties["audio-out-params/format"] = "floatp";
        p.Handle(new MpvEvent(MpvEventId.AudioReconfig));
        Assert.False(p.SoundPassedThrough);
    }
}
