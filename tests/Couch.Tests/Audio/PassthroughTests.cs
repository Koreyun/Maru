using Couch.Core.Audio;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Audio;

/// <summary>
/// Sound to a receiver per device: the setting's entries, the
/// rules that turn them into mpv's audio-spdif and audio-exclusive, the TV-speaker and play-time
/// fallbacks, and the Info tab's badge. No sound is played: mpv is a fake.
/// </summary>
public class PassthroughTests
{
    private const string Receiver = "{0.0.0.00000000}.{aaaa-receiver}";
    private const string Tv = "{0.0.0.00000000}.{bbbb-tv}";
    private static readonly SoundOutput ReceiverOut = new(Receiver, "DENON-AVR (NVIDIA High Definition Audio)");
    private static readonly SoundOutput TvOut = new(Tv, "HISENSE (NVIDIA High Definition Audio)");

    [Fact]
    public void Codecs_use_mpvs_own_audio_spdif_names_in_a_fixed_order()
    {
        // mpv 0.42 DOCS/man/options.rst, --audio-spdif: ac3, dts, dts-hd, eac3, truehd (and dsd).
        Assert.Equal(["ac3", "eac3", "truehd", "dts", "dts-hd"], PassthroughCodecs.All.Select(PassthroughCodecs.MpvName));
        Assert.Equal("ac3,truehd,dts-hd", PassthroughCodecs.MpvList([PassthroughCodec.DtsHd, PassthroughCodec.Ac3, PassthroughCodec.TrueHd, PassthroughCodec.Ac3]));
        Assert.All(PassthroughCodecs.All, c => Assert.Equal(c, PassthroughCodecs.Parse(PassthroughCodecs.MpvName(c))));
        Assert.Equal([PassthroughCodec.TrueHd, PassthroughCodec.DtsHd], PassthroughCodecs.All.Where(PassthroughCodecs.IsLossless));
    }

    [Fact]
    public void Entries_are_keyed_by_endpoint_id_and_a_device_with_nothing_ticked_has_no_entry()
    {
        string[] set = PassthroughDevices.Toggle([], Receiver, PassthroughCodec.TrueHd);
        set = PassthroughDevices.Toggle(set, Receiver, PassthroughCodec.Ac3);
        Assert.Equal([$"{Receiver}|ac3,truehd"], set);
        Assert.Equal([PassthroughCodec.Ac3, PassthroughCodec.TrueHd], PassthroughDevices.For(set, Receiver.ToUpperInvariant()).Codecs);
        Assert.Empty(PassthroughDevices.For(set, Tv).Codecs);

        set = PassthroughDevices.Toggle(set, Tv, PassthroughCodec.Ac3);
        Assert.Equal(2, set.Length);
        set = PassthroughDevices.Toggle(PassthroughDevices.Toggle(set, Receiver, PassthroughCodec.Ac3), Receiver, PassthroughCodec.TrueHd);
        Assert.Equal([$"{Tv}|ac3"], set); // the receiver's entry went with its last format
    }

    [Theory]
    [InlineData("no-bar")]
    [InlineData("|ac3")]
    [InlineData("id|mp3")]
    [InlineData("id|ac3,dolby")]
    public void A_malformed_entry_is_refused_and_skipped(string entry)
    {
        Assert.Null(PassthroughDevices.ParseEntry(entry));
        Assert.NotNull(PassthroughDevices.Problem(entry));
        Assert.Empty(PassthroughDevices.Parse([entry]));
        Assert.NotNull(SettingValidation.Problem(SettingsCatalog.Get(nameof(CouchSettings.AudioPassthroughDevices)), new[] { entry }));
    }

    [Fact]
    public void An_entry_with_no_formats_is_kept_well_formed_but_passes_nothing()
    {
        var d = PassthroughDevices.ParseEntry("id|");
        Assert.NotNull(d);
        Assert.False(d!.Any);
    }

    [Fact]
    public void Every_device_starts_off_so_the_PC_decodes()
    {
        Assert.Empty(TestPc.Settings.AudioPassthroughDevices);
        var plan = PassthroughRules.Decide([], everyDevice: false, ReceiverOut, "HISENSE", exclusiveForLossless: true);
        Assert.False(plan.On);
        Assert.Equal("", plan.Spdif);
        Assert.False(plan.Exclusive);
        Assert.Contains("PCM", plan.Why);
    }

    [Fact]
    public void A_device_with_lossy_formats_passes_them_without_exclusive_mode()
    {
        var plan = PassthroughRules.Decide([$"{Receiver}|ac3,eac3,dts"], false, ReceiverOut, "HISENSE", true);
        Assert.Equal("ac3,eac3,dts", plan.Spdif);
        Assert.False(plan.Exclusive);
    }

    [Fact]
    public void TrueHD_or_DTS_HD_hold_the_device_in_exclusive_mode_unless_that_workaround_is_off()
    {
        var plan = PassthroughRules.Decide([$"{Receiver}|ac3,eac3,truehd,dts,dts-hd"], false, ReceiverOut, "HISENSE", true);
        Assert.Equal("ac3,eac3,truehd,dts,dts-hd", plan.Spdif);
        Assert.True(plan.Exclusive);
        Assert.Contains("PassthroughExclusiveForHd", plan.Why);

        var off = PassthroughRules.Decide([$"{Receiver}|truehd"], false, ReceiverOut, "HISENSE", false);
        Assert.Equal("truehd", off.Spdif);
        Assert.False(off.Exclusive);
        Assert.Contains("may not reach", off.Why);
    }

    [Fact]
    public void Only_the_device_in_use_counts()
    {
        var plan = PassthroughRules.Decide([$"{Receiver}|truehd"], false, TvOut, "HISENSE", true);
        Assert.False(plan.On);
    }

    [Fact]
    public void The_older_all_devices_switch_never_sends_bitstream_to_the_TVs_own_speakers()
    {
        var tv = PassthroughRules.Decide([], everyDevice: true, TvOut, "HISENSE", true);
        Assert.False(tv.On);
        Assert.Contains("TV's own", tv.Why);

        var receiver = PassthroughRules.Decide([], everyDevice: true, ReceiverOut, "HISENSE", true);
        Assert.Equal("ac3,eac3,truehd,dts,dts-hd", receiver.Spdif);
        Assert.False(receiver.Exclusive); // as before per-device settings: exclusive mode was its own switch, off
    }

    [Fact]
    public void A_device_named_in_Sound_to_a_receiver_wins_over_the_older_switch()
    {
        var plan = PassthroughRules.Decide([$"{Tv}|eac3"], everyDevice: true, TvOut, "HISENSE", true);
        Assert.Equal("eac3", plan.Spdif); // ticked on purpose: a soundbar on the TV's eARC
    }

    [Fact]
    public void No_device_known_decodes()
    {
        Assert.False(PassthroughRules.Decide([$"{Receiver}|ac3"], true, null, "HISENSE", true).On);
    }

    [Fact]
    public void The_sound_device_in_use_is_read_without_changing_anything()
    {
        var audio = new ReadOnlyAudio(Receiver, [new AudioDevice(Tv, TvOut.Name), new AudioDevice(Receiver, ReceiverOut.Name)]);
        Assert.Equal(ReceiverOut, SoundOutputs.Current(audio));
        Assert.Null(SoundOutputs.Current(new ReadOnlyAudio(null, [])));
    }

    // ---- to mpv ----

    [Fact]
    public void The_plan_becomes_mpvs_audio_spdif_and_audio_exclusive()
    {
        var plan = PassthroughRules.Decide([$"{Receiver}|eac3,truehd"], false, ReceiverOut, "HISENSE", true);
        var opts = new MpvPlayerOptions().WithPassthrough(plan).ToMpvOptions();
        Assert.Contains(("audio-spdif", "eac3,truehd"), opts);
        Assert.Contains(("audio-exclusive", "yes"), opts);

        var pcm = new MpvPlayerOptions().WithPassthrough(PassthroughPlan.Pcm("off")).ToMpvOptions();
        Assert.DoesNotContain(pcm, o => o.Name is "audio-spdif" or "audio-exclusive");
    }

    [Fact]
    public void The_player_logs_why_and_gives_mpv_the_devices_formats()
    {
        var mpv = new FakeMpv();
        var log = new List<string>();
        var plan = PassthroughRules.Decide([$"{Receiver}|ac3,dts-hd"], false, ReceiverOut, "HISENSE", true);
        using (new MpvPlayer(mpv, new MpvPlayerOptions().WithPassthrough(plan), ListSink.Logger(log), startEventThread: false)) { }
        Assert.Contains("option audio-spdif=ac3,dts-hd", mpv.Calls);
        Assert.Contains("option audio-exclusive=yes", mpv.Calls);
        Assert.Contains(log, l => l.Contains("is set to pass ac3,dts-hd through"));
    }

    // ---- the fallback ----

    private static (MpvPlayer Player, FakeMpv Mpv, List<string> Log) Passing(bool fallback = true)
    {
        var mpv = new FakeMpv();
        var log = new List<string>();
        var plan = PassthroughRules.Decide([$"{Receiver}|truehd"], false, ReceiverOut, "HISENSE", true);
        var p = new MpvPlayer(mpv, new MpvPlayerOptions { PassthroughFallbackToPcm = fallback }.WithPassthrough(plan), ListSink.Logger(log), startEventThread: false);
        mpv.Calls.Clear();
        return (p, mpv, log);
    }

    [Fact]
    public void When_mpv_says_the_sound_device_would_not_open_the_player_drops_back_to_PCM_and_logs_it()
    {
        var (p, mpv, log) = Passing();
        using (p)
        {
            Assert.True(p.Passthrough);
            p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "cplayer: Could not open/initialize audio device -> no sound." });
            Assert.False(p.Passthrough);
            Assert.Equal(["set audio-spdif=", "set audio-exclusive=no", "command ao-reload"], mpv.Calls);
            Assert.Contains(log, l => l.Contains("falling back to PCM") && l.Contains("Before:"));
            Assert.Contains(log, l => l.Contains("decoded by the PC. After:"));

            // Once only: a second error changes nothing more.
            mpv.Calls.Clear();
            p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "ao/wasapi: unsupported format" });
            Assert.Empty(mpv.Calls);
        }
    }

    [Fact]
    public void No_sound_output_once_playback_starts_is_a_failure_too()
    {
        var (p, mpv, _) = Passing();
        using (p)
        {
            mpv.Properties["aid"] = "1";
            mpv.Properties["current-ao"] = "wasapi";
            p.Handle(new MpvEvent(MpvEventId.PlaybackRestart));
            Assert.True(p.Passthrough); // the output runs

            mpv.Properties.Remove("current-ao");
            p.Handle(new MpvEvent(MpvEventId.PlaybackRestart));
            Assert.False(p.Passthrough);
            Assert.Contains("command ao-reload", mpv.Calls);
        }
    }

    [Fact]
    public void A_film_without_sound_is_not_a_failure()
    {
        var (p, mpv, _) = Passing();
        using (p)
        {
            mpv.Properties["aid"] = "no";
            p.Handle(new MpvEvent(MpvEventId.PlaybackRestart));
            Assert.True(p.Passthrough);
            Assert.Empty(mpv.Calls);
        }
    }

    [Fact]
    public void Other_errors_and_warnings_do_not_drop_passthrough()
    {
        var (p, mpv, _) = Passing();
        using (p)
        {
            p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "vd: Could not decode a frame" });
            p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "warn", LogText = "ao/wasapi: device busy, retrying" });
            Assert.True(p.Passthrough);
            Assert.Empty(mpv.Calls);
        }
    }

    [Fact]
    public void With_the_fallback_switched_off_a_failure_is_only_logged()
    {
        var (p, mpv, log) = Passing(fallback: false);
        using (p)
        {
            p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "cplayer: Could not open/initialize audio device -> no sound." });
            Assert.True(p.Passthrough);
            Assert.Empty(mpv.Calls);
            Assert.Contains(log, l => l.Contains("PassthroughFallbackToPcm is off"));
        }
    }

    [Fact]
    public void Decoded_sound_never_falls_back_or_shows_a_badge()
    {
        var mpv = new FakeMpv();
        using var p = new MpvPlayer(mpv, new MpvPlayerOptions(), ListSink.Logger(new List<string>()), startEventThread: false);
        mpv.Calls.Clear();
        mpv.Properties["audio-out-params/format"] = "floatp";
        mpv.Properties["current-tracks/audio/codec-profile"] = "Dolby TrueHD + Dolby Atmos";
        p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "cplayer: Could not open/initialize audio device -> no sound." });
        p.Handle(new MpvEvent(MpvEventId.AudioReconfig));
        Assert.Empty(mpv.Calls);
        Assert.Null(p.SoundBadge);
    }

    // ---- the badge ----

    [Theory]
    [InlineData("spdif-truehd", "Dolby TrueHD + Dolby Atmos", SoundBadge.Atmos)]
    [InlineData("spdif-eac3", "Dolby Digital Plus + Dolby Atmos", SoundBadge.Atmos)]
    [InlineData("spdif-dtshd", "DTS-HD MA + DTS:X", SoundBadge.DtsX)]
    [InlineData("spdif-dtshd", "DTS-HD MA + DTS:X IMAX", SoundBadge.DtsX)]
    [InlineData("spdif-truehd", null, null)]
    [InlineData("spdif-dtshd", "DTS-HD MA", null)]
    [InlineData("s16", "Dolby TrueHD + Dolby Atmos", null)] // decoded: the PC played it as PCM, Atmos is gone
    [InlineData(null, "Dolby TrueHD + Dolby Atmos", null)]
    public void The_badge_shows_only_Atmos_or_DTS_X_while_bitstreaming(string? format, string? profile, string? badge) =>
        Assert.Equal(badge, SoundBadge.For(format, profile));

    [Fact]
    public void The_player_reads_the_badge_when_the_sound_starts_and_drops_it_on_the_fallback()
    {
        var (p, mpv, _) = Passing();
        using (p)
        {
            int changed = 0;
            p.TracksChanged += (_, _) => changed++;
            mpv.Properties["aid"] = "1";
            mpv.Properties["current-ao"] = "wasapi";
            mpv.Properties["audio-out-params/format"] = "spdif-truehd";
            mpv.Properties["current-tracks/audio/codec-profile"] = "Dolby TrueHD + Dolby Atmos";
            p.Handle(new MpvEvent(MpvEventId.PlaybackRestart));
            Assert.Equal("Dolby Atmos", p.SoundBadge);
            Assert.Equal(1, changed);

            p.FallBackToPcm("test");
            Assert.Null(p.SoundBadge);
        }
    }

    private sealed class ReadOnlyAudio(string? id, IReadOnlyList<AudioDevice> devices) : IAudio
    {
        public string? DefaultPlaybackId() => id;
        public IReadOnlyList<AudioDevice> PlaybackDevices() => devices;
        public void SetDefault(string id) => throw new InvalidOperationException("never changed here");
        public string? DefaultCommunicationsId() => null;
        public void SetDefaultCommunications(string id) => throw new InvalidOperationException("never changed here");
    }
}
