using Couch.Core.Design;
using Couch.Core.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>The accessibility settings as tokens (Core AccessibilityLook): text size, reduced motion, high contrast.</summary>
public class AccessibilityLookTests
{
    [Fact]
    public void The_settings_are_on_look_and_feel_off_by_default_and_read_into_one_look()
    {
        var s = TestPc.Settings;
        Assert.Equal(AccessibilityLook.Standard, AccessibilityLook.From(s));
        foreach (var name in new[] { "TextSize", "ReduceMotion", "HighContrast" })
            Assert.Equal(SettingGroup.Look, SettingsCatalog.Get(name).Group);
        Assert.Equal(["standard", "large", "larger"], SettingsCatalog.Get("TextSize").Choices.Select(c => c.Value));
        Assert.Equal(Enum.GetValues<TextSize>().Select(AccessibilityLook.Id), SettingsCatalog.Get("TextSize").Choices.Select(c => c.Value));

        var all = SettingsCatalog.With(SettingsCatalog.With(SettingsCatalog.With(s, "TextSize", "larger"), "ReduceMotion", true), "HighContrast", true);
        Assert.Equal(new AccessibilityLook(TextSize.Larger, true, true), AccessibilityLook.From(all));
        Assert.Equal(TextSize.Standard, AccessibilityLook.ParseTextSize("huge"));
        Assert.Equal(TextSize.Large, AccessibilityLook.ParseTextSize(" LARGE "));
    }

    [Theory]
    [InlineData(TextSize.Standard, 1.0)]
    [InlineData(TextSize.Large, 1.15)]
    [InlineData(TextSize.Larger, 1.3)]
    public void Text_size_scales_every_type_step_and_keeps_weight_and_tracking(TextSize size, double scale)
    {
        var look = new AccessibilityLook(size);
        Assert.Equal(scale, look.TextScale);
        foreach (var step in T.Type.All)
        {
            var s = look.Step(step);
            Assert.Equal(Math.Round(step.Size * scale), s.Size);
            Assert.Equal(Math.Round(step.LineHeight * scale), s.LineHeight);
            Assert.Equal(step.Weight, s.Weight);
            Assert.Equal(step.TrackingEm, s.TrackingEm);
            Assert.True(s.LineHeight >= s.Size, $"{s.Name}: a line is never shorter than its letters");
        }
        // Order is kept, and nothing is ever under the floor.
        var sizes = look.Type.Select(t => t.Size).ToList();
        Assert.All(sizes, v => Assert.True(v >= T.Type.Floor));
    }

    [Fact]
    public void Line_limits_drop_when_bigger_lines_no_longer_fit_their_box()
    {
        // The shelf's name: two Headline lines in the 160 high logo box at Standard (144), one from Large (2 x 83 > 160).
        Assert.Equal(2, AccessibilityLook.Standard.Lines(2, T.Size.ShelfLogoHeight, T.Type.Headline));
        Assert.Equal(1, new AccessibilityLook(TextSize.Large).Lines(2, T.Size.ShelfLogoHeight, T.Type.Headline));
        Assert.Equal(1, new AccessibilityLook(TextSize.Larger).Lines(2, T.Size.ShelfLogoHeight, T.Type.Headline));
        Assert.Equal(1, new AccessibilityLook(TextSize.Larger).Lines(3, 10, T.Type.Body)); // never fewer than one
    }

    [Fact]
    public void Reduced_motion_makes_every_interface_motion_a_short_cross_fade()
    {
        var reduced = new AccessibilityLook(ReduceMotion: true);
        Assert.False(reduced.Moves);
        foreach (var m in T.Motion.Interface.Append(T.Motion.ArtworkChange))
        {
            var r = reduced.Motion(m);
            Assert.NotEqual(T.Easing.Spring, r.Easing);
            Assert.True(r.Milliseconds <= T.Accessibility.ReducedFade.Milliseconds, $"{m.Name} is {r.Milliseconds} ms");
        }
        // The loading screen's fades are fades already and cover the desk: unchanged.
        Assert.Equal(T.Motion.LoadingIn, reduced.Motion(T.Motion.LoadingIn));
        Assert.Equal(T.Motion.LoadingOut, reduced.Motion(T.Motion.LoadingOut));
        // Without it nothing changes.
        Assert.All(T.Motion.All, m => Assert.Equal(m, AccessibilityLook.Standard.Motion(m)));
        Assert.True(reduced.SpinnerDegreesPerSecond < T.Motion.SpinnerDegreesPerSecond);
        Assert.Equal(0, LoadingLook.TextRiseFor(reduceMotion: true));
        Assert.Equal(LoadingLook.TextRise, LoadingLook.TextRiseFor(reduceMotion: false));
        Assert.Equal(LoadingLook.SpinnerAngle(1.5), LoadingLook.SpinnerAngle(1.5, reduceMotion: false));
        Assert.True(LoadingLook.SpinnerAngle(1, reduceMotion: true) < LoadingLook.SpinnerAngle(1, reduceMotion: false));
    }

    public static TheoryData<string> EveryTheme() => new(T.Themes.All.Select(t => t.Id));

    [Theory]
    [MemberData(nameof(EveryTheme))]
    public void High_contrast_meets_WCAG_AAA_for_body_text_on_everything_it_is_drawn_on_and_over_the_brightest_art(string theme)
    {
        var p = new AccessibilityLook(HighContrast: true).Palette(T.Themes.Resolve(theme, "blue"));
        Assert.True(p.HighContrast);
        Assert.Contains(p.TextBackgrounds, b => b.Name.Contains("white art"));
        foreach (var text in new[] { T.Colors.TextPrimary, p.TextSecondary, p.TextTertiary })
            foreach (var bg in p.TextBackgrounds)
            {
                double ratio = text.ContrastOn(bg.Value);
                Assert.True(ratio >= T.Accessibility.ContrastAAA, $"{theme} high contrast: {text} on {bg.Name} ({bg.Value}) is {ratio:0.00}:1, needs 7:1");
            }
        // Text at full white, black on the focus fill; glass is solid; the focus carries an outline.
        Assert.Equal(T.Colors.TextPrimary, p.TextSecondary);
        Assert.Equal(T.Colors.TextPrimary, p.TextTertiary);
        Assert.Equal(DesignColor.Rgb(0, 0, 0), p.TextOnFocus);
        Assert.Equal(255, p.Glass.A);
        Assert.True(p.TextOnFocus.ContrastOn(T.Colors.FocusFill) >= T.Accessibility.ContrastAAA);
        Assert.Equal(T.Accessibility.FocusOutlineWidth, new AccessibilityLook(HighContrast: true).FocusOutline);
        Assert.Equal(0, AccessibilityLook.Standard.FocusOutline);
        // The outline (the accent, deepened as far as it needs) stands out from the paper fill as
        // well as from the page, whichever accent is chosen.
        foreach (var accent in T.Accents.All)
        {
            var o = p.WithAccent(accent).FocusOutline;
            Assert.True(o.ContrastOn(T.Colors.FocusFill) >= 3, $"{accent.Label}: the outline shows against the focus fill");
            Assert.True(o.ContrastOn(p.BgBase) >= 3, $"{accent.Label}: the outline shows against the page");
        }
    }

    [Theory]
    [MemberData(nameof(EveryTheme))]
    public void Caption_text_reads_over_the_brightest_art_in_every_theme(string theme)
    {
        // Design review round 2: a tile's caption over very bright art. The scrim reaches CaptionDim where the words start.
        var p = T.Themes.Resolve(theme, "blue");
        var under = p.BgBase.WithOpacity(p.CaptionDim).Over(T.Material.WhiteArt);
        foreach (var text in new[] { T.Colors.TextPrimary, T.Colors.TextSecondary, T.Colors.TextTertiary })
            Assert.True(text.ContrastOn(under) >= 4.5, $"{theme}: {text} over a caption on white art is {text.ContrastOn(under):0.00}:1");
        Assert.True(T.Material.CaptionTextFrom * (T.Space.Xxl + T.Type.Subtitle.LineHeight + T.Space.M) <= T.Space.Xxl,
            "the scrim is at full strength before the caption's first line starts");
    }

    [Fact]
    public void High_contrast_is_a_change_of_colours_only_and_applies_once()
    {
        var hc = new AccessibilityLook(HighContrast: true);
        var once = hc.Palette(T.Themes.Graphite);
        Assert.Equal(once, hc.Palette(once));
        Assert.Equal(T.Themes.Graphite.BgBase, once.BgBase);
        Assert.Equal(T.Themes.Graphite.Accent, once.Accent);
        Assert.Same(T.Themes.Graphite, AccessibilityLook.Standard.Palette(T.Themes.Graphite));
        Assert.Equal(T.Colors.All.Select(c => c.Name), once.All.Select(c => c.Name));
    }

    [Fact]
    public void Every_mode_has_a_name_for_logs_and_files()
    {
        Assert.Equal("standard", AccessibilityLook.Standard.Name);
        Assert.Equal("larger text, reduced motion, high contrast", new AccessibilityLook(TextSize.Larger, true, true).Name);
        Assert.Equal("larger-text-reduced-motion-high-contrast", new AccessibilityLook(TextSize.Larger, true, true).Slug);
        Assert.Equal(AccessibilityLook.Modes.Count, AccessibilityLook.Modes.Select(m => m.Slug).Distinct().Count());
    }
}
