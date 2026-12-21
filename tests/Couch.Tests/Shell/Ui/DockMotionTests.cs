using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;
using Couch.Shell.QuickMenu;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// Two of rc.52's fixes on the D3 redesign's new parts: the quick menu slides in and out as the
/// sheets do (from the foot now), and a control of the player's panel (class still) changes at once,
/// its sill included, since every faded step there is a frame drawn into the video.
/// </summary>
public class DockMotionTests
{
    [Fact]
    public void The_dock_slides_up_from_the_foot_and_fades_like_the_sheets() => Headless.Run(() =>
    {
        var panel = new QuickMenuPanel(SampleQuickMenu.Model("Ember", full: true));
        SidePanelMotion.StartAway(panel);
        var window = Headless.Show(panel, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            Assert.Equal(T.Size.SheetSlide, panel.RenderTransform!.Value.M32, 0.01);
            Assert.Equal(0, panel.RenderTransform.Value.M31, 0.01);
            Assert.Equal(0, panel.Opacity);
            SidePanelMotion.In(panel);
            // Only the place and the opacity move: nothing that lays the menu out again.
            Assert.Equal(new AvaloniaProperty[] { Visual.OpacityProperty, Visual.RenderTransformProperty }.OrderBy(p => p.Name),
                panel.Transitions!.Cast<Avalonia.Animation.TransitionBase>().Select(t => t.Property!).OrderBy(p => p.Name));
            Headless.Until(() => panel.Opacity >= 1 && Math.Abs(panel.RenderTransform!.Value.M32) <= 0.5);
            Assert.Equal(1, panel.Opacity, 0.01);
            Assert.Equal(0, panel.RenderTransform.Value.M32, 0.5);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void In_the_players_panel_the_sill_does_not_fade() => Headless.Run(() =>
    {
        int Fades(params string[] classes)
        {
            var button = new CouchButton { Content = "Off" };
            button.Classes.AddRange(classes);
            var window = Headless.Show(button);
            Headless.Settle();
            int fades = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Sill").Transitions?.Count ?? 0;
            window.Close();
            return fades;
        }
        Assert.Equal(1, Fades());
        Assert.Equal(0, Fades("still"));
    });
}
