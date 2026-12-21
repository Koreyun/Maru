using System.Text.RegularExpressions;
using Couch.Core.Design;
using L = Couch.Core.Design.LoadingLook;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>
/// The loading-screen values both screens share (the agent's WinForms CurtainPainter and the
/// shell's LoadingScreen): every one comes from the design tokens, and both painters draw from
/// the same LoadingLook members, so the two can never drift apart.
/// </summary>
public class LoadingLookTimingTests
{
    [Fact]
    public void The_prototypes_cover_timings_are_kept_and_the_rest_are_motion_tokens()
    {
        Assert.Equal(0.2, L.WindowFadeIn.TotalSeconds, 3);
        Assert.Same(T.Motion.LoadingOut, L.WindowOut);
        Assert.Same(T.Motion.LoadingIn, L.ContentIn);
        Assert.Same(T.Motion.PageChange, L.TextIn);
        Assert.Equal(0.10, L.ArtDelay, 3);
        Assert.Equal(0.35, L.TextDelay, 3);
        Assert.Equal(0.05, L.TextChangeDelay, 3);
    }

    [Fact]
    public void The_window_is_solid_before_the_content_has_faded_in()
    {
        Assert.True(L.WindowFadeIn < T.Motion.LoadingIn.Duration);
        Assert.Equal(0, L.ContentFade(0), 6);
        Assert.Equal(1, L.ContentFade(L.ArtDelay + T.Motion.LoadingIn.Duration.TotalSeconds), 6);
        Assert.Equal(1, L.TextFade(10, 0, 0), 6);
        Assert.Equal(0, L.TextFade(L.TextDelay, 0, 0), 6);
    }

    [Fact]
    public void Colours_type_and_sizes_are_the_design_systems()
    {
        foreach (var theme in T.Themes.All)
        {
            Assert.Equal(theme.BgBase, L.GroundFor(theme));
            Assert.Equal(theme.BgOverlay, L.GlowFor(theme));
            Assert.Equal(theme.AmbientScrim, L.ArtScrimFor(theme)); // dimmed like the shelf's ambient backdrop
            Assert.Equal(theme.Accent, L.SpinnerArcFor(theme));
        }
        Assert.Equal(T.Colors.BgBase, L.Ground);
        Assert.Equal(T.Colors.TextDisabled, L.SpinnerTrack);
        Assert.Equal(T.Colors.TextPrimary, L.TextColor);
        Assert.Same(T.Type.Subtitle, L.TextStep);
        Assert.Equal(T.Weight.SemiBold, L.TextStep.Weight); // the curtain draws it in Inter SemiBold (CurtainFont.TextFamily)
        Assert.Equal(T.Size.SpinnerSize, L.SpinnerSize);
        Assert.Equal(T.Size.SpinnerStroke, L.SpinnerStroke);
        Assert.Equal(T.Size.SpinnerArcDegrees, L.SpinnerArcDegrees);
        Assert.Equal(T.Motion.SpinnerDegreesPerSecond, L.SpinnerDegreesPerSecond);
        Assert.Equal(T.Size.ShelfLogoWidth, L.LogoMaxWidth);
        Assert.Equal(T.Size.ShelfLogoHeight, L.LogoMaxHeight);
        Assert.Contains(L.LogoGap, T.Space.All.Select(s => s.Value));
        Assert.Contains(L.TextGap, T.Space.All.Select(s => s.Value));
        Assert.Contains(L.TextRise, T.Space.All.Select(s => s.Value));
    }

    [Fact]
    public void Each_backdrop_is_the_themes_own_and_opaque()
    {
        foreach (var theme in T.Themes.All)
        {
            var px = L.RenderBackdrop(96, 54, theme);
            for (int i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
            var avg = L.AverageColor(px);
            // Near the theme's base: the light behind the middle is its overlay layer, nothing brighter.
            Assert.InRange(avg.R, 0, Math.Max(theme.BgOverlay.R, theme.BgBase.R) + 2);
            Assert.InRange(avg.B, 0, Math.Max(theme.BgOverlay.B, theme.BgBase.B) + 2);
        }
    }

    [Fact]
    public void The_wording_is_sentence_case_but_a_games_name_is_kept()
    {
        Assert.Equal("Starting", L.Wording("STARTING"));
        Assert.Equal("Returning to desk", L.Wording("Returning to desk"));
        Assert.Equal("Starting REANIMAL", L.Wording("Starting REANIMAL"));
        Assert.Equal("", L.Wording(null));
    }

    [Fact]
    public void The_layout_is_the_same_design_at_1080_and_4K_and_stays_in_the_safe_area()
    {
        var hd = L.Layout(1920, 1080, 640, 160);
        var uhd = L.Layout(3840, 2160, 640, 160);
        Assert.Equal(1, hd.Scale, 6);
        Assert.Equal(2, uhd.Scale, 6);
        Assert.Equal(hd.Logo.Scale(2), uhd.Logo);
        Assert.Equal(hd.TextTop * 2, uhd.TextTop, 6);
        Assert.Equal(T.Size.SpinnerSize, (hd.SpinnerRadius * 2) + hd.SpinnerStroke, 6);
        // The logo sits above the spinner, the wording below it, centred.
        Assert.True(hd.Logo.Bottom < hd.SpinnerCenterY - hd.SpinnerRadius);
        Assert.True(hd.TextTop > hd.SpinnerCenterY + hd.SpinnerRadius);
        Assert.Equal(960, hd.Logo.X + hd.Logo.Width / 2, 6);
        Assert.True(hd.Logo.Y >= T.SafeArea.Vertical);
        // A logo is fitted, never stretched: a square one keeps its shape inside the logo box.
        var square = L.Layout(1920, 1080, 500, 500);
        Assert.Equal(square.Logo.Width, square.Logo.Height, 6);
        Assert.Equal(T.Size.ShelfLogoHeight, square.Logo.Height, 6);
        Assert.Equal(0, L.Layout(1920, 1080).Logo.Width);
    }

    private static HashSet<string> LookMembersUsedIn(string relative)
    {
        string code = File.ReadAllText(Path.Combine(Repo.Root, relative));
        return [.. Regex.Matches(code, @"\bL\.([A-Z][A-Za-z]+)").Select(m => m.Groups[1].Value)];
    }

    [Fact]
    public void Both_loading_screens_draw_from_the_same_LoadingLook_values()
    {
        var shell = LookMembersUsedIn(Path.Combine("src", "Couch.Shell", "Design", "Controls", "LoadingScreen.cs"));
        var curtain = LookMembersUsedIn(Path.Combine("src", "Couch.Agent", "Curtain", "CurtainPainter.cs"));
        // What one draws from, the other draws from too (each may also name Ground for its window's own fill).
        string[] drawn = ["RenderBackdrop", "AverageColor", "Layout", "ContentFade", "TextFade", "Wording", "SpinnerTrack", "SpinnerArcFor",
            "SpinnerAngle", "SpinnerArcDegrees", "ArtScrimFor", "TextColor"];
        foreach (var m in drawn)
        {
            Assert.Contains(m, shell);
            Assert.Contains(m, curtain);
        }
        // The quiet line under the wording (a game's "Played 2 days ago") is the shell's alone: it is
        // gone (DetailFade) before the curtain can take over, so the hand-over is the same picture.
        Assert.Empty(shell.Except(curtain).Except(["Ground", "TextStep", "DetailFade", "DetailStep", "DetailColor", "DetailTop"]));
        Assert.Empty(curtain.Except(shell).Except(["Ground", "GroundFor"]));
    }

    [Fact]
    public void Neither_loading_screen_has_a_colour_or_size_of_its_own()
    {
        foreach (var file in new[] { Path.Combine("src", "Couch.Shell", "Design", "Controls", "LoadingScreen.cs"), Path.Combine("src", "Couch.Agent", "Curtain", "CurtainPainter.cs") })
        {
            var lines = File.ReadAllLines(Path.Combine(Repo.Root, file))
                .Select(l => l.Contains("//", StringComparison.Ordinal) ? l[..l.IndexOf("//", StringComparison.Ordinal)] : l);
            // No Color.FromArgb with numbers, no hex colours, no font sizes in numbers.
            Assert.DoesNotContain(lines, l => Regex.IsMatch(l, @"FromArgb\(\s*\d") || Regex.IsMatch(l, "\"#[0-9A-Fa-f]{6}") || Regex.IsMatch(l, @"new Font\([^,]+,\s*\d"));
        }
    }

    [Fact]
    public void The_quiet_line_comes_in_with_the_wording_and_is_gone_before_the_curtain_can_take_over()
    {
        // Session bookends ("Played 2 days ago", FEATURE-GAPS-2026-11-19 batch item 1): the agent's
        // curtain draws no such line, and it can take over 8 s in (ShellGameOptions.StartingCoverSeconds).
        Assert.Equal(0, L.DetailFade(0.1, 0, 0), 3);                      // not before the wording
        Assert.Equal(L.TextFade(2, 0, 0), L.DetailFade(2, 0, 0), 3);       // in with it
        Assert.Equal(1, L.DetailFade(3, 0, 0), 3);
        double gone = L.TextDelay + L.TextIn.Duration.TotalSeconds + L.DetailHold + L.WindowOut.Duration.TotalSeconds;
        Assert.Equal(0, L.DetailFade(gone + 0.01, 0, 0), 3);
        Assert.True(gone < new Couch.Shell.Pages.Games.ShellGameOptions().StartingCoverSeconds);
        Assert.Same(T.Type.Caption, L.DetailStep);                          // existing steps only
        Assert.Equal(T.Colors.TextSecondary, L.DetailColor);
        var lay = L.Layout(1920, 1080);
        Assert.True(L.DetailTop(lay) > lay.TextTop + lay.TextSize);         // under the wording
    }
}
