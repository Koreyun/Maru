using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Video;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;
using Couch.Tests.Media;

namespace Couch.Tests.Video;

/// <summary>
/// RTX Video Super Resolution and RTX Video HDR in the player:
/// when they apply, the d3d11vpp filter they become, the player adding and removing it, and the
/// installed libmpv accepting the filter's names (vo=null, ao=null, mute, volume 0: no window, no sound).
/// </summary>
public class RtxVideoTests
{
    private static readonly GpuInfo Rtx3070 = new("NVIDIA GeForce RTX 3070", GpuInfo.NvidiaVendor);
    private static readonly GpuInfo Gtx1080 = new("NVIDIA GeForce GTX 1080", GpuInfo.NvidiaVendor);
    private static readonly GpuInfo Radeon = new("AMD Radeon RX 7900 XTX (RTX in name)", 0x1002);

    private static RtxVideoInput Input(bool sharpen = true, bool hdr = true, GpuInfo? gpu = null, int w = 1920, int h = 1080,
        int outW = 3840, int outH = 2160, bool sourceHdr = false, bool screenHdr = true) =>
        new(sharpen, hdr, gpu ?? Rtx3070, w, h, outW, outH, sourceHdr, screenHdr);

    [Fact]
    public void Both_settings_start_off()
    {
        var s = TestPc.Settings;
        Assert.False(s.RtxVideoSuperResolution);
        Assert.False(s.RtxVideoHdr);
        Assert.False(RtxVideo.Decide(Input(sharpen: false, hdr: false)).Any);
    }

    [Fact]
    public void Only_an_NVIDIA_RTX_card_gets_it()
    {
        Assert.True(Rtx3070.IsNvidiaRtx);
        Assert.False(Gtx1080.IsNvidiaRtx);
        Assert.False(Radeon.IsNvidiaRtx);
        Assert.False(RtxVideo.Decide(Input(gpu: Gtx1080)).Any);
        Assert.False(RtxVideo.Decide(Input(gpu: Radeon)).Any);
        Assert.Contains("not known", RtxVideo.Decide(new RtxVideoInput(true, true, null, 1920, 1080, 3840, 2160, false, true)).Why);
    }

    [Fact]
    public void Sharpening_only_when_the_film_is_smaller_than_the_screen()
    {
        var hd = RtxVideo.Decide(Input(hdr: false));
        Assert.True(hd.Sharpen);
        Assert.Equal(2, hd.Scale);
        Assert.Equal("@maru-rtx:d3d11vpp=scaling-mode=nvidia:scale=2", hd.Filter);

        var uhd = RtxVideo.Decide(Input(hdr: false, w: 3840, h: 2160));
        Assert.False(uhd.Any);
        Assert.Contains("not smaller", uhd.Why);
        Assert.Null(uhd.Filter);

        // A scope film (1920 x 800) fits by width: 2x, not 2.7x.
        Assert.Equal(2, RtxVideo.Decide(Input(hdr: false, h: 800)).Scale);
        // 480p to 4K stops at NVIDIA's 4x.
        Assert.Equal(RtxVideo.MaxScale, RtxVideo.Decide(Input(hdr: false, w: 640, h: 480)).Scale);
        Assert.Equal(1.5, RtxVideo.Decide(Input(hdr: false, w: 1280, h: 720, outW: 1920, outH: 1080)).Scale);
        Assert.False(RtxVideo.Decide(Input(hdr: false, w: 0, h: 0)).Sharpen);
    }

    [Fact]
    public void HDR_only_for_SDR_films_on_a_screen_in_HDR()
    {
        var sdr = RtxVideo.Decide(Input(sharpen: false));
        Assert.True(sdr.Hdr);
        Assert.Equal("@maru-rtx:d3d11vpp=nvidia-true-hdr=yes", sdr.Filter);

        Assert.Contains("already HDR", RtxVideo.Decide(Input(sharpen: false, sourceHdr: true)).Why);
        Assert.False(RtxVideo.Decide(Input(sharpen: false, sourceHdr: true)).Any);
        Assert.Contains("not in HDR", RtxVideo.Decide(Input(sharpen: false, screenHdr: false)).Why);
        Assert.False(RtxVideo.Decide(Input(sharpen: false, screenHdr: false)).Any);
    }

    [Fact]
    public void Both_together_are_one_filter()
    {
        var both = RtxVideo.Decide(Input());
        Assert.Equal("@maru-rtx:d3d11vpp=scaling-mode=nvidia:scale=2:nvidia-true-hdr=yes", both.Filter);
        Assert.Contains("sharpen: 1920 x 1080 to 3840 x 2160", both.Why);
        Assert.Contains("hdr: SDR film on a screen in HDR", both.Why);
    }

    [Theory]
    [InlineData("pq", true)]
    [InlineData("hlg", true)]
    [InlineData("bt.1886", false)]
    [InlineData("srgb", false)]
    [InlineData(null, false)]
    public void HDR_films_are_told_by_their_transfer(string? gamma, bool hdr) => Assert.Equal(hdr, RtxVideo.IsHdrGamma(gamma));

    [Fact]
    public void The_screens_are_in_HDR_only_when_every_screen_in_use_is()
    {
        Assert.True(RtxVideo.ScreensInHdr([new HdrScreen(1, true, true, "HISENSE")]));
        Assert.False(RtxVideo.ScreensInHdr([new HdrScreen(1, true, true, "LG"), new HdrScreen(2, false, false, "AOC")]));
        Assert.False(RtxVideo.ScreensInHdr([]));
    }

    // ---- in the player (a fake mpv) ----

    private static (MpvPlayer Player, FakeMpv Mpv, List<string> Log) Player(RtxVideoSetup? rtx)
    {
        var mpv = new FakeMpv();
        var log = new List<string>();
        var p = new MpvPlayer(mpv, new MpvPlayerOptions { Rtx = rtx }, ListSink.Logger(log), startEventThread: false);
        mpv.Properties["video-params/w"] = "1920";
        mpv.Properties["video-params/h"] = "1080";
        mpv.Properties["video-params/gamma"] = "bt.1886";
        mpv.Properties["display-width"] = "3840";
        mpv.Properties["display-height"] = "2160";
        mpv.Calls.Clear();
        return (p, mpv, log);
    }

    [Fact]
    public void The_old_picture_going_away_does_not_decide_for_the_next_film()
    {
        var (p, mpv, _) = Player(new RtxVideoSetup(true, true, Rtx3070, () => true));
        using (p)
        {
            p.Open(@"D:\Shows\Next episode.mkv");
            mpv.Properties.Remove("video-params/w");
            mpv.Properties.Remove("video-params/h");
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig)); // no picture yet
            mpv.Properties["video-params/w"] = "1920";
            mpv.Properties["video-params/h"] = "1080";
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
            Assert.Single(mpv.Calls, c => c.Contains("vf | add"));
            Assert.Contains(mpv.Calls, c => c.Contains("scaling-mode=nvidia:scale=2"));
        }
    }

    [Fact]
    public void The_player_adds_the_filter_once_per_film_and_takes_it_away_for_the_next()
    {
        var (p, mpv, log) = Player(new RtxVideoSetup(true, true, Rtx3070, () => true));
        using (p)
        {
            p.Open(@"D:\Films\Old film (1999).mkv");
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig)); // the filter itself reconfigures the video: decided once
            Assert.Single(mpv.Calls, c => c == "command vf | add | @maru-rtx:d3d11vpp=scaling-mode=nvidia:scale=2:nvidia-true-hdr=yes");
            Assert.True(p.RtxApplied);
            Assert.Contains(log, l => l.Contains("rtx video on NVIDIA GeForce RTX 3070: sharpen: 1920 x 1080 to 3840 x 2160"));

            mpv.Calls.Clear();
            p.Open(@"D:\Films\New film (2024).mkv");
            Assert.Contains("command vf | remove | @maru-rtx", mpv.Calls);
            mpv.Properties["video-params/w"] = "3840";
            mpv.Properties["video-params/h"] = "2160";
            mpv.Properties["video-params/gamma"] = "pq";
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
            Assert.DoesNotContain(mpv.Calls, c => c.Contains("vf | add"));
            Assert.False(p.RtxApplied);
        }
    }

    [Fact]
    public void Without_the_settings_or_on_another_card_nothing_is_added()
    {
        foreach (var rtx in new RtxVideoSetup?[] { null, new(false, false, Rtx3070, () => true), new(true, true, Gtx1080, () => true) })
        {
            var (p, mpv, _) = Player(rtx);
            using (p)
            {
                p.Open(@"D:\Films\Old film (1999).mkv");
                p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
                Assert.DoesNotContain(mpv.Calls, c => c.Contains("vf |"));
            }
        }
    }

    [Fact]
    public void The_screens_HDR_state_is_read_per_film_and_a_failed_read_counts_as_off()
    {
        var (p, mpv, log) = Player(new RtxVideoSetup(false, true, Rtx3070, () => throw new InvalidOperationException("no display config")));
        using (p)
        {
            p.Open(@"D:\Films\Old film (1999).mkv");
            p.Handle(new MpvEvent(MpvEventId.VideoReconfig));
            Assert.DoesNotContain(mpv.Calls, c => c.Contains("vf |"));
            Assert.Contains(log, l => l.Contains("HDR state could not be read"));
        }
    }

    // ---- the real libmpv accepts the names ----

    /// <summary>A silent, windowless mpv: vo=null, ao=null, mute, volume 0, no config, no file.</summary>
    private static LibMpv Silent()
    {
        var mpv = LibMpv.Create(LibMpvFactAttribute.Path);
        foreach (var (name, value) in new[] { ("vo", "null"), ("ao", "null"), ("mute", "yes"), ("volume", "0"), ("config", "no"), ("terminal", "no"), ("input-default-bindings", "no"), ("idle", "yes") })
            mpv.SetOption(name, value);
        mpv.Initialize();
        return mpv;
    }

    [LibMpvFact]
    public void The_installed_libmpv_knows_d3d11vpps_RTX_options()
    {
        using var mpv = Silent();
        string filter = RtxVideo.Decide(Input()).Filter!;
        mpv.Command("vf", "add", filter);
        Assert.Contains("d3d11vpp", mpv.GetProperty("vf") ?? "");
        mpv.Command("vf", "remove", RtxVideoPlan.Label);
        Assert.DoesNotContain("d3d11vpp", mpv.GetProperty("vf") ?? "");

        mpv.SetProperty("vf", RtxVideo.Decide(Input(sharpen: false)).Filter!);
        mpv.SetProperty("vf", RtxVideo.Decide(Input(hdr: false)).Filter!);
        mpv.SetProperty("vf", "");

        // The check is real: a wrong name or value is refused.
        Assert.Throws<MpvException>(() => mpv.Command("vf", "add", "@x:d3d11vpp=scaling-mode=geforce"));
        Assert.Throws<MpvException>(() => mpv.Command("vf", "add", "@x:d3d11vpp=rtx-hdr=yes"));
        Assert.Throws<MpvException>(() => mpv.Command("vf", "add", "@x:no-such-filter"));
    }

    [LibMpvFact]
    public void The_installed_libmpv_knows_the_passthrough_options()
    {
        using var mpv = Silent();
        mpv.SetProperty("audio-spdif", "ac3,eac3,truehd,dts,dts-hd");
        Assert.Equal("ac3,eac3,truehd,dts,dts-hd", mpv.GetProperty("audio-spdif"));
        mpv.SetProperty("audio-exclusive", "yes");
        Assert.Equal("yes", mpv.GetProperty("audio-exclusive"));
        mpv.SetProperty("audio-spdif", "");
        mpv.SetProperty("audio-exclusive", "no");
    }
}
