using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>Records what the player asks of mpv and answers properties from a dictionary. No DLL, no sound.</summary>
public sealed class FakeMpv : IMpv
{
    public List<string> Calls { get; } = [];
    public Dictionary<string, string> Properties { get; } = [];
    public bool Disposed { get; private set; }

    // The player also calls from its own threads; a test locks Calls to read it while one may be running.
    private void Add(string call) { lock (Calls) Calls.Add(call); }

    public void SetOption(string name, string value) => Add($"option {name}={value}");
    public void Initialize() => Add("initialize");
    public void Command(params string[] args) => Add("command " + string.Join(" | ", args));
    public void SetProperty(string name, string value) => Add($"set {name}={value}");
    public string? GetProperty(string name) => Properties.GetValueOrDefault(name);
    public void ObserveProperty(ulong id, string name, MpvFormat format) => Add($"observe {id} {name} {format}");
    public void RequestLogMessages(string minLevel) => Add($"log {minLevel}");
    public MpvEvent WaitEvent(double timeoutSeconds) => new(MpvEventId.None);
    public void Wakeup() { }
    public void Dispose() => Disposed = true;

    public void AddTrack(int index, string type, int id, string? lang = null, string? title = null, string? codec = null,
        bool selected = false, bool forced = false, bool external = false, bool isDefault = false, int? channels = null)
    {
        string p = $"track-list/{index}/";
        Properties["track-list/count"] = (index + 1).ToString();
        Properties[p + "type"] = type;
        Properties[p + "id"] = id.ToString();
        if (lang is not null) Properties[p + "lang"] = lang;
        if (title is not null) Properties[p + "title"] = title;
        if (codec is not null) Properties[p + "codec"] = codec;
        Properties[p + "selected"] = selected ? "yes" : "no";
        Properties[p + "forced"] = forced ? "yes" : "no";
        Properties[p + "external"] = external ? "yes" : "no";
        Properties[p + "default"] = isDefault ? "yes" : "no";
        if (channels is not null) Properties[p + "demux-channel-count"] = channels.ToString()!;
    }
}

public class MpvPlayerTests
{
    private readonly FakeMpv _mpv = new();
    private readonly List<string> _log = [];

    private MpvPlayer Player(MpvPlayerOptions? options = null) =>
        new(_mpv, options ?? new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);

    [Fact]
    public void The_log_says_whether_each_film_is_HDR_or_SDR_once()
    {
        using var p = Player();
        _mpv.Properties["video-params/gamma"] = "pq";
        _mpv.Properties["video-params/primaries"] = "bt.2020";
        p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
        p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
        Assert.Single(_log, l => l.StartsWith("player: HDR picture (gamma pq, primaries bt.2020"));
        _mpv.Properties["video-params/gamma"] = "bt.1886";
        p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
        Assert.Contains(_log, l => l.StartsWith("player: SDR picture (gamma bt.1886"));
    }

    [Fact]
    public void Lost_frames_are_logged_at_most_every_ten_seconds_and_only_when_there_are_some()
    {
        using var p = Player();
        var now = new DateTime(2026, 12, 21, 23, 0, 0, DateTimeKind.Utc);
        p.UtcNow = () => now;
        void At(double seconds, int dropped)
        {
            now = now.AddSeconds(seconds);
            _mpv.Properties["frame-drop-count"] = dropped.ToString();
            p.Handle(Prop(1, 60.0));
        }
        At(0, 0);
        At(10, 0);
        Assert.DoesNotContain(_log, l => l.Contains("frames lost"));
        At(5, 7);
        Assert.DoesNotContain(_log, l => l.Contains("frames lost"));
        At(5, 9);
        Assert.Single(_log, l => l.Contains("in the last 10 s: 9 dropped, 0 dropped by the decoder, 0 shown late"));
        At(10, 9);
        Assert.Single(_log, l => l.Contains("frames lost"));
        At(10, 2); // another file: its count starts again
        Assert.Contains(_log, l => l.Contains("in the last 10 s: 2 dropped"));
    }

    internal static MpvEvent Prop(ulong id, object? value) => new(MpvEventId.PropertyChange, ReplyUserdata: id) { PropertyValue = value };

    private void SampleTracks()
    {
        _mpv.AddTrack(0, "video", 1, codec: "hevc", selected: true);
        _mpv.AddTrack(1, "audio", 1, lang: "eng", codec: "truehd", selected: true, isDefault: true, channels: 8);
        _mpv.AddTrack(2, "audio", 2, lang: "eng", title: "Commentary", codec: "ac3", channels: 2);
        _mpv.AddTrack(3, "sub", 1, lang: "eng", title: "Forced", codec: "subrip", forced: true);
        _mpv.AddTrack(4, "sub", 2, lang: "deu", codec: "hdmv_pgs_subtitle");
        _mpv.AddTrack(5, "sub", 3, lang: "fre", codec: "ass", external: true);
    }

    [Fact]
    public void Starts_mpv_with_the_shell_in_charge_of_input_and_hdr_passthrough_on()
    {
        using var p = Player(new MpvPlayerOptions { WindowHandle = 0x1234 });

        Assert.Contains("option input-default-bindings=no", _mpv.Calls);
        Assert.Contains("option osc=no", _mpv.Calls);
        Assert.Contains("option config=no", _mpv.Calls);
        Assert.Contains("option vo=gpu-next,gpu", _mpv.Calls); // gpu-next for HDR, mpv's own fallback after the comma
        Assert.Contains("option gpu-api=d3d11", _mpv.Calls);
        Assert.Contains("option hwdec=auto-safe", _mpv.Calls);
        Assert.Contains("option osd-level=0", _mpv.Calls);
        Assert.Contains("option ytdl=no", _mpv.Calls);
        Assert.Contains("option target-colorspace-hint=yes", _mpv.Calls);
        Assert.DoesNotContain(_mpv.Calls, c => c.StartsWith("option audio-spdif")); // passthrough is off by default
        Assert.Contains("option wid=4660", _mpv.Calls);
        Assert.Equal("initialize", _mpv.Calls.First(c => !c.StartsWith("option")));
        Assert.Contains("observe 1 time-pos Double", _mpv.Calls);
        Assert.Contains("observe 4 track-list None", _mpv.Calls);
        Assert.Contains(_log, l => l.StartsWith("player: mpv options:") && l.Contains("target-colorspace-hint=yes"));
    }

    [Fact]
    public void Workarounds_can_be_switched_off_and_extra_options_come_last()
    {
        using var p = Player(new MpvPlayerOptions
        {
            HdrPassthrough = false,
            IgnoreUserMpvConfig = false,
            SubtitleLanguages = "eng",
            Extra = new Dictionary<string, string> { ["vo"] = "gpu" },
        });

        Assert.Contains("option target-colorspace-hint=no", _mpv.Calls);
        Assert.Contains("option config=yes", _mpv.Calls);
        Assert.Contains("option slang=eng", _mpv.Calls);
        Assert.Equal("option vo=gpu", _mpv.Calls.Last(c => c.StartsWith("option vo=")));
        Assert.DoesNotContain(_mpv.Calls, c => c.StartsWith("option wid"));
    }

    [Fact]
    public void Open_with_a_resume_point_sets_start_then_loads_the_file()
    {
        using var p = Player();
        var states = new List<PlayerState>();
        p.StateChanged += (_, s) => states.Add(s);

        p.Open(@"D:\Films\Alien (1979).mkv", TimeSpan.FromSeconds(1234.5));

        var tail = _mpv.Calls.SkipWhile(c => !c.StartsWith("set start")).ToList();
        Assert.Equal(["set start=1234.5", "set pause=no", @"command loadfile | D:\Films\Alien (1979).mkv | replace"], tail);
        Assert.Equal(PlayerState.Loading, p.State);
        Assert.Equal([PlayerState.Loading], states);
        Assert.Contains(_log, l => l.Contains("player: open D:\\Films\\Alien (1979).mkv at 20:34"));
    }

    [Fact]
    public void Open_without_a_resume_point_starts_at_the_beginning()
    {
        using var p = Player();
        p.Open(@"D:\a.mkv");
        Assert.Contains("set start=none", _mpv.Calls);
    }

    [Fact]
    public void Loaded_file_plays_and_reports_position_and_duration()
    {
        using var p = Player();
        SampleTracks();
        var positions = new List<(TimeSpan, TimeSpan?)>();
        p.PositionChanged += (_, e) => positions.Add(e);
        p.Open(@"D:\a.mkv");

        p.Handle(Prop(2, 6000.0));
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Prop(1, 12.25));

        Assert.Equal(PlayerState.Playing, p.State);
        Assert.Equal(TimeSpan.FromSeconds(6000), p.Duration);
        Assert.Equal(TimeSpan.FromSeconds(12.25), p.Position);
        Assert.Equal([(TimeSpan.FromSeconds(12.25), (TimeSpan?)TimeSpan.FromSeconds(6000))], positions);
        Assert.Contains(_log, l => l.Contains("player: playing D:\\a.mkv (1:40:00, 2 audio, 3 subtitle track(s))"));
    }

    [Fact]
    public void Pause_and_play_follow_mpv_pause_property()
    {
        using var p = Player();
        p.Open(@"D:\a.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));

        p.Pause();
        Assert.Contains("set pause=yes", _mpv.Calls);
        p.Handle(Prop(3, true));
        Assert.Equal(PlayerState.Paused, p.State);

        p.TogglePause();
        Assert.Equal("set pause=no", _mpv.Calls[^1]);
        p.Handle(Prop(3, false));
        Assert.Equal(PlayerState.Playing, p.State);
    }

    [Fact]
    public void Seek_and_track_choice_map_to_mpv_commands_and_properties()
    {
        using var p = Player();
        p.Seek(TimeSpan.FromMinutes(10));
        p.SeekBy(TimeSpan.FromSeconds(-10));
        p.SelectAudio(2);
        p.SelectSubtitle(3);
        p.SelectSubtitle(null);
        p.Stop();

        Assert.Equal(["command seek | 600 | absolute+exact", "command seek | -10 | relative+exact", "set aid=2", "set sid=3", "set sid=no", "command stop"],
            _mpv.Calls.TakeLast(6));
        p.Seek(TimeSpan.FromSeconds(90), exact: false); // a scrub's preview
        p.SetSpeed(1.5);
        p.SetSubtitleSize("large");
        Assert.Equal(["command seek | 90 | absolute+keyframes", "set speed=1.5", $"set sub-font-size={MpvPlayerOptions.SubtitleFontSize("large")}"], _mpv.Calls.TakeLast(3));
        Assert.Equal("44", MpvPlayerOptions.SubtitleFontSize("large"));
        Assert.Contains(_log, l => l == "player: subtitles off (was Idle at 0:00)");
    }

    [Fact]
    public void Tracks_are_split_by_kind_with_their_flags()
    {
        using var p = Player();
        SampleTracks();
        int changes = 0;
        p.TracksChanged += (_, _) => changes++;

        p.Handle(Prop(4, null));
        p.Handle(Prop(4, null)); // same list again: no second event

        Assert.Equal(1, changes);
        Assert.Equal([1, 2], p.AudioTracks.Select(t => t.Id));
        Assert.Equal([1, 2, 3], p.SubtitleTracks.Select(t => t.Id));
        Assert.True(p.AudioTracks[0].IsSelected);
        Assert.True(p.SubtitleTracks[0].IsForced);
        Assert.True(p.SubtitleTracks[2].IsExternal);
        Assert.Equal(8, p.AudioTracks[0].Channels);
    }

    [Fact]
    public void Ending_reports_reason_and_last_position_for_the_resume_rules()
    {
        using var p = Player();
        var ended = new List<PlaybackEnded>();
        p.Ended += (_, e) => ended.Add(e);
        p.Open(@"D:\a.mkv");
        p.Handle(Prop(2, 3000.0));
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(Prop(1, 1500.0));

        p.Handle(Prop(1, null)); // time-pos goes away as the file closes: the last position is kept
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });

        var e = Assert.Single(ended);
        Assert.Equal(new PlaybackEnded(@"D:\a.mkv", EndReason.Stopped, TimeSpan.FromSeconds(1500), TimeSpan.FromSeconds(3000), null), e);
        Assert.Equal(PlayerState.Idle, p.State);
    }

    [Theory]
    [InlineData(MpvEndFileReason.Eof, EndReason.EndOfFile)]
    [InlineData(MpvEndFileReason.Stop, EndReason.Stopped)]
    [InlineData(MpvEndFileReason.Quit, EndReason.Stopped)]
    [InlineData(MpvEndFileReason.Error, EndReason.Error)]
    public void End_reasons(MpvEndFileReason mpv, EndReason expected)
    {
        using var p = Player();
        PlaybackEnded? ended = null;
        p.Ended += (_, e) => ended = e;
        p.Open(@"D:\a.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));

        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = mpv, EndError = -13 });

        Assert.Equal(expected, ended!.Reason);
        Assert.Equal(expected == EndReason.Error ? "The file could not be opened. It may be damaged, or its drive may not be connected. (mpv error -13)" : null, ended.Error);

    }

    [Fact]
    public void Opening_the_next_file_ends_the_current_one_but_stays_loading()
    {
        using var p = Player();
        p.Open(@"D:\e1.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));

        p.Open(@"D:\e2.mkv");
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });

        Assert.Equal(PlayerState.Loading, p.State);
    }

    [Fact]
    public void Mpv_errors_go_to_the_log_as_warnings()
    {
        using var p = Player();
        p.Handle(new MpvEvent(MpvEventId.LogMessage) { LogLevel = "error", LogText = "ffmpeg: file is broken" });
        Assert.Contains("mpv: ffmpeg: file is broken", _log);
    }

    [Fact]
    public void Dispose_destroys_mpv()
    {
        var p = Player();
        p.Dispose();
        p.Dispose();
        Assert.True(_mpv.Disposed);
    }
}

public class MpvTrackListTests
{
    [Fact]
    public void Reads_tracks_from_sub_properties()
    {
        var mpv = new FakeMpv();
        mpv.AddTrack(0, "audio", 1, lang: "jpn", codec: "flac", selected: true, channels: 6);
        mpv.AddTrack(1, "sub", 1, lang: "eng", title: "Signs & Songs", codec: "ass", isDefault: true);
        mpv.AddTrack(2, "weird", 9);

        var tracks = MpvTrackList.Read(mpv.GetProperty);

        Assert.Equal(2, tracks.Count);
        Assert.Equal(new MediaTrack(1, TrackKind.Audio, null, "jpn", "flac", false, false, false, true, 6), tracks[0]);
        Assert.Equal(new MediaTrack(1, TrackKind.Subtitle, "Signs & Songs", "eng", "ass", true, false, false, false, null), tracks[1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("nonsense")]
    public void No_file_means_no_tracks(string? count)
    {
        var props = new Dictionary<string, string>();
        if (count is not null) props["track-list/count"] = count;
        Assert.Empty(MpvTrackList.Read(props.GetValueOrDefault));
    }

    [Theory]
    [InlineData("eng", "ac3", 6, null, false, false, "English · Dolby Digital 5.1")]
    [InlineData("eng", "truehd", 8, "Commentary", false, false, "English · Dolby TrueHD 7.1 · Commentary")]
    [InlineData("eng", "opus", 3, null, false, false, "English · Opus 3 channels")]
    [InlineData("xx-nope", null, 2, null, false, false, "xx-nope · stereo")]
    public void Labels(string? lang, string? codec, int? channels, string? title, bool forced, bool external, string label) =>
        Assert.Equal(label, new MediaTrack(4, TrackKind.Audio, title, lang, codec, false, forced, external, false, channels).Label);

    // A subtitle's format (SubRip, ASS) is jargon on the couch: only language, title, forced, from a file.
    [Theory]
    [InlineData("deu", "subrip", null, true, false, "German (forced)")]
    [InlineData(null, "ass", null, false, true, "Track 4 (from a file)")]
    [InlineData("eng", "subrip", "SDH", false, false, "English · SDH")]
    public void Subtitle_labels(string? lang, string? codec, string? title, bool forced, bool external, string label) =>
        Assert.Equal(label, new MediaTrack(4, TrackKind.Subtitle, title, lang, codec, false, forced, external, false, null).Label);
}

public class LanguageNameTests
{
    [Theory]
    [InlineData("en-US", "eng", true)]
    [InlineData("es-419", "spa", true)]
    [InlineData("fre", "fr-CA", true)]
    [InlineData("en-US", "deu", false)]
    [InlineData("zzz-US", "eng", false)]
    [InlineData("und", "eng", false)]
    public void A_language_with_a_region_is_still_that_language(string a, string b, bool same) =>
        Assert.Equal(same, TrackChoice.SameLanguage(a, b));

    [Theory]
    [InlineData("eng", "English")]
    [InlineData("en", "English")]
    [InlineData("deu", "German")]
    [InlineData("ger", "German")]
    [InlineData("fre", "French")]
    [InlineData("jpn", "Japanese")]
    [InlineData("und", "und")]
    [InlineData("zzz", "zzz")]
    public void Language_codes_become_names(string code, string name) => Assert.Equal(name, MediaTrack.LanguageName(code));
}

public class LibMpvTests
{
    [Fact]
    public void The_dll_is_looked_for_in_the_setting_then_local_app_data_then_beside_couch()
    {
        var c = LibMpv.Candidates(@"E:\Tools\mpv", @"C:\Users\test\AppData\Local", @"C:\Program Files\Couch");

        Assert.Equal([
            @"E:\Tools\mpv\libmpv-2.dll",
            @"C:\Users\test\AppData\Local\Maru\mpv\libmpv-2.dll",
            @"C:\Program Files\Couch\libmpv-2.dll",
        ], c);
        Assert.Equal(@"E:\x\libmpv-2.dll", LibMpv.Candidates(@"E:\x\libmpv-2.dll", "L", "P")[0]);
        Assert.Equal(2, LibMpv.Candidates(null, "L", "P").Count);
    }
}

public class MpvPlayerMoreTests
{
    private readonly FakeMpv _mpv = new();
    private readonly List<string> _log = [];

    private MpvPlayer Player(MpvPlayerOptions? options = null) =>
        new(_mpv, options ?? new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);

    [Fact]
    public void Chapters_are_read_in_order_and_announced_with_the_tracks()
    {
        using var p = Player();
        int changes = 0;
        p.TracksChanged += (_, _) => changes++;
        _mpv.Properties["chapter-list/count"] = "3";
        _mpv.Properties["chapter-list/0/time"] = "0.000000";
        _mpv.Properties["chapter-list/1/time"] = "1200.5";
        _mpv.Properties["chapter-list/2/time"] = "600";
        p.Handle(new MpvEvent(MpvEventId.PropertyChange, ReplyUserdata: 5));
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(1200.5)], p.Chapters);
        Assert.Equal(1, changes);
        Assert.Contains("observe 5 chapter-list None", _mpv.Calls);
        Assert.Empty(MpvPlayer.ReadChapters(_ => null));
    }

    [Fact]
    public void Opening_the_next_file_reports_the_end_of_the_one_it_replaced_not_the_new_one()
    {
        using var p = Player();
        var ended = new List<PlaybackEnded>();
        p.Ended += (_, e) => ended.Add(e);
        p.Open(@"D:\Shows\S01E01.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        Assert.Equal(PlayerState.Playing, p.State);

        p.Open(@"D:\Shows\S01E02.mkv");
        // mpv ends the first file only now, with "stop", while the second is loading.
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });
        var e = Assert.Single(ended);
        Assert.Equal(@"D:\Shows\S01E01.mkv", e.Path);
        Assert.Equal(PlayerState.Loading, p.State);
        Assert.Equal(@"D:\Shows\S01E02.mkv", p.Path);

        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        Assert.Equal(PlayerState.Playing, p.State);
        // Its own end later is its own.
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Eof });
        Assert.Equal(@"D:\Shows\S01E02.mkv", ended[^1].Path);
        Assert.Equal(PlayerState.Idle, p.State);
    }

    [Fact]
    public void A_file_that_reached_its_end_as_the_next_one_opened_is_not_the_next_ones_end()
    {
        // Bug hunt 2026-12-17: E1's own end was still in mpv's queue when E2 opened, and E2 was marked watched.
        using var p = Player();
        var ended = new List<PlaybackEnded>();
        p.Ended += (_, e) => ended.Add(e);
        p.Open(@"D:\Shows\S01E01.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Open(@"D:\Shows\S01E02.mkv");
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Eof });
        Assert.Equal(@"D:\Shows\S01E01.mkv", Assert.Single(ended).Path);
        Assert.Equal(PlayerState.Loading, p.State);
    }

    [Fact]
    public void Two_files_opened_quickly_each_keep_their_own_end()
    {
        using var p = Player();
        var ended = new List<PlaybackEnded>();
        p.Ended += (_, e) => ended.Add(e);
        p.Open(@"D:\1.mkv");
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Open(@"D:\2.mkv");
        p.Open(@"D:\3.mkv");
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });
        Assert.Equal([@"D:\1.mkv", @"D:\2.mkv"], ended.Select(e => e.Path));
        Assert.Equal(PlayerState.Loading, p.State);

        // mpv never started 4 before 5 took its place: no end comes for it, and 5's own problem is 5's.
        p.Open(@"D:\4.mkv");
        p.Open(@"D:\5.mkv");
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop }); // 3's
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Error, EndError = -13 });
        Assert.Equal((@"D:\5.mkv", EndReason.Error), (ended[^1].Path, ended[^1].Reason));
        Assert.Equal(PlayerState.Idle, p.State);
    }

    [Fact]
    public void Pausing_twice_while_a_file_loads_plays_it()
    {
        using var p = Player();
        p.Open(@"D:\a.mkv");
        p.TogglePause();
        p.Handle(MpvPlayerTests.Prop(3, true));
        p.TogglePause();
        Assert.Equal("set pause=no", _mpv.Calls[^1]);
    }

    [Fact]
    public void A_position_of_the_replaced_file_is_not_taken_as_the_next_ones()
    {
        // 2026-12-08: E7 at 23:56 of 26:58 skipped its credits to E8, and E8 was saved at 23:56.
        using var p = Player();
        var positions = new List<(TimeSpan, TimeSpan?)>();
        p.PositionChanged += (_, e) => positions.Add(e);
        p.Open(@"D:\Shows\S01E07.mkv");
        p.Handle(MpvPlayerTests.Prop(2, 1618.0));
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(MpvPlayerTests.Prop(1, 1436.0));
        positions.Clear();

        p.Open(@"D:\Shows\S01E08.mkv");
        // mpv's queue still holds the first file's time-pos and duration, then its end.
        p.Handle(MpvPlayerTests.Prop(1, 1437.0));
        p.Handle(MpvPlayerTests.Prop(2, 1618.0));
        Assert.Empty(positions);
        Assert.Equal(TimeSpan.Zero, p.Position);
        Assert.Null(p.Duration);
        p.Handle(new MpvEvent(MpvEventId.EndFile) { EndReason = MpvEndFileReason.Stop });
        // Its end is logged where it stood (it said "Stopped at 0:00").
        Assert.Contains(_log, l => l == @"player: ended D:\Shows\S01E07.mkv: Stopped at 23:56 of 26:58");

        // The new file's own values count again, while it loads and once it plays.
        p.Handle(MpvPlayerTests.Prop(2, 1532.0));
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        p.Handle(MpvPlayerTests.Prop(1, 0.5));
        Assert.Equal([(TimeSpan.FromSeconds(0.5), (TimeSpan?)TimeSpan.FromSeconds(1532))], positions);
    }

    [Fact]
    public void A_stalled_stream_is_told_with_its_read_ahead_and_once_when_it_catches_up()
    {
        using var p = Player();
        var told = new List<int?>();
        p.BufferingChanged += (_, f) => told.Add(f);
        p.Handle(MpvPlayerTests.Prop(9, 30L));
        p.Handle(MpvPlayerTests.Prop(8, true));
        p.Handle(MpvPlayerTests.Prop(9, 64L));
        p.Handle(MpvPlayerTests.Prop(8, false));
        p.Handle(MpvPlayerTests.Prop(8, false));
        Assert.Equal([30, 64, null], told);
    }

    [Fact]
    public void Speed_follows_mpv()

    {
        using var p = Player();
        Assert.Equal(1, p.Speed);
        p.Handle(new MpvEvent(MpvEventId.PropertyChange, ReplyUserdata: 6) { PropertyValue = 1.25 });
        Assert.Equal(1.25, p.Speed);
    }

    [Fact]
    public void Audio_passthrough_is_a_setting_with_exclusive_mode_its_own_switch()
    {
        using (Player(new MpvPlayerOptions { AudioPassthrough = true })) { }
        Assert.Contains("option audio-spdif=ac3,eac3,dts,dts-hd,truehd", _mpv.Calls);
        Assert.DoesNotContain(_mpv.Calls, c => c.StartsWith("option audio-exclusive"));
        _mpv.Calls.Clear();
        using (Player(new MpvPlayerOptions { AudioPassthrough = true, AudioExclusive = true })) { }
        Assert.Contains("option audio-exclusive=yes", _mpv.Calls);
    }

    [Fact]
    public void An_option_this_mpv_does_not_know_is_skipped_and_logged_unless_it_is_required()
    {
        var picky = new PickyMpv("ytdl", "gpu-api");
        using (new MpvPlayer(picky, new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false)) { }
        Assert.Contains(_log, l => l.Contains("option ytdl not set"));
        Assert.Contains(_log, l => l.Contains("option gpu-api not set"));
        Assert.Throws<MpvException>(() => new MpvPlayer(new PickyMpv("vo"), new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false));
    }

    [Theory]
    [InlineData(-13, "The file could not be opened.")]
    [InlineData(-17, "The file is in a format the video player cannot read.")]
    [InlineData(-16, "The file has no picture or sound to play.")]
    [InlineData(-99, "The video player stopped while opening it.")]
    public void Mpvs_errors_are_said_in_plain_words_with_the_code_for_the_logs(int code, string start)
    {
        string text = MpvPlayer.Describe(code);
        Assert.StartsWith(start, text);
        Assert.EndsWith($"(mpv error {code})", text);
    }

    [Fact]
    public void Extra_options_for_testing_come_from_one_variable()
    {
        Assert.Equal(new Dictionary<string, string> { ["volume"] = "10", ["mute"] = "yes" },
            MpvPlayerOptions.ParseExtra(" volume=10; mute=yes ;bad;=x"));
        Assert.Empty(MpvPlayerOptions.ParseExtra(null));
        Assert.Equal("MARU_MPV_OPTIONS", MpvPlayerOptions.ExtraVariable);
    }

    private sealed class PickyMpv(params string[] unknown) : IMpv
    {
        public void SetOption(string name, string value)
        {
            if (unknown.Contains(name)) throw new MpvException($"mpv set option {name}: option not found (-5)", -5);
        }
        public void Initialize() { }
        public void Command(params string[] args) { }
        public void SetProperty(string name, string value) { }
        public string? GetProperty(string name) => null;
        public void ObserveProperty(ulong id, string name, MpvFormat format) { }
        public void RequestLogMessages(string minLevel) { }
        public MpvEvent WaitEvent(double timeoutSeconds) => new(MpvEventId.None);
        public void Wakeup() { }
        public void Dispose() { }
    }
}

public class TrackNameTests
{
    private static MediaTrack Sub(string lang, string? title, bool forced = false) =>
        new(1, TrackKind.Subtitle, title, lang, "subrip", false, forced, false, false, null);

    [Theory]
    [InlineData("ita", "Italian (Forced)", true, "Italian (forced)")]
    [InlineData("eng", "English (SDH)", false, "English · SDH")]
    [InlineData("eng", "English", false, "English")]
    [InlineData("eng", "SDH", false, "English · SDH")]
    [InlineData("eng", "Forced", true, "English (forced)")]
    [InlineData("eng", "Commentary by the director", false, "English · Commentary by the director")]
    [InlineData("eng", "English - Signs & Songs", false, "English · Signs & Songs")]
    public void A_title_that_repeats_the_language_is_not_said_twice(string lang, string title, bool forced, string expected) =>
        Assert.Equal(expected, Sub(lang, title, forced).Label);
}

public sealed class MpvSubtitleLiftTests
{
    [Fact]
    public void Subtitles_are_lifted_with_a_whole_number_margin_mpv_accepts()
    {
        var mpv = new FakeMpv();
        var log = new List<string>();
        var player = new MpvPlayer(mpv, new MpvPlayerOptions(), ListSink.Logger(log), startEventThread: false);
        player.LiftSubtitles(Couch.Media.Playback.SubtitleLift.OverBar);
        player.LiftSubtitles(Couch.Media.Playback.SubtitleLift.None);
        var sets = mpv.Calls.Where(c => c.StartsWith("set sub-margin-y=", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, sets.Count);
        Assert.All(sets, c => Assert.True(int.TryParse(c["set sub-margin-y=".Length..], out _), c));
        Assert.Equal("set sub-margin-y=40", sets[1]);
        Assert.True(int.Parse(sets[0]["set sub-margin-y=".Length..]) > 40);
    }
}
