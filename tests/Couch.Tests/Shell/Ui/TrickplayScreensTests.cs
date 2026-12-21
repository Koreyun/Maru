using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Couch.Media.Data;
using Couch.Media.Playback;
using Couch.Media.Trickplay;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Media;
using Couch.Shell.Pages.Media.Trickplay;
using Couch.Tests.Shell.Media;
using Xunit.Abstractions;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The scrub thumbnail over the film, headless: where it sits (over the playhead, inside the bar
/// and the safe area, above the time, nothing else moving), its look from the design system, the
/// chapter's name with it, toasts reaching the overlay drawn in the video, and the perf budget of
/// a held scrub with thumbnails (docs/perf/budgets.json, "player-scrub-thumbs").
/// </summary>
[Collection(Couch.Tests.Performance.PerformanceCollection.Name)]
public sealed class TrickplayScreensTests(ITestOutputHelper output) : IDisposable
{
    private const string Film = @"Films\Alien (1979)\Alien (1979).mkv";
    private readonly MediaWorld _w = new MediaWorld().Add(Film);
    private readonly FakePlayerFactory _factory = new();
    private FakePlayer Mpv => _factory.Player;

    public void Dispose() => _w.Dispose();

    /// <summary>A sheet as a real decoded bitmap (black), counting where decodes ran.</summary>
    private sealed class Sheets
    {
        public int Calls;
        public readonly List<int> Threads = [];

        public IImage Decode(string path)
        {
            Interlocked.Increment(ref Calls);
            lock (Threads) Threads.Add(Environment.CurrentManagedThreadId);
            return new WriteableBitmap(new PixelSize(3200, 1340), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
    }

    private PlayerViewModel Vm()
    {
        var film = _w.Library.Films().Single();
        var vm = new PlayerViewModel(PlayRequest.ForFilm(film, film.Files[0], null), _w.Library, _factory, PlaybackRules.Default, PlayerOptions.Default,
            () => _w.Now, a => a(), _w.Logger);
        vm.Start();
        vm.AttachSurface(1);
        return vm;
    }

    private (PlayerOverlayView View, Window Window) Show(PlayerViewModel vm)
    {
        var view = new PlayerOverlayView(vm);
        foreach (var c in view.GetLogicalDescendants().OfType<Control>()) c.Transitions = null;
        return (view, Headless.Show(new Viewbox { Child = view }));
    }

    private TrickplayStrip StripFor(Sheets sheets) =>
        new(PlayerTrickplayTests.Index(), @"C:\nowhere", a => Avalonia.Threading.Dispatcher.UIThread.Post(a), _w.Logger, sheets.Decode);

    /// <summary>Holds Right (the controller's repeat) until the scrub reaches about <paramref name="seconds"/>.</summary>
    private void ScrubTo(PlayerViewModel vm, double seconds, TrickplayStrip? strip)
    {
        int guard = 0;
        int direction = seconds >= vm.ShownPosition.TotalSeconds ? 1 : -1;
        while ((direction > 0 ? vm.ShownPosition.TotalSeconds < seconds : vm.ShownPosition.TotalSeconds > seconds) && guard++ < 400)
        {
            vm.Handle(direction > 0 ? NavAction.Right : NavAction.Left);
            _w.Now += TimeSpan.FromMilliseconds(110);
        }
        if (strip is not null)
        {
            Assert.True(strip.WaitForDecodes(TimeSpan.FromSeconds(10)));
            Headless.Settle(); // the sheet's "loaded" comes back on the interface thread
        }
        Headless.Settle();
    }

    private static FocusRect Box(Visual v, Visual root) => FocusController.LayoutBox(v, root)!.Value;

    [Fact]
    public void The_thumbnail_sits_over_the_playhead_above_the_time_inside_the_bar_and_the_safe_area() => Headless.Run(() =>
    {
        var vm = Vm();
        var sheets = new Sheets();
        var strip = StripFor(sheets);
        Mpv.Playing(3000, 7020);
        vm.Strip = strip;
        var (view, w) = Show(vm);
        var bar = Box(view.GetVisualDescendants().OfType<CouchProgressBar>().Single(), view);
        var timeRowBefore = Box(view.ScrubTime, view);

        ScrubTo(vm, 3400, strip);
        Assert.True(vm.IsScrubbing);
        Assert.True(view.PreviewThumb.IsVisible, "the thumbnail shows once its sheet is decoded");
        Assert.NotNull(view.PreviewImage.Source);
        Assert.Equal(1, view.Preview.Opacity);

        var thumb = Box(view.PreviewThumb, view);
        var time = Box(view.ScrubTime, view);
        double head = bar.Left + vm.Progress * T.Size.PlayerBarWidth;
        // The design system's size and shape: ScrubThumbWidth wide, the picture's own shape, Radius.Card corners.
        Assert.Equal(T.Size.ScrubThumbWidth, thumb.Width, 1);
        Assert.Equal(Math.Round(T.Size.ScrubThumbWidth * 134 / 320), thumb.Height, 1);
        Assert.Equal(new CornerRadius(T.Radius.Card), view.PreviewThumb.CornerRadius);
        Assert.True(view.PreviewThumb.ClipToBounds);
        // Centred over the playhead, above the scrub time with a gap, the time above the line.
        Assert.InRange(thumb.Left + thumb.Width / 2 - head, -1, 1); // layout rounds to whole pixels
        Assert.True(thumb.Bottom <= time.Top - T.Space.S + 0.5, $"thumbnail foot {thumb.Bottom}, time top {time.Top}");
        Assert.True(time.Bottom <= bar.Top, "the time stays above the line");
        Assert.True(thumb.Top >= T.SafeArea.Vertical && thumb.Left >= T.SafeArea.Horizontal && thumb.Right <= T.ReferenceWidth - T.SafeArea.Horizontal);
        // Nothing else moves when it shows: the bar and the time's row are where they were.
        Assert.Equal(bar, Box(view.GetVisualDescendants().OfType<CouchProgressBar>().Single(), view));
        Assert.Equal(timeRowBefore.Top, time.Top, 1);
        // Never decoded on the interface thread.
        Assert.Equal(0, strip.DecodesOnAskingThread);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, sheets.Threads);
        w.Close();
    });

    [Theory]
    [InlineData(0.5)]
    [InlineData(7019)]
    public void At_either_end_the_thumbnail_is_kept_inside_the_bar(double at) => Headless.Run(() =>
    {
        var vm = Vm();
        var sheets = new Sheets();
        var strip = StripFor(sheets);
        Mpv.Playing(at < 100 ? 60 : 6950, 7020);
        vm.Strip = strip;
        var (view, w) = Show(vm);
        var bar = Box(view.GetVisualDescendants().OfType<CouchProgressBar>().Single(), view);
        ScrubTo(vm, at, strip);
        var thumb = Box(view.PreviewThumb, view);
        if (at < 100) Assert.Equal(bar.Left, thumb.Left, 1);
        else Assert.Equal(bar.Right, thumb.Right, 1);
        Assert.Equal(0, PlayerOverlayView.PreviewX(0, T.Size.ScrubThumbWidth));
        Assert.Equal(T.Size.PlayerBarWidth - T.Size.ScrubThumbWidth, PlayerOverlayView.PreviewX(1, T.Size.ScrubThumbWidth));
        Assert.Equal(T.Size.PlayerBarWidth / 2 - T.Size.ScrubThumbWidth / 2, PlayerOverlayView.PreviewX(0.5, T.Size.ScrubThumbWidth));
        w.Close();
    });

    [Fact]
    public void A_chapter_jump_shows_the_name_over_its_thumbnail_and_then_goes() => Headless.Run(() =>
    {
        var vm = Vm();
        var sheets = new Sheets();
        var strip = StripFor(sheets);
        Mpv.SetNamedChapters((0, "Opening"), (600, "The Nostromo"), (1800, "Mother"));
        Mpv.Playing(100, 7020);
        vm.Strip = strip;
        var (view, w) = Show(vm);
        vm.Handle(NavAction.PageDown);
        Assert.True(strip.WaitForDecodes(TimeSpan.FromSeconds(10)));
        Headless.Settle();
        Assert.Equal("The Nostromo", view.PreviewChapter.Text);
        Assert.True(view.PreviewChapter.IsVisible);
        Assert.Contains("body", view.PreviewChapter.Classes);
        Assert.True(view.PreviewThumb.IsVisible);
        var name = Box(view.PreviewChapter, view);
        var thumb = Box(view.PreviewThumb, view);
        Assert.True(name.Bottom <= thumb.Top + 0.5, "the name sits over its thumbnail");
        Assert.True(name.Top >= T.SafeArea.Vertical);
        Assert.Equal("10:00", view.ScrubTime.Text);

        _w.Now += PlayerOptions.Default.ChapterPreviewHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        Headless.Settle();
        Assert.Equal(0, view.Preview.Opacity);
        w.Close();
    });

    [Fact]
    public void Without_a_strip_the_scrub_shows_the_time_and_no_empty_frame() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(3000, 7020);
        var (view, w) = Show(vm);
        ScrubTo(vm, 3300, null);
        Assert.False(view.PreviewThumb.IsVisible);
        Assert.Equal(0, view.Preview.Opacity);
        Assert.Equal(1, view.ScrubTime.Opacity);
        w.Close();
    });

    [Fact]
    public void Paused_the_overlay_shows_the_players_own_hints_with_y() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(100, 7020);
        var (view, w) = Show(vm);
        Assert.Equal(0, view.HintsView.Opacity);
        vm.Handle(NavAction.Activate);
        Headless.Settle();
        Assert.True(Headless.Until(() => view.HintsView.Opacity >= 1), $"the hints stayed at {view.HintsView.Opacity}");
        Assert.Equal(1, view.HintsView.Opacity);
        Assert.Contains(new ButtonHint(HintButton.Y, ReplayWords.Label), view.HintsView.Hints);
        var hints = Box(view.HintsView, view);
        Assert.True(hints.Top >= T.SafeArea.Vertical - 0.5 && hints.Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5);
        // The title at the top left never runs under them.
        var title = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == vm.Title);
        Assert.True(Box(title, view).Right <= hints.Left || Box(title, view).Bottom <= hints.Top, "the title runs under the hints");
        w.Close();
    });

    // ---- toasts over the film ----

    /// <summary>Paints the box of every visible text or surface (headless has no pixels of its own).</summary>
    private sealed class BoxCapture : IOverlayCapture
    {
        public byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse)
        {
            var frame = new byte[width * height * 4];
            foreach (var c in view.GetVisualDescendants().OfType<Control>())
            {
                if (!c.IsEffectivelyVisible || c is not (TextBlock { Text.Length: > 0 } or CouchToast or CouchProgressBar)) continue;
                double o = 1;
                for (Visual? a = c; a is not null && !ReferenceEquals(a, view.GetVisualParent()); a = a.GetVisualParent()) o *= a.Opacity;
                if (o <= 0 || FocusController.LayoutBox(c, (Control)view) is not { } box) continue;
                int x0 = Math.Clamp((int)(box.Left * scale), 0, width), x1 = Math.Clamp((int)Math.Ceiling(box.Right * scale), 0, width);
                int y0 = Math.Clamp((int)(box.Top * scale), 0, height), y1 = Math.Clamp((int)Math.Ceiling(box.Bottom * scale), 0, height);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++) frame.AsSpan((y * width + x) * 4, 4).Fill(255);
            }
            return frame;
        }
    }

    [Fact]
    public void A_toast_raised_during_playback_reaches_the_overlay_drawn_in_the_video() => Headless.Run(() =>
    {
        var vm = Vm();
        Mpv.Playing(2000, 7020);
        _w.Now += Couch.Core.Design.DesignTokens.Motion.PlayerOverlayHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        var frame = new NavigationFrame();
        var frameWindow = Headless.Show(frame);
        var stop = PlayerPage.RouteToasts(frame, vm);
        var (view, w) = Show(vm);
        var presenter = new MpvOverlayPresenter(view, vm, () => Mpv, () => new PixelSize(1920, 1080), PlayerOptions.Default, _w.Logger, new BoxCapture(), () => _w.Now);
        presenter.Invalidate();
        _w.Now += TimeSpan.FromSeconds(2);
        presenter.Frame();
        Assert.Empty(Mpv.Overlays); // the film plays with nothing over it

        frame.ShowToast("Controller battery low", ToastKind.Error); // the shell's own toast (under the video on the TV)
        Headless.Settle();
        Thread.Sleep(Couch.Shell.Design.CouchMotion.OpenTime + TimeSpan.FromMilliseconds(100)); // its Open motion runs on the wall clock
        Headless.Settle();
        presenter.Frame();
        Assert.Equal(("Controller battery low", ToastKind.Error), vm.Toast);
        Assert.True(view.ToastView.IsOpen);
        Assert.Contains("solid", view.ToastView.Classes);
        var box = Box(view.ToastView, view);
        Assert.True(box.Top >= T.SafeArea.Vertical - 0.5 && box.Right <= T.ReferenceWidth - T.SafeArea.Horizontal + 0.5);
        // Drawn by mpv in the top band, where a toast sits.
        Assert.Contains(0, Mpv.Overlays.Keys);
        Assert.True(presenter.Showing);

        // It leaves after its hold, and the video is clear again.
        _w.Now += Couch.Core.Design.DesignTokens.Motion.ToastHold + TimeSpan.FromSeconds(1);
        vm.Tick();
        Headless.Settle();
        _w.Now += TimeSpan.FromSeconds(2);
        presenter.Frame();
        Assert.Empty(Mpv.Overlays);

        // After the page goes, toasts are the frame's alone.
        stop();
        frame.ShowToast("Library updated");
        Assert.Null(vm.Toast);
        presenter.Dispose();
        w.Close();
        frameWindow.Close();
    });

    // ---- the perf budget ----

    /// <summary>A capture that costs nothing of its own (the real one, RenderTargetBitmap, is measured at the desk).</summary>
    private sealed class FreeCapture : IOverlayCapture
    {
        private byte[]? _a, _b;
        private bool _flip;

        public byte[] Capture(Visual view, int width, int height, double scale, byte[]? reuse)
        {
            _flip = !_flip;
            ref byte[]? buffer = ref _flip ? ref _a : ref _b;
            if (buffer is null || buffer.Length != width * height * 4) buffer = new byte[width * height * 4];
            return buffer;
        }
    }

}
