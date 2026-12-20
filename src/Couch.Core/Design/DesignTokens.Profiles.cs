namespace Couch.Core.Design;

/// <summary>One of the pictures a profile can have: a colour from Maru's own palette and one of its icons.</summary>
public sealed record ProfileAvatar(string Key, string Name, DesignColor Color, string Icon);

// Profiles and a title's own picture and sound: the
// sizes of "Who's watching?", the PIN pad and the profile's badge on Home, and the avatars.
// docs/DESIGN-SYSTEM.md, "Profiles", explains each; the gallery's "Profiles" page shows them.
public static partial class DesignTokens
{
    public static class Profiles
    {
        /// <summary>An avatar on "Who's watching?": a circle this wide (the focus lifts it like a tile).</summary>
        public const double AvatarSize = 200;

        /// <summary>The icon inside an avatar.</summary>
        public const double AvatarGlyph = 96;

        /// <summary>Between two avatars (wider than a row's TileGap: there are only a few, centred).</summary>
        public const double AvatarGap = Space.Xxxl;

        /// <summary>The profile's badge at the top right of Home (a Kids profile is always shown there).</summary>
        public const double BadgeSize = 56;

        /// <summary>The PIN's four dots: their size and the space between them.</summary>
        public const double PinDot = 28, PinDotGap = Space.Xl;

        /// <summary>A key of the PIN pad: the on-screen keyboard's key, a little wider.</summary>
        public const double PinKeyWidth = 120;

        /// <summary>The pictures, in the order the desk window offers them. The first is Everyone's. Each keeps its white icon at 3:1 or more.</summary>
        public static readonly IReadOnlyList<ProfileAvatar> Avatars =
        [
            new("wood", "Wood", Accents.Maru.Color, "IconMaru"),
            new("blue", "Blue", Accents.Blue.Color, "IconStar"),
            new("violet", "Violet", DesignColor.Parse("#9B87F5"), "IconMoon"),
            new("teal", "Teal", Accents.Teal.Color, "IconController"),
            new("rose", "Rose", Accents.Rose.Color, "IconFilm"),
            new("green", "Green", DesignColor.Parse("#2F8F4E"), "IconDice"),
            new("amber", "Amber", DesignColor.Parse("#A86A12"), "IconPerson"),
        ];

        /// <summary>The avatar for a key, the first when the key is not one of them.</summary>
        public static ProfileAvatar Avatar(string? key) =>
            Avatars.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase)) ?? Avatars[0];
    }
}
