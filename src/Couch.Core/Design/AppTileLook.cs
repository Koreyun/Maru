namespace Couch.Core.Design;

/// <summary>
/// The web app tile: the same 16:9 wide tile as a
/// game's, with the site's own icon (or its first letter) in the middle on the site's colour.
/// The colour is a wash, never the site's logo: it runs from <see cref="TintTop"/> of the colour
/// over the theme's control layer at the top-left to <see cref="TintFoot"/> over the raised
/// layer at the bottom-right, and is darkened further if white text (the tile's caption, the
/// monogram) would read under WCAG AA on it (<see cref="Stops"/>). No tint: the action tile's
/// accent-free placeholder gradient.
/// </summary>
public static class AppTileLook
{
    /// <summary>How much of the site's colour lies over BgControl at the tile's top-left.</summary>
    public const double TintTop = 0.6;

    /// <summary>How much of it lies over BgRaised at the bottom-right.</summary>
    public const double TintFoot = 0.25;

    /// <summary>The icon's size in the tile's middle (design px): a touch icon is 180 px, so it is never blown up at 4K (2x).</summary>
    public const double IconSize = 96;

    /// <summary>The icon's rounded plate (a site's icon is often a square with a white or clear ground).</summary>
    public const double IconPlate = 128;

    /// <summary>The plate is white at this opacity over the tint: a dark icon on a clear ground still shows, and it is never a white fill.</summary>
    public const double PlateOpacity = 0.14;

    /// <summary>
    /// The letter when there is no icon, bold: a mark like the icon it stands for, so one size at
    /// every text size (the Text size setting grows the caption under it, never the letter into it).
    /// </summary>
    public const double MonogramSize = 88, MonogramLineHeight = 96;

    /// <summary>The smallest contrast white text must have on every part of the tile (WCAG AA).</summary>
    public const double MinTextContrast = 4.5;

    /// <summary>
    /// The gradient's two colours for this site colour in this theme: (top-left, bottom-right).
    /// The tint is lowered step by step until white text reads at <see cref="MinTextContrast"/>
    /// on both, so a yellow or white brand never makes the caption unreadable.
    /// </summary>
    public static (DesignColor Top, DesignColor Foot) Stops(string? tint, DesignTokens.ThemePalette palette)
    {
        if (!TryParse(tint, out var colour)) return (palette.BgControl, palette.BgRaised);
        double top = TintTop, foot = TintFoot;
        var white = DesignTokens.Colors.TextPrimary;
        for (int i = 0; i < 20; i++)
        {
            var a = Mix(palette.BgControl, colour, top);
            var b = Mix(palette.BgRaised, colour, foot);
            if (white.ContrastOn(a) >= MinTextContrast && white.ContrastOn(b) >= MinTextContrast) return (a, b);
            top *= 0.85;
            foot *= 0.85;
        }
        return (palette.BgControl, palette.BgRaised);
    }

    /// <summary><paramref name="amount"/> (0 to 1) of <paramref name="over"/> laid on <paramref name="under"/>.</summary>
    public static DesignColor Mix(DesignColor under, DesignColor over, double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        byte M(byte u, byte o) => (byte)Math.Round(u + (o - u) * t);
        return DesignColor.Rgb(M(under.R, over.R), M(under.G, over.G), M(under.B, over.B));
    }

    public static bool TryParse(string? hex, out DesignColor colour)
    {
        colour = default;
        if (hex is not { Length: 7 } || hex[0] != '#' || !hex.Skip(1).All(Uri.IsHexDigit)) return false;
        colour = DesignColor.Parse(hex);
        return true;
    }
}
