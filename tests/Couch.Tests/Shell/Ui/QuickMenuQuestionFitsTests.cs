using Avalonia.VisualTree;
using Couch.Core.Power;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.QuickMenu;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The quick menu's questions (overnight sweep, 2026-12-14): at Larger text "Stay" and "Exit to
/// desktop" side by side ran past the panel's edge. The two buttons now wrap to a second line when
/// they don't fit, in every look and for every question the panel asks.
/// </summary>
public class QuickMenuQuestionFitsTests
{
    public static IEnumerable<object[]> Cases() =>
        from look in Looks.Layout
        from question in new[] { "desk", "quit", "power" }
        select new object[] { question, look };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Both_buttons_sit_inside_the_panel(string question, string look) => Headless.Run(() => Looks.With(look, () =>
    {
        var model = SampleQuickMenu.Model("Ember", full: true);
        var panel = new QuickMenuPanel(model);
        var window = Headless.Show(panel, T.ReferenceWidth, T.ReferenceHeight);
        try
        {
            Headless.Settle();
            switch (question)
            {
                case "desk": model.Choose(QuickMenuItem.BackToDesk).GetAwaiter().GetResult(); break;
                case "quit": model.Choose(QuickMenuItem.QuitGame).GetAwaiter().GetResult(); break;
                default: model.Choose(QuickMenuItem.Power).GetAwaiter().GetResult(); model.ChoosePower(PowerChoice.Sleep); break;
            }
            Headless.Settle();
            var buttons = panel.GetVisualDescendants().OfType<CouchButton>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.Equal(2, buttons.Count);
            var edge = FocusController.LayoutBox(panel, window)!.Value;
            foreach (var b in buttons)
            {
                var box = FocusController.LayoutBox(b, window)!.Value;
                Assert.True(box.Left >= edge.Left + T.Space.L - 0.5 && box.Right <= edge.Right - T.Space.L + 0.5,
                    $"{question} ({look}): \"{b.Content}\" spans {box.Left:0} to {box.Right:0}, the panel {edge.Left:0} to {edge.Right:0}");
            }
        }
        finally { window.Close(); }
    }));
}
