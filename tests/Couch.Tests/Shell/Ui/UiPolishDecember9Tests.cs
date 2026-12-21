using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Pages.Settings;
using Couch.Shell.Pages.Setup;
using Couch.Shell.QuickMenu;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// The overnight UI polish pass of 2026-12-09: each look it
/// fixed, kept as a rule, in the standard look and at Larger text.
/// </summary>
public class UiPolishDecember9Tests
{
    /// <summary>Where a control's left edge sits in another's coordinates.</summary>
    private static double LeftIn(Visual v, Visual root) => v.TranslatePoint(default, root)!.Value.X;

    [Theory]
    [InlineData("standard")]
    [InlineData("larger-text")]
    public void A_quick_menu_questions_focused_Cancel_lifts_whole_inside_the_menu(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        // Quit Ember?: the focused Cancel was cut flat along its foot by the menu's scroller.
        var panel = new QuickMenuPanel(SampleQuickMenu.Model("Ember", true));
        var window = Headless.Show(panel);
        try
        {
            panel.FocusFirst();
            Headless.Settle();
            var cancel = panel.Pressables[0];
            Assert.Equal("Cancel", cancel.Content);
            double scale = cancel.Bounds.Width >= T.Focus.WideFrom ? T.Focus.WideScale : T.Focus.Scale;
            double growth = cancel.Bounds.Height * (scale - 1) / 2;
            // Where the row of buttons ends by layout (Quit game, beside it, is not lifted).
            var row = panel.Pressables[1];
            double bottom = row.TranslatePoint(new Point(0, row.Bounds.Height), panel)!.Value.Y;
            // The floor line is under the question now; the lift and the sill stay over it.
            var floor = panel.GetVisualDescendants().OfType<FloorLine>().Single();
            double room = floor.TranslatePoint(default, panel)!.Value.Y - bottom - T.Floor.SillGap - T.Floor.SillHeight;
            Assert.True(room >= growth, $"{look}: {room:0.0} px under Cancel for a lift of {growth:0.0}");
        }
        finally { window.Close(); }
    }));

    [Theory]
    [InlineData("standard")]
    [InlineData("larger-text")]
    public void An_error_cards_steps_hang_their_words_clear_of_the_number(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        // "1.  Open setup, enter the TV's network address, …" wrapped its second line back under "1.".
        var view = new CouchErrorView
        {
            Title = "The TV is not set up yet",
            Steps =
            [
                "Open setup, enter the TV's network address, and on the TV allow the connection when it asks “Allow USB debugging?”.",
                "Or switch TV control off in Settings and change the TV's input yourself.",
            ],
        };
        var window = Headless.Show(view);
        try
        {
            Headless.Settle();
            var steps = view.GetVisualDescendants().OfType<CouchNumberedStep>().ToList();
            Assert.Equal(2, steps.Count);
            Assert.Equal(["1.", "2."], steps.Select(s => s.NumberView.Text));
            // The first step wraps, and its words start right of its number, as the second's do.
            Assert.True(steps[0].TextView.TextLayout.TextLines.Count > 1, $"{look}: the long step did not wrap");
            double first = LeftIn(steps[0].TextView, view), second = LeftIn(steps[1].TextView, view);
            Assert.Equal(first, second, 0.5);
            Assert.True(first >= LeftIn(steps[0].NumberView, view) + steps[0].NumberView.Bounds.Width, $"{look}: the words start under the number");
            // The numbers stay on the card's left edge, under the title.
            var title = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == view.Title);
            foreach (var s in steps) Assert.Equal(LeftIn(title, view), LeftIn(s.NumberView, view), 0.5);
            // No text on the card carries its own number any more.
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is { } s && System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d\.\s+\w"));
        }
        finally { window.Close(); }
    }));

    [Theory]
    [InlineData("standard")]
    [InlineData("larger-text")]
    public void Setups_step_names_and_numbered_steps_line_up(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        // "7.  Controller" started left of "4.  Main desk screen" (a narrower digit), and the
        // current step's bolder number pushed its name further right.
        var ctx = new SettingsContext { Store = new MemorySettingsStore(), Probe = () => new SimulatedSetupProbe(), Capture = true };
        var page = new SetupPage(ctx, new SetupViewModel(TestPc.Settings, ctx.Probe(), _ => ""));
        var window = Headless.Show(page, 3840 / 2, 2160 / 2);
        try
        {
            page.ShowStep(SetupStep.Tv);
            Headless.Settle();
            var all = page.GetVisualDescendants().OfType<CouchNumberedStep>().Where(s => s.IsEffectivelyVisible).ToList();
            // The four stage names (the TV is a stage of one step), then the TV's three steps.
            var names = all.Where(s => s.TextView.TextWrapping == Avalonia.Media.TextWrapping.NoWrap).ToList();
            Assert.Equal(4, names.Count);
            var lefts = names.Select(s => LeftIn(s.TextView, page)).ToList();
            Assert.True(lefts.Max() - lefts.Min() < 0.5, $"{look}: names start at {string.Join(", ", lefts.Select(l => l.ToString("0.0")))}");
            var tvSteps = all.Except(names).ToList();
            Assert.NotEmpty(tvSteps);
            var tvLefts = tvSteps.Select(s => LeftIn(s.TextView, page)).ToList();
            Assert.True(tvLefts.Max() - tvLefts.Min() < 0.5, $"{look}: the TV steps start at {string.Join(", ", tvLefts.Select(l => l.ToString("0.0")))}");
            // Your screens' three steps hang under its name, their words in line with the stages' names.
            page.ShowStep(SetupStep.DeskScreens);
            Headless.Settle();
            var side = page.GetVisualDescendants().OfType<CouchNumberedStep>()
                .Where(s => s.IsEffectivelyVisible && s.TextView.TextWrapping == Avalonia.Media.TextWrapping.NoWrap).ToList();
            Assert.Equal(7, side.Count);
            var sideLefts = side.Select(s => LeftIn(s.TextView, page)).ToList();
            Assert.True(sideLefts.Max() - sideLefts.Min() < 0.5, $"{look}: the side list starts at {string.Join(", ", sideLefts.Select(l => l.ToString("0.0")))}");
        }
        finally { window.Close(); }
    }));

    [Fact]
    public void A_single_step_has_no_number_and_starts_flush() => Headless.Run(() =>
    {
        var view = new CouchErrorView { Title = "Films and shows cannot play yet", Steps = ["Choose Install video player."] };
        var window = Headless.Show(view);
        try
        {
            Headless.Settle();
            var step = view.GetVisualDescendants().OfType<CouchNumberedStep>().Single();
            Assert.False(step.NumberView.IsVisible);
            Assert.Equal(LeftIn(step, view), LeftIn(step.TextView, view), 0.5);
        }
        finally { window.Close(); }
    });

    /// <summary>The gap from a title's foot to the top of the sentence under it.</summary>
    private static double TitleGap(Control card, string title)
    {
        var blocks = card.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
        var head = blocks.Single(t => t.Text == title);
        var next = blocks.First(t => t.Classes.Contains("secondary"));
        double headFoot = head.TranslatePoint(new Point(0, head.Bounds.Height), card)!.Value.Y;
        return next.TranslatePoint(default, card)!.Value.Y - headFoot;
    }

    [Fact]
    public void A_notice_and_an_error_card_keep_their_title_and_sentence_together() => Headless.Run(() =>
    {
        // "This film is no longer here" sat a full SpaceL above its sentence; the error card, SpaceS.
        var notice = new CouchNotice { Title = "This film is no longer here", Text = "It was removed from your media folders." };
        var error = new CouchErrorView { Title = "The game did not start", Message = "Its store was asked to start it, and it did not open." };
        var window = Headless.Show(new StackPanel { Children = { notice, error } });
        try
        {
            Headless.Settle();
            Assert.Equal(T.Space.S, TitleGap(notice, notice.Title!), 0.5);
            Assert.Equal(TitleGap(error, error.Title!), TitleGap(notice, notice.Title!), 0.5);
        }
        finally { window.Close(); }
    });
}
