using Couch.Core.Support;

namespace Couch.Core.Design;

/// <summary>
/// The loading screen's look, from the design system's tokens only, so the shell's loading page
/// (Avalonia, Couch.Shell LoadingScreen) and the agent's curtain (WinForms, CurtainPainter) draw
/// the same picture from the same numbers: the theme's base with a quiet light behind the middle
/// (dithered, so it never bands on a TV), the game's own art frosted and dimmed exactly like the
/// top shelf's ambient backdrop, the game's logo, the design system's one busy spinner in the
/// accent, and the wording in Inter at the Subtitle step, sentence case. Every pixel is opaque.
/// Lengths are design pixels at 1080, scaled by the screen's height, so the design
/// is the same at 1080p and 4K.
/// </summary>
public static class LoadingLook
{
    /// <summary>The ground of the default theme (the window's own background before anything is
    /// drawn).</summary>
    public static DesignColor Ground => DesignTokens.Colors.BgBase;

    /// <summary>The ground: the theme's base layer.</summary>
    public static DesignColor GroundFor(DesignTokens.ThemePalette theme) => theme.BgBase;

    /// <summary>The quiet light behind the middle: the theme's overlay layer, fading into the base.</summary>
    public static DesignColor GlowFor(DesignTokens.ThemePalette theme) => theme.BgOverlay;

    public const double GlowX = 0.5, GlowY = 0.46, GlowRadiusOfHeight = 0.95, GlowStrength = 0.85;

    /// <summary>How much darker the corners are than the middle.</summary>
    public const double Vignette = 0.30;

    /// <summary>Over the game's frosted art: the same dim the top shelf's ambient backdrop has
    /// (Material.AmbientDim of the base).</summary>
    public static DesignColor ArtScrimFor(DesignTokens.ThemePalette theme) => theme.AmbientScrim;

    /// <summary>The frame the game's art is frosted for: the whole screen (the shell's BlurCache
    /// makes it, the curtain reads its file).</summary>
    public static DesignRect ArtFrame => new(0, 0, DesignTokens.ReferenceWidth, DesignTokens.ReferenceHeight);

    // ---- the middle column ----

    /// <summary>The spinner's centre, as a fraction of the height.</summary>
    public const double CenterY = 0.5;

    /// <summary>The design system's busy spinner (Size.Spinner*), its arc in the theme's accent on a
    /// quiet track.</summary>
    public static double SpinnerSize => DesignTokens.Size.SpinnerSize;
    public static double SpinnerStroke => DesignTokens.Size.SpinnerStroke;
    public static double SpinnerArcDegrees => DesignTokens.Size.SpinnerArcDegrees;
    public static double SpinnerDegreesPerSecond => DesignTokens.Motion.SpinnerDegreesPerSecond;
    public static DesignColor SpinnerTrack => DesignTokens.Colors.TextDisabled;
    public static DesignColor SpinnerArcFor(DesignTokens.ThemePalette theme) => theme.Accent;

    /// <summary>The logo's box above the spinner: the shelf's logo size.</summary>
    public static double LogoMaxWidth => DesignTokens.Size.ShelfLogoWidth;
    public static double LogoMaxHeight => DesignTokens.Size.ShelfLogoHeight;
    public static double LogoGap => DesignTokens.Space.Xxl;

    /// <summary>The wording under the spinner: Subtitle (Inter SemiBold), primary text colour, as
    /// written in sentence case.</summary>
    public static DesignTokens.TypeStep TextStep => DesignTokens.Type.Subtitle;
    public static DesignColor TextColor => DesignTokens.Colors.TextPrimary;
    public static double TextGap => DesignTokens.Space.L;

    /// <summary>The wording rises this far into place as it fades in.</summary>
    public static double TextRise => DesignTokens.Space.S;

    // ---- the quiet line under the wording ----

    /// <summary>
    /// One quiet line under the wording, for a moment (a game's "Played 2 days ago",
    /// FEATURE-GAPS-2026-11-19 batch item 1): Caption in the secondary colour, the existing steps
    /// only. It comes in with the wording and goes after <see cref="DetailHold"/>, before the
    /// agent's curtain can take over, so the hand-over shows the same picture. The curtain draws one
    /// only under a question of its own (PictureCheck), for as long as the question stands.
    /// </summary>
    public static DesignTokens.TypeStep DetailStep => DesignTokens.Type.Caption;
    public static DesignColor DetailColor => DesignTokens.Colors.TextSecondary;
    public static double DetailGap => DesignTokens.Space.S;

    /// <summary>Seconds the quiet line stays after the wording is in, then it fades with LoadingOut;
    /// well inside the 8 s before the curtain.</summary>
    public const double DetailHold = 4.0;

    /// <summary>The top of the quiet line: under the wording's line.</summary>
    public static double DetailTop(LoadingLayout lay) => lay.TextTop + TextStep.LineHeight * lay.Scale + DetailGap * lay.Scale;

    /// <summary>The quiet line's fade: in with the wording, out after <see cref="DetailHold"/>; with
    /// reduced motion the same, it only fades.</summary>
    public static double DetailFade(double now, double shownAt, double textAt)
    {
        double inAt = Math.Max(shownAt + TextDelay, textAt + TextChangeDelay);
        double fadeIn = DesignTokens.Motion.Evaluate(TextIn.Easing, (now - inAt) / TextIn.Duration.TotalSeconds);
        double outStart = inAt + TextIn.Duration.TotalSeconds + DetailHold;
        double fadeOut = 1 - DesignTokens.Motion.Evaluate(WindowOut.Easing, (now - outStart) / WindowOut.Duration.TotalSeconds);
        return Math.Clamp(Math.Min(fadeIn, fadeOut), 0, 1);
    }

    /// <summary>The curtain's marker file as its wording and the quiet line under it ("" for none): the first line, and the rest.</summary>
    public static (string Text, string Detail) Lines(string marker)
    {
        var parts = marker.Trim().Split('\n', 2);
        return (parts[0].Trim(), parts.Length > 1 ? parts[1].Trim() : "");
    }

    /// <summary>The words to draw: as written, but a setting in capitals from the prototype
    /// ("STARTING") in sentence case.</summary>
    public static string Wording(string? text) => PlainWords.SentenceCase(text ?? "");

    // ---- timing ----

    /// <summary>After the screen is shown, the art and spinner fade in with LoadingIn after ArtDelay;
    /// the wording after TextDelay, or TextChangeDelay after it changes.</summary>
    public const double ArtDelay = 0.10, TextDelay = 0.35, TextChangeDelay = 0.05;

    public static DesignTokens.MotionToken ContentIn => DesignTokens.Motion.LoadingIn;

    /// <summary>The wording fades (and rises) in with the PageChange motion.</summary>
    public static DesignTokens.MotionToken TextIn => DesignTokens.Motion.PageChange;

    /// <summary>
    /// How long the agent's window takes to become solid when a loading screen is asked for
    /// (covering the desktop on its own is instant). It goes away with LoadingOut.
    /// </summary>
    public static readonly TimeSpan WindowFadeIn = TimeSpan.FromMilliseconds(200);

    public static DesignTokens.MotionToken WindowOut => DesignTokens.Motion.LoadingOut;

    /// <summary>How far the art, logo and spinner have faded in, 0 to 1,
    /// <paramref name="sinceShown"/> seconds after the screen came up.</summary>
    public static double ContentFade(double sinceShown) =>
        DesignTokens.Motion.Evaluate(ContentIn.Easing, (sinceShown - ArtDelay) / ContentIn.Duration.TotalSeconds);

    /// <summary>The wording's fade, from when the screen came up and when the words last changed.</summary>
    public static double TextFade(double now, double shownAt, double textAt) =>
        DesignTokens.Motion.Evaluate(TextIn.Easing, (now - Math.Max(shownAt + TextDelay, textAt + TextChangeDelay)) / TextIn.Duration.TotalSeconds);

    /// <summary>Where the spinner's arc starts at a moment, degrees clockwise from the top.</summary>
    public static double SpinnerAngle(double seconds) => seconds * SpinnerDegreesPerSecond % 360;

    /// <summary>The same with the reduced-motion setting: the arc turns at AccessibilityLook's slower
    /// speed.</summary>
    public static double SpinnerAngle(double seconds, bool reduceMotion) =>
        seconds * new AccessibilityLook(ReduceMotion: reduceMotion).SpinnerDegreesPerSecond % 360;

    /// <summary>How far the wording rises as it fades in: none with reduced motion (it only fades).</summary>
    public static double TextRiseFor(bool reduceMotion) => reduceMotion ? 0 : TextRise;

    // ---- layout ----

    /// <summary>Where everything goes on a screen of this size (pixels), for a logo of this size (0 x
    /// 0 for none).</summary>
    public static LoadingLayout Layout(double width, double height, double logoWidth = 0, double logoHeight = 0)
    {
        double s = height / DesignTokens.ReferenceHeight;
        double cx = width / 2, cy = height * CenterY;
        double size = SpinnerSize * s, stroke = SpinnerStroke * s;
        var logo = default(DesignRect);
        if (logoWidth > 0 && logoHeight > 0)
        {
            double fit = Math.Min(LogoMaxWidth * s / logoWidth, LogoMaxHeight * s / logoHeight);
            double w = logoWidth * fit, h = logoHeight * fit;
            logo = new DesignRect(cx - w / 2, cy - size / 2 - LogoGap * s - h, w, h);
        }
        return new LoadingLayout(s, cx, cy, (size - stroke) / 2, stroke, logo, cy + size / 2 + TextGap * s, TextStep.Size * s, TextRise * s);
    }

    // ---- the ground ----

    /// <summary>
    /// The dithered ground, as BGRA bytes (premultiplied is the same: it is fully opaque): the
    /// theme's base with its overlay layer as a soft light behind the middle and darker corners.
    /// The same seed every time, so it is the same picture every time. No floorboards: the
    /// loading screen is the calm one.
    /// </summary>
    public static byte[] RenderBackdrop(int width, int height, DesignTokens.ThemePalette? theme = null)
    {
        if (width <= 0 || height <= 0) return [];
        theme ??= DesignTokens.Themes.Dark;
        var ground = GroundFor(theme);
        var glow = GlowFor(theme);
        var px = new byte[width * height * 4];
        float gx = (float)(GlowX * width), gy = (float)(GlowY * height);
        float gr = (float)(GlowRadiusOfHeight * height), inv = 1f / (gr * gr), strength = (float)GlowStrength;
        float dr = glow.R - ground.R, dg = glow.G - ground.G, db = glow.B - ground.B;
        float hw = width / 2f, hh = height / 2f, vig = (float)Vignette;
        uint seed = 0x9E3779B9;
        int idx = 0;
        for (int y = 0; y < height; y++)
        {
            float vy = (y - hh) / hh;
            float vy2 = vy * vy * 0.5f;
            for (int x = 0; x < width; x++)
            {
                float r = ground.R, g = ground.G, b = ground.B;
                float dx = x - gx, dy = y - gy;
                float q = 1f - (dx * dx + dy * dy) * inv;
                if (q > 0f)
                {
                    q = q * q * strength;
                    r += dr * q; g += dg * q; b += db * q;
                }
                float vx = (x - hw) / hw;
                float v = 1f - vig * (vx * vx * 0.5f + vy2);
                r *= v; g *= v; b *= v;
                seed = seed * 1664525u + 1013904223u;
                float n1 = (seed >> 8) * (1f / 16777216f);
                seed = seed * 1664525u + 1013904223u;
                float n2 = (seed >> 8) * (1f / 16777216f);
                float noise = (n1 - n2) * 0.8f + 0.5f;
                px[idx] = (byte)Math.Clamp((int)(b + noise), 0, 255);
                px[idx + 1] = (byte)Math.Clamp((int)(g + noise), 0, 255);
                px[idx + 2] = (byte)Math.Clamp((int)(r + noise), 0, 255);
                px[idx + 3] = 255;
                idx += 4;
            }
        }
        return px;
    }

    /// <summary>The backdrop's average colour, used to fill anything outside it so no black edge
    /// shows.</summary>
    public static DesignColor AverageColor(byte[] bgra)
    {
        long r = 0, g = 0, b = 0;
        int count = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4 * 97) { b += bgra[i]; g += bgra[i + 1]; r += bgra[i + 2]; count++; }
        return count == 0 ? Ground : DesignColor.Rgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
    }
}

/// <summary>Where the loading screen's parts go on one screen (pixels).</summary>
/// <param name="Scale">Pixels per design pixel.</param>
/// <param name="Logo">The logo's box; empty (0 wide) when there is none.</param>
/// <param name="TextTop">The top of the wording's line.</param>
public readonly record struct LoadingLayout(double Scale, double CenterX, double SpinnerCenterY, double SpinnerRadius, double SpinnerStroke,
    DesignRect Logo, double TextTop, double TextSize, double TextRise);
