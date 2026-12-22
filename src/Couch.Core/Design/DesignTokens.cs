namespace Couch.Core.Design;

/// <summary>
/// The design system's plain values, in one place. The Avalonia shell turns these into its
/// resources (Couch.Shell/Design/DesignResources.cs) and the WinForms loading screen can read
/// them directly, so a value is never typed twice. docs/DESIGN-SYSTEM.md explains each one,
/// and the direction they follow (calm, dark, glass, artwork carries the colour, focus lifts).
///
/// Units: every length is in design pixels on a 1920 x 1080 reference screen. The shell scales
/// that canvas to the real screen, so at 4K one design pixel is two physical pixels.
/// </summary>
public static partial class DesignTokens
{
    public const double ReferenceWidth = 1920;
    public const double ReferenceHeight = 1080;

    /// <summary>Physical pixels per design pixel on a 3840 x 2160 TV.</summary>
    public const double ScaleAt4K = 2160 / ReferenceHeight;

    public sealed record NamedColor(string Name, DesignColor Value, string Use);

    /// <summary>
    /// Warm ink (near-black with a touch of brown), paper-white text at a few opacity levels and
    /// one accent, the wood of a maru floor. Artwork carries the colour; the interface stays out
    /// of its way.
    /// </summary>
    public static class Colors
    {
        // Background layers, darkest first.
        public static readonly DesignColor BgBase = DesignColor.Parse("#0D0B09");
        public static readonly DesignColor BgRaised = DesignColor.Parse("#191512");
        public static readonly DesignColor BgOverlay = DesignColor.Parse("#231E1A");
        public static readonly DesignColor BgControl = DesignColor.Parse("#2F2A26");

        /// <summary>Frosted glass: a translucent fill. Used alone where real blur is not available.</summary>
        public static readonly DesignColor Glass = DesignColor.Parse("#DB191512");

        /// <summary>The hairline of light along a glass panel's top edge.</summary>
        public static readonly DesignColor GlassEdge = DesignColor.Parse("#14F5F1E9");

        public static readonly DesignColor Scrim = DesignColor.Parse("#B3000000");
        public static readonly DesignColor Shadow = DesignColor.Parse("#99000000");

        // Text: paper white (never pure white on an OLED at night) at a few opacity levels.
        public static readonly DesignColor TextPrimary = DesignColor.Parse("#F5F1E9");
        public static readonly DesignColor TextSecondary = DesignColor.Parse("#B8F5F1E9");
        // 72 % and 55 %: the least that keep AA (4.5:1) on every layer, glass and scrim of every theme
        // (ThemeTests). DESIGN.md first said 68 % and 50 %, which fell to 4.2:1 on a control.
        public static readonly DesignColor TextTertiary = DesignColor.Parse("#8CF5F1E9");
        public static readonly DesignColor TextDisabled = DesignColor.Parse("#4DF5F1E9");

        /// <summary>
        /// A QR code is dark on light in every theme: phone cameras read that way round reliably,
        /// an inverted code not always. The light is a soft white (no bloom on the TV) and only
        /// ever fills the code's own square (Size.QrSide).
        /// </summary>
        public static readonly DesignColor QrLight = DesignColor.Parse("#F5F1E9");
        public static readonly DesignColor QrDark = DesignColor.Parse("#0D0B09");

        /// <summary>A focused button or row turns paper; its text turns ink.</summary>
        public static readonly DesignColor FocusFill = DesignColor.Parse("#F5F1E9");
        public static readonly DesignColor TextOnFocus = DesignColor.Parse("#120F0C");

        /// <summary>The specular highlight across a focused tile (top-left, fading out).</summary>
        public static readonly DesignColor Specular = DesignColor.Parse("#24F5F1E9");


        /// <summary>The one accent: wood (oklch 0.70 0.115 62). Progress, selection marks, toggles, the sill under focus. Ink text on it (7:1).</summary>
        public static readonly DesignColor Accent = DesignColor.Parse("#D18D4E");
        public static readonly DesignColor TextOnAccent = DesignColor.Parse("#120F0C");

        public static readonly DesignColor Error = DesignColor.Parse("#EB664E");
        public static readonly DesignColor Success = DesignColor.Parse("#66C7A0");

        // Controller button glyphs (the hint bar): our own simple shapes, in the pads' usual colours.
        public static readonly DesignColor GlyphA = DesignColor.Parse("#5DC236");
        public static readonly DesignColor GlyphB = DesignColor.Parse("#F04B3E");
        public static readonly DesignColor GlyphX = DesignColor.Parse("#3D8BF2");
        public static readonly DesignColor GlyphY = DesignColor.Parse("#F5C125");
        public static readonly DesignColor GlyphCross = DesignColor.Parse("#7BA6F0");
        public static readonly DesignColor GlyphCircle = DesignColor.Parse("#F0736B");
        public static readonly DesignColor GlyphSquare = DesignColor.Parse("#E08FD0");
        public static readonly DesignColor GlyphTriangle = DesignColor.Parse("#4CC9A6");

        /// <summary>The disc every glyph sits on, and the neutral glyphs (Menu, View, bumpers, triggers).</summary>
        public static readonly DesignColor GlyphDisc = DesignColor.Parse("#2F2A26");
        public static readonly DesignColor GlyphNeutral = DesignColor.Parse("#E6F5F1E9");

        /// <summary>The glyph colours by resource name.</summary>
        public static IReadOnlyList<NamedColor> Glyphs =>
        [
            new("GlyphA", GlyphA, "A (green)"), new("GlyphB", GlyphB, "B (red)"),
            new("GlyphX", GlyphX, "X (blue)"), new("GlyphY", GlyphY, "Y (yellow)"),
            new("GlyphCross", GlyphCross, "Cross"), new("GlyphCircle", GlyphCircle, "Circle"),
            new("GlyphSquare", GlyphSquare, "Square"), new("GlyphTriangle", GlyphTriangle, "Triangle"),
            new("GlyphDisc", GlyphDisc, "Behind every glyph"), new("GlyphNeutral", GlyphNeutral, "Menu, View, LB/RB, LT/RT; a Switch pad's letters"),
        ];

        /// <summary>Every colour of the default theme (Dark), by name. Themes.Dark.All is the same list.</summary>
        public static IReadOnlyList<NamedColor> All => Themes.Dark.All;

        /// <summary>The layers text is drawn on in the default theme (see ThemePalette.TextBackgrounds).</summary>
        public static IReadOnlyList<NamedColor> TextBackgrounds => Themes.Dark.TextBackgrounds;
    }

    /// <summary>
    /// One theme: the background layers, glass and the accent. Text, focus, shadows and the
    /// signal colours are shared by every theme (white text at fixed opacities), so a theme can
    /// never make text unreadable; tests check WCAG AA for every theme and accent.
    /// </summary>
    public sealed record ThemePalette(string Id, string Label, string Use,
        DesignColor BgBase, DesignColor BgRaised, DesignColor BgOverlay, DesignColor BgControl,
        DesignColor Glass, DesignColor GlassEdge, DesignColor Accent)
    {
        /// <summary>The same theme with another accent.</summary>
        public ThemePalette WithAccent(AccentChoice accent) => this with { Accent = accent.Color };

        // Shared by every theme, but stronger in high contrast (WithHighContrast).
        public DesignColor TextSecondary { get; init; } = Colors.TextSecondary;
        public DesignColor TextTertiary { get; init; } = Colors.TextTertiary;
        public DesignColor TextDisabled { get; init; } = Colors.TextDisabled;
        public DesignColor TextOnFocus { get; init; } = Colors.TextOnFocus;
        public DesignColor Scrim { get; init; } = Colors.Scrim;

        /// <summary>
        /// High contrast's outline round the focused control: the accent, deepened until it stands
        /// out 3:1 from the paper focus fill (wood itself is 2.4:1 on paper) as well as from the page.
        /// </summary>
        public DesignColor FocusOutline
        {
            get
            {
                var c = Accent;
                while (c.ContrastOn(Colors.FocusFill) < 3)
                    c = DesignColor.Rgb((byte)(c.R * 0.97), (byte)(c.G * 0.97), (byte)(c.B * 0.97));
                return c;
            }
        }

        /// <summary>How much of BgBase lies over the ambient backdrop (Material.AmbientDim).</summary>
        public double AmbientDim { get; init; } = Material.AmbientDim;

        /// <summary>How much of BgBase lies under a tile's caption, from Material.CaptionTextFrom down (Material.CaptionDim).</summary>
        public double CaptionDim { get; init; } = Material.CaptionDim;

        /// <summary>How much of BgBase lies behind the top shelf's text at the left edge (Material.ShelfTextDim).</summary>
        public double ShelfTextDim { get; init; } = Material.ShelfTextDim;

        /// <summary>The player's scrims at the screen's top and bottom edge, behind its title and time.</summary>
        public double PlayerTopDim { get; init; } = Material.PlayerTopDim;
        public double PlayerBottomDim { get; init; } = Material.PlayerBottomDim;

        /// <summary>
        /// High contrast (setting HighContrast): the shelf's scrim holds <see cref="ShelfTextDim"/>
        /// across the whole text column (Material.ShelfTextReach) instead of clearing from the left.
        /// </summary>
        public bool HighContrast { get; init; }

        /// <summary>
        /// The theme in high contrast: text at full white (black on the focus fill), solid glass
        /// with a clear edge, and every scrim behind words over art at Accessibility.HighContrastScrim
        /// or more, so body text meets WCAG AAA (7:1) over the brightest art (ThemeTests).
        /// </summary>
        public ThemePalette WithHighContrast() => this with
        {
            Glass = BgOverlay,
            GlassEdge = Accessibility.HighContrastEdge,
            TextSecondary = Colors.TextPrimary,
            TextTertiary = Colors.TextPrimary,
            TextDisabled = Accessibility.HighContrastDisabled,
            TextOnFocus = Accessibility.HighContrastOnFocus,
            Scrim = Accessibility.HighContrastDialogScrim,
            AmbientDim = Accessibility.HighContrastScrim,
            CaptionDim = Accessibility.HighContrastScrim,
            ShelfTextDim = Accessibility.HighContrastScrim,
            PlayerTopDim = Accessibility.HighContrastScrim,
            PlayerBottomDim = Accessibility.HighContrastScrim,
            HighContrast = true,
        };

        /// <summary>BgBase over the ambient backdrop (the blurred art behind a page), so text below the top shelf reads.</summary>
        public DesignColor AmbientScrim => BgBase.WithOpacity(AmbientDim);

        /// <summary>
        /// A large focused row (an episode row, 1400 x 212): it takes the control colour and the
        /// covers' paper outline instead of turning paper, because a paper bar that size would be
        /// the brightest thing on the TV. Its text stays paper.
        /// </summary>
        public DesignColor FocusTint => BgControl;

        /// <summary>Every colour of the theme by name: the resource names the shell uses.</summary>
        public IReadOnlyList<NamedColor> All =>
        [
            new("BgBase", BgBase, "Page background"),
            new("BgRaised", BgRaised, "Rows, tiles at rest"),
            new("BgOverlay", BgOverlay, "Solid fallback for glass"),
            new("BgControl", BgControl, "Buttons and keys at rest"),
            new("Glass", Glass, "Frosted panels: the tint over blurred art, and the fallback"),
            new("GlassEdge", GlassEdge, "Glass top edge"),
            new("AmbientScrim", AmbientScrim, "Over the blurred backdrop"),
            new("Scrim", Scrim, "Behind a dialog"),
            new("Shadow", Colors.Shadow, "Soft shadows"),
            new("TextPrimary", Colors.TextPrimary, "Titles, body"),
            new("TextSecondary", TextSecondary, "Details"),
            new("TextTertiary", TextTertiary, "Hints, captions"),
            new("TextDisabled", TextDisabled, "Unavailable"),
            new("FocusFill", Colors.FocusFill, "Focused button"),
            new("TextOnFocus", TextOnFocus, "Text when focused"),
            new("FocusTint", FocusTint, "A large focused row (episodes)"),
            new("Specular", Colors.Specular, "Focus highlight"),
            new("Accent", Accent, "The one accent"),
            new("TextOnAccent", Colors.TextOnAccent, "Text on accent"),
            new("FocusOutline", FocusOutline, "High contrast: the outline round the focused control"),
            new("Error", Colors.Error, "Errors"),
            new("Success", Colors.Success, "Success"),
        ];

        /// <summary>
        /// Everything text is drawn on: the opaque layers, glass over the base, and the two
        /// materials over the brightest art they can show (Material.BrightestFrost): frosted
        /// glass, and the ambient backdrop under its scrim.
        /// </summary>
        public IReadOnlyList<NamedColor> TextBackgrounds =>
        [
            new("BgBase", BgBase, ""),
            new("BgRaised", BgRaised, ""),
            new("BgOverlay", BgOverlay, ""),
            new("BgControl", BgControl, ""),
            new("Glass over BgBase", Glass.Over(BgBase), ""),
            new("Frosted glass over the brightest art", Glass.Over(Material.BrightestFrost), ""),
            new("Ambient backdrop at its brightest", AmbientScrim.Over(Material.BrightestFrost), ""),
            // A tile's caption sits on CaptionScrim, which is at CaptionDim from where the words start; tiles show sharp art, so white.
            // The button hints and the corner's status stand straight on the picture, over the ink at its foot.
            new("Button hints over white art", BgBase.WithOpacity(HighContrast ? Accessibility.HighContrastScrim : Material.HintsInkDim).Over(Material.WhiteArt), ""),
            new("Tile caption over white art", BgBase.WithOpacity(CaptionDim).Over(Material.WhiteArt), ""),
            .. HighContrast
                ? (NamedColor[])
                [
                    new("Shelf text column over white art", BgBase.WithOpacity(ShelfTextDim).Over(Material.WhiteArt), ""),
                    new("Player title and time over a white frame", BgBase.WithOpacity(Math.Min(PlayerTopDim, PlayerBottomDim)).Over(Material.WhiteArt), ""),
                ]
                : [],
        ];
    }

    /// <summary>One accent colour the person can choose. White text on it is for large text only (buttons).</summary>
    public sealed record AccentChoice(string Id, string Label, DesignColor Color);

    /// <summary>The accent choices. Each keeps large white text at 3:1 and stands out 3:1 from every theme's base.</summary>
    public static class Accents
    {
        /// <summary>The wood of a maru floor (MaruLook.Wood): Maru's own accent and the default.</summary>
        public static readonly AccentChoice Maru = new("maru", "Wood", Colors.Accent);
        public static readonly AccentChoice Blue = new("blue", "Blue", DesignColor.Parse("#4FA3F0"));
        public static readonly AccentChoice Teal = new("teal", "Celadon", DesignColor.Parse("#66C7A0"));
        public static readonly AccentChoice Rose = new("rose", "Vermilion", DesignColor.Parse("#EB664E"));

        // Violet was dropped (2026-12-15): a saved "violet" reads as the default, Wood.
        public static readonly IReadOnlyList<AccentChoice> All = [Maru, Blue, Teal, Rose];

        /// <summary>The accent with this id, or Wood.</summary>
        public static AccentChoice Find(string? id) =>
            All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Maru;
    }

    /// <summary>
    /// The themes. Dark is the original look; Midnight is true black for OLED TVs (nothing
    /// glows in a dark room); Graphite is a warmer, softer grey; Hanji is warm paper, like light
    /// through the hanji of a hanok's doors: warm dark layers, softer, warmer glass with a paper-white
    /// edge (white text still meets AA on all of it). Settings: Theme, AccentColor.
    /// </summary>
    public static class Themes
    {
        public static readonly ThemePalette Dark = new("dark", "Ink", "Warm ink, the default",
            Colors.BgBase, Colors.BgRaised, Colors.BgOverlay, Colors.BgControl, Colors.Glass, Colors.GlassEdge, Colors.Accent);

        public static readonly ThemePalette Midnight = new("midnight", "Midnight", "True black for OLED TVs",
            DesignColor.Parse("#000000"), DesignColor.Parse("#110E0C"), DesignColor.Parse("#1A1613"), DesignColor.Parse("#29241F"),
            DesignColor.Parse("#DB110E0C"), DesignColor.Parse("#14F5F1E9"), Colors.Accent);

        public static readonly ThemePalette Graphite = new("graphite", "Graphite", "Warmer, softer grey",
            DesignColor.Parse("#0E0D0B"), DesignColor.Parse("#191714"), DesignColor.Parse("#221F1C"), DesignColor.Parse("#322E2A"),
            DesignColor.Parse("#B8221F1C"), DesignColor.Parse("#26FFF6E8"), Colors.Accent);

        public static readonly ThemePalette Hanji = new("hanji", "Hanji", "Warm paper, like hanji",
            DesignColor.Parse("#100E0B"), DesignColor.Parse("#1C1915"), DesignColor.Parse("#27231E"), DesignColor.Parse("#35302A"),
            DesignColor.Parse("#CC26221D"), DesignColor.Parse("#33FFF0D8"), Colors.Accent);

        public static readonly IReadOnlyList<ThemePalette> All = [Dark, Midnight, Graphite, Hanji];

        /// <summary>The theme with this id (Dark when unknown), with the chosen accent.</summary>
        public static ThemePalette Resolve(string? themeId, string? accentId)
        {
            var theme = All.FirstOrDefault(t => string.Equals(t.Id, themeId, StringComparison.OrdinalIgnoreCase)) ?? Dark;
            return theme.WithAccent(Accents.Find(accentId));
        }
    }

    /// <summary>
    /// Materials: frosted glass and the ambient backdrop. Artwork behind glass is blurred and
    /// darkened ahead of time (the shell's BlurCache) and cached; without it, glass is its
    /// translucent Glass fill alone (the fallback).
    /// </summary>
    public static class Material
    {
        /// <summary>The blur of frosted art, as a Gaussian sigma in design pixels.</summary>
        public const double FrostBlur = 40;

        /// <summary>
        /// Hide spoilers (HideSpoilers): the blur over an unwatched episode's still, as a radius in
        /// design pixels. Strong enough that faces and places cannot be made out on a 320-wide
        /// still, light enough that its colours still tell the rows apart.
        /// </summary>
        public const double SpoilerBlur = 24;

        /// <summary>
        /// The ink under the button hints (they have no box): the screen's whole foot, as Home's floor
        /// is ink, coming in softly from HintsInkRise above the bar and even at HintsInkDim from
        /// HintsInkFull (the top of the words) down. White art under it still leaves the words AA.
        /// </summary>
        /// <remarks>HintsWordsAt: the top of the hints' words, down the screen (1 is its foot). A page whose own
        /// picture goes to ink (IInkFoot) is at HintsInkDim by there.</remarks>
        public const double HintsWordsAt = 0.88;
        public const double HintsInkRise = Space.Xxl, HintsInkFull = Space.Xxl + Space.S, HintsInkDim = 0.86;

        /// <summary>
        /// The same ink behind the top right corner's small words (batteries, clock): a shade in the
        /// screen's corner reaching this far past them, even for CornerInkHold of its radius.
        /// </summary>
        public const double CornerInkReachX = 5 * Space.Huge, CornerInkReachY = 2 * Space.Huge, CornerInkHold = 0.6;

        /// <summary>
        /// An action tile (a tile that does something rather than show a game: Surprise me) is
        /// tinted with this much of the accent at its top-left corner, fading to the raised
        /// surface, so it reads as designed and never as a cover that failed to load.
        /// </summary>
        public const double ActionTileTint = 0.35;

        /// <summary>
        /// A game you own that is not installed: its art
        /// at this opacity over the tile's placeholder, so the row reads as "not here yet" at a
        /// glance; the caption stays at full strength over its scrim, so the words keep AA.
        /// </summary>
        public const double NotInstalledArt = 0.4;

        /// <summary>Blurred art is made at this fraction of the design size (it is smooth, so it scales up cleanly).</summary>
        public const double FrostScale = 0.25;

        /// <summary>Blurred art is darkened so no channel is brighter than this, which keeps all text on glass readable over any art.</summary>
        public const double FrostBrightness = 0.35;

        /// <summary>Blurred art keeps its colour a little stronger than the original (1 = unchanged).</summary>
        public const double FrostSaturation = 1.3;

        /// <summary>How much of BgBase lies over the ambient backdrop below the top shelf.</summary>
        public const double AmbientDim = 0.55;

        /// <summary>
        /// A tile's caption scrim: clear at the caption's top, BgBase at this strength from
        /// <see cref="CaptionTextFrom"/> of the caption's height down, where its words start (the
        /// caption's top padding is Space.Xxl of at least 104). Before round 4 the scrim reached its
        /// strength only at 0.7, so a title over white art read at 3:1.
        /// </summary>
        public const double CaptionDim = 220 / 255.0;
        public const double CaptionTextFrom = 0.3;

        /// <summary>
        /// A living hero (visual upgrade 10): once focus has rested this long on full-bleed art,
        /// the picture pushes in slowly to <see cref="HeroPushScale"/> with Motion.HeroPush,
        /// then holds still (Home at rest draws nothing again). Never with Reduce motion.
        /// </summary>
        public const double HeroPushAfterMs = 2500, HeroPushScale = 1.045;

        /// <summary>Full-bleed shelf art (visual upgrade 1): the base over the art at the page's foot, so the last rows sit on near-black.</summary>
        public const double FullBleedFoot = 0.94;

        /// <summary>Full-bleed shelf art, down the page (1 is its foot): where the ink starts, and where the first row stands in it (at its full depth from HintsWordsAt).</summary>
        public const double FullBleedFrom = 0.14, FullBleedRowsAt = 0.44;

        /// <summary>Full-bleed shelf art: the base laid over it just under the shelf's foot, so a row's title reads over any picture.</summary>
        public const double FullBleedRowsDim = 0.72;

        /// <summary>Under a tile's logo: clear down to this share of the tile's height, then fading to <see cref="LogoScrimDim"/> of BgBase at the foot.</summary>
        public const double LogoScrimFrom = 0.4;

        /// <summary>The base at a logo tile's foot: half the caption's band, enough to keep a pale logo off pale art.</summary>
        public const double LogoScrimDim = 0.45;

        /// <summary>The top shelf's side scrim at the screen's left edge (behind the shelf's words).</summary>
        public const double ShelfTextDim = 235 / 255.0;

        /// <summary>Where the shelf's text column ends, as a fraction of the screen's width (safe margin plus TopShelfTextWidth).</summary>
        public const double ShelfTextReach = (SafeArea.Horizontal + Size.TopShelfTextWidth) / ReferenceWidth;

        /// <summary>The player's scrims at the top and bottom edges (behind the title and the time).</summary>
        public const double PlayerTopDim = 200 / 255.0, PlayerBottomDim = 220 / 255.0;

        /// <summary>The brightest sharp art (a white sky): what tile captions and shelf text must read over.</summary>
        public static DesignColor WhiteArt => DesignColor.Rgb(255, 255, 255);

        /// <summary>
        /// A details page's hero: BgBase over the art at its top and right edges (HeroTopScrim,
        /// HeroSideScrim), clearing over <see cref="HeroEdgeReach"/> of the screen. White art
        /// stays under 70 % at either edge and about half in the top-right corner.
        /// </summary>
        public const double HeroEdgeDim = 0.3;
        public const double HeroEdgeReach = 0.4;

        /// <summary>How bright pure white art is under the hero's edge scrims at a point (x, y as fractions of the screen).</summary>
        public static double HeroBrightness(double x, double y)
        {
            double side = HeroEdgeDim * Math.Clamp(1 - (1 - x) / HeroEdgeReach, 0, 1);
            double topDim = HeroEdgeDim * Math.Clamp(1 - y / HeroEdgeReach, 0, 1);
            return (1 - side) * (1 - topDim);
        }

        /// <summary>The brightest colour blurred art can have after darkening (white art), for the contrast tests.</summary>
        public static DesignColor BrightestFrost
        {
            get
            {
                byte v = (byte)Math.Floor(255 * FrostBrightness);
                return DesignColor.Rgb(v, v, v);
            }
        }
    }

    public enum Weight { Light = 300, Regular = 400, Medium = 500, SemiBold = 600, Bold = 700, ExtraBold = 800 }

    public sealed record TypeStep(string Name, double Size, double LineHeight, Weight Weight, double TrackingEm, string Use)
    {
        public double PixelsAt4K => Size * ScaleAt4K;
    }

    /// <summary>
    /// One typeface, Wanted Sans (SIL OFL 1.1, shipped in the shell's Assets/Fonts, so every PC
    /// renders the same): geometric with a humanist warmth, and it has Hangul for 마루. Big bold titles with
    /// tight tracking, calm regular text below. Nothing smaller than Caption: 24 design px, 48 px at 4K.
    /// </summary>
    public static class Type
    {
        public const string FontFamily = "Wanted Sans";

        /// <summary>The smallest text allowed anywhere, in design pixels.</summary>
        public const double Floor = 24;

        /// <summary>A tile without artwork shows its title in the middle on at most this many lines, then an ellipsis.</summary>
        public const int TileTitleMaxLines = 3;

        /// <summary>A small cover on a floor with no art (DesignTokens.Floor): its name at Caption size, on at most this many lines.</summary>
        public const int FloorTitleMaxLines = 4;

        /// <summary>
        /// A title over a tile's art (its caption) wraps to at most this many lines, then an
        /// ellipsis: one line cut "Tidewater 2: Return to…" mid-thought.
        /// </summary>
        public const int TileCaptionMaxLines = 2;

        /// <summary>
        /// A row's title at Larger text takes a second line before it ends with "…" (overnight
        /// check, follow-up 2: "Films and s…", "Only this contro…", "Your rat…", "So…"); one line
        /// at the other sizes.
        /// </summary>
        public const int RowTitleMaxLinesAtLarger = 2;

        public static readonly TypeStep Caption = new("Caption", 24, 32, Weight.Medium, 0, "Hints, metadata, key labels (Medium: small text is never thin, tvOS HIG)");
        public static readonly TypeStep Label = new("Label", 24, 32, Weight.SemiBold, 0.06, "Uppercase section labels");
        public static readonly TypeStep Body = new("Body", 29, 38, Weight.Regular, 0, "Reading text, meta lines (29: tvOS HIG Body)");
        public static readonly TypeStep Subtitle = new("Subtitle", 32, 40, Weight.SemiBold, -0.005, "Buttons, tile titles, dialog titles");
        public static readonly TypeStep Title = new("Title", 48, 56, Weight.Bold, -0.03, "Page titles");
        public static readonly TypeStep Headline = new("Headline", 64, 72, Weight.Bold, -0.03, "Top shelf, game names");
        public static readonly TypeStep Display = new("Display", 96, 104, Weight.ExtraBold, -0.045, "Hero moments");

        /// <summary>The sizes, smallest first. Label shares Caption's size: it differs only in weight, case and tracking.</summary>
        public static readonly IReadOnlyList<TypeStep> Scale = [Caption, Body, Subtitle, Title, Headline, Display];

        public static readonly IReadOnlyList<TypeStep> All = [Caption, Label, Body, Subtitle, Title, Headline, Display];

        /// <summary>The loading screen's wide tracking (the prototype's 0.46 of the font size), kept as its signature.</summary>
        public const double LoadingTrackingEm = 0.46;
    }

    public sealed record NamedLength(string Name, double Value);

    /// <summary>One spacing scale. Every gap, padding and margin is one of these.</summary>
    public static class Space
    {
        public const double Xxs = 4, Xs = 8, S = 12, M = 16, L = 24, Xl = 32, Xxl = 48, Xxxl = 64, Huge = 96;

        public static readonly IReadOnlyList<NamedLength> All =
        [
            new("Xxs", Xxs), new("Xs", Xs), new("S", S), new("M", M), new("L", L),
            new("Xl", Xl), new("Xxl", Xxl), new("Xxxl", Xxxl), new("Huge", Huge),
        ];
    }

    /// <summary>One corner radius set, named by what it is for: artwork and keys, panels and rows, buttons and chips.</summary>
    public static class Radius
    {
        public const double Cover = 10, Card = 16, Pill = 999;

        public static readonly IReadOnlyList<NamedLength> All =
        [
            new("Cover", Cover), new("Card", Card), new("Pill", Pill),
        ];
    }

    /// <summary>TV safe margins: nothing important closer to the edge than this (overscan, and breathing room).</summary>
    public static class SafeArea
    {
        public const double Horizontal = 96, Vertical = 60;
    }

    /// <summary>
    /// The one focus look: the focused control lifts towards you. It grows, casts a soft shadow
    /// and catches a specular highlight; buttons and rows also turn paper. No outline rings.
    /// Everything else stays still.
    /// </summary>
    public static class Focus
    {
        /// <summary>The lift: the focused control grows by this factor.</summary>
        public const double Scale = 1.08;

        /// <summary>Controls wider than <see cref="WideFrom"/> (rows) grow by this instead, so the lift is about the same in pixels.</summary>
        public const double WideScale = 1.03;
        public const double WideFrom = 600;

        /// <summary>The lifted shadow: offset down, blur.</summary>
        public const double ShadowOffsetY = 18, ShadowBlur = 44;

        /// <summary>
        /// Room a clipping row keeps above and below its controls so the lifted one and its whole
        /// shadow fit: half of what the lift adds to a <see cref="Size.ButtonHeight"/> control, then
        /// the shadow's blur, less or more its offset. With less, the glow ended on a hard line.
        /// </summary>
        public const double GlowRoomTop = Size.ButtonHeight * (Scale - 1) / 2 + ShadowBlur - ShadowOffsetY;
        public const double GlowRoomBottom = Size.ButtonHeight * (Scale - 1) / 2 + ShadowBlur + ShadowOffsetY;

        /// <summary>The resting shadow of tiles and glass panels.</summary>
        public const double RestShadowOffsetY = 6, RestShadowBlur = 18;

        /// <summary>The focused tile leans towards the left stick by at most this many degrees (setting FocusTilt).</summary>
        public const double MaxTiltDegrees = 3;

        /// <summary>Its highlight slides with the lean by at most this many design pixels (parallax).</summary>
        public const double TiltShift = 6;

        /// <summary>The stick's dead zone for tilt, as a fraction of full deflection (XInput's recommended 7849 of 32767).</summary>
        public const double TiltDeadZone = 0.24;

        /// <summary>Full lean is reached here: where the stick starts moving focus (16000 of 32767).</summary>
        public const double TiltFullAt = 0.49;

        /// <summary>The lean follows the stick with this time constant, so it is smooth and never jitters.</summary>
        public const double TiltResponseMs = 90;

        /// <summary>A lean smaller than this (of full) counts as none.</summary>
        public const double TiltRestBelow = 0.002;

        /// <summary>The perspective distance of the lean, in design pixels (bigger is flatter).</summary>
        public const double TiltDepth = 1200;

        /// <summary>The edge bump: when focus cannot move, the focused control nudges this far that way and springs back.</summary>
        public const double BumpDistance = 10;

        /// <summary>
        /// The focus ring of a tile:
        /// besides the lift, the focused tile carries a thin white ring this wide, standing
        /// <see cref="TileRingGap"/> off its edge, so a bright cover among bright covers still reads
        /// as the one chosen. Thin and set off the art, never a thick ring on it. Buttons, rows and
        /// keys need none: they turn paper. High contrast has its own 4 px accent outline instead.
        /// </summary>
        public const double TileRingWidth = 3;

        /// <summary>The gap between a focused tile's edge and its ring, in design pixels.</summary>
        public const double TileRingGap = 5;

        /// <summary>The ring: white at this alpha (of 255): bright enough to read on any art, softer than pure white.</summary>
        public const byte TileRingAlpha = 235;

        /// <summary>
        /// While a tile has focus, every other tile on the page dims by BgBase at this share, so
        /// the focused one stands out of a row of bright covers. Light enough
        /// that the rest still read as art, not as disabled.
        /// </summary>
        public const double UnfocusedTileDim = 0.32;

        /// <summary>
        /// The press: a control settles to this scale for the Press motion when A is pressed,
        /// then lifts again with FocusMove (tvOS's click). Rest scale: a press reads as pushing
        /// the lifted control back down to the page.
        /// </summary>
        public const double PressScale = 1.0;


        /// <summary>
        /// The highlight's travel with the lean, as a fraction of the tile: at full lean the light
        /// slides this far towards the stick, over the art, while the tile itself turns only
        /// MaxTiltDegrees (tvOS's parallax: the light moves more than the surface).
        /// </summary>
        public const double SheenTravel = 0.3;
    }

    /// <summary>Sizes of the core controls, so screens built by different people match.</summary>
    public static class Size
    {
        public const double ButtonHeight = 76;
        public const double ButtonMinWidth = 220;
        public const double RowHeight = 88;

        /// <summary>A row without a box (Controls/QuietRows) and the gap to the next: a hairline runs in its middle.</summary>
        public const double QuietRowHeight = 78, QuietRowGap = 6;

        /// <summary>The wood bar at the left of the side list's current row.</summary>
        public const double SideMarkHeight = 28;

        /// <summary>
        /// A row of a menu one longer than a sheet holds (the main menu, since Music): eight rows
        /// stand in the height of seven, all in view and evenly spaced, and nothing scrolls.
        /// </summary>
        public const double MenuRowHeight = 76;
        public const double RowMaxWidth = 880;
        /// <summary>A row's value (right side) is cut with an ellipsis past this, so the title always keeps its room.</summary>
        public const double RowValueMaxWidth = RowMaxWidth / 2;
        /// <summary>How far a list or grid fades out under a fixed header (less than the room every list keeps above its first row).</summary>
        public const double ScrollFade = Space.M;
        /// <summary>
        /// How far a list fades out at an end that has more rows past it (the settings lists, the
        /// show's episodes): a row cut by the viewport is faded, never sliced mid-text.
        /// </summary>
        public const double ListEdgeFade = Space.Xxxl;
        public const double TileWidth = 280, TileHeight = 420;          // 2:3, store cover art
        /// <summary>
        /// A cover on a shelf: 2:3, small enough that two whole rows stand under
        /// a page's header. At TileHeight one row filled Watch and the third of the screen under it
        /// stayed empty (seen on a TV, 2026-12-15).
        /// </summary>
        public const double TileShelfWidth = 176, TileShelfHeight = 264;
        /// <summary>
        /// A feature card (visual upgrade 5: Watch's Up next): 16:9, two across the safe width with
        /// a tile gap between, so the row reads at a glance as the one to start with.
        /// </summary>
        public const double TileFeatureWidth = (ReferenceWidth - 2 * SafeArea.Horizontal - TileGap) / 2 - 2 * Space.L, TileFeatureHeight = TileFeatureWidth * 9 / 16;
        /// <summary>
        /// A wide tile's title logo over clean art (visual upgrade 2): at most this share of the
        /// tile's width and height, bottom left in the caption's inset, as the Apple TV app sets them.
        /// </summary>
        public const double TileLogoWidthShare = 0.55, TileLogoHeightShare = 0.34;
        /// <summary>Between tiles in a row or grid: tvOS HIG's 40 pt horizontal grid spacing.</summary>
        public const double TileGap = 40;
        /// <summary>
        /// A cover in a grid (games, films, shows): six 2:3 columns, TileGap apart, filling the safe
        /// width (tvOS's six-column grid; five 280-wide columns left a 170 px gap on the right).
        /// </summary>
        public const int GridColumns = 6;
        public const double GridTileWidth = 254, GridTileHeight = 381;

        /// <summary>Between rows of a grid: room for the lift (1.08) and its shadow, so a focused tile never overlaps the next row.</summary>
        public const double TileRowGap = Space.Xxxl;

        /// <summary>The wood mark under the tab you are on in the top tabs (CouchTabBar): a short rounded bar.</summary>
        public const double TabMarkWidth = Floor.SillWidth, TabMarkHeight = Floor.SillHeight;

        /// <summary>A divider between groups of rows (CouchDivider): one hairline in the glass edge's colour.</summary>
        public const double Hairline = 1;

        /// <summary>
        /// Setup's line drawings (CouchIllustration): drawn on this canvas, then scaled to the room
        /// under the side list. One stroke width for every line; the part the step is about in wood.
        /// </summary>
        public const double IllustrationWidth = 600, IllustrationHeight = 340, IllustrationStroke = 5;

        /// <summary>The wood floor a setup drawing stands on, from the canvas's top: the same in every one, room for the lamp's light under it.</summary>
        public const double IllustrationFloorY = 290;

        /// <summary>The lamp under a drawing, wider than what it stands under by this.</summary>
        public const double IllustrationLampReach = 160;

        /// <summary>The wood fill inside the part an illustration is about, as a fraction of the wood.</summary>
        public const double IllustrationFillAlpha = 0.16;
        public const double TileWideWidth = 480, TileWideHeight = 270;  // 16:9, store header art
        public const double KeySize = 80;
        public const double DialogWidth = 960;
        public const double ToastWidth = 720;
        /// <summary>
        /// The top shelf (the hero) at full size: a little over half the screen, so one whole row
        /// of 16:9 tiles and the next row's title fit under it, inside the safe area.
        /// </summary>
        public const double TopShelfHeight = 600;

        /// <summary>
        /// The top shelf once focus has gone down past the first row: the art gives way and only the
        /// focused item's name and details stay, so two whole rows fit under it (HeroRowsPlan).
        /// </summary>
        public const double TopShelfCompactHeight = 232;

        /// <summary>
        /// The bottom band kept for the button hints: the safe area, the hint bar (a glyph and its
        /// padding) and a gap. No page puts text, a control or a whole row of tiles in it, so the
        /// bar never covers anything (backgrounds and art may run under it).
        /// </summary>
        public const double HintBarReserve = SafeArea.Vertical + GlyphSize + 2 * Space.S + Space.M;

        /// <summary>
        /// A page that scrolls ends its viewport at the hint bar's band and fades out over this much
        /// above it: a row on its way off the bottom softens away, never sliced by the bar.
        /// </summary>
        public const double HintBarFade = Space.Huge;

        /// <summary>
        /// Room after a row's last tile: the safe margin plus up to one tile, so a row can stop on a
        /// tile boundary with its last tile in view (ScrollRule.Row; never a cut tile at the left).
        /// </summary>
        public const double RowEndRoom = SafeArea.Horizontal + TileWideWidth + TileGap;

        /// <summary>The game's logo art in place of its name on the top shelf: never taller or wider than this.</summary>
        public const double ShelfLogoHeight = 160, ShelfLogoWidth = 640;

        /// <summary>How far rows fade in under the shelf's foot (a soft edge, never a hard clip, as the shelf moves).</summary>
        public const double ShelfEdgeFade = Space.Xxl;

        /// <summary>The logo in the compact shelf (focus down in the rows): the same identity, smaller.</summary>
        public const double ShelfLogoCompactHeight = 88;
        public const double TopShelfTextWidth = 1000;

        /// <summary>
        /// The shelf's synopsis at most this many lines; fewer (down to none) when the shelf is too
        /// short for its text and actions (the Watch space's poster rows leave it about 460 high).
        /// </summary>
        public const int ShelfSynopsisLines = 2;
        public const double IconSize = 32;

        /// <summary>
        /// The disc a notice's icon sits in (an empty state, an error card): a quiet round
        /// medallion in the control colour, so an empty page greets with a shape that says what
        /// is missing (the library, films, a search) rather than a bare system "i".
        /// </summary>
        public const double NoticeMedallion = 112;
        public const double ChevronSize = Space.L;

        // Films and shows.
        /// <summary>A progress bar: how far a film or episode has been watched, and the player's position.</summary>
        public const double ProgressHeight = Space.Xs;
        /// <summary>The large 2:3 poster on a film or show page.</summary>
        public const double PosterWidth = 400, PosterHeight = 600;
        /// <summary>The round "watched" mark on tiles.</summary>
        public const double BadgeSize = Space.Xl + Space.Xxs;
        /// <summary>The player's control bar and the up-next card.</summary>
        public const double PlayerBarWidth = ReferenceWidth - 2 * SafeArea.Horizontal;
        public const double UpNextWidth = 640;
        /// <summary>A chapter's start on the player's progress line: a gap this wide in the line (tvOS's marks).</summary>
        public const double ChapterMarkWidth = Space.Xxs;
        /// <summary>The playhead: a dot on the progress line while scrubbing or paused.</summary>
        public const double PlayheadSize = Space.L;
        /// <summary>
        /// A scrub thumbnail above the playhead (trickplay, tvOS): this wide at 1080 (the strip's
        /// own pixels, so it is drawn 1:1), its height the picture's own shape; Radius.Card
        /// corners, a Space.S gap to the scrub time under it.
        /// </summary>
        public const double ScrubThumbWidth = 320;
        /// <summary>The swipe-down panel's text column (Info's synopsis, the track lists): readable line length at Body.</summary>
        public const double PlayerPanelColumnWidth = 1000;
        /// <summary>
        /// The room kept under the swipe-down panel for the transport (the scrub time's row, the
        /// progress line with its playhead, the times) at the largest text, plus a gap: the panel
        /// grows with its rows down to here and its list scrolls past it, so it never reaches the
        /// bar and no row is cut by the panel's edge. On the 4 px grid.
        /// </summary>
        public static readonly double PlayerPanelBottomReserve = PlayerBarRoom(Accessibility.LargerScale) + Space.L;

        /// <summary>
        /// The player's transport at one text scale, from the screen's foot up to the scrub time's
        /// row (PlayerPanelBottomReserve is this at the largest, plus a gap): a panel that fits its
        /// rows to the text size in use (the subtitle search's list) ends above it. On the 4 px
        /// grid.
        /// </summary>
        public static double PlayerBarRoom(double textScale) => Math.Ceiling(
            (SafeArea.Vertical + (Type.Subtitle.LineHeight + Type.Caption.LineHeight) * textScale
             + Space.M + PlayheadSize + Space.S) / Space.Xxs) * Space.Xxs;

        /// <summary>
        /// The player's menu (Info, Audio, Subtitles...): a line of tab names and a line of cards
        /// standing over the progress line. Its cards are this high and at most this wide, and their
        /// foot stands this far over the screen's (<see cref="PlayerMenuFoot"/>, on the 4 px grid).
        /// The menu never reaches higher than PlayerMenuRoom, so subtitles stand over it; the ink
        /// behind it starts PlayerMenuInk up the screen.
        /// </summary>
        public const double PlayerCardHeight = 140, PlayerCardMinWidth = 152, PlayerCardMaxWidth = 440, PlayerMenuRoom = 448, PlayerMenuInk = 620;
        /// <summary>Info's story: a longer line than a page's, so it keeps to the cards' height.</summary>
        public const double PlayerInfoWidth = 1300;
        public static double PlayerMenuFoot(double textScale) => Math.Ceiling(
            (SafeArea.Vertical + Type.Caption.LineHeight * textScale + Space.S + PlayheadSize + Space.Xl) / Space.Xxs) * Space.Xxs;

        /// <summary>Keys sit this far apart; a key N units wide is N keys plus the gaps between them.</summary>
        public const double KeyGap = Space.Xs;
        public static double KeyWidth(int units) => KeySize * units + KeyGap * (units - 1);

        /// <summary>A filter chip (pill): search filters, choices in a row.</summary>
        public const double ChipHeight = 64;

        /// <summary>
        /// The age-rating badge beside a meta line ("PEGI 16", "12A"): Caption text in a thin
        /// outline (TextSecondary, Radius.Cover), never filled, so it reads as a fact and not as a
        /// control. Its stroke, and its padding across and down.
        /// </summary>
        public const double RatingBadgeStroke = 2, RatingBadgePadX = Space.S, RatingBadgePadY = Space.Xxs;


        /// <summary>A panel that slides over the side of the screen: the quick menu.</summary>
        public const double SidePanelWidth = 640;

        /// <summary>A controller button glyph in the hint bar (a disc), its stroke, and how far a menu sheet slides in from.</summary>
        public const double GlyphSize = 44, GlyphStroke = 3, SheetSlide = 64;

        /// <summary>
        /// A pad's battery beside its icon (Home's corner, the quick menu, Settings): an outlined cell
        /// with a nub, filled to the level; its stroke; and the gap between pads in Home's corner.
        /// </summary>
        public const double BatteryWidth = 36, BatteryHeight = 18, BatteryStroke = 2;

        /// <summary>The text cursor in a text field.</summary>
        public const double CaretWidth = Space.Xxs;
        /// <summary>The big icon at the top of an error screen.</summary>
        public const double IconLargeSize = 64;

        /// <summary>The on/off switch at the end of a toggle row: a pill with a round knob inside it.</summary>
        public const double ToggleWidth = 64, ToggleHeight = 36, ToggleKnob = 28, ToggleInset = Space.Xxs;

        /// <summary>
        /// A slider row's bar (the quick menu's volume and speakers): the track is the row's text
        /// colour at this opacity, the whole bar at SliderDimmed while muted, and the bar sits
        /// Space.S under the title. The bar itself is ProgressHeight thick.
        /// </summary>
        public const double SliderTrackOpacity = 0.22, SliderDimmedOpacity = 0.4, SliderBarGap = Space.S;

        /// <summary>An inline slider row (a list of levels: the speakers): its title and value columns at body size.</summary>
        public const double SliderInlineTitleWidth = 216, SliderInlineValueWidth = 96;

        /// <summary>A whole screen part shown smaller on a gallery page (the quick menu panel beside its rows).</summary>
        public const double GalleryPreviewScale = 0.8;

        /// <summary>How far the knob travels from off to on.</summary>
        public const double ToggleTravel = ToggleWidth - ToggleKnob - 2 * ToggleInset;

        /// <summary>
        /// Settings and setup: the column of groups or steps on the left, next to a column of rows.
        /// Wide enough for the longest group with its count ("Controller and idle", "1 changed"):
        /// at 560 that name lost its end to an ellipsis.
        /// </summary>
        public const double SideColumnWidth = 600;

        /// <summary>
        /// The busy spinner (something is being looked for or loaded): a ring the size of a notice's
        /// icon, a quiet track and a brighter arc going round at the loading screen's inner speed.
        /// </summary>
        public const double SpinnerSize = IconSize * 2, SpinnerStroke = 6, SpinnerArcDegrees = 100;

        /// <summary>
        /// A QR code ("Open on your phone" on a game's details): its side, quiet zone included,
        /// so a phone reads it from the couch (a long link is about 40 modules, 8 design pixels
        /// each, 16 on the 4K TV). Light only inside this square (Colors.QrLight).
        /// </summary>
        public const double QrSide = 400;

        /// <summary>A star of your own rating (game details, the rating row of X), and the gap between stars.</summary>
        public const double StarSize = IconSize, StarGap = Space.Xxs;
    }

    /// <summary>One subtitle size: its name in settings and its text size in design pixels.</summary>
    public sealed record SubtitleStep(string Name, double Size);

    /// <summary>
    /// How subtitles look in the player (mpv draws them; MpvPlayerOptions turns these into
    /// sub-* options). The type is Inter like every screen, in the primary text colour, with a
    /// soft dark outline and shadow from the shadow colour so it reads on any picture, and sits
    /// on the safe area's bottom edge. Sizes are design pixels at 1080; the SubtitleSize setting
    /// picks one.
    /// </summary>
    public static class Subtitles
    {
        public const string FontFamily = "Inter"; // the interface's face is cut to Latin; subtitles come in every script

        public static readonly SubtitleStep Small = new("small", 44);
        public static readonly SubtitleStep Medium = new("medium", 54);
        public static readonly SubtitleStep Large = new("large", 66);
        public static readonly IReadOnlyList<SubtitleStep> Sizes = [Small, Medium, Large];

        public static DesignColor Text => Colors.TextPrimary;

        /// <summary>The outline around each letter: the shadow colour, a little stronger.</summary>
        public static readonly DesignColor Outline = DesignColor.Parse("#CC000000");
        public static DesignColor Shadow => Colors.Shadow;

        /// <summary>Outline width and shadow offset, design pixels at 1080.</summary>
        public const double OutlineWidth = 3;
        public const double ShadowOffset = 2;

        /// <summary>Bottom margin: the safe area, so subtitles never sit under the TV's overscan.</summary>
        public const double BottomMargin = SafeArea.Vertical;

        /// <summary>
        /// While the player's bar is up, subtitles stand above it (tvOS): the room the panel keeps
        /// for the transport (Size.PlayerPanelBottomReserve). Seen at the desk, 2026-11-17: "What
        /// did they say?" shows the bar and the subtitles together, and the line ran through the times.
        /// </summary>
        public static double BottomMarginOverBar => Size.PlayerPanelBottomReserve;

        /// <summary>While the player's menu is open, over the bar: subtitles stand above it, so a track chosen there is read at once.</summary>
        public static double BottomMarginOverMenu => Size.PlayerMenuRoom;

        /// <summary>The size for a SubtitleSize setting value; unknown values are Medium.</summary>
        public static SubtitleStep For(string? name) =>
            Sizes.FirstOrDefault(s => string.Equals(s.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Medium;
    }

    public enum Easing { Linear, EaseIn, EaseOut, EaseInOut, Spring }

    public sealed record MotionToken(string Name, double Milliseconds, Easing Easing, string Use)
    {
        public TimeSpan Duration => TimeSpan.FromMilliseconds(Milliseconds);
    }

    /// <summary>The only timings and curves any screen may use. Short, smooth, a little springy.</summary>
    public static class Motion
    {
        public static readonly MotionToken FocusMove = new("FocusMove", 150, Easing.Spring, "Lift moving to the next control");
        public static readonly MotionToken PageChange = new("PageChange", 260, Easing.EaseInOut, "Cross-fade between pages, nothing moving");
        /// <summary>B: most of the page below is there within a few frames (PageChange starts slowly, which read as lag on B, 2026-12-15).</summary>
        public static readonly MotionToken PageBack = new("PageBack", 180, Easing.EaseOut, "Cross-fade back to the page below, quick from the press");
        public static readonly MotionToken Open = new("Open", 280, Easing.Spring, "Dialogs, toasts, menus appearing");
        public static readonly MotionToken Close = new("Close", 180, Easing.EaseIn, "Dialogs, toasts, menus going away");
        public static readonly MotionToken ScrimIn = new("ScrimIn", 300, Easing.EaseInOut, "The dim behind a dialog or menu coming up (never springs: on the TV a spring read as a black flash)");

        public static readonly MotionToken ArtworkChange = new("ArtworkChange", 450, Easing.EaseInOut, "Top shelf and backdrop art cross-fading to the focused item");
        public static readonly MotionToken Scroll = new("Scroll", 340, Easing.EaseOut, "Rows and grids gliding to keep the focused tile in place");

        // Carried from the prototype's loading screen.
        public static readonly MotionToken LoadingIn = new("LoadingIn", 700, Easing.EaseOut, "Loading screen artwork fading in");
        public static readonly MotionToken LoadingOut = new("LoadingOut", 350, Easing.Linear, "Loading screen fading away");
        /// <summary>The living hero's one slow push into the full-bleed art (visual upgrade 10; Material.HeroPushAfterMs, HeroPushScale).</summary>
        public static readonly MotionToken HeroPush = new("HeroPush", 8000, Easing.EaseInOut, "The Home hero's art pushing in once, slowly, after focus rests");
        public static readonly MotionToken Bump = new("Bump", 110, Easing.EaseOut, "Edge bump: the nudge out when focus cannot move (it springs back with FocusMove)");

        /// <summary>
        /// Something giving way to what replaces it in the same place (the shelf's big title for its
        /// compact one, a row scrolling away above): out quickly, so the two are never seen at once;
        /// what comes in waits this long, then fades in with the rest of the Scroll motion.
        /// </summary>
        public static readonly MotionToken Swap = new("Swap", 120, Easing.EaseOut, "Shelf text and rows giving way to what replaces them");

        /// <summary>
        /// A focused control's fill and text turning to the focus colours (and back), and a
        /// toggle's track taking the accent: as long as the lift, so colour and lift land
        /// together. Never a spring: a colour cannot overshoot.
        /// </summary>
        public static readonly MotionToken FocusFill = new("FocusFill", 150, Easing.EaseOut, "A focused control's fill and text changing colour");

        /// <summary>The press: the lifted control settles to Focus.PressScale this long, then lifts again with FocusMove.</summary>
        public static readonly MotionToken Press = new("Press", 100, Easing.EaseOut, "A pressed control dipping back towards the page");

        /// <summary>
        /// A tile's art arriving after the tile was drawn (decoded late, downloaded): it fades in
        /// over the placeholder, never pops. Art already decoded when the tile is built shows at once.
        /// </summary>
        public static readonly MotionToken ArtIn = new("ArtIn", 240, Easing.EaseOut, "Tile art fading in over its placeholder");

        /// <summary>A progress line moving to a new value (a download, an install, a tile's watched part): eased, never a jump. The player's own bar follows the film at once.</summary>
        public static readonly MotionToken Progress = new("Progress", 400, Easing.EaseInOut, "A progress line easing to its new value");

        /// <summary>The interface motions (not the loading screen).</summary>
        public static readonly IReadOnlyList<MotionToken> Interface = [FocusMove, PageChange, PageBack, Open, Close, ScrimIn, Scroll, Bump, Swap, FocusFill, Press, ArtIn, Progress];

        public static readonly IReadOnlyList<MotionToken> All = [FocusMove, PageChange, PageBack, Open, Close, ScrimIn, Scroll, ArtworkChange, LoadingIn, LoadingOut, Bump, Swap, FocusFill, Press, ArtIn, Progress];

        /// <summary>
        /// Where scrolling keeps the focused item in a page or grid, as a fraction of the visible
        /// height (its centre): a little above the middle. Rows of tiles do not centre: the focused
        /// tile keeps the first column, on the safe margin (tvOS), see <see cref="ScrollRule.Leading"/>.
        /// </summary>
        public const double ScrollAnchorVertical = 0.42;

        /// <summary>Scrolls shorter than this (design pixels) jump, so a tiny correction never wobbles.</summary>
        public const double ScrollMinDistance = 1;

        /// <summary>How fast the busy spinner turns: the loading screen's inner ring, so waiting looks the same everywhere.</summary>
        public const double SpinnerDegreesPerSecond = 200;

        /// <summary>How long a toast stays before it closes.</summary>
        public static readonly TimeSpan ToastHold = TimeSpan.FromSeconds(4);

        /// <summary>The player's transport bar (title, progress, time) hides after this long without a press. Stays while paused.</summary>
        public static readonly TimeSpan PlayerOverlayHold = TimeSpan.FromSeconds(4);

        /// <summary>The player's swipe-down panel (Info, Audio, Subtitles, Speed) closes after this long without a press.</summary>
        public static readonly TimeSpan PlayerPanelHold = TimeSpan.FromSeconds(10);

        /// <summary>A title's logo may take this long to come before its name is shown in words instead.</summary>
        public static readonly TimeSpan LogoHold = TimeSpan.FromSeconds(2.5);

        /// <summary>After a seek with the overlay hidden, the progress bar shows for this long.</summary>
        public static readonly TimeSpan PlayerSeekHold = TimeSpan.FromSeconds(3);

        /// <summary>A tab's one-time hints (FirstVisitTips) leave after this long on screen, and are not shown again: long enough to read three short lines and try a button.</summary>
        public static readonly TimeSpan TipHold = TimeSpan.FromSeconds(10);

        /// <summary>The button hints fade out after this long without a press, like a TV app's; any press brings them back.</summary>
        public static readonly TimeSpan HintsHold = TimeSpan.FromSeconds(6);

        /// <summary>
        /// While the stick is held, focus moves every RepeatInterval (110 ms, then 55 ms): the
        /// shelf's name, details and art wait this long after the last of a run of quick moves
        /// before they swap (Core Browse/SettleRule), so a long glide is not a flicker of names
        /// and the art decoder is not asked for every tile passed. A single press swaps at once.
        /// </summary>
        public static readonly TimeSpan ShelfSettle = TimeSpan.FromMilliseconds(150);

        /// <summary>The holds: how long something stays on screen before it leaves by itself.</summary>
        public static readonly IReadOnlyList<(string Name, TimeSpan Hold, string Use)> Holds =
        [
            ("ToastHold", ToastHold, "Toast on screen"),
            ("HintsHold", HintsHold, "Button hints without a press"),
            ("TipHold", TipHold, "One-time hints on a tab's first visit"),
            ("LogoHold", LogoHold, "A title's logo before its name in words"),
            ("PlayerOverlayHold", PlayerOverlayHold, "Player overlay without a press"),
            ("PlayerSeekHold", PlayerSeekHold, "Progress bar after a seek"),
            ("PlayerPanelHold", PlayerPanelHold, "Player panel without a press"),
        ];

        /// <summary>Opening surfaces grow from this scale as they fade in; closing ones shrink back to it.</summary>
        public const double OpenScaleFrom = 0.94;

        // The spring: a damped oscillation normalised to end exactly at 1. With these constants it
        // overshoots by about 3 percent and settles: quick, alive, never cartoon-bouncy.
        private const double SpringDamping = 6.0, SpringFrequency = 4.5;
        private static readonly double SpringEnd = 1 - Math.Exp(-SpringDamping) * Math.Cos(SpringFrequency);

        /// <summary>The curve's value at time t (0 to 1). The shell's easings call this, so XAML and tests agree.</summary>
        public static double Evaluate(Easing easing, double t)
        {
            t = Math.Clamp(t, 0, 1);
            return easing switch
            {
                Easing.Linear => t,
                Easing.EaseIn => t * t * t,
                Easing.EaseOut => 1 - Math.Pow(1 - t, 3),
                Easing.EaseInOut => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,
                Easing.Spring => (1 - Math.Exp(-SpringDamping * t) * Math.Cos(SpringFrequency * t)) / SpringEnd,
                _ => t,
            };
        }
    }

    /// <summary>
    /// The accessibility settings' values (Couch.Core.Design.AccessibilityLook applies them):
    /// text size, reduced motion and high contrast.
    /// </summary>
    public static class Accessibility
    {
        /// <summary>Every type step's size and line height at Large and Larger (Standard is 1).</summary>
        public const double LargeScale = 1.15, LargerScale = 1.3;

        /// <summary>
        /// Reduced motion: every change that moved is a short cross-fade instead (no spring, no
        /// slide, no growth, no tilt), and scrolls land at once.
        /// </summary>
        public static readonly MotionToken ReducedFade = new("ReducedFade", 120, Easing.EaseOut, "Reduced motion: every change is a short cross-fade");

        /// <summary>Reduced motion: the busy spinner (and the loading screen's) turns this slowly.</summary>
        public const double ReducedSpinnerDegreesPerSecond = 60;

        /// <summary>High contrast: the focused control also carries an outline this wide, in the accent, as well as its fill.</summary>
        public const double FocusOutlineWidth = 4;

        /// <summary>High contrast: the least BgBase behind any words over art (captions, the shelf's column, the player, the ambient backdrop).</summary>
        public const double HighContrastScrim = 0.9;

        /// <summary>High contrast: WCAG AAA for body text.</summary>
        public const double ContrastAAA = 7.0;

        public static readonly DesignColor HighContrastEdge = DesignColor.Parse("#80FFFFFF");
        public static readonly DesignColor HighContrastDisabled = DesignColor.Parse("#99FFFFFF");
        public static readonly DesignColor HighContrastOnFocus = DesignColor.Parse("#000000");
        public static readonly DesignColor HighContrastDialogScrim = DesignColor.Parse("#E6000000");
    }

    /// <summary>
    /// The desk scale: the same tokens for the one window used at the desk with a mouse and a
    /// keyboard (the tray's Settings window, Couch.Shell/Desk). The TV is read from a sofa three
    /// metres away; the desk from half a metre, so every type step, space and radius is the TV's
    /// times <see cref="Scale"/> (Body 29 becomes 14.5, Space.L 24 becomes 12). Colours, the
    /// typeface, weights and tracking are the TV's as they are. Lengths are in Avalonia's
    /// device-independent pixels, so Windows' own display scaling still applies on top.
    /// </summary>
    public static class Desk
    {
        /// <summary>One desk pixel per two TV design pixels.</summary>
        public const double Scale = 0.5;

        /// <summary>A TV length at the desk.</summary>
        public static double Of(double tv) => tv * Scale;

        /// <summary>The TV type step at the desk: size and line height scaled, everything else the same.</summary>
        public static TypeStep Step(TypeStep tv) => tv with { Size = Of(tv.Size), LineHeight = Of(tv.LineHeight) };

        /// <summary>The type scale at the desk (Caption ... Display).</summary>
        public static readonly IReadOnlyList<TypeStep> Type = [.. DesignTokens.Type.All.Select(Step)];

        /// <summary>The spacing scale at the desk.</summary>
        public static readonly IReadOnlyList<NamedLength> Space = [.. DesignTokens.Space.All.Select(s => s with { Value = Of(s.Value) })];

        /// <summary>The corner radii at the desk (Pill stays a pill).</summary>
        public static readonly IReadOnlyList<NamedLength> Radius =
            [.. DesignTokens.Radius.All.Select(r => r with { Value = r.Value >= DesignTokens.Radius.Pill ? r.Value : Of(r.Value) })];

        /// <summary>The spacing scale at the desk, by name, for code (the same values as <see cref="Space"/>).</summary>
        public static class Gap
        {
            public const double Xxs = DesignTokens.Space.Xxs * Scale, Xs = DesignTokens.Space.Xs * Scale, S = DesignTokens.Space.S * Scale,
                M = DesignTokens.Space.M * Scale, L = DesignTokens.Space.L * Scale, Xl = DesignTokens.Space.Xl * Scale,
                Xxl = DesignTokens.Space.Xxl * Scale, Xxxl = DesignTokens.Space.Xxxl * Scale, Huge = DesignTokens.Space.Huge * Scale;
        }

        /// <summary>The corner radii at the desk, by name, for code.</summary>
        public static class Corner
        {
            public const double Cover = DesignTokens.Radius.Cover * Scale, Card = DesignTokens.Radius.Card * Scale;
        }

        /// <summary>The hairline between rows, and the selected section's bar (the rating badge's stroke at the desk scale, and its double).</summary>
        public const double RuleWidth = Size.RatingBadgeStroke * Scale, BarWidth = Size.RatingBadgeStroke;

        /// <summary>The settings window's first size: the 1080 reference screen at the desk scale, plus a third.</summary>
        public const double WindowWidth = ReferenceWidth * Scale * 4 / 3, WindowHeight = ReferenceHeight * Scale * 4 / 3;

        /// <summary>Smaller than this and the rows stop making sense.</summary>
        public const double WindowMinWidth = ReferenceWidth * Scale, WindowMinHeight = ReferenceHeight * Scale;

        /// <summary>The column of groups on the left (the TV's side column at the desk scale).</summary>
        public const double SideColumnWidth = Size.SideColumnWidth * Scale;

        /// <summary>A setting's editor on the right of its row: text boxes, lists and dropdowns are this wide.</summary>
        public const double EditorWidth = Size.RowValueMaxWidth * Scale * 4 / 3;

        /// <summary>A list editor shows this many items before it scrolls.</summary>
        public const double ListHeight = Size.RowHeight * Scale * 4;

        /// <summary>The longest line of help or an About paragraph, for reading comfort.</summary>
        public const double TextWidth = Size.TopShelfTextWidth * Scale * 4 / 3;
    }
}
