using Couch.Core.Design;
using Couch.Core.WebApps;

namespace Couch.Tests.WebApps;

/// <summary>The web app tile's colour: the site's tint, never at the cost of readable white text (WCAG AA), in every theme.</summary>
public sealed class AppTileLookTests
{
    public static TheoryData<string> Tints()
    {
        var data = new TheoryData<string>();
        foreach (var app in WebAppCatalog.BuiltIns) data.Add(app.Tint);
        data.Add("#FFFFFF"); // a white brand
        data.Add("#FFEB3B"); // a yellow one
        data.Add("#000000");
        return data;
    }

    [Theory]
    [MemberData(nameof(Tints))]
    public void White_text_reads_on_every_part_of_every_app_tile_in_every_theme(string tint)
    {
        foreach (var theme in DesignTokens.Themes.All)
        {
            var (top, foot) = AppTileLook.Stops(tint, theme);
            Assert.True(DesignTokens.Colors.TextPrimary.ContrastOn(top) >= AppTileLook.MinTextContrast, $"{tint} top in {theme.Id}: {top}");
            Assert.True(DesignTokens.Colors.TextPrimary.ContrastOn(foot) >= AppTileLook.MinTextContrast, $"{tint} foot in {theme.Id}: {foot}");
            Assert.Equal(255, top.A);
            Assert.Equal(255, foot.A);
        }
    }

    [Fact]
    public void A_tint_shows_and_no_tint_is_the_quiet_placeholder()
    {
        var dark = DesignTokens.Themes.Dark;
        var (top, _) = AppTileLook.Stops("#E50914", dark);
        Assert.True(top.R > top.G + 60, $"Netflix's tile should read red: {top}");
        Assert.Equal((dark.BgControl, dark.BgRaised), AppTileLook.Stops("", dark));
        Assert.Equal((dark.BgControl, dark.BgRaised), AppTileLook.Stops("red", dark));
    }

    [Fact]
    public void The_icon_is_never_blown_up_and_the_letter_fits_above_the_caption_at_every_text_size()
    {
        Assert.True(AppTileLook.IconSize * 2 <= 192, "a 180 to 192 px touch icon covers the icon at 4K");
        Assert.True(AppTileLook.IconPlate > AppTileLook.IconSize);
        Assert.True(AppTileLook.IconPlate < DesignTokens.Size.TileWideHeight / 2, "the plate leaves room for the caption");
        // The tallest caption (Larger text: Subtitle and Caption at x1.3, the caption's padding) leaves room for the letter.
        double caption = DesignTokens.Space.M * 2 + (DesignTokens.Type.Subtitle.LineHeight + DesignTokens.Type.Caption.LineHeight) * 1.3;
        Assert.True(DesignTokens.Size.TileWideHeight - caption - DesignTokens.Space.L >= AppTileLook.MonogramLineHeight);
        Assert.True(AppTileLook.MonogramSize >= DesignTokens.Type.Headline.Size);
    }
}
