using Couch.Core.Design;
using Couch.Core.Input;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>
/// The premium polish pass (night/premium-polish, 2026-11-19): the motion, focus and no-art
/// tokens it added, held to the design system's rules (one family of short, eased motions; a
/// colour never springs; text over a placeholder keeps AA in every theme).
/// </summary>
public class PremiumPolishTokenTests
{
    [Fact]
    public void The_new_motions_are_listed_short_and_never_spring_a_colour_or_a_fade()
    {
        foreach (var m in new[] { T.Motion.FocusFill, T.Motion.Press, T.Motion.ArtIn, T.Motion.Progress })
        {
            Assert.Contains(m, T.Motion.All);
            Assert.Contains(m, T.Motion.Interface);
            Assert.NotEqual(T.Easing.Spring, m.Easing);
        }
        // The fill lands with the lift (one focus move, one length); the press is a dip, shorter than the lift's return.
        Assert.Equal(T.Motion.FocusMove.Milliseconds, T.Motion.FocusFill.Milliseconds);
        Assert.True(T.Motion.Press.Milliseconds < T.Motion.FocusMove.Milliseconds);
        // Art arriving is quicker than the shelf's cross-fade (a tile is small; the shelf is the page).
        Assert.True(T.Motion.ArtIn.Milliseconds < T.Motion.ArtworkChange.Milliseconds);
    }

    [Fact]
    public void Reduced_motion_turns_every_new_motion_into_the_short_cross_fade()
    {
        var reduced = new AccessibilityLook(ReduceMotion: true);
        foreach (var m in new[] { T.Motion.FocusFill, T.Motion.Press, T.Motion.ArtIn, T.Motion.Progress })
            Assert.True(reduced.Motion(m).Milliseconds <= T.Accessibility.ReducedFade.Milliseconds, m.Name);
    }

    [Fact]
    public void The_press_settles_between_rest_and_the_lift()
    {
        Assert.InRange(T.Focus.PressScale, 1.0, T.Focus.WideScale);
    }

    public static TheoryData<string, bool> EveryThemeAndContrast()
    {
        var data = new TheoryData<string, bool>();
        foreach (var t in T.Themes.All) { data.Add(t.Id, false); data.Add(t.Id, true); }
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryThemeAndContrast))]
    public void Words_on_a_cover_without_art_keep_AA_in_every_theme(string theme, bool highContrast)
    {
        var p = T.Themes.Resolve(theme, "blue");
        if (highContrast) p = p.WithHighContrast();
        // The ink card's two ends (TilePlaceholder).
        foreach (var ink in new[] { p.BgControl, p.BgRaised })
        {
            Assert.True(T.Colors.TextPrimary.ContrastOn(ink) >= 4.5, $"{theme}: name on {ink} is {T.Colors.TextPrimary.ContrastOn(ink):0.0}:1");
            Assert.True(p.TextSecondary.ContrastOn(ink) >= 4.5, $"{theme}: play time on {ink} is {p.TextSecondary.ContrastOn(ink):0.0}:1");
        }
    }

    [Fact]
    public void The_highlight_slides_further_than_the_tile_and_towards_the_stick()
    {
        var right = new Tilt(1, 0);
        Assert.Equal(T.Focus.SheenTravel, right.SheenX, 6);
        Assert.Equal(0, right.SheenY, 6);
        var up = new Tilt(0, 1);
        Assert.Equal(-T.Focus.SheenTravel, up.SheenY, 6); // stick up, the light goes up the tile
        Assert.Equal(0, Tilt.None.SheenX);
        // As a share of a 2:3 tile, the light moves more than the tile shifts (parallax).
        Assert.True(right.SheenX * T.Size.TileWidth > right.ShiftX);
    }

    private static byte[] Logo(int width, int height, int x0, int y0, int x1, int y1)
    {
        var px = new byte[width * height * 4];
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * width + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 255;
            }
        return px;
    }

    [Fact]
    public void A_logo_is_laid_out_by_its_ink_not_its_files_margins()
    {
        // RIVALS-like: ink from x 60 to 340 of 400, a margin top and bottom.
        Assert.Equal((60, 20, 280, 100), LogoContrast.OpaqueBounds(Logo(400, 160, 60, 20, 340, 120), 400, 160));
        // Ink edge to edge (within 2 %): nothing worth trimming.
        Assert.Null(LogoContrast.OpaqueBounds(Logo(400, 160, 2, 1, 399, 160), 400, 160));
        // Nothing visible at all.
        Assert.Null(LogoContrast.OpaqueBounds(new byte[400 * 160 * 4], 400, 160));
    }
}
