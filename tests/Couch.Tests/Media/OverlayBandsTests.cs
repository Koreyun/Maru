using Couch.Media.Playback;
using Couch.Media.Playback.Mpv;
using Couch.Tests.Fakes;
using Xunit.Abstractions;

namespace Couch.Tests.Media;

/// <summary>
/// The overlay as mpv draws it (rc.4: the bar and panel never showed over full-screen video on
/// the TV): the picture is premultiplied BGRA of the size asked, cut into bands, and a frame
/// sends only the bands that changed, trimmed to what is drawn in them.
/// </summary>
public class OverlayBandsTests
{
    private const int W = 192, H = 108;

    private static byte[] Blank() => new byte[W * H * 4];

    /// <summary>Fills a box with a premultiplied colour (white at <paramref name="alpha"/>).</summary>
    private static byte[] Box(byte[] frame, int left, int top, int right, int bottom, byte alpha = 255)
    {
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int i = (y * W + x) * 4;
                frame[i] = frame[i + 1] = frame[i + 2] = alpha;
                frame[i + 3] = alpha;
            }
        return frame;
    }

    [Fact]
    public void Nothing_drawn_sends_nothing()
    {
        var bands = new OverlayBands(8);
        Assert.Empty(bands.Update(Blank(), W, H));
        Assert.False(bands.AnyShown);
    }

    [Fact]
    public void A_bar_at_the_bottom_sends_only_its_bands_trimmed_to_what_is_drawn()
    {
        var bands = new OverlayBands(8);
        // The bands are 13 or 14 rows: rows 90..100 are in bands 6 (81..94) and 7 (94..108).
        var updates = bands.Update(Box(Blank(), 20, 90, 172, 100), W, H);
        Assert.Equal([6, 7], updates.Select(u => u.Id));
        Assert.All(updates, u => Assert.Equal(OverlayBandChange.Show, u.Change));
        var first = updates[0].Image!;
        Assert.Equal((20, 90, 152, 4), (first.X, first.Y, first.Width, first.Height));
        Assert.Equal(W * 4, first.Stride);
        Assert.Equal((90 * W + 20) * 4, first.Offset);
        Assert.Equal((152, 4), (first.DisplayWidth, first.DisplayHeight)); // drawn pixel for pixel
        var second = updates[1].Image!;
        Assert.Equal((20, 94, 152, 6), (second.X, second.Y, second.Width, second.Height));
        Assert.True(bands.AnyShown);
    }

    [Fact]
    public void The_same_frame_again_sends_nothing_and_a_change_sends_only_its_band()
    {
        var bands = new OverlayBands(8);
        bands.Update(Box(Box(Blank(), 20, 5, 100, 12), 20, 90, 172, 100), W, H);
        Assert.Empty(bands.Update(Box(Box(Blank(), 20, 5, 100, 12), 20, 90, 172, 100), W, H));
        // The clock under the bar changes: band 7 only.
        var updates = bands.Update(Box(Box(Box(Blank(), 20, 5, 100, 12), 20, 90, 172, 100), 20, 102, 40, 106), W, H);
        var u = Assert.Single(updates);
        Assert.Equal(7, u.Id);
        Assert.Equal(OverlayBandChange.Show, u.Change);
    }

    [Fact]
    public void A_band_that_empties_is_removed_once()
    {
        var bands = new OverlayBands(8);
        bands.Update(Box(Blank(), 20, 90, 172, 100), W, H);
        var updates = bands.Update(Blank(), W, H);
        Assert.Equal([(6, OverlayBandChange.Remove), (7, OverlayBandChange.Remove)], updates.Select(u => (u.Id, u.Change)));
        Assert.False(bands.AnyShown);
        Assert.Empty(bands.Update(Blank(), W, H));
    }

    [Fact]
    public void A_scaled_frame_is_placed_and_sized_in_the_windows_pixels()
    {
        var bands = new OverlayBands(4);
        // Drawn at 192 x 108, shown twice as big, 10 pixels in from the left (a window wider than 16:9).
        var u = Assert.Single(bands.Update(Box(Blank(), 10, 2, 50, 20), W, H, x: 10, y: 0, scale: 2));
        var image = u.Image!;
        Assert.Equal((30, 4, 40, 18), (image.X, image.Y, image.Width, image.Height));
        Assert.Equal((80, 36), (image.DisplayWidth, image.DisplayHeight));
    }

    [Fact]
    public void A_new_size_sends_every_drawn_band_again()
    {
        var bands = new OverlayBands(2);
        bands.Update(Box(new byte[W * H * 4], 0, 0, 10, 10), W, H);
        var bigger = new byte[W * 2 * H * 2 * 4];
        bigger[3] = 255; bigger[0] = 255; // one pixel, top left
        var updates = bands.Update(bigger, W * 2, H * 2);
        var u = Assert.Single(updates);
        Assert.Equal((0, OverlayBandChange.Show), (u.Id, u.Change));
        Assert.Equal((1, 1), (u.Image!.Width, u.Image.Height));
    }

    [Fact]
    public void Clear_removes_every_shown_band_and_forgets_the_last_frame()
    {
        var bands = new OverlayBands(8, firstId: 10);
        bands.Update(Box(Box(Blank(), 0, 0, 5, 5), 0, 100, 5, 105), W, H);
        Assert.Equal([10, 17], bands.Clear().Select(u => u.Id));
        Assert.False(bands.AnyShown);
        Assert.Equal([10, 17], bands.Update(Box(Box(Blank(), 0, 0, 5, 5), 0, 100, 5, 105), W, H).Select(u => u.Id)); // sent again, not "unchanged"
    }

    [Fact]
    public void Ids_stay_inside_mpvs_range()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OverlayBands(8, firstId: 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OverlayBands(0));
        Assert.Equal(Enumerable.Range(56, 8), new OverlayBands(8, firstId: 56).Ids);
    }

    [Fact]
    public void The_player_sends_its_overlay_as_one_picture_so_a_frame_lands_whole()
    {
        // Several bands were several overlay-add commands, drawn by mpv one after another (lines
        // down the screen at 24 Hz); one band is one command a frame.
        Assert.Equal(1, Couch.Shell.Pages.Media.PlayerOptions.Default.OverlayBands);
        var bands = new OverlayBands(1);
        var frame = new byte[16 * 8 * 4];
        for (int i = 3; i < frame.Length; i += 4) frame[i] = 255; // every pixel drawn
        Assert.Single(bands.Update(frame, 16, 8));
    }

    [Fact]
    public void A_frame_too_small_for_its_size_is_refused() =>
        Assert.Throws<ArgumentException>(() => new OverlayBands().Update(new byte[10], W, H));

    [Fact]
    public void Premultiplied_means_no_colour_above_its_alpha()
    {
        Assert.True(OverlayBands.IsPremultiplied([10, 20, 30, 40, 0, 0, 0, 0, 255, 255, 255, 255]));
        Assert.False(OverlayBands.IsPremultiplied([200, 0, 0, 100]));
        byte[] straight = [255, 128, 0, 128, 255, 255, 255, 255, 9, 9, 9, 0];
        OverlayBands.Premultiply(straight);
        Assert.Equal([128, 64, 0, 128, 255, 255, 255, 255, 0, 0, 0, 0], straight);
        Assert.True(OverlayBands.IsPremultiplied(straight));
    }

    [Fact]
    public void Half_transparent_pixels_count_as_drawn()
    {
        var bands = new OverlayBands(1);
        var u = Assert.Single(bands.Update(Box(Blank(), 50, 50, 51, 51, alpha: 1), W, H));
        Assert.Equal((50, 50, 1, 1), (u.Image!.X, u.Image.Y, u.Image.Width, u.Image.Height));
    }
}

/// <summary>What MpvPlayer asks of mpv for an overlay (a fake mpv: no DLL).</summary>
public class MpvPlayerOverlayTests
{
    private readonly FakeMpv _mpv = new();
    private readonly List<string> _log = [];

    [Fact]
    public void Show_is_overlay_add_with_the_pixels_address_and_remove_is_overlay_remove()
    {
        using var p = new MpvPlayer(_mpv, new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);
        var pixels = new byte[16 * 4 * 4];
        Assert.True(p.ShowOverlay(3, new OverlayImage(100, 200, 4, 2, 64, pixels, 68, 4, 2)));
        var add = _mpv.Calls.Last().Split(" | ");
        Assert.Equal("command overlay-add", add[0]);
        Assert.Equal(["3", "100", "200"], add[1..4]);
        Assert.StartsWith("&", add[4]);
        Assert.True(long.Parse(add[4][1..]) != 0);
        Assert.Equal(["68", "bgra", "4", "2", "64"], add[5..10]);
        Assert.Equal(10, add.Length); // no display size when it is drawn pixel for pixel (mpv before 0.37 takes it)

        p.ShowOverlay(3, new OverlayImage(0, 0, 4, 2, 64, pixels, 0, 8, 4));
        Assert.Equal(["8", "4"], _mpv.Calls.Last().Split(" | ")[10..]);

        p.RemoveOverlay(3);
        Assert.Equal("command overlay-remove | 3", _mpv.Calls.Last());
    }

    [Fact]
    public void The_video_window_stays_black_from_start_to_close()
    {
        using var p = new MpvPlayer(_mpv, new MpvPlayerOptions(), ListSink.Logger(_log), startEventThread: false);
        Assert.Contains("option force-window=yes", _mpv.Calls);
        Assert.Contains("option background-color=#000000", _mpv.Calls);
        _mpv.Calls.Clear();
        using var off = new MpvPlayer(_mpv, new MpvPlayerOptions { KeepVideoWindowBlack = false }, ListSink.Logger(_log), startEventThread: false);
        Assert.DoesNotContain(_mpv.Calls, c => c.Contains("force-window"));
    }
}

/// <summary>
/// The real libmpv, with no window and no sound (vo=null, ao=null, nothing loaded): mpv takes
/// the overlay commands exactly as MpvPlayer sends them, and refuses a bad one. Drawing them over
/// a picture needs a real window, which only the desk check can show. The installed DLL, read
/// only, as LibMpvSmokeTests (skipped on a PC without one).
/// </summary>
public class RealMpvOverlayTests(ITestOutputHelper output)
{
    [LibMpvFact]
    public void Real_mpv_takes_overlay_add_and_remove_headless()
    {
        string path = LibMpvFactAttribute.Path;
        var log = new List<string>();
        var options = new MpvPlayerOptions
        {
            LibraryPath = path,
            VideoOutput = "null",
            StyleSubtitles = false,
            Extra = new Dictionary<string, string> { ["ao"] = "null" },
        };
        var player = new MpvPlayer(LibMpv.Create(path), options, ListSink.Logger(log), startEventThread: true);
        output.WriteLine("mpv " + player.Property("mpv-version"));
        bool refused;

        // A 64 x 32 picture, premultiplied half-white, inside a bigger buffer (offset and stride as the bands send them).
        int stride = 100 * 4;
        var pixels = new byte[stride * 40];
        for (int y = 4; y < 36; y++)
            for (int x = 10; x < 74; x++) { int i = y * stride + x * 4; pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = 128; }
        bool first, scaled, replaced;
        try
        {
            first = player.ShowOverlay(0, new OverlayImage(50, 60, 64, 32, stride, pixels, 4 * stride + 40, 64, 32));
            scaled = player.ShowOverlay(63, new OverlayImage(0, 0, 64, 32, stride, pixels, 4 * stride + 40, 128, 64)); // dw, dh
            replaced = player.ShowOverlay(0, new OverlayImage(51, 61, 64, 32, stride, pixels, 4 * stride + 40, 64, 32)); // in place
            player.RemoveOverlay(0);
            player.RemoveOverlay(63);
            player.RemoveOverlay(5); // never shown: mpv says nothing
            // mpv really reads the arguments: an id past 63 is refused.
            refused = !player.ShowOverlay(64, new OverlayImage(0, 0, 64, 32, stride, pixels, 0, 64, 32));
        }
        finally
        {
            player.Dispose(); // the event thread stops writing to the log
        }
        string all = string.Join("\n", log);
        output.WriteLine(all);
        Assert.True(first && scaled && replaced, all);
        Assert.DoesNotContain(log, l => l.Contains("not removed"));
        Assert.True(refused, all);
        Assert.Contains(log, l => l.Contains("overlay 64") && l.Contains("not drawn"));
    }
}
