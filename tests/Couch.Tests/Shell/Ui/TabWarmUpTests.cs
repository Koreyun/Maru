using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Host;
using Serilog;

namespace Couch.Tests.Shell.Ui;

/// <summary>The first visit to a tab as smooth as the second: covers a few a frame (PictureSteps), tabs made ready while Home rests (TabWarmUp).</summary>
public sealed class TabWarmUpTests
{
    private static WriteableBitmap Cover(int width, int height) => new(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

    [Fact]
    public void With_no_window_counted_a_picture_lands_at_once() => Headless.Run(() =>
    {
        PictureSteps.UseFrames(null);
        bool set = false;
        PictureSteps.Give(Cover(392, 588), () => set = true);
        Assert.True(set);
        Assert.Equal(0, PictureSteps.Waiting);
    });

    [Fact]
    public void Covers_land_two_a_frame_in_order_and_a_large_picture_alone() => Headless.Run(() =>
    {
        var window = Headless.Show(new Border());
        bool was = StagedTiles.Enabled;
        try
        {
            StagedTiles.Enabled = true;
            PictureSteps.UseFrames(window);
            var landed = new List<int>();
            for (int i = 0; i < 5; i++) { int n = i; PictureSteps.Give(n == 2 ? Cover(1920, 1080) : Cover(392, 588), () => landed.Add(n)); }
            Assert.Empty(landed);
            PictureSteps.OneFrame();
            Assert.Equal([0, 1], landed);
            PictureSteps.OneFrame();
            Assert.Equal([0, 1, 2], landed);
            PictureSteps.OneFrame();
            Assert.Equal([0, 1, 2, 3, 4], landed);
            Assert.Equal(0, PictureSteps.Waiting);

            // The window let go with pictures waiting: none is lost.
            PictureSteps.Give(Cover(392, 588), () => landed.Add(5));
            PictureSteps.UseFrames(null);
            Assert.Equal(5, landed[^1]);
        }
        finally { PictureSteps.UseFrames(null); StagedTiles.Enabled = was; window.Close(); }
    });

    [Fact]
    public void Tabs_are_made_one_per_rest_unseen_and_taken_away() => Headless.Run(() =>
    {
        var home = new Button { Content = "Home" };
        var frame = new NavigationFrame();
        frame.Push(home);
        var window = Headless.Show(frame);
        try
        {
            home.Focus();
            var now = TimeSpan.Zero;
            bool still = true, loading = true;
            var made = new List<(string Route, Button Page)>();
            var warm = new TabWarmUp(frame, ["games", "media"],
                r => { var b = new Button(); made.Add((r, b)); return b; }, () => still, () => loading, new LoggerConfiguration().CreateLogger(), () => now);

            warm.Turn();
            Assert.Empty(made); // not before a rest
            now += TabWarmUp.Rest;
            warm.Turn();
            Assert.Equal("games", Assert.Single(made).Route);
            Assert.True(warm.Drawing);
            var page = made[0].Page;
            Assert.NotNull(TopLevel.GetTopLevel(page));
            // Under Home, and it cannot take Home's focus, however hard it tries.
            Assert.False(page.Focus(NavigationMethod.Directional));
            Assert.True(home.IsFocused);

            // Its covers are in: gone, and the next tab after a rest of its own.
            loading = false;
            now += TimeSpan.FromMilliseconds(300);
            warm.Turn();
            Assert.False(warm.Drawing);
            Assert.Null(TopLevel.GetTopLevel(page));
            warm.Turn();
            Assert.Single(made);
            now += TabWarmUp.Rest;
            warm.Turn();
            Assert.Equal("media", made[^1].Route);

            // A press goes first: the page goes at once.
            warm.Pressed();
            Assert.False(warm.Drawing);
            Assert.Equal(0, warm.Left);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Nothing_is_made_while_something_goes_on_and_a_tab_not_ready_is_asked_for_again() => Headless.Run(() =>
    {
        var frame = new NavigationFrame();
        var window = Headless.Show(frame);
        try
        {
            var now = TimeSpan.Zero;
            bool still = false;
            int asked = 0;
            var warm = new TabWarmUp(frame, ["media"], _ => { asked++; return null; }, () => still, () => false, new LoggerConfiguration().CreateLogger(), () => now);
            now += TimeSpan.FromMinutes(1);
            warm.Turn();
            Assert.Equal(0, asked);
            still = true;
            warm.Turn();
            Assert.Equal(0, asked); // the rest starts when Home is still again
            for (int i = 0; i < 30; i++) { now += TabWarmUp.Rest; warm.Turn(); }
            Assert.Equal(11, asked); // it stops asking
            Assert.Equal(0, warm.Left);
        }
        finally { window.Close(); }
    });
}
