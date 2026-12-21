using Couch.Core.Audio.Surround;
using Couch.Core.Settings;
using Couch.Tests.Fakes;
using Couch.Tv.WebOs;

namespace Couch.Tests.Audio;

public sealed class SurroundTvFollowTests
{
    private sealed class FakeWatch : ITvVolumeWatch
    {
        public bool Disposed;
        public event Action<TvVolume>? Changed;
        public void Say(int level, bool muted = false) => Changed?.Invoke(new TvVolume(level, muted, "external_arc"));
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSession : ISurroundSession
    {
        public readonly List<string> Follows = [];
        public string VirtualDeviceId => "cable";
        public void SetFollow(double db, bool muted) => Follows.Add($"{db:0.0}{(muted ? " muted" : "")}");
        public void Dispose() { }
    }

    private readonly List<string> _log = [];
    private bool _on = true;
    private int _at = 8;
    private string _step = "1";
    private CouchSettings Settings() => new() { SurroundFollowTv = _on, SurroundTvVolumeAt = _at, SurroundDbPerTvStep = _step };
    private readonly List<FakeWatch> _watches = [];

    private SurroundTvFollow Follow() => new(() => { var w = new FakeWatch(); _watches.Add(w); return w; },
        Settings, at => _at = at, ListSink.Logger(_log));

    [Fact]
    public void The_surround_speakers_move_with_each_step_of_the_remote_and_mute_with_the_TV()
    {
        using var f = Follow();
        var s = new FakeSession();
        f.OnPlaying(s);
        var w = Assert.Single(_watches);

        w.Say(8);
        w.Say(10);
        w.Say(10); // the TV repeats itself: nothing changes
        w.Say(5);
        w.Say(5, muted: true);
        Assert.Equal(["0.0", "1.9", "-4.1", "-4.1 muted"], s.Follows);
        Assert.Contains(_log, l => l.Contains("TV volume 10 (external_arc), matched at 8: surround speakers +1.9 dB"));

        f.OnPlaying(null);
        Assert.True(w.Disposed);
        w.Say(20); // after the film: ignored
        Assert.Equal(4, s.Follows.Count);
    }

    [Fact]
    public void Not_matched_yet_the_first_volume_heard_becomes_the_match_and_the_next_film_starts_where_the_last_left()
    {
        _at = 0;
        _step = "0.5";
        using var f = Follow();
        var first = new FakeSession();
        f.OnPlaying(first);
        _watches[0].Say(12);
        Assert.Equal(12, _at);
        _watches[0].Say(16);
        Assert.Equal(["0.0", "2.5"], first.Follows);
        f.OnPlaying(null);

        var next = new FakeSession();
        f.OnPlaying(next);
        Assert.Equal(["2.5"], next.Follows); // at once, before the TV answers
    }

    [Fact]
    public void The_speakers_follow_in_proportion_all_the_way_down_and_the_zeros_line_up()
    {
        _at = 13;
        _step = "1.5";
        using var f = Follow();
        var s = new FakeSession();
        f.OnPlaying(s);
        foreach (int v in new[] { 13, 12, 5, 4, 1, 0, 1 }) _watches[0].Say(v);
        Assert.Equal(["0.0", "-1.5", "-15.0", "-17.7", "-32.3", "-60.0 muted", "-32.3"], s.Follows);

        // Quieter at every step down, whatever the match and step; no change where they were matched, even at 2.
        foreach (int at in new[] { 2, 8, 13, 40 })
            foreach (double step in new[] { 0.5, 1, 2 })
            {
                Assert.Equal(0, SurroundTvFollow.OffsetDb(at, at, step));
                for (int v = 1; v <= at; v++)
                    Assert.True(SurroundTvFollow.OffsetDb(v - 1, at, step) <= SurroundTvFollow.OffsetDb(v, at, step), $"{v} at {at}, {step} dB");
            }
    }

    [Fact]
    public void A_match_taken_back_is_taken_from_what_the_TV_says_next_not_from_the_last_film()
    {
        using var f = Follow();
        f.OnPlaying(new FakeSession());
        _watches[0].Say(20);
        f.OnPlaying(null);

        _at = 0; // "Matched at TV volume" set back to not matched, and the TV turned since
        var next = new FakeSession();
        f.OnPlaying(next);
        Assert.Empty(next.Follows);
        _watches[1].Say(12);
        Assert.Equal(12, _at);

        // The same volume as the last film's is heard too.
        f.OnPlaying(null);
        _at = 0;
        var third = new FakeSession();
        f.OnPlaying(third);
        _watches[2].Say(12);
        Assert.Equal(12, _at);
        Assert.Equal(["0.0"], third.Follows);
    }

    [Fact]
    public void A_silent_TV_is_never_taken_as_the_match()
    {
        _at = 0;
        using var f = Follow();
        var s = new FakeSession();
        f.OnPlaying(s);
        _watches[0].Say(0);
        _watches[0].Say(9, muted: true);
        Assert.Equal(0, _at);
        _watches[0].Say(9);
        Assert.Equal(9, _at);
        Assert.Equal(["-60.0 muted", "-60.0 muted", "0.0"], s.Follows);
    }

    [Fact]
    public void Off_it_never_listens_and_the_change_has_limits()
    {
        _on = false;
        using (var f = Follow()) f.OnPlaying(new FakeSession());
        Assert.Empty(_watches);

        Assert.Equal(-60, SurroundTvFollow.OffsetDb(0, 60, 1));
        Assert.Equal(12, SurroundTvFollow.OffsetDb(100, 8, 2));
        Assert.Equal(1, SurroundTvFollow.ParseStep("nonsense"));
        Assert.Equal(1.5, SurroundTvFollow.ParseStep("1.5"));
    }

    [Fact]
    public void The_follow_moves_only_the_surround_speakers()
    {
        var mix = new SurroundMix { HeadroomDb = 0, FollowDb = -6 };
        var m = new SurroundMixer(SurroundLayout.From(6, SurroundLayout.FivePointOneSide), mix, 2, 2, 2);
        Assert.Equal(1f, m.Gain(SurroundOutput.Front, 0, SurroundBus.FrontLeft));
        Assert.Equal(0.501, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft), 3);
        Assert.Equal(0.501, m.Gain(SurroundOutput.Right, 0, SurroundBus.SurroundRight), 3);
        m.SetMix(mix with { FollowMuted = true });
        Assert.Equal(0f, m.Gain(SurroundOutput.Left, 0, SurroundBus.SurroundLeft));
        Assert.Equal(1f, m.Gain(SurroundOutput.Front, 0, SurroundBus.FrontLeft));
    }

    [Fact]
    public void The_TVs_volume_answer_is_read_in_both_shapes()
    {
        // the owner's LG with the soundbar on ARC, 2026-12-13 (trimmed).
        var now = System.Text.Json.JsonDocument.Parse("""
            {"returnValue":true,"volumeStatus":{"soundOutput":"external_arc","volume":9,"cause":"volumeUp","muteStatus":false,"maxVolume":100}}
            """).RootElement;
        Assert.Equal(new TvVolume(9, false, "external_arc"), WebOsProtocol.Volume(now));
        var older = System.Text.Json.JsonDocument.Parse("""{"returnValue":true,"scenario":"mastervolume_tv_speaker","volume":14,"muted":true}""").RootElement;
        Assert.Equal(new TvVolume(14, true, "mastervolume_tv_speaker"), WebOsProtocol.Volume(older));
        Assert.Null(WebOsProtocol.Volume(System.Text.Json.JsonDocument.Parse("""{"returnValue":true}""").RootElement));
        Assert.Contains("\"type\":\"subscribe\"", WebOsProtocol.Subscribe("volume", WebOsProtocol.GetVolume));
    }
}
