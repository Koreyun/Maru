namespace Couch.Core.Design;

/// <summary>
/// Whether a game's logo art reads on Maru's dark shelf. Store logos are made for their own
/// backgrounds; a dark one (Assetto Corsa's black lettering) vanishes into the shelf's scrim,
/// so the shelf shows the name as text instead. Judged on the logo's visible pixels: their
/// average luminance must reach <see cref="MinLuminance"/>.
/// </summary>
public static class LogoContrast
{
    /// <summary>The average luminance (0 to 1) a logo's visible pixels need to read on the near-black shelf.</summary>
    public const double MinLuminance = 0.45;

    /// <summary>Pixels more transparent than this do not count (anti-aliased edges, shadows).</summary>
    public const byte MinAlpha = 128;

    /// <summary>The average relative luminance of the visible pixels of a BGRA (premultiplied or straight) image; null if none is visible.</summary>
    public static double? MeanLuminance(ReadOnlySpan<byte> bgra)
    {
        double sum = 0;
        long count = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a < MinAlpha) continue;
            // Undo premultiplication when there is any (straight alpha leaves colours at most alpha anyway).
            double scale = 255.0 / a;
            double b = Math.Min(1, bgra[i] * scale / 255), g = Math.Min(1, bgra[i + 1] * scale / 255), r = Math.Min(1, bgra[i + 2] * scale / 255);
            sum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
            count++;
        }
        return count == 0 ? null : sum / count;
    }

    public static bool Readable(ReadOnlySpan<byte> bgra) => MeanLuminance(bgra) is { } l && l >= MinLuminance;

    /// <summary>Pixels at least this opaque are the logo's own (a soft glow's faint edge is kept inside the box).</summary>
    public const byte TrimAlpha = 8;

    /// <summary>A transparent margin narrower than this share of the picture is left alone (nothing worth moving).</summary>
    public const double MinTrimShare = 0.02;

    /// <summary>
    /// The box of a logo's visible pixels (alpha at least <see cref="TrimAlpha"/>) in a BGRA
    /// image, or null when there is nothing to trim: no visible pixel, or margins all under
    /// <see cref="MinTrimShare"/>. Store logos often carry wide transparent margins, so a logo
    /// laid at the safe margin started visibly right of (and above) the text column under it;
    /// the shelf shows the logo cropped to this box, its ink on the margin like the words.
    /// </summary>
    public static (int X, int Y, int Width, int Height)? OpaqueBounds(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return null;
        int left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            var row = bgra.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                if (row[x * 4 + 3] < TrimAlpha) continue;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                bottom = y;
            }
        }
        if (right < 0) return null;
        int w = right - left + 1, h = bottom - top + 1;
        bool worth = left >= width * MinTrimShare || width - 1 - right >= width * MinTrimShare
            || top >= height * MinTrimShare || height - 1 - bottom >= height * MinTrimShare;
        return worth ? (left, top, w, h) : null;
    }
}
