using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The motion audit of 2026-12-17 (Maru.exe --profile-nav FILE --profile-motion): every transition read
/// frame by frame on the desk. What it found cut short, doubled or jumping stays fixed here.
/// </summary>
public class MotionContinuityTests
{
    private static void Frame()
    {
        Thread.Sleep(8);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Frames until this is so, or for half a minute (only a test that fails anyway waits that long); what was read on each.</summary>
    private static List<double> Until(Func<bool> done, Func<double> read)
    {
        var seen = new List<double>();
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!done() && DateTime.UtcNow < until)
        {
            seen.Add(read());
            Frame();
        }
        seen.Add(read());
        return seen;
    }

    /// <summary>The dim behind a menu was hidden with a fifth of it still there (by a timer of the fade's own length).</summary>
    [Fact]
    public void A_dialog_and_its_dim_are_taken_away_only_once_they_have_faded() => Headless.Run(() =>
    {
        var frame = new NavigationFrame();
        var window = Headless.Show(frame, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            frame.Push(new Border { Child = new CouchButton { Content = "One" } });
            Headless.Settle();
            frame.Ask("Return home?", "The desk comes back as it was.", "Return", () => { });
            Headless.Settle();
            var dialog = window.GetVisualDescendants().OfType<CouchDialog>().Single();
            Until(() => dialog.Opacity >= 1 && frame.Scrim.Opacity >= 1, () => 0);
            Assert.Equal(1, dialog.Opacity, 0.001);
            Assert.True(frame.CloseOverlay());
            double card = 1;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan read = default, last = default;
            Until(() => TopLevel.GetTopLevel(dialog) is null, () =>
            {
                last = clock.Elapsed - read;
                read = clock.Elapsed;
                return TopLevel.GetTopLevel(dialog) is null ? 0 : card = dialog.Opacity;
            });
            Assert.Null(TopLevel.GetTopLevel(dialog));
            if (clock.Elapsed > 2 * T.Motion.Close.Duration) return; // a stalled PC: MotionEnd takes it away after twice the fade
            Assert.Equal(0, frame.Scrim.Opacity); // read the moment the card went
            // On the frame before its last. A busy PC can leave one long frame there, and the fade ends inside it.
            Assert.True(card < 0.15 || last > TimeSpan.FromMilliseconds(25), $"the card went at {card}, {last.TotalMilliseconds:0} ms after");
        }
        finally { window.Close(); }
    });

    /// <summary>B pressed while a menu still opens: it was whole for a frame, then faded.</summary>
    [Fact]
    public void A_dialog_closed_while_it_opens_goes_on_from_where_it_is() => Headless.Run(() =>
    {
        var dialog = new CouchDialog { Title = "Return home?" };
        var window = Headless.Show(new Panel { Children = { dialog } });
        try
        {
            dialog.IsOpen = true;
            var opening = Until(() => dialog.Opacity > 0.1, () => dialog.Opacity);
            double at = dialog.Opacity;
            Assert.InRange(at, 0.1, 0.95);
            dialog.IsOpen = false;
            var closing = Until(() => dialog.Opacity <= 0, () => dialog.Opacity);
            Assert.All(closing, o => Assert.True(o <= at + 0.001, $"{o} after {at}"));
            Assert.Equal(0, dialog.Opacity);
            // And whole again the next time: nothing was left holding it.
            dialog.IsOpen = true;
            Until(() => dialog.Opacity >= 1, () => 0);
            Assert.Equal(1, dialog.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_menu_closed_while_it_opens_goes_on_from_where_it_is() => Headless.Run(() =>
    {
        var panel = new Border { Width = 100, Height = 100 };
        SidePanelMotion.StartAway(panel);
        var window = Headless.Show(panel);
        try
        {
            SidePanelMotion.In(panel);
            Until(() => panel.Opacity > 0.1, () => 0);
            double at = panel.Opacity;
            Assert.InRange(at, 0.1, 0.95);
            SidePanelMotion.Out(panel);
            Assert.Equal(at, panel.Opacity, 0.02);
            Assert.All(Until(() => panel.Opacity <= 0, () => panel.Opacity), o => Assert.True(o <= at + 0.001, $"{o} after {at}"));
            Assert.Equal(0, panel.Opacity);
        }
        finally { window.Close(); }
    });

    /// <summary>Focus coming to a shelf on another cover than the last told the lamp twice, and its light was there at once.</summary>
    [Fact]
    public void The_lamp_comes_up_where_focus_lands() => Headless.Run(() =>
    {
        var shelf = new FloorShelf(T.Floor.Shelf, 500);
        shelf.SetCovers(Enumerable.Range(0, 6).Select(i => new CouchTile { Title = "Cover " + i }));
        var window = Headless.Show(shelf);
        try
        {
            var lamp = shelf.GetVisualDescendants().OfType<Border>().First(b => b.Width == T.Floor.Shelf.FocusWidth + T.Floor.LampReach);
            Assert.Equal(0, lamp.Opacity);
            shelf.Covers[3].Focus(Avalonia.Input.NavigationMethod.Directional);
            Assert.Equal(3, shelf.Current);
            Assert.True(lamp.Opacity < 0.5, $"{lamp.Opacity} at once");
            Until(() => lamp.Opacity >= 1, () => 0);
            Assert.Equal(1, lamp.Opacity);
        }
        finally { window.Close(); }
    });

    /// <summary>The cover a menu opened over was dark at once for a frame, then faded back.</summary>
    [Fact]
    public void A_cover_that_gives_its_focus_to_a_menu_never_dims_and_one_that_gives_it_to_a_cover_does() => Headless.Run(() =>
    {
        CouchTile one = new() { Title = "One" }, two = new() { Title = "Two" };
        var menu = new CouchButton { Content = "Home" };
        var window = Headless.Show(new StackPanel { Children = { one, two, menu } });
        try
        {
            double Dim(CouchTile t) => t.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Dim").Opacity;
            one.Focus(Avalonia.Input.NavigationMethod.Directional);
            Until(() => Dim(two) >= 1, () => 0);
            Assert.Equal(1, Dim(two));
            menu.Focus(Avalonia.Input.NavigationMethod.Directional);
            Assert.All(Until(() => Dim(two) <= 0, () => Dim(one)), d => Assert.Equal(0, d));
            one.Focus(Avalonia.Input.NavigationMethod.Directional);
            two.Focus(Avalonia.Input.NavigationMethod.Directional);
            Until(() => Dim(one) >= 1, () => 0);
            Assert.Equal(1, Dim(one));
            Until(() => Dim(two) <= 0, () => 0);
            Assert.Equal(0, Dim(two));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_setup_step_fades_in_and_its_title_stays_where_it_was() => Headless.Run(() =>
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe() };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        var window = Headless.Show(page, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            double Top() => page.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("title")).TranslatePoint(default, page)!.Value.Y;
            double at = Top();
            double floor = 0;
            foreach (var step in Enum.GetValues<SetupStep>())
            {
                if (step != page.ViewModel.Step)
                {
                    page.ShowStep(step);
                    Assert.True(page.StepScroller.Opacity < 0.5, $"{step}: there at once");
                }
                Until(() => page.StepScroller.Opacity >= 1, () => 0);
                Headless.Settle();
                Assert.Equal(1, page.StepScroller.Opacity);
                Assert.Equal(at, Top(), 0.5);
                // The drawing's floor stands in one place too, whatever the list over it.
                double line = page.Picture.TranslatePoint(new Point(0, T.Size.IllustrationFloorY), page)!.Value.Y;
                if (floor == 0) floor = line;
                Assert.Equal(floor, line, 12);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Another_albums_cover_fades_in_over_the_last() => Headless.Run(() =>
    {
        static WriteableBitmap Art() => new(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        var stand = new NowPlayingStand { Source = Art() };
        Assert.False(stand.Fading); // the first one is there with the page
        var window = Headless.Show(stand);
        try
        {
            stand.Source = Art();
            Assert.True(stand.Fading);
            Until(() => !stand.Fading, () => 0);
            Assert.False(stand.Fading); // and the last one is let go
            stand.Source = null;
            Assert.False(stand.Fading);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Every_motion_of_the_interface_is_in_the_gallery_and_the_dim_never_springs()
    {
        Assert.All(T.Motion.Interface, m => Assert.Contains(m, T.Motion.All));
        Assert.Contains(T.Motion.ScrimIn, T.Motion.Interface);
        Assert.NotEqual(T.Easing.Spring, T.Motion.ScrimIn.Easing);
    }
}
