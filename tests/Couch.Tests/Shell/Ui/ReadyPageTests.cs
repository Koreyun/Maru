using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Tests.Shell.Ui;

/// <summary>The page of the cover the cursor rests on, made before A is pressed (ReadyPage, setting ShellWarmPage).</summary>
public sealed class ReadyPageTests
{
    private sealed class Covers : UserControl, IStaysUnder
    {
        public Button One { get; } = new() { Content = "One" };
        public Button Two { get; } = new() { Content = "Two" };
        public Button Play { get; } = new() { Content = "Play" };
        public Covers()
        {
            ReadyPage.SetOpens(One, new OpenGame("one"));
            ReadyPage.SetOpens(Two, new OpenGame("two"));
            Content = new StackPanel { Children = { One, Two, Play } };
        }
        public void Covered() { }
        public void ShownAgain() { }
    }

    private sealed class Details(string id) : KeptPage
    {
        public string Id => id;
        public int Woken { get; private set; }
        public Button First { get; } = new() { Content = id };
        protected override void OnInitialized() { base.OnInitialized(); Content = First; }
        protected override void Wake() => Woken++;
    }

    private sealed class World : IDisposable
    {
        private readonly Window _window;
        public readonly NavigationFrame Frame = new() { PageTransition = null };
        public readonly Covers Covers = new();
        public readonly ReadyPage Ready;
        public readonly List<Details> Made = [];
        public TimeSpan Now;
        public bool Still = true, Loading, Away;
        public object Stamp = 1;
        public bool Fails;

        public World()
        {
            Ready = new ReadyPage(Frame, o => { if (Fails) throw new InvalidOperationException("no"); var d = new Details(((OpenGame)o).GameId); Made.Add(d); return d; },
                _ => Stamp, () => Still, () => Loading, () => Away, new LoggerConfiguration().CreateLogger(), () => Now);
            Frame.Push(Covers);
            _window = Headless.Show(Frame);
            Covers.One.Focus();
        }

        public void MoveTo(Button cover) { Ready.Pressed(); cover.Focus(NavigationMethod.Directional); }

        public void Settle()
        {
            for (int i = 0; i < 8; i++) { Now += ReadyPage.Rest; Ready.Turn(); Headless.Settle(); }
        }

        /// <summary>A on a cover, as the host does it: the page made ahead, or null.</summary>
        public Details? Open(string id)
        {
            Ready.Pressed();
            var page = Ready.Take(new OpenGame(id)) as Details;
            if (page is not null) { Frame.Push(page); Headless.Settle(); }
            return page;
        }

        public void Dispose() => _window.Close();
    }

    [Fact]
    public void The_page_of_the_cover_rested_on_is_made_unseen_and_only_uncovered_by_A() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        var page = Assert.Single(w.Made);
        Assert.Equal("one", page.Id);
        Assert.Equal(new OpenGame("one"), w.Ready.Ready);
        Assert.True(page.Bounds.Width > 0, "laid out");
        Assert.False(page.IsEffectivelyVisible);
        Assert.Equal(0, page.Woken);
        Assert.True(w.Covers.One.IsFocused);

        Assert.Same(page, w.Open("one"));
        Assert.True(page.IsEffectivelyVisible && page.Awake && page.First.IsFocused);
        Assert.Single(w.Made);

        // Back on its cover it is made again, so opening it again is as quick.
        w.Ready.Pressed();
        w.Frame.GoBack();
        Headless.Settle();
        Assert.True(w.Covers.One.IsFocused);
        w.Settle();
        Assert.Equal(["one", "one"], w.Made.Select(m => m.Id));
        Assert.Null(page.GetVisualParent());
    });

    [Fact]
    public void Nothing_is_made_while_moving_along_the_covers() => Headless.Run(() =>
    {
        using var w = new World();
        for (int i = 0; i < 20; i++)
        {
            w.MoveTo(i % 2 == 0 ? w.Covers.Two : w.Covers.One);
            for (int n = 0; n < 3; n++) { w.Now += TimeSpan.FromMilliseconds(100); w.Ready.Turn(); }
        }
        Assert.Empty(w.Made);
    });

    [Fact]
    public void One_page_at_a_time_and_the_buttons_keep_it() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        w.MoveTo(w.Covers.Play);
        w.Settle();
        Assert.Equal(new OpenGame("one"), w.Ready.Ready);
        w.MoveTo(w.Covers.Two);
        w.Settle();
        Assert.Equal(["one", "two"], w.Made.Select(m => m.Id));
        Assert.Equal(new OpenGame("two"), w.Ready.Ready);
        Assert.Null(w.Made[0].GetVisualParent());
        Assert.Null(w.Open("one"));
    });

    [Fact]
    public void A_press_before_it_is_laid_out_still_uses_it() => Headless.Run(() =>
    {
        using var w = new World();
        w.Now += ReadyPage.Rest;
        w.Ready.Turn();
        var page = Assert.Single(w.Made);
        Assert.Null(TopLevel.GetTopLevel(page));
        Assert.Same(page, w.Open("one"));
        Assert.True(page.Awake);
    });

    [Fact]
    public void One_made_from_something_that_changed_is_not_used() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        w.Stamp = 2;
        Assert.Null(w.Open("one"));

        // A sheet was open over the page: a mark may have been set there.
        w.Settle();
        w.Still = false;
        w.Ready.Pressed();
        w.Still = true;
        Assert.Null(w.Open("one"));

        // Too old for "2 hours ago".
        w.Settle();
        w.Now += ReadyPage.Longest;
        Assert.Null(w.Open("one"));
    });

    [Fact]
    public void A_game_gets_the_memory_and_a_page_that_fails_is_left_to_open_itself() => Headless.Run(() =>
    {
        using var w = new World();
        w.Settle();
        w.Away = true;
        w.Ready.Turn();
        Assert.Null(w.Ready.Ready);
        Assert.Null(w.Made[0].GetVisualParent());
        w.Settle();
        Assert.Single(w.Made);

        w.Away = false;
        w.Fails = true;
        w.Ready.Pressed();
        w.Settle();
        Assert.Null(w.Open("one"));
    });

    [Fact]
    public void A_picture_coming_to_a_page_nobody_sees_is_there_at_once_and_fades_in_on_one_they_see() => Headless.Run(() =>
    {
        // The fades behind the sheet kept the window drawing, and the next press waited (2026-12-22).
        var frame = new NavigationFrame { PageTransition = null };
        var (seenTile, seenShelf) = (new CouchTile { Width = 100, Height = 150 }, new TopShelf { Floor = true });
        var (tile, shelf) = (new CouchTile { Width = 100, Height = 150 }, new TopShelf { Floor = true });
        frame.Push(new UserControl { Content = new Panel { Children = { seenShelf, seenTile } } });
        var window = Headless.Show(frame);
        frame.Layers.PutAside(new UserControl { Content = new Panel { Children = { shelf, tile } } });
        Headless.Settle();
        Thread.Sleep(60); // past the time in which a picture counts as there from the start
        foreach (var t in new[] { seenTile, tile }) t.Source = Picture();
        foreach (var s in new[] { seenShelf, shelf }) s.Source = Picture();

        Assert.NotEmpty(Art(seenTile).Transitions!);
        Assert.Equal(2, seenShelf.LayerCount.Art);
        Assert.True(Art(tile).Transitions is null or { Count: 0 });
        Assert.Equal(1, Art(tile).Opacity);
        Assert.Equal(1, shelf.LayerCount.Art);
        window.Close();

        static Image Art(CouchTile t) => t.GetVisualDescendants().OfType<Image>().First(i => i.Name == "PART_Art");
        static WriteableBitmap Picture() => new(new PixelSize(64, 36), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
    });
}
