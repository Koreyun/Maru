namespace Couch.Core.Design;

// The screensaver (art mode) and the play stats:
// their timings, the corner text's drift against burn-in, and the one way Maru draws numbers
// (stat figures and the monthly bar chart). docs/DESIGN-SYSTEM.md, "Art mode" and "Data and
// charts", explains each; the gallery's "Art mode and play stats" page shows them.
public static partial class DesignTokens
{
    /// <summary>
    /// Art mode: after a while without a press on a Maru page in couch mode, the TV shows the
    /// library's own artwork full screen, slowly panning, one picture every <see cref="Hold"/>
    /// with a long cross-fade, and a small clock with the picture's name in a corner. These are
    /// ambient timings, much slower than the interface's (<see cref="Motion.All"/> keeps to a
    /// second); every one of them is here so the screensaver never makes up its own.
    /// </summary>
    public static class ArtMode
    {
        /// <summary>How long each picture stays before the next one fades in.</summary>
        public static readonly TimeSpan Hold = TimeSpan.FromSeconds(30);

        /// <summary>The next picture fading in over the last one.</summary>
        public static readonly MotionToken CrossFade = new("ArtCrossFade", 2000, Easing.EaseInOut, "Art mode: the next picture fading in over the last");

        /// <summary>Art mode coming up over the page (slow, so it never startles).</summary>
        public static readonly MotionToken FadeIn = new("ArtFadeIn", 1500, Easing.EaseInOut, "Art mode coming up over the page");

        /// <summary>A press: art mode goes at once, the page is where it was (the interface's Close).</summary>
        public static MotionToken FadeOut => Motion.Close;

        /// <summary>Dimming to protect the panel, and coming back from it.</summary>
        public static readonly MotionToken Dim = new("ArtDim", 3000, Easing.EaseInOut, "Art mode dimming to protect the panel");

        /// <summary>The ambient motions of art mode (not part of the interface's <see cref="Motion.All"/>).</summary>
        public static readonly IReadOnlyList<MotionToken> All = [CrossFade, FadeIn, Dim];

        /// <summary>
        /// The pan is moved this many times a second, not every frame: at 4K it moves about 4
        /// pixels a second, so 10 steps of under half a pixel look smooth, and the screen is
        /// drawn 10 times a second instead of at the display's rate.
        /// </summary>
        public const double PanFramesPerSecond = 10;

        /// <summary>How far a picture travels while it is shown (design pixels; alternate pictures go the other way).</summary>
        public const double PanDistance = Space.Xxxl;

        /// <summary>The picture is drawn this much larger than the screen, so the pan never shows an edge.</summary>
        public const double PanZoom = 1.08;

        /// <summary>The corner text moves one step this often (against burn-in), and with the clock's minute.</summary>
        public static readonly TimeSpan ShiftEvery = TimeSpan.FromMinutes(1);

        /// <summary>One step of the corner text's drift, and the grid of places it walks (columns x rows).</summary>
        public const double ShiftStep = Space.L;
        public const int ShiftColumns = 3, ShiftRows = 2;

        /// <summary>The corner text changes sides (bottom left, bottom right) this often.</summary>
        public static readonly TimeSpan CornerEvery = TimeSpan.FromMinutes(15);

        /// <summary>
        /// BgBase behind the corner text, from <see cref="CornerScrimFull"/> of the screen's height
        /// down (where the words can be at their highest), clearing by <see cref="CornerScrimFrom"/>:
        /// secondary text reads at AA over white art (ThemeTests).
        /// </summary>
        public const double CornerScrimDim = 0.8;
        public const double CornerScrimFrom = 0.45, CornerScrimFull = 0.76;

        /// <summary>Pictures are decoded once for the screen at the TV's size (with the pan's room).</summary>
        public const double DecodeWidth = ReferenceWidth * PanZoom;

        /// <summary>How many pictures one turn of art mode walks through before it starts again.</summary>
        public const int MaxSlides = 40;
    }

    /// <summary>
    /// Numbers and charts (the play stats): one quiet look. A figure is a big number with a
    /// short label under it; a chart is bars on a single baseline, no grid, no axis, no legend,
    /// the bars in <c>TextDisabled</c> and the one that matters (this month) in the accent, the
    /// only colour; its value is the only number written on the chart.
    /// </summary>
    public static class Chart
    {
        /// <summary>The bars' height at the tallest (the busiest month).</summary>
        public const double Height = 240;

        /// <summary>Between two bars.</summary>
        public const double BarGap = Space.M;

        /// <summary>A bar's corners (top and bottom alike).</summary>
        public const double BarRadius = Radius.Cover;

        /// <summary>A month with any time at all shows at least this much bar, so it never reads as none.</summary>
        public const double MinBar = Space.Xxs;

        /// <summary>The single baseline under the bars.</summary>
        public const double Baseline = Size.RatingBadgeStroke;

        /// <summary>A figure's number and its label (Headline over Caption, the label tertiary).</summary>
        public const double FigureGap = Space.Xxs;

        /// <summary>Between figures in a row.</summary>
        public const double FigureSpacing = Space.Xxxl;
    }

    /// <summary>The "Your year" recap: full-screen cards over the year's art, moved through with Left and Right.</summary>
    public static class Recap
    {
        /// <summary>BgBase over the card's art, so the big words read over any picture (AA over white art: ThemeTests).</summary>
        public const double BackdropDim = 0.72;

        /// <summary>The dots that say which card this is, and the gap between them.</summary>
        public const double Dot = Space.S, DotGap = Space.S;

        /// <summary>The card's words stay this wide (the shelf's text column).</summary>
        public const double TextWidth = Size.TopShelfTextWidth;
    }
}
