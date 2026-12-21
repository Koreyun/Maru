using Couch.Core.Design;
using Couch.Shell.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

public class DesignColorTests
{
    [Fact]
    public void White_on_black_is_the_maximum_contrast()
    {
        Assert.Equal(21.0, DesignColor.Parse("#FFFFFF").ContrastOn(DesignColor.Parse("#000000")), 2);
    }

    [Theory]
    [InlineData("#0A84FF")]
    [InlineData("#80FFFFFF")]
    public void Hex_round_trips(string hex)
    {
        Assert.Equal(hex, DesignColor.Parse(hex).Hex);
    }

    [Fact]
    public void Translucent_text_is_judged_as_it_looks_over_its_background()
    {
        var halfWhite = DesignColor.Parse("#80FFFFFF");
        var black = DesignColor.Parse("#000000");
        Assert.Equal(DesignColor.Rgb(128, 128, 128), halfWhite.Over(black));
        Assert.True(halfWhite.ContrastOn(black) < 21);
    }
}

public class ColourTokenTests
{
    public static TheoryData<string> BodyTextColours => new() { "TextPrimary", "TextSecondary", "TextTertiary" };

    private static DesignColor Named(string name) => T.Colors.All.Single(c => c.Name == name).Value;

    [Theory]
    [MemberData(nameof(BodyTextColours))]
    public void Body_text_meets_WCAG_AA_on_every_background(string name)
    {
        foreach (var bg in T.Colors.TextBackgrounds)
        {
            double ratio = Named(name).ContrastOn(bg.Value);
            Assert.True(ratio >= 4.5, $"{name} on {bg.Name} is {ratio:0.00}:1, needs 4.5:1");
        }
    }

    [Fact]
    public void Focused_text_meets_AA_on_the_focus_fill()
    {
        Assert.True(T.Colors.TextOnFocus.ContrastOn(T.Colors.FocusFill) >= 4.5);
    }

    [Fact]
    public void Text_on_the_accent_meets_AA_for_large_text_and_is_only_used_large()
    {
        // WCAG large text: 24 px and up, or about 18.7 px bold. Accent text is buttons and keys (Subtitle and up).
        Assert.True(T.Colors.TextOnAccent.ContrastOn(T.Colors.Accent) >= 3.0);
        Assert.True(T.Type.Subtitle.Size >= 24);
    }

    [Theory]
    [InlineData("Accent")]
    [InlineData("Error")]
    [InlineData("Success")]
    public void Signal_colours_stand_out_from_the_page(string name)
    {
        // WCAG non-text contrast: 3:1 against what is next to them.
        Assert.True(Named(name).ContrastOn(T.Colors.BgBase) >= 3.0);
    }

    [Fact]
    public void Background_layers_get_lighter_with_each_layer()
    {
        var layers = new[] { T.Colors.BgBase, T.Colors.BgRaised, T.Colors.BgOverlay, T.Colors.BgControl };
        for (int i = 1; i < layers.Length; i++)
            Assert.True(layers[i].RelativeLuminance > layers[i - 1].RelativeLuminance);
    }

    [Fact]
    public void Text_levels_step_down_in_contrast()
    {
        var levels = new[] { T.Colors.TextPrimary, T.Colors.TextSecondary, T.Colors.TextTertiary, T.Colors.TextDisabled };
        for (int i = 1; i < levels.Length; i++)
            Assert.True(levels[i].ContrastOn(T.Colors.BgBase) < levels[i - 1].ContrastOn(T.Colors.BgBase));
    }

    [Fact]
    public void Colour_names_are_unique()
    {
        Assert.Equal(T.Colors.All.Count, T.Colors.All.Select(c => c.Name).Distinct().Count());
    }
}

public class TypeTokenTests
{
    [Fact]
    public void Scale_grows_at_every_step()
    {
        for (int i = 1; i < T.Type.Scale.Count; i++)
        {
            Assert.True(T.Type.Scale[i].Size > T.Type.Scale[i - 1].Size);
            Assert.True(T.Type.Scale[i].LineHeight > T.Type.Scale[i - 1].LineHeight);
        }
    }

    [Fact]
    public void Nothing_is_smaller_than_the_floor_which_is_readable_from_the_couch_at_4K()
    {
        Assert.All(T.Type.All, s => Assert.True(s.Size >= T.Type.Floor, s.Name));
        Assert.Equal(T.Type.Floor, T.Type.Scale[0].Size);
        // 24 design px is 48 physical px on a 3840 x 2160 TV.
        Assert.True(T.Type.Floor * T.ScaleAt4K >= 48);
    }

    [Fact]
    public void Lines_are_never_tighter_than_the_text()
    {
        Assert.All(T.Type.All, s => Assert.True(s.LineHeight >= s.Size, s.Name));
    }

    [Fact]
    public void Big_titles_are_tracked_tight_and_small_text_is_never()
    {
        Assert.All(T.Type.All.Where(s => s.Size >= T.Type.Title.Size), s => Assert.True(s.TrackingEm < 0, s.Name));
        Assert.All(T.Type.All.Where(s => s.Size < T.Type.Subtitle.Size), s => Assert.True(s.TrackingEm >= 0, s.Name));
    }
}

public class SpaceAndShapeTokenTests
{
    [Fact]
    public void Spacing_grows_and_sits_on_a_four_pixel_grid()
    {
        var values = T.Space.All.Select(s => s.Value).ToList();
        Assert.Equal(values.OrderBy(v => v), values);
        Assert.Equal(values.Count, values.Distinct().Count());
        Assert.All(values, v => Assert.Equal(0, v % 4));
    }

    [Fact]
    public void Radii_grow()
    {
        var values = T.Radius.All.Select(r => r.Value).ToList();
        Assert.Equal(values.OrderBy(v => v), values);
    }

    [Fact]
    public void Safe_margins_are_at_least_the_five_percent_title_safe_area()
    {
        Assert.True(T.SafeArea.Horizontal / T.ReferenceWidth >= 0.05);
        Assert.True(T.SafeArea.Vertical / T.ReferenceHeight >= 0.05);
    }

    [Fact]
    public void The_lift_is_noticeable_but_never_cartoonish()
    {
        Assert.InRange(T.Focus.Scale, 1.05, 1.12);
        Assert.InRange(T.Focus.WideScale, 1.0, T.Focus.Scale);
        // A lifted row grows by about as many pixels as a lifted tile at the wide threshold.
        double rowGrowth = T.Size.RowMaxWidth * (T.Focus.WideScale - 1);
        double tileGrowth = T.Size.TileWidth * (T.Focus.Scale - 1);
        Assert.InRange(rowGrowth, tileGrowth * 0.5, tileGrowth * 2);
    }

    [Fact]
    public void Tiles_have_store_art_shapes()
    {
        Assert.Equal(2.0 / 3.0, T.Size.TileWidth / T.Size.TileHeight, 3);
        Assert.Equal(16.0 / 9.0, T.Size.TileWideWidth / T.Size.TileWideHeight, 3);
    }
}

public class MotionTokenTests
{
    [Fact]
    public void Interface_motions_are_short()
    {
        Assert.All(T.Motion.Interface, m => Assert.InRange(m.Milliseconds, 100, 400));
        Assert.All(T.Motion.All, m => Assert.InRange(m.Milliseconds, 100, 1000));
    }

    [Fact]
    public void Closing_is_quicker_than_opening_and_focus_is_quicker_than_a_page_change()
    {
        Assert.True(T.Motion.Close.Milliseconds < T.Motion.Open.Milliseconds);
        Assert.True(T.Motion.FocusMove.Milliseconds < T.Motion.PageChange.Milliseconds);
    }

    [Theory]
    [InlineData(T.Easing.Linear)]
    [InlineData(T.Easing.EaseIn)]
    [InlineData(T.Easing.EaseOut)]
    [InlineData(T.Easing.EaseInOut)]
    [InlineData(T.Easing.Spring)]
    public void Every_curve_starts_at_zero_and_ends_at_one(T.Easing easing)
    {
        Assert.Equal(0, T.Motion.Evaluate(easing, 0), 6);
        Assert.Equal(1, T.Motion.Evaluate(easing, 1), 6);
    }

    [Theory]
    [InlineData(T.Easing.Linear)]
    [InlineData(T.Easing.EaseIn)]
    [InlineData(T.Easing.EaseOut)]
    [InlineData(T.Easing.EaseInOut)]
    public void Plain_curves_never_go_backwards_or_overshoot(T.Easing easing)
    {
        double last = 0;
        for (int i = 1; i <= 100; i++)
        {
            double v = T.Motion.Evaluate(easing, i / 100.0);
            Assert.True(v >= last - 1e-9);
            Assert.True(v <= 1 + 1e-9);
            last = v;
        }
    }

    [Fact]
    public void The_spring_overshoots_slightly_and_settles()
    {
        var values = Enumerable.Range(0, 1001).Select(i => T.Motion.Evaluate(T.Easing.Spring, i / 1000.0)).ToList();
        double peak = values.Max();
        Assert.InRange(peak, 1.01, 1.06);
        Assert.True(values.Min() >= 0);
        // Quick: most of the way there in the first third.
        Assert.True(T.Motion.Evaluate(T.Easing.Spring, 1 / 3.0) > 0.8);
    }

    [Theory]
    [InlineData(T.Easing.EaseOut)]
    [InlineData(T.Easing.Spring)]
    public void The_shell_easing_is_exactly_the_token_curve(T.Easing easing)
    {
        var shell = new CouchEasing(easing);
        for (int i = 0; i <= 10; i++)
            Assert.Equal(T.Motion.Evaluate(easing, i / 10.0), shell.Ease(i / 10.0), 9);
    }

    [Fact]
    public void The_open_scale_is_slight()
    {
        Assert.InRange(T.Motion.OpenScaleFrom, 0.9, 0.99);
    }
}

public class SoundSetTests
{
    [Theory]
    [InlineData(UiSound.Move)]
    [InlineData(UiSound.Select)]
    [InlineData(UiSound.Back)]
    [InlineData(UiSound.Error)]
    public void Interface_sounds_are_short_soft_and_click_free(UiSound sound)
    {
        var s = SoundSynth.Render(sound);
        Assert.True(s.Length <= SoundSynth.UiMaxLength.TotalSeconds * SoundSynth.SampleRate, $"{s.Length} samples");
        Assert.True(s.Max(Math.Abs) <= SoundSynth.UiPeak + 1e-6);
        Assert.True(Math.Abs(s[0]) < 0.01, "starts silent");
        Assert.True(Math.Abs(s[^1]) < 0.001, "ends silent");
    }

    [Fact]
    public void Move_is_the_quietest_and_shortest_because_it_plays_the_most()
    {
        var move = SoundSynth.Render(UiSound.Move);
        foreach (var other in new[] { UiSound.Select, UiSound.Back, UiSound.Error })
        {
            var s = SoundSynth.Render(other);
            Assert.True(move.Max(Math.Abs) < s.Max(Math.Abs));
            Assert.True(move.Length <= s.Length);
        }
    }

    [Fact]
    public void Sounds_are_the_same_every_time()
    {
        Assert.Equal(SoundSynth.Render(UiSound.Select), SoundSynth.Render(UiSound.Select));
    }

    [Fact]
    public void The_ambient_tone_is_eight_seconds_of_stereo_that_loops_without_a_click()
    {
        var s = SoundSynth.RenderAmbient();
        Assert.Equal((int)(SoundSynth.SampleRate * SoundSynth.AmbientSeconds) * 2, s.Length);
        Assert.InRange(s.Max(Math.Abs), 0.45, 0.5001);
        // The last frame leads smoothly into the first.
        Assert.True(Math.Abs(s[^2] - s[0]) < 0.02);
        Assert.True(Math.Abs(s[^1] - s[1]) < 0.02);
    }

    [Fact]
    public void Wav_bytes_have_a_proper_header()
    {
        var wav = SoundSynth.ToWav(SoundSynth.Render(UiSound.Move), 1);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4));
    }

    [Fact]
    public void The_silent_player_plays_nothing_and_never_fails()
    {
        ISoundPlayer p = SilentSoundPlayer.Instance;
        p.Play(UiSound.Error);
        p.StartAmbient();
        p.StopAmbient();
    }
}

public class LoadingLookTests
{
    [Fact]
    public void Every_backdrop_pixel_is_fully_opaque()
    {
        // LESSONS.md: at 99.9 percent the desktop shows through on a TV.
        var px = LoadingLook.RenderBackdrop(320, 180);
        for (int i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
    }

    [Fact]
    public void The_backdrop_is_the_same_picture_every_time_and_stays_dark()
    {
        var a = LoadingLook.RenderBackdrop(160, 90);
        Assert.Equal(a, LoadingLook.RenderBackdrop(160, 90));
        var avg = LoadingLook.AverageColor(a);
        Assert.True(avg.R < 40 && avg.G < 40 && avg.B < 60, avg.Hex);
    }

    [Fact]
    public void The_wording_is_drawn_no_smaller_than_the_type_floor()
    {
        Assert.True(LoadingLook.TextStep.Size >= T.Type.Floor);
        Assert.Equal(T.Type.Subtitle.Size, LoadingLook.Layout(1920, 1080).TextSize, 6);
        Assert.Equal(T.Type.Subtitle.Size * 2, LoadingLook.Layout(3840, 2160).TextSize, 6);
    }
}
