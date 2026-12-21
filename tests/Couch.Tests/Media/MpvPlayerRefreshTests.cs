using Couch.Core.Displays;
using Couch.Core.Settings;
using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Shell.Pages.Media;
using Couch.Tests.Fakes;

namespace Couch.Tests.Media;

/// <summary>P8 in mpv's terms: a file opened paused, its frame rate, and the shell's hook over the real switcher.</summary>
public class MpvPlayerRefreshTests
{
    private readonly FakeMpv _mpv = new();
    private readonly List<string> _log = [];

    private MpvPlayer Player() => new(_mpv, new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);

    [Fact]
    public void Opening_held_paused_sets_pause_before_the_file_loads_and_reports_paused()
    {
        using var p = Player();
        var states = new List<PlayerState>();
        p.StateChanged += (_, s) => states.Add(s);

        ((IPlayer)p).Open(@"D:\movies\Alien.mkv", null, paused: true);

        int pause = _mpv.Calls.IndexOf("set pause=yes"), load = _mpv.Calls.FindIndex(c => c.StartsWith("command loadfile"));
        Assert.True(pause >= 0 && pause < load, string.Join("\n", _mpv.Calls));
        _mpv.Properties["container-fps"] = "23.976024";
        p.Handle(new MpvEvent(MpvEventId.FileLoaded));
        Assert.Equal(PlayerState.Paused, states[^1]);
        Assert.Contains("player: frame rate 23.976 fps; held paused", _log);
    }

    [Fact]
    public void Opening_as_before_still_plays_at_once()
    {
        using var p = Player();
        p.Open(@"D:\movies\Alien.mkv");
        Assert.Contains("set pause=no", _mpv.Calls);
    }

    [Theory]
    [InlineData("23.976024", null, 23.976024)]
    [InlineData(null, "25.000", 25.0)]       // no container rate: the measured one
    [InlineData("0", "29.97", 29.97)]
    [InlineData(null, null, null)]
    [InlineData("nope", "inf", null)]
    public void The_frame_rate_is_the_container_rate_else_the_measured_one(string? container, string? estimated, double? expected)
    {
        using var p = Player();
        if (container is not null) _mpv.Properties["container-fps"] = container;
        if (estimated is not null) _mpv.Properties["estimated-vf-fps"] = estimated;
        Assert.Equal(expected, p.FrameRate);
    }

    [Fact]
    public async Task The_shell_hook_switches_waits_and_restores_through_the_switcher()
    {
        var w = new FakeWorld(TestPc.After(new CouchSettings { MatchRefreshRate = true, RefreshMatchPauseSeconds = 0 }));
        var switcher = new RefreshRateSwitcher(() => w.Settings, () => w.Modes, () => true, w.Files, () => w.Paths.RefreshRate, w.Log);
        var hook = new RefreshRateHook(switcher, () => w.Settings.RefreshMatchPauseSeconds, w.Log);
        string? note = null;

        Assert.True(hook.Wanted());
        var r = await hook.SwitchAsync(23.976, "Alien (1979)", n => note = n);
        Assert.True(r.Changed);
        Assert.Equal("Matching the TV to 23.976 Hz", note);
        Assert.Equal(RefreshRate.Ntsc(24), w.Modes.Tv.Current.Rate);

        await hook.RestoreAsync("the player closed");
        Assert.Equal(RefreshRate.Whole(60), w.Modes.Tv.Current.Rate);
    }
}
