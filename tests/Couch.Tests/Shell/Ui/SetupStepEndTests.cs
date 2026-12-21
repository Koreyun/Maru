using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Setup's TV step (overnight sweep, 2026-12-14): its "On the TV, once" lines come after the last
/// row and take no focus, so with a controller they stayed faded under the scroller's edge. On Back
/// or Next the step now shows its end. And the brand list puts every note in one place.
/// </summary>
public class SetupStepEndTests
{
    [Fact]
    public void On_Next_the_TV_step_shows_its_last_lines() => Headless.Run(() =>
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(), Capture = true };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        var window = Headless.Show(page, 3840 / 2, 2160 / 2);
        bool animate = FocusScroller.Animate;
        FocusScroller.Animate = false;
        try
        {
            page.ShowStep(SetupStep.Tv);
            Headless.Settle();
            var scroll = page.StepScroller;
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 1, "the TV step fits without scrolling; this test needs it not to");

            var next = page.GetVisualDescendants().OfType<CouchButton>().Single(b => Equals(b.Content, "Next"));
            next.Focus();
            Headless.Settle();
            Assert.True(scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1,
                $"scrolled to {scroll.Offset.Y} of {scroll.Extent.Height - scroll.Viewport.Height}");
        }
        finally
        {
            FocusScroller.Animate = animate;
            window.Close();
        }
    });

    [Fact]
    public void The_TV_brands_put_every_note_under_its_label() => Headless.Run(() =>
    {
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(), Capture = true };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        var window = Headless.Show(page, 3840 / 2, 2160 / 2);
        try
        {
            page.ShowStep(SetupStep.Tv);
            Headless.Settle();
            var brands = page.StepControls.OfType<CouchListRow>().Where(r => r.Tag is "androidtv" or "lg" or "none").ToList();
            Assert.Equal(3, brands.Count);
            Assert.All(brands, r => Assert.True(r.ValueBelow, $"{r.Title}: note beside the label"));
        }
        finally { window.Close(); }
    });
}
