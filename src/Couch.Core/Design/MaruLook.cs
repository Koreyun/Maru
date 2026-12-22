namespace Couch.Core.Design;

/// <summary>
/// Maru's brand inside the design system. A maru is the
/// wooden-floored hall at the heart of a hanok: long boards, calm horizontal lines, open space,
/// light softened by hanji paper. That is folded into the existing dark, glass and focus-lift
/// look rather than replacing it: a warm wood tone (the Maru accent and a faint material), a
/// very faint rhythm of floor boards under the loading screen and the top shelf, and the
/// wordmark. Everything is drawn in code; nothing is copied from anywhere.
/// </summary>
public static class MaruLook
{
    /// <summary>The wood of the floor: the Maru accent's colour, a warm honey brown.</summary>
    public static DesignColor Wood => DesignTokens.Accents.Maru.Color;

    /// <summary>Lamplight on the floor right under what has focus, and the line of the floor where it is brightest.</summary>
    public static readonly DesignColor Lamp = DesignColor.Parse("#ECAA68"), LampLine = DesignColor.Parse("#FFCE96");

    /// <summary>The same wood, deep and quiet: the faint warm material the board lines are drawn with.</summary>
    public static readonly DesignColor WoodDeep = DesignColor.Parse("#5A3A22");

    /// <summary>Light along a board's edge, warm as if through hanji.</summary>
    public static readonly DesignColor BoardEdge = DesignColor.Parse("#FFE9CF");

    // ---- the wordmark ----

    /// <summary>The wordmark is the name in Inter, set by hand: SemiBold, a little open, never all caps.</summary>
    public const string Wordmark = Brand.AppName;
    public const DesignTokens.Weight WordmarkWeight = DesignTokens.Weight.SemiBold;

    /// <summary>Tracking of the wordmark: slightly open (Inter is tight at display sizes; a calm name breathes).</summary>
    public const double WordmarkTrackingEm = 0.04;

    /// <summary>The Hangul beside it, at this share of the wordmark's size, in TextSecondary.</summary>
    public const double HangulShare = 0.52;

    /// <summary>Gap between the wordmark and the Hangul, as a share of the wordmark's size.</summary>
    public const double HangulGapShare = 0.30;

    /// <summary>
    /// Inter has no Hangul. These two characters are drawn in the Windows system font Malgun
    /// Gothic (on every Windows 10 and 11, never bundled or copied), Regular, which sits well
    /// beside Inter's SemiBold at this size. Without it the Hangul is simply left out.
    /// </summary>
    public const string HangulFontFamily = "Malgun Gothic";

    /// <summary>Wordmark sizes: on the loading screen (fraction of the screen height), and on About (design px).</summary>
    public const double LoadingWordmarkOfHeight = 0.0445;
    public static double AboutWordmarkSize => DesignTokens.Type.Display.Size;

    /// <summary>The loading screen's wordmark sits low, on the floor, centred: its baseline at this fraction of the height.</summary>
    public const double LoadingWordmarkY = 0.885;

    /// <summary>The loading screen's wordmark is quiet: white at this alpha (of 255).</summary>
    public const byte LoadingWordmarkAlpha = 120;

    // ---- the board rhythm ----

    /// <summary>One seam between two boards: where it is (0 = top of the band, 1 = bottom) and how strong (0 to 1).</summary>
    public readonly record struct Seam(double Y, double Strength);

    /// <summary>How many boards a band holds (the loading screen's floor, the top shelf's base).</summary>
    public const int Boards = 7;

    /// <summary>
    /// Seams crowd towards the far edge (the top of the band) like boards seen in perspective:
    /// the seam i of n sits at (i / n) to this power.
    /// </summary>
    public const double Perspective = 1.65;

    /// <summary>Far seams fade: the nearest is at full strength, the farthest at this.</summary>
    public const double FarStrength = 0.25;

    /// <summary>The seams of a band of <paramref name="boards"/> boards, far (top) to near (bottom). The band's own edges are not seams.</summary>
    public static IReadOnlyList<Seam> Seams(int boards = Boards)
    {
        if (boards < 2) return [];
        var list = new List<Seam>(boards - 1);
        for (int i = 1; i < boards; i++)
        {
            double t = i / (double)boards;
            list.Add(new(Math.Pow(t, Perspective), FarStrength + (1 - FarStrength) * t));
        }
        return list;
    }

    /// <summary>The loading screen's floor: from this fraction of the height to the bottom.</summary>
    public const double FloorTop = 0.72;

    /// <summary>
    /// How much a seam lifts the backdrop (8-bit levels at full strength): a faint warm line of
    /// light, with a softer shadow just below it. Small enough to read only as a calm rhythm.
    /// </summary>
    public const double SeamLight = 2.6, SeamShadow = 1.4;

    /// <summary>The seam's light is this many pixels thick at 1080 lines (scaled with the screen).</summary>
    public const double SeamWidthAt1080 = 1.2;

    /// <summary>The floor's faint warm wash at the bottom edge: WoodDeep mixed in at this share, fading to nothing at FloorTop.</summary>
    public const double FloorWarmth = 0.10;

    /// <summary>Top shelf base: the band of boards along the shelf's lower edge, design px high, and the seams' white alpha (of 255) at full strength.</summary>
    public const double ShelfBoardsHeight = 150;
    public const byte ShelfSeamAlpha = 14;

    /// <summary>
    /// The floor's change to one backdrop pixel row (in 8-bit levels, per channel R, G, B), for a
    /// row y of a screen <paramref name="height"/> high. Pure, so the WinForms and Avalonia
    /// loading screens (which share LoadingLook.RenderBackdrop) and the tests agree.
    /// </summary>
    public static (float R, float G, float B) FloorAt(int y, int height)
    {
        if (height <= 0) return (0, 0, 0);
        double top = FloorTop * height, span = height - top;
        if (y < top || span <= 0) return (0, 0, 0);
        double v = (y - top) / span;                 // 0 at the far edge, 1 at the bottom
        double warm = FloorWarmth * v * v;           // the wash grows towards you
        float r = (float)(WoodDeep.R * warm * 0.25), g = (float)(WoodDeep.G * warm * 0.25), b = (float)(WoodDeep.B * warm * 0.25);
        double px = Math.Max(0.6, SeamWidthAt1080 * height / 1080.0);
        double light = 0;
        foreach (var s in Seams())
        {
            double sy = top + s.Y * span;
            double d = y - sy;
            if (d > -px * 2 && d < px * 4)
            {
                // A narrow bright line on the seam, a softer shadow just below it.
                double lift = Math.Exp(-(d * d) / (px * px)) * SeamLight;
                double dd = d - px * 1.8;
                double drop = d > 0 ? Math.Exp(-(dd * dd) / (px * px * 2)) * SeamShadow : 0;
                light += (lift - drop) * s.Strength;
            }
        }
        float lr = (float)(light * BoardEdge.R / 255.0), lg = (float)(light * BoardEdge.G / 255.0), lb = (float)(light * BoardEdge.B / 255.0);
        return (r + lr, g + lg, b + lb);
    }
}
