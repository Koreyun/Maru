using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>The tokens behind design review round 2's page fixes (show page, details pages).</summary>
public class DetailsTokenTests
{
    [Fact]
    public void White_hero_art_stays_under_seventy_percent_at_the_top_and_right()
    {
        Assert.True(T.Material.HeroBrightness(1, 0) <= 0.5);         // the top-right corner
        Assert.True(T.Material.HeroBrightness(0.5, 0) <= 0.7);       // the top edge
        Assert.True(T.Material.HeroBrightness(1, 0.5) <= 0.7);       // the right edge
        // The quarter the review measured (x 1400-1920, y 0-300) is no longer pure white anywhere.
        Assert.True(T.Material.HeroBrightness(1400.0 / 1920, 300.0 / 1080) < 1);
        // Where the title and buttons are (bottom left), the art is untouched.
        Assert.Equal(1, T.Material.HeroBrightness(0.2, 0.6));
    }

    [Fact]
    public void A_large_focused_row_is_lit_but_never_white()
    {
        foreach (var theme in T.Themes.All)
        {
            Assert.NotEqual(T.Colors.FocusFill, theme.FocusTint);
            Assert.Equal(255, theme.FocusTint.A);
            // The row's text is white and its secondary lines TextSecondary: both meet WCAG AA on it.
            // (Tertiary text is never drawn on a focused episode row.)
            Assert.True(T.Colors.TextPrimary.ContrastOn(theme.FocusTint) >= 4.5);
            Assert.True(T.Colors.TextSecondary.ContrastOn(theme.FocusTint) >= 4.5);
        }
    }

    [Fact]
    public void The_list_edge_fade_is_longer_than_the_header_fade() =>
        Assert.True(T.Size.ListEdgeFade > T.Size.ScrollFade);
}
