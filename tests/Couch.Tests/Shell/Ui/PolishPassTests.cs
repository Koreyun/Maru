using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Shell.Design.Controls;

namespace Couch.Tests.Shell.Ui;

/// <summary>The polish pass of 2026-11-19 (evening): small rules found on the 4K captures.</summary>
public class PolishPassTests
{
    [Fact]
    public void An_error_with_one_step_shows_it_without_a_number() => Headless.Run(() =>
    {
        // "Films and shows cannot play yet" showed "1.  Choose Install video player…" alone.
        var one = new CouchErrorView { Steps = ["Choose Install video player."] };
        Assert.Equal([new NumberedStepItem(null, "Choose Install video player.")], one.NumberedSteps);

        var two = new CouchErrorView { Steps = ["Try again.", "Send the logs."] };
        Assert.Equal([new NumberedStepItem("1.", "Try again."), new NumberedStepItem("2.", "Send the logs.")], two.NumberedSteps);
    });

    [Theory]
    [InlineData("standard", 300)]
    [InlineData("larger-text", 300)]
    [InlineData("larger-text", 340)]
    [InlineData("larger-text", 380)]
    [InlineData("larger-text", 420)]
    public void A_list_rows_value_gives_way_before_its_title_breaks_a_word(string look, double width) => Headless.Run(() => Looks.With(look, () =>
    {
        // Larger text, Picture and sound: "Sou / nd" beside "Denon AVR-X1800H".
        var row = new CouchListRow { Title = "Sound", Value = "Denon AVR-X1800H", Width = width, Icon = Avalonia.Media.Geometry.Parse("M0,0 L10,10") };
        var window = Headless.Show(row);
        try
        {
            Headless.Settle();
            var title = row.GetVisualDescendants().OfType<CouchTitleText>().Single();
            Assert.False(title.SplitsAWord(), $"{look} {width}: the title broke a word: lines {title.TextLayout.TextLines.Count}, title {title.Bounds.Width:0}, kept {title.KeptWordsWhole}, wrap {title.TextWrapping}");
            Assert.Single(title.TextLayout.TextLines);
            Assert.False(title.KeptWordsWhole, $"{look}: the title was cut instead of the value");
        }
        finally { window.Close(); }
    }));

    [Theory]
    [InlineData("standard")]
    [InlineData("larger-text")]
    public void A_sheet_row_keeps_its_title_whole_beside_a_long_value(string look) => Headless.Run(() => Looks.With(look, () =>
    {
        // Picture and sound, Larger text: "Sou / nd" beside "Denon AVR-X1800H".
        var sheet = new CouchSheet("Picture and sound", "Night Raid",
        [
            new MenuChoice("Resolution", "IconScreen", () => { }, "2560 × 1440"),
            new MenuChoice("Sound", "IconSound", () => { }, "Denon AVR-X1800H"),
        ]);
        sheet.Open();
        var window = Headless.Show(new Panel { Width = Couch.Core.Design.DesignTokens.ReferenceWidth, Height = Couch.Core.Design.DesignTokens.ReferenceHeight, Children = { sheet } });
        try
        {
            Headless.Settle();
            var row = sheet.GetVisualDescendants().OfType<CouchListRow>().Single(r => r.Title == "Sound");
            var title = row.GetVisualDescendants().OfType<CouchTitleText>().Single();
            Assert.False(title.SplitsAWord(), $"{look}: lines {title.TextLayout.TextLines.Count}, title {title.Bounds.Width:0}, row {row.Bounds.Width:0}, kept {title.KeptWordsWhole}");
            Assert.Single(title.TextLayout.TextLines);
        }
        finally { window.Close(); }
    }));

    [Fact]
    public void The_quick_menus_back_line_names_the_button_of_the_pad_in_use()
    {
        // The power and sleep timer sheets said "B goes back" to a PlayStation pad.
        Assert.Equal("B goes back", Couch.Shell.QuickMenu.QuickMenuPanel.BackLine(Couch.Core.Input.PadFamily.Xbox));
        Assert.DoesNotContain("B ", Couch.Shell.QuickMenu.QuickMenuPanel.BackLine(Couch.Core.Input.PadFamily.PlayStation));
    }
}
