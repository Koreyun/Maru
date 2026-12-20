namespace Couch.Core.Design;

public static partial class DesignTokens
{
    /// <summary>
    /// "Floor, lamplight": things stand on a floor line, and focus is a pool of warm
    /// light on that floor with the cover above it risen, outlined in paper. Every number the floor,
    /// its covers and the screens built on it use. Design pixels, from the approved mockups.
    /// </summary>
    public static class Floor
    {
        /// <summary>A 2:3 cover on a floor: its size at rest, and risen (the one with focus).</summary>
        public sealed record Stand(double Width, double Height, double FocusWidth)
        {
            /// <summary>How much the cover grows, from its bottom left corner.</summary>
            public double Rise => FocusWidth / Width;
            public double FocusHeight => Height * Rise;

            /// <summary>What the covers after the risen one step aside by.</summary>
            public double StepAside => FocusWidth - Width;
            public double Pitch => Width + Gap;
        }

        /// <summary>Home's one shelf: small covers under a full-screen picture, the chosen one half as large again.</summary>
        public static readonly Stand Home = new(150, 225, 232);

        /// <summary>The Games space's shelves: two fit on the screen (Size.TileShelfWidth in Watch is the same cover).</summary>
        public static readonly Stand Shelf = new(176, 264, 196);

        /// <summary>Music's shelves: square album covers, as large as the Games shelves' are wide, so they rise the same.</summary>
        public static readonly Stand Square = new(176, 176, 196);

        /// <summary>Between covers on a floor.</summary>
        public const double Gap = 26;

        /// <summary>The floor: a hairline in paper (Home), or 2 px of wood that fades out at both ends (Games, details, the quick menu).</summary>
        public const double LineOpacity = 0.22, LineHeight = 1;
        public const double WoodLineOpacity = 0.85, WoodLineHeight = 2;

        /// <summary>Where the wood line starts and ends, and how far it fades, as shares of the screen's width.</summary>
        public const double WoodLineInset = 0.02, WoodLineFade = 0.05;

        /// <summary>The focused cover's paper outline, as seen (the cover is drawn at rest size and scaled, so the control divides by Rise).</summary>
        public const double Outline = 2;

        /// <summary>
        /// The lamp: an ellipse this high, wider than the cover by LampReach, its light centred
        /// LampCentre down (on the floor line), gone by LampEnd of its radius. Centred in its box,
        /// so the light fades out before every edge: centred 0.35 down, the box's top cut the
        /// ellipse while it was still faintly lit (a straight edge over the floor, rc.54).
        /// </summary>
        public const double LampHeight = 156, LampReach = 120, LampCentre = 0.5, LampOpacity = 0.30, LampEnd = 1, GlowShoulder = 0.42;

        /// <summary>The lamp while focus is not on the shelf (Home's Play): still there, turned down.</summary>
        public const double LampAway = 0.5;

        /// <summary>The contact shadow: a soft dark ellipse where the cover meets the floor.</summary>
        public const double ContactHeight = 28, ContactOpacity = 0.65, ContactReach = 20;

        /// <summary>The elevation shadow of the risen cover, as seen.</summary>
        public const double ShadowOffsetY = 24, ShadowBlur = 50;

        /// <summary>The focused cover's name, this far under the floor: on Home its line is the button hints' line.</summary>
        public const double NameGap = 22, NameGapLow = 18;

        /// <summary>The sill: the short wood bar under a focused pill, card or the current tab, and its gap.</summary>
        public const double SillWidth = 24, SillHeight = 4, SillRadius = 2, SillGap = 12;

        /// <summary>Unfocused pills and cards: paper this thin over whatever is behind.</summary>
        public const double PillRest = 0.12, ChipRest = 0.10, CardRest = 0.07;

        // The top line: the tabs, and the pads and the time across from them.
        /// <summary>Between two tabs.</summary>
        public const double TabGap = 42;

        /// <summary>The time of day in the corner (a step over Caption, as drawn in the mockups).</summary>
        public const double ClockSize = 26;

        // Home.
        /// <summary>Home's floor, its shelf names' line, and where the hero block (logo, meta, buttons) starts.</summary>
        public const double HomeLineY = 948, HomeNamesY = 541, HomeHeroY = 138;
        public const double ShelfNameGap = 30;

        /// <summary>The game's logo on Home and on its own page: never larger than this.</summary>
        public const double HomeLogoWidth = 330, HomeLogoHeight = 184;
        public const double BannerLogoWidth = 460, BannerLogoHeight = 250;
        public const double HeroMetaGap = 22, HeroButtonsGap = 28;

        /// <summary>The top of the covers' band on Home: room over the risen cover for its shadow.</summary>
        public static double HomeDeckTop => HomeLineY - Home.FocusHeight - Space.L;

        /// <summary>
        /// The ink over Home's picture: from the left behind the words, from the foot behind the
        /// covers (shares of the screen, measured from that edge), and over the tabs at the top.
        /// </summary>
        /// <remarks>SideScrimAfter is the dim that stays over the whole picture (a little over the mockup's 0.08, so it meets SideScrimFar without a crease).</remarks>
        public const double SideScrimAfter = 0.16;

        /// <summary>The dim at the right edge: a white sky there is the brightest thing on the TV, so it is taken down to about 70 %.</summary>
        public const double SideScrimFar = 0.28;
        public const double SideScrim = 0.92, SideScrimMid = 0.30, SideScrimMidDim = 0.62, SideScrimEnd = 0.62;
        public const double FootScrimFull = 0.22, FootScrimMid = 0.40, FootScrimMidDim = 0.75, FootScrimEnd = 0.62;
        public const double TopScrim = 0.72, TopScrimHeight = 220;

        /// <summary>The ink over a game's banner, from its foot up.</summary>
        public const double BannerFootMid = 0.35, BannerFootMidDim = 0.7, BannerFootEnd = 0.85;

        // Games.
        /// <summary>The page's title, its chips and the first shelf's floor.</summary>
        public const double GamesTitleY = 138, GamesChipsY = 236, GamesChipHeight = 52, GamesChipGap = 12;

        /// <summary>A shelf's name over its risen covers, and from one floor to the next.</summary>
        public const double ShelfNameOver = 8, ShelfPitch = 394;

        /// <summary>The first shelf's floor: under the chips with room for its name and the risen cover.</summary>
        public const double GamesLineY = 644;

        // Game details.
        /// <summary>The banner's height, the hero block's top, the wood floor line and the facts under it.</summary>
        public const double BannerHeight = 720, BannerHeroY = 250, DetailsLineY = 746;
        public const double FactWidth = 300, FactsGap = 42, DescriptionWidth = 1300;

        // Music.
        /// <summary>The album that plays: its side, and the floor it stands on. The words beside it start at its top edge.</summary>
        public const double MusicArt = 408, MusicLineY = 596, MusicHeroY = MusicLineY - MusicArt;

        /// <summary>The seek bar's width, and the floor of the shelves under it: Home's own floor, so it stays put from tab to tab (one at a time, as there; its search's too).</summary>
        public const double MusicSeekWidth = 900, MusicShelfLineY = HomeLineY;

        // The quick menu's dock.
        public const double DockLineY = 788, DockCardY = 820, DockCardHeight = 176, DockGap = 14, DockGroupGap = 36;
        public const double DockCardWidth = 186, DockWideWidth = 330, DockFadeHeight = 470, DockTitleY = 688;
        /// <summary>The ink behind the dock: solid at the foot, still dark behind the name over a bright game, gone DockFadeRoom over it.</summary>
        public const double DockScrimDim = 0.92, DockScrimFull = 0.55, DockScrimName = 0.74, DockScrimNameAt = 0.82;
        public const double DockFadeRoom = DockFadeHeight - (ReferenceHeight - DockTitleY);

        /// <summary>The game's name is this far over the floor; the line of hints under the cards is centred here.</summary>
        public const double DockNameGap = 42, DockHintY = 1034;

        /// <summary>A card in the row over the floor (a sound device, a power action): as wide as fits, never wider.</summary>
        public const double DockRowWidth = 276;

        /// <summary>A card's name may take two lines ("Exit to / desktop").</summary>
        public const int DockTitleLines = 2;
    }
}
