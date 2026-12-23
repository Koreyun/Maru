using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Tests.Shell.Media;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// rc.4 on the TV: over full-screen video the overlay window was never seen (Windows showed
/// mpv's picture straight on the screen), so the bar, the panel, Up next and Skip intro were
/// invisible while every press worked. The overlay is now drawn by mpv (overlay-add). Laid out
/// headless with a fake player: when the bar shows, the panel opens, Skip intro or Up next
/// appears, mpv is given the bands those cover, and when they go the bands are taken away; a
/// frame with nothing new sends nothing; if mpv refuses, the page is told to fall back.
/// The drawing here paints each visible part's box (headless has no pixels of its own).
/// </summary>
public sealed class MpvOverlayPresenterTests : IDisposable
{
    private const string Ep1 = @"Shows\Severance\Season 1\Severance S01E01.mkv";
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";
    private readonly MediaWorld _w = new();
    private readonly FakePlayerFactory _factory = new();
    private FakePlayer Mpv => _factory.Player;

    public MpvOverlayPresenterTests() => _w.Add(Film, Ep1, @"Shows\Severance\Season 1\Severance S01E02.mkv");

    public void Dispose() => _w.Dispose();

    /// <summary>Paints the box of every visible part of the overlay, premultiplied white at its opacity.</summary>
    private sealed class BoxCapture : IOverlayCapture
    {
        public List<(int W, int H, double Scale)> Sizes { get; } = [];

        public byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse)
        {
            Sizes.Add((width, height, scale));
            var frame = new byte[width * height * 4];
            foreach (var c in view.GetVisualDescendants().OfType<Control>())
            {
                if (!c.IsEffectivelyVisible || c.Bounds.Width <= 0) continue;
                bool paints = c is TextBlock { Text.Length: > 0 } or CouchProgressBar or CouchButton or GlassPanel or CouchSpinner
                    || c is Border { Background: not null } b && b.Bounds.Width > 0;
                if (!paints) continue;
                double o = 1;
                for (Visual? a = c; a is not null && !ReferenceEquals(a, view.GetVisualParent()); a = a.GetVisualParent()) o *= a.Opacity;
                if (o <= 0) continue;
                if (FocusController.LayoutBox(c, (Control)view) is not { } box) continue;
                // A text's box is painted in a shade of its words, so changed words are changed pixels.
                double shade = c is TextBlock t ? (128 + (StringComparer.Ordinal.GetHashCode(t.Text!) & 127)) / 255.0 : 1;
                byte alpha = (byte)Math.Max(1, Math.Round(255 * shade * Math.Min(1, o)));
                int x0 = Math.Clamp((int)(box.Left * scale), 0, width), x1 = Math.Clamp((int)Math.Ceiling(box.Right * scale), 0, width);
                int y0 = Math.Clamp((int)(box.Top * scale), 0, height), y1 = Math.Clamp((int)Math.Ceiling(box.Bottom * scale), 0, height);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int i = (y * width + x) * 4;
                        frame[i] = frame[i + 1] = frame[i + 2] = frame[i + 3] = alpha; // the topmost part's shade

                    }
            }
            return frame;
        }
    }

    private PlayerViewModel Vm(bool episode = false)
    {
        PlayRequest request;
        if (episode)
        {
            var show = _w.Library.Shows().Single();
            request = PlayRequest.ForEpisode(show, show.Episodes.Single(e => e.FileId == _w.FileId(Ep1)), null);
        }
        else
        {
            var film = _w.Library.Films().Single();
            request = PlayRequest.ForFilm(film, film.Files[0], null);
        }
        var vm = new PlayerViewModel(request, _w.Library, _factory, PlaybackRules.Default, PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        vm.Start();
        vm.AttachSurface(1);
        return vm;
    }

    private (PlayerOverlayView View, MpvOverlayPresenter Presenter, BoxCapture Capture, Window Window) Present(PlayerViewModel vm, int width = 3840, int height = 2160, PlayerOptions? options = null)
    {
        var view = new PlayerOverlayView(vm);
        foreach (var c in view.GetLogicalDescendants().OfType<Control>()) c.Transitions = null; // the fades land at once headless
        var window = Headless.Show(new Viewbox { Child = view });
        var capture = new BoxCapture();
        var presenter = new MpvOverlayPresenter(view, vm, () => Mpv, () => new PixelSize(width, height), options ?? PlayerOptions.Default, _w.Logger, capture, () => _w.Now);
        return (view, presenter, capture, window);
    }

    /// <summary>The overlay ids mpv shows now, as their band numbers.</summary>
    private int[] Shown() => Mpv.Overlays.Keys.Order().ToArray();

    /// <summary>Past the fades: the next frame is a settled one.</summary>
    private void PastTheFade(MpvOverlayPresenter p)
    {
        _w.Now += TimeSpan.FromSeconds(2);
        p.Frame();
    }

    /// <summary>
    /// Every layer handed to the capture asks for grey smoothing itself (it is drawn on its own, so
    /// nothing above it counts). With the default, words up to 48 pixels high come out with no alpha
    /// and mpv draws nothing of them: the age rating's box stood empty on the TV, 2026-12-22.
    /// </summary>
    [Fact]
    public void Each_layer_draws_its_words_in_grey_so_small_ones_are_seen_over_the_film() => Headless.Run(() =>
    {
        var view = new PlayerOverlayView(Vm());
        Assert.All(new Visual[] { view.RestLayer, view.PanelLayer }, l => Assert.Equal(TextRenderingMode.Antialias, TextOptions.GetTextRenderingMode(l)));
    });

    [Fact]
    public void The_bar_shows_in_the_video_and_goes_when_it_hides() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(2530, 7020);
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        var (_, p, capture, w) = Present(vm, options: PlayerOptions.Default with { OverlayBands = 8 });
        p.Invalidate();
        PastTheFade(p);
        Assert.Empty(Mpv.Overlays); // playing: nothing over the film

        vm.Handle(NavAction.Up);
        Headless.Settle();
        Assert.NotEmpty(Mpv.Overlays);
        Assert.True(p.Showing);
        // The title at the top and the bar at the bottom: the first and the last bands, nothing in the middle.
        Assert.Contains(0, Shown());
        Assert.Contains(7, Shown());
        Assert.DoesNotContain(4, Shown());
        // Drawn at the TV's own pixels.
        Assert.Equal((3840, 2160, 2.0), capture.Sizes[^1]);
        var bottom = Mpv.Overlays[7];
        Assert.True(bottom.Y + bottom.DisplayHeight <= 2160 && bottom.X >= 0 && bottom.X + bottom.DisplayWidth <= 3840);
        Assert.True(bottom.Y >= 2160 * 7 / 8);

        // A frame with nothing new sends nothing.
        int calls = Mpv.OverlayCalls.Count;
        p.Frame();
        Assert.Equal(calls, Mpv.OverlayCalls.Count);

        // The clock moves a second: only the band with the times is sent again.
        Mpv.At(2531, 7020);
        Headless.Settle();
        var sent = Mpv.OverlayCalls.Skip(calls).ToList();
        Assert.NotEmpty(sent);
        Assert.All(sent, c => Assert.StartsWith("add 7 ", c));

        // The bar's hold ends: every band is taken away once the fade is over.
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        Headless.Settle();
        PastTheFade(p);
        Assert.Empty(Mpv.Overlays);
        Assert.False(p.Showing);
        Assert.Contains("remove 7", Mpv.OverlayCalls);
        Assert.Contains(_w.Log, l => l.Contains("player overlay: shown in the video (3840 x 2160 window"));
        Assert.Contains(_w.Log, l => l.Contains("player overlay: hidden"));
        Assert.False(p.Running); // nothing on screen: no frames drawn until the next change
        p.Dispose();
        w.Close();
    });

    [Fact]
    public void A_film_playing_with_nothing_over_it_draws_no_overlay_frames() => Headless.Run(() =>
    {
        // 2026-12-13: the clock moving each second under the hidden bar drew the whole overlay at
        // 4K about ten times a second, all through every film.
        var vm = Vm();
        Mpv.Playing(2530, 7020);
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        var (_, p, capture, w) = Present(vm);
        p.Invalidate();
        PastTheFade(p);
        Assert.Empty(Mpv.Overlays);
        Assert.False(p.Running);
        int drawn = p.FramesDrawn, sizes = capture.Sizes.Count;

        for (int s = 1; s <= 30; s++)
        {
            Mpv.At(2530 + s, 7020);
            _w.Now += TimeSpan.FromSeconds(1);
            vm.Tick();
            Headless.Settle();
        }
        Assert.Equal(drawn, p.FramesDrawn);
        Assert.Equal(sizes, capture.Sizes.Count);
        Assert.False(p.Running);
        Assert.Empty(Mpv.Overlays);

        // A press still shows the bar at once.
        vm.Handle(NavAction.Up);
        Headless.Settle();
        Assert.NotEmpty(Mpv.Overlays);
        Assert.True(p.FramesDrawn > drawn);
        p.Dispose();
        w.Close();
    });

    [Fact]
    public void The_menu_opens_in_its_own_bands_and_paused_dims_the_whole_picture() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.SetTracks();
        Mpv.Playing(100, 7020);
        var (_, p, capture, w) = Present(vm, options: PlayerOptions.Default with { OverlayBands = 8 });
        vm.Handle(NavAction.Down);
        Headless.Settle();
        Assert.Equal(PanelTab.Info, vm.Tab);
        Assert.Contains(8, Shown()); // the panel's own layer, above the rest
        Assert.Contains(_w.Log, l => l.Contains("panel opened on Info"));
        PastTheFade(p);
        PastTheFade(p);
        Assert.False(p.Running);

        // A press in the panel draws and sends the panel alone, once, at the press itself; never the
        // whole dimmed picture with it (that was the panel's lag, seen on a TV 2026-12-15).
        foreach (var press in new[] { NavAction.Right, NavAction.Right, NavAction.Left, NavAction.Left })
        {
            int calls = Mpv.OverlayCalls.Count, sizes = capture.Sizes.Count;
            vm.Handle(press);
            Assert.Single(Mpv.OverlayCalls.Skip(calls));
            Assert.StartsWith("add 8 ", Mpv.OverlayCalls[^1]);
            Assert.All(capture.Sizes.Skip(sizes), s => Assert.True(s.H < 2160 * 0.45, $"drew {s.W} x {s.H}"));
            PastTheFade(p);
            PastTheFade(p);
            Assert.False(p.Running);
            Assert.Equal(calls + 1, Mpv.OverlayCalls.Count);
        }

        // Paused (B closes the panel, A pauses): the dim covers the picture, so every band is drawn.
        vm.Handle(NavAction.Back);
        vm.Handle(NavAction.Activate);
        Mpv.Paused();
        Headless.Settle();
        Assert.Equal(Enumerable.Range(0, 8), Shown());
        p.Dispose();
        Assert.Empty(Mpv.Overlays); // the page closing takes it all out of the video
        w.Close();
    });

    [Fact]
    public void Skip_intro_alone_is_one_small_picture_at_the_bottom_right() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.SetNamedChapters((0, "Intro"), (90, "Chapter 1"));
        Mpv.Playing(20, 7020);
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        var (view, p, _, w) = Present(vm);
        p.Invalidate();
        Assert.True(vm.SkipVisible);
        Assert.NotEmpty(Mpv.Overlays);
        var box = FocusController.LayoutBox(view.SkipButton, view)!.Value;
        foreach (var image in Mpv.Overlays.Values)
        {
            Assert.True(image.X >= box.Left * 2 - 1 && image.X + image.DisplayWidth <= box.Right * 2 + 1, $"a picture from {image.X} wide {image.DisplayWidth}, the button {box.Left * 2}..{box.Right * 2}");
            Assert.True(image.DisplayWidth < 3840 / 4);
        }

        vm.Handle(NavAction.Activate); // skipped
        Headless.Settle();
        PastTheFade(p);
        Assert.Empty(Mpv.Overlays);
        Assert.Contains(Mpv.Calls, c => c.StartsWith("seek to 90"));
        p.Dispose();
        w.Close();
    });

    [Fact]
    public void Up_next_appears_in_the_video_near_the_end_of_an_episode() => Headless.Run(() =>
    {
        var vm = Vm(episode: true);
        Mpv.Playing(100, 3000);
        _w.Now += T.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        var (view, p, _, w) = Present(vm);
        p.Invalidate();
        PastTheFade(p);
        Assert.Empty(Mpv.Overlays);

        Mpv.At(2980, 3000);
        Headless.Settle();
        Assert.True(vm.UpNextVisible);
        Assert.NotEmpty(Mpv.Overlays);
        Assert.All(Mpv.Overlays.Values, i => Assert.True(i.X > 3840 / 2, "the card is on the right"));
        p.Dispose();
        w.Close();
    });

    [Fact]
    public void A_window_wider_than_16_by_9_centres_the_canvas_and_a_render_cap_lets_mpv_scale() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(100, 7020);
        var (_, p, capture, w) = Present(vm, width: 2560, height: 1080, options: PlayerOptions.Default with { OverlayMaxRenderHeight = 540 });
        p.Invalidate();
        Assert.Equal((960, 540, 0.5), capture.Sizes[^1]);
        Assert.NotEmpty(Mpv.Overlays);
        Assert.All(Mpv.Overlays.Values, i =>
        {
            Assert.True(i.X >= 320 && i.X + i.DisplayWidth <= 320 + 1920 + 1, $"x {i.X}..{i.X + i.DisplayWidth}");
            Assert.True(i.DisplayWidth >= i.Width * 2 - 2);
        });
        p.Dispose();
        w.Close();
    });

    [Fact]
    public void An_mpv_that_refuses_the_overlay_hands_back_to_the_window_once() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.OverlayFails = true;
        Mpv.Playing(100, 7020);
        var (_, p, _, w) = Present(vm);
        int failed = 0;
        p.Failed += () => failed++;
        p.Invalidate();
        vm.Handle(NavAction.Up);
        Headless.Settle();
        Assert.Equal(1, failed);
        Assert.Contains(_w.Log, l => l.Contains("falling back to the window over the video"));
        Assert.False(p.Running);
        p.Dispose();
        w.Close();
    });

    private sealed class BlankCapture : IOverlayCapture
    {
        public byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse) => new byte[width * height * 4];
    }

    [Fact]
    public void A_drawing_that_comes_back_empty_hands_back_to_the_window() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(100, 7020);
        var view = new PlayerOverlayView(vm);
        var window = Headless.Show(new Viewbox { Child = view });
        var p = new MpvOverlayPresenter(view, vm, () => Mpv, () => new PixelSize(1920, 1080), PlayerOptions.Default, _w.Logger, new BlankCapture(), () => _w.Now);
        int failed = 0;
        p.Failed += () => failed++;
        vm.Handle(NavAction.Up);
        Assert.Equal(0, failed); // a fade may start from nothing
        PastTheFade(p);
        Assert.Equal(1, failed);
        Assert.Contains(_w.Log, l => l.Contains("came back empty"));
        p.Dispose();
        window.Close();
    });

    [Fact]
    public void Nothing_is_drawn_while_mpv_has_no_file_yet() => Headless.Run(() =>
    {
        // On the TV mpv's first start let a timer tick run inside it, and the overlay's first frame
        // (0.5 to 0.8 s at 4K) was drawn before the film's file was opened (2026-11-19 logs).
        var vm = new PlayerViewModel(new PlayRequest(1, @"D:\x.mkv", "Alien", "1979", null), _w.Library, _factory, PlaybackRules.Default,
            PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        vm.Start();
        var view = new PlayerOverlayView(vm);
        var window = Headless.Show(new Viewbox { Child = view });
        var capture = new BoxCapture();
        var p = new MpvOverlayPresenter(view, vm, () => Mpv, () => new PixelSize(3840, 2160), PlayerOptions.Default, _w.Logger, capture, () => _w.Now);
        Assert.False(vm.FileHanded);
        p.Invalidate();
        p.Frame();
        Assert.Empty(capture.Sizes); // mpv is there, its file is not: nothing drawn yet
        vm.AttachSurface(1);          // the file first, then the overlay
        Headless.Settle();
        Assert.True(vm.FileHanded);
        Assert.NotEmpty(capture.Sizes);
        p.Dispose();
        window.Close();
    });

    [Fact]
    public void Nothing_is_drawn_before_mpv_has_its_window() => Headless.Run(() =>
    {
        var vm = new PlayerViewModel(new PlayRequest(1, @"D:\x.mkv", "Alien", "1979", null), _w.Library, _factory, PlaybackRules.Default,
            PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        vm.Start();
        var view = new PlayerOverlayView(vm);
        var window = Headless.Show(new Viewbox { Child = view });
        var capture = new BoxCapture();
        var p = new MpvOverlayPresenter(view, vm, () => _factory.Handle is null ? null : Mpv, () => new PixelSize(3840, 2160), PlayerOptions.Default, _w.Logger, capture, () => _w.Now);
        p.Invalidate();
        Assert.Empty(capture.Sizes);
        vm.AttachSurface(1); // the file opens: the loading state is drawn into the video
        Headless.Settle();
        Assert.NotEmpty(capture.Sizes);
        Assert.NotEmpty(Mpv.Overlays);
        p.Dispose();
        window.Close();
    });

    [Fact]
    public void A_file_that_fails_still_shows_its_notice() => Headless.Run(() =>
    {
        // Bug hunt's check of d51c4b4: drawing waits for the file, so a failure must still reach the screen.
        // mpv rejects the file right after it is handed over: the notice, with the video window hidden.
        var vm = Vm();
        Assert.True(vm.FileHanded);
        Mpv.Error("Failed to recognize file format.");
        Headless.Settle();
        Assert.Equal(PlayerPhase.Failed, vm.Phase);
        Assert.NotNull(vm.Problem);
        Assert.False(PlayerPage.VideoShown(vm.Phase)); // the notice shows on the page, not inside the video

        // mpv cannot even start (before any file): the same, from the page.
        var broken = new FakePlayerFactory { Throws = new InvalidOperationException("no d3d11") };
        var vm2 = new PlayerViewModel(new PlayRequest(1, @"D:\x.mkv", "Alien", "1979", null), _w.Library, broken, PlaybackRules.Default,
            PlayerOptions.Default, () => _w.Now, a => a(), _w.Logger);
        vm2.Start();
        vm2.AttachSurface(1);
        Assert.False(vm2.FileHanded);
        Assert.Equal(PlayerPhase.Failed, vm2.Phase);
        Assert.NotNull(vm2.Problem);
    });

    [Theory]
    [InlineData(PlayerPhase.Starting, false)]
    [InlineData(PlayerPhase.Playing, true)]
    [InlineData(PlayerPhase.Failed, false)]
    [InlineData(PlayerPhase.Closed, false)]
    public void The_video_window_shows_only_while_the_film_plays(PlayerPhase phase, bool shown) =>
        Assert.Equal(shown, PlayerPage.VideoShown(phase));

    [Fact]
    public void The_setting_is_on_by_default_and_reaches_the_player() =>
        Assert.True(new Couch.Core.Settings.CouchSettings().PlayerOverlayInVideo && PlayerPreferences.Default.OverlayInVideo);
}
