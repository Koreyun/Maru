using Couch.Core;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

public class MaruLookTests
{
    [Fact]
    public void The_wood_accent_keeps_white_text_and_stands_out_in_every_theme()
    {
        Assert.Equal(MaruLook.Wood, T.Accents.Maru.Color);
        Assert.Contains(T.Accents.Maru, T.Accents.All);
        foreach (var theme in T.Themes.All)
        {
            var p = theme.WithAccent(T.Accents.Maru);
            Assert.True(T.Colors.TextOnAccent.ContrastOn(p.Accent) >= 3.0);
            Assert.True(p.Accent.ContrastOn(p.BgBase) >= 3.0 && p.Accent.ContrastOn(p.BgRaised) >= 3.0, theme.Id);
        }
        Assert.Equal(T.Accents.Maru, T.Accents.Find("MARU"));
    }

    [Fact]
    public void Hanji_is_warm_paper_and_keeps_every_text_level_at_AA()
    {
        var h = T.Themes.Hanji;
        Assert.Contains(h, T.Themes.All);
        // Warm: red above blue in every layer and in the glass edge (light through paper).
        foreach (var c in new[] { h.BgBase, h.BgRaised, h.BgOverlay, h.BgControl, h.GlassEdge })
            Assert.True(c.R > c.B, c.Hex);
        // Softer than Graphite: its layers are a touch lighter, its glass a touch more solid.
        Assert.True(h.BgRaised.RelativeLuminance > T.Themes.Graphite.BgRaised.RelativeLuminance);
        Assert.True(h.Glass.A > T.Themes.Graphite.Glass.A);
        foreach (var text in new[] { T.Colors.TextPrimary, T.Colors.TextSecondary, T.Colors.TextTertiary })
            foreach (var bg in h.TextBackgrounds)
                Assert.True(text.ContrastOn(bg.Value) >= 4.5, $"{text} on {bg.Name}");
    }

    [Fact]
    public void Boards_crowd_towards_the_far_edge_like_a_floor_in_perspective()
    {
        var seams = MaruLook.Seams();
        Assert.Equal(MaruLook.Boards - 1, seams.Count);
        double last = 0, lastGap = 0;
        for (int i = 0; i < seams.Count; i++)
        {
            Assert.InRange(seams[i].Y, 0.0, 1.0);
            double gap = seams[i].Y - last;
            Assert.True(gap > lastGap, "each board is deeper than the one behind it");
            Assert.InRange(seams[i].Strength, MaruLook.FarStrength, 1.0);
            if (i > 0) Assert.True(seams[i].Strength > seams[i - 1].Strength, "far seams fade");
            last = seams[i].Y; lastGap = gap;
        }
        Assert.Empty(MaruLook.Seams(1));
    }

    [Fact]
    public void The_floor_is_only_at_the_bottom_and_only_faint()
    {
        const int h = 1080;
        for (int y = 0; y < (int)(MaruLook.FloorTop * h); y++) Assert.Equal((0f, 0f, 0f), MaruLook.FloorAt(y, h));
        float max = 0, min = 0;
        for (int y = 0; y < h; y++)
        {
            var (r, g, b) = MaruLook.FloorAt(y, h);
            max = Math.Max(max, Math.Max(r, Math.Max(g, b)));
            min = Math.Min(min, Math.Min(r, Math.Min(g, b)));
        }
        Assert.InRange(max, 1.0f, 5.0f);   // visible on a TV as a rhythm, never a drawn line
        Assert.InRange(min, -2.0f, 0f);
    }

    [Fact]
    public void The_loading_backdrop_is_calm_no_floorboards_and_stays_opaque()
    {
        // The owner (2026-11-15): the loading screen should fit the app's design; it is the calm
        // screen, so the floor's seams are not drawn on it (the top shelf keeps them).
        const int w = 64, h = 1080;
        var px = LoadingLook.RenderBackdrop(w, h);
        for (int i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
        double Row(int y) { double s = 0; for (int x = 0; x < w; x++) s += px[(y * w + x) * 4 + 2]; return s / w; }
        double top = MaruLook.FloorTop * h, span = h - top;
        var near = MaruLook.Seams()[^1];
        int seamRow = (int)Math.Round(top + near.Y * span);
        int boardRow = (int)Math.Round(top + (near.Y + 1) / 2 * span);
        // No bright line on the seam: it is level with the rows around it (the glow changes smoothly).
        double around = (Row(seamRow - 4) + Row(seamRow + 4)) / 2;
        Assert.True(Math.Abs(Row(seamRow) - around) < 0.5, $"seam {Row(seamRow):0.00} vs around {around:0.00}");
        Assert.True(Math.Abs(Row(boardRow) - (Row(boardRow - 4) + Row(boardRow + 4)) / 2) < 0.5);
    }

    [Fact]
    public void The_wordmark_is_the_name_and_its_Hangul_is_never_below_the_type_floor()
    {
        Assert.Equal("Maru", MaruLook.Wordmark);
        Assert.Equal("마루", Brand.AppNameHangul);
        double loading = MaruLook.LoadingWordmarkOfHeight * T.ReferenceHeight;
        Assert.True(loading * MaruLook.HangulShare >= T.Type.Floor, $"loading screen Hangul {loading * MaruLook.HangulShare:0.0} px");
        Assert.True(MaruLook.AboutWordmarkSize * MaruLook.HangulShare >= T.Type.Floor);
        var lay = LoadingLook.Layout(T.ReferenceWidth, T.ReferenceHeight);
        Assert.InRange(MaruLook.LoadingWordmarkY, (lay.TextTop + lay.TextSize * 2) / T.ReferenceHeight, 1 - T.SafeArea.Vertical / T.ReferenceHeight);
    }
}
