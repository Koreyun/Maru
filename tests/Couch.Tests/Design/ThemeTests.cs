using Couch.Core.Design;
using Couch.Core.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

public class ThemeTests
{
    public static TheoryData<string, string> EveryThemeAndAccent()
    {
        var data = new TheoryData<string, string>();
        foreach (var t in T.Themes.All)
            foreach (var a in T.Accents.All) data.Add(t.Id, a.Id);
        return data;
    }

    public static TheoryData<string> EveryTheme() => new(T.Themes.All.Select(t => t.Id));

    private static T.ThemePalette Palette(string theme, string accent = "blue") => T.Themes.Resolve(theme, accent);

    [Theory]
    [MemberData(nameof(EveryTheme))]
    public void Body_text_meets_WCAG_AA_on_everything_it_is_drawn_on(string theme)
    {
        var p = Palette(theme);
        foreach (var text in new[] { T.Colors.TextPrimary, T.Colors.TextSecondary, T.Colors.TextTertiary })
            foreach (var bg in p.TextBackgrounds)
            {
                double ratio = text.ContrastOn(bg.Value);
                Assert.True(ratio >= 4.5, $"{theme}: {text} on {bg.Name} ({bg.Value}) is {ratio:0.00}:1, needs 4.5:1");
            }
    }

    [Theory]
    [MemberData(nameof(EveryThemeAndAccent))]
    public void Every_accent_works_in_every_theme(string theme, string accent)
    {
        var p = Palette(theme, accent);
        Assert.True(T.Colors.TextOnAccent.ContrastOn(p.Accent) >= 3.0, $"white on {accent} is for large text and needs 3:1");
        Assert.True(p.Accent.ContrastOn(p.BgBase) >= 3.0, $"{accent} must stand out 3:1 from the {theme} page");
        Assert.True(p.Accent.ContrastOn(p.BgRaised) >= 3.0, $"{accent} must stand out 3:1 from {theme} tiles");
    }

    [Theory]
    [MemberData(nameof(EveryTheme))]
    public void Layers_get_lighter_and_glass_is_translucent(string theme)
    {
        var p = Palette(theme);
        var layers = new[] { p.BgBase, p.BgRaised, p.BgOverlay, p.BgControl };
        for (int i = 1; i < layers.Length; i++) Assert.True(layers[i].RelativeLuminance > layers[i - 1].RelativeLuminance);
        Assert.InRange(p.Glass.A, 128, 230);
        Assert.True(p.GlassEdge.A < 64, "the edge is a hairline of light, not a border");
        Assert.True(T.Colors.TextOnFocus.ContrastOn(T.Colors.FocusFill) >= 4.5);
    }

    [Theory]
    [MemberData(nameof(EveryTheme))]
    public void Every_theme_has_every_colour_the_shell_looks_up(string theme)
    {
        var names = Palette(theme).All.Select(c => c.Name).ToArray();
        Assert.Equal(T.Colors.All.Select(c => c.Name), names);
        Assert.Equal(names.Length, names.Distinct().Count());
    }

    [Fact]
    public void Midnight_is_true_black_for_OLED()
    {
        Assert.Equal(DesignColor.Rgb(0, 0, 0), T.Themes.Midnight.BgBase);
    }

    [Fact]
    public void Dark_is_the_original_look_and_the_default()
    {
        Assert.Equal(T.Colors.BgBase, T.Themes.Dark.BgBase);
        Assert.Equal(T.Colors.Glass, T.Themes.Dark.Glass);
        Assert.Equal(T.Colors.Accent, T.Themes.Dark.Accent);
        Assert.Same(T.Themes.Dark, T.Themes.All[0]);
        Assert.Equal(T.Themes.Dark, T.Themes.Resolve(TestPc.Settings.Theme, TestPc.Settings.AccentColor));
    }

    [Fact]
    public void Unknown_names_fall_back_to_ink_and_wood()
    {
        var p = T.Themes.Resolve("neon", "chartreuse");
        Assert.Equal(T.Themes.Dark.BgBase, p.BgBase);
        Assert.Equal(T.Accents.Maru.Color, p.Accent);
        Assert.Equal(T.Accents.Maru.Color, T.Themes.Resolve(null, "violet").Accent);
        Assert.Equal(T.Themes.Graphite.BgBase, T.Themes.Resolve("GRAPHITE", null).BgBase);
    }

    [Fact]
    public void The_settings_offer_exactly_the_themes_and_accents()
    {
        Assert.Equal(T.Themes.All.Select(t => t.Id), SettingsCatalog.Get("Theme").Choices.Select(c => c.Value));
        Assert.Equal(T.Themes.All.Select(t => t.Label), SettingsCatalog.Get("Theme").Choices.Select(c => c.Label));
        Assert.Equal(T.Accents.All.Select(a => a.Id), SettingsCatalog.Get("AccentColor").Choices.Select(c => c.Value));
        Assert.Equal(T.Accents.All.Select(a => a.Label), SettingsCatalog.Get("AccentColor").Choices.Select(c => c.Label));
    }

    [Fact]
    public void Frosted_art_is_darkened_enough_that_glass_text_reads_over_white_art()
    {
        Assert.InRange(T.Material.FrostBrightness, 0.1, 0.6);
        Assert.True(T.Material.BrightestFrost.R <= 255 * T.Material.FrostBrightness);
        Assert.InRange(T.Material.AmbientDim, 0.3, 0.9);
    }
}
