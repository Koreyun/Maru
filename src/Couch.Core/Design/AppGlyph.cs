namespace Couch.Core.Design;

/// <summary>
/// Maru's own mark: an open hall, drawn as simply as it can be. A hanok's roof, its eaves
/// curving up at both ends, over the long boards of the wooden floor (the maru), with open
/// space between: shelter and a floor to gather on, nothing else. Deliberately no posts or
/// crossbars, so it never reads as a gate. White on a wood-coloured tile
/// (MaruLook.Wood) with the radius of a small tile, on the 32 grid the icons use. The tray icon
/// and the program icon (maru.ico) are drawn from it, and the shell has the same shape as
/// IconMaru (Design/Icons.axaml). Our own shape; nothing of anyone else's.
/// </summary>
public static class AppGlyph
{
    /// <summary>The hall as polygons on a 32 x 32 grid: roof, far board, near board.</summary>
    public static IReadOnlyList<IReadOnlyList<(float X, float Y)>> Shapes { get; } =
    [
        // The roof: a short ridge, slopes that sag a little (a hanok roof's curve) and wide eaves
        // whose tips lift; its underside curves gently. No posts: it shelters, it does not frame.
        [(11f, 6.6f), (21f, 6.6f), (25.2f, 10f), (28.2f, 11f), (30.4f, 9.4f),
         (29.4f, 12f), (25.6f, 13.7f), (16f, 14.5f), (6.4f, 13.7f), (2.6f, 12f), (1.6f, 9.4f), (3.8f, 11f), (6.8f, 10f)],
        // Open space, then the floor: a far board, thin and short, and the near one, long and deep.
        [(8f, 19.4f), (24f, 19.4f), (24f, 20.9f), (8f, 20.9f)],
        [(4.5f, 22.6f), (27.5f, 22.6f), (27.5f, 26.4f), (4.5f, 26.4f)],
    ];

    /// <summary>
    /// The same shapes as path data, for Avalonia's StreamGeometry (IconMaru). F1 (non-zero
    /// fill), like every icon.
    /// </summary>
    public static string PathData { get; } = "F1 " + string.Join(' ', Shapes.Select(s =>
        "M" + string.Join(" L", s.Select(p => $"{Num(p.X)},{Num(p.Y)}")) + " Z"));

    /// <summary>The tile behind the mark: the wood of the floor (the Maru accent), whatever accent the screens use.</summary>
    public static DesignColor Tile => MaruLook.Wood;

    /// <summary>The mark itself.</summary>
    public static DesignColor Mark => DesignTokens.Colors.TextOnAccent;

    /// <summary>Corner radius of the tile as a share of its side (rounded like a small tile).</summary>
    public const float TileCornerShare = 0.22f;

    /// <summary>The mark's size as a share of the tile, so it sits with an even margin.</summary>
    public const float MarkShare = 0.80f;

    private static string Num(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
