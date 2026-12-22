using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Tests.Shell.Ui;

/// <summary>The first visit to a tab as smooth as the second: covers a few a frame (PictureSteps), tabs made ready while nothing happens (ReadyTabs).</summary>
public sealed class ReadyTabsTests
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

    /// <summary>A tab's page that says when it woke and slept.</summary>
    private sealed class Tab : KeptPage
    {
        public Button First { get; } = new() { Content = "First" };
        public int Woken { get; private set; }
        public int Slept { get; private set; }
        public Tab() => Content = First;
        protected override void Wake() => Woken++;
        protected override void Sleep() => Slept++;
    }

    /// <summary>A frame over Home with two other tabs, its own clock, and the host's part played by <see cref="Go"/>.</summary>
    private sealed class World : IDisposable
    {
        private readonly Window _window;
        public readonly NavigationFrame Frame = new() { PageTransition = null };
        public readonly Tab Home = new();
        public readonly ReadyTabs Tabs;
        public readonly List<(string Route, Tab Page)> Made = [];
        public TimeSpan Now;
        public bool Still = true, Loading, Away;
        public object Stamp = 1;
        public Func<string, Control?>? Make;

        public World()
        {
            Tabs = new ReadyTabs(Frame, ["games", "media"], r => { if (Make is { } make) return make(r); var t = new Tab(); Made.Add((r, t)); return t; },
                _ => Stamp, () => Still, () => Loading, () => Away, new LoggerConfiguration().CreateLogger(), () => Now);
            Frame.Push(Home);
            _window = Headless.Show(Frame);
            Home.First.Focus();
        }

        /// <summary>A rest, then turns until nothing is left to do.</summary>
        public void Settle()
        {
            for (int i = 0; i < 12; i++) { Now += ReadyTabs.Rest; Tabs.Turn(); Headless.Settle(); }
        }

        /// <summary>LB or RB to a tab from Home, as the host does it.</summary>
        public Tab Go(string route)
        {
            Tabs.Pressed(Frame.CurrentPage, NavAction.NextTab);
            var page = Tabs.Take(route) as Tab ?? new Tab();
            Tabs.Showing(route, page);
            Frame.Push(page);
            Headless.Settle();
            return page;
        }

        public void Back()
        {
            Tabs.Pressed(Frame.CurrentPage, NavAction.Back);
            Frame.GoBack();
            Headless.Settle();
        }

        public void Dispose() => _window.Close();
    }

    [Fact]
    public void Tabs_are_made_at_rest_unseen_and_asleep_and_only_uncovered_when_opened() => Headless.Run(() =>
    {
        using var w = new World();
        w.Tabs.Turn();
        Assert.Empty(w.Made); // not before a rest
        w.Now += ReadyTabs.Rest;
        w.Tabs.Turn();
        var page = Assert.Single(w.Made).Page;
        Assert.Null(TopLevel.GetTopLevel(page)); // made in one turn, laid out in the next
        w.Loading = true;
        w.Tabs.Turn();
        Headless.Settle();
        Assert.True(page.Bounds.Width > 0, "laid out");
        // It takes no focus, however hard it tries, and does nothing of its own yet.
        page.First.Focus(NavigationMethod.Directional);
        Headless.Settle();
        Assert.True(w.Home.First.IsFocused);
        Assert.False(page.Awake);
        Assert.True(w.Tabs.Making);
        w.Loading = false;
        w.Now += TimeSpan.FromMilliseconds(300);
        w.Tabs.Turn();
        Assert.False(page.IsEffectivelyVisible);
        w.Settle();
        Assert.Equal(["games", "media"], w.Tabs.Ready.Order());
        Assert.All(w.Made, m => Assert.Equal(0, m.Page.Woken));

        Assert.Same(page, w.Go("games"));
        Assert.True(page.IsEffectivelyVisible && page.Awake && page.First.IsFocused);
        Assert.Equal(1, page.Woken);
        Assert.False(w.Home.Awake); // covered, and still in the window
        Assert.NotNull(TopLevel.GetTopLevel(w.Home));
    });

    [Fact]
    public void A_tab_only_passed_by_is_kept_and_one_that_was_used_opens_fresh() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        var page = w.Go("games");
        w.Back();
        Assert.False(page.Awake);
        Assert.Contains("games", w.Tabs.Ready);
        Assert.Same(page, w.Go("games"));
        w.Tabs.Pressed(page, NavAction.Down);
        w.Back();
        Assert.Null(TopLevel.GetTopLevel(page));
        Assert.DoesNotContain("games", w.Tabs.Ready);
        w.Settle();
        Assert.NotSame(page, w.Go("games"));
    });

    [Fact]
    public void A_page_made_from_something_that_changed_is_not_shown() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        var old = w.Made.Single(m => m.Route == "games").Page;
        w.Stamp = 2;
        Assert.NotSame(old, w.Go("games"));
        Assert.Null(TopLevel.GetTopLevel(old));
        // The other one is made again at the next rest.
        w.Settle();
        Assert.Equal(2, w.Made.Count(m => m.Route == "media"));
    });

    /// <summary>A hidden page's art and busy ring made the window draw every frame with nothing moving on screen.</summary>
    [Fact]
    public void A_hidden_page_moves_nothing_and_dims_nothing() => Headless.Run(() =>
    {
        var frame = new NavigationFrame { PageTransition = null };
        var ring = new CouchSpinner();
        var tiles = new[] { new CouchTile { Title = "Cedar" }, new CouchTile { Title = "Harbour" } };
        var under = new Tab { Content = new StackPanel { Children = { ring, tiles[0], tiles[1] } } };
        frame.Push(under);
        var window = Headless.Show(frame);
        try
        {
            tiles[0].Focus(NavigationMethod.Directional);
            Headless.Settle();
            var slot = CouchTile.DimScope(tiles[0])!;
            Assert.Contains(CouchTile.TileFocusClass, slot.Classes);
            Assert.DoesNotContain(CouchTile.TileFocusClass, window.Classes);
            Thread.Sleep(40);
            Headless.Settle();
            Assert.NotEqual(0, ring.Angle);

            var top = new CouchTile { Title = "Ember" };
            frame.Push(new Tab { Content = top });
            top.Focus(NavigationMethod.Directional);
            Headless.Settle();
            Assert.DoesNotContain(CouchTile.TileFocusClass, slot.Classes);
            Assert.Contains(CouchTile.TileFocusClass, CouchTile.DimScope(top)!.Classes);
            double angle = ring.Angle;
            Thread.Sleep(40);
            Headless.Settle();
            Assert.Equal(angle, ring.Angle);

            frame.GoBack();
            Thread.Sleep(40);
            Headless.Settle();
            Thread.Sleep(40);
            Headless.Settle();
            Assert.NotEqual(angle, ring.Angle);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void None_are_kept_while_a_game_runs() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        w.Away = true;
        w.Tabs.Turn();
        Assert.Empty(w.Tabs.Ready);
        Assert.All(w.Made, m => Assert.Null(TopLevel.GetTopLevel(m.Page)));
        Assert.Single(w.Frame.Layers.Held);
    });

    [Fact]
    public void Nothing_is_made_while_something_goes_on_and_a_tab_not_ready_is_asked_for_again() => Headless.Run(() =>
    {
        using var w = new World { Still = false };
        int asked = 0;
        w.Make = r => { if (r == "media") asked++; return r == "media" ? null : new Tab(); };
        w.Now += TimeSpan.FromMinutes(1);
        w.Tabs.Turn();
        Assert.Equal(0, asked);
        w.Still = true;
        w.Tabs.Turn();
        Assert.Equal(0, asked); // the rest starts when it is still again
        for (int i = 0; i < 5; i++) w.Settle();
        Assert.Equal(10, asked); // it stops asking
        Assert.True(w.Tabs.Done);
        w.Tabs.Pressed(w.Home, NavAction.Down); // until someone is there again
        Assert.False(w.Tabs.Done);
    });
}
