namespace Couch.Core.QuickMenu;

/// <summary>
/// An HDR screen's picture as an ordinary one that looks the same behind the quick menu. Windows gives the
/// screen as light (1.0 = 80 nits, 16-bit floats) and shows an ordinary window at the screen's own "SDR
/// brightness", so the light is divided by that. Up to the knee the brightness is the game's own; what is
/// brighter is pressed together under white, where a plain copy cut it off and the picture looked overexposed.
/// </summary>
public static class HdrPicture
{
    /// <summary>The share of white kept exactly.</summary>
    public const double Knee = 0.8;

    /// <summary>One channel: light (1.0 = 80 nits) on a screen whose ordinary white is <paramref name="white"/> times 80 nits, as an sRGB byte.</summary>
    public static byte ToSdr(double light, double white)
    {
        double v = light / Math.Max(white, 0.1);
        if (!(v > 0)) return 0; // black, a colour outside sRGB, not a number
        if (v > Knee) v = Knee + (1 - Knee) * (1 - Math.Exp(-(v - Knee) / (1 - Knee)));
        double s = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp(Math.Round(s * 255), 0, 255);
    }

    /// <summary>The answer for every 16-bit float there is, so a 4K picture is only looked up.</summary>
    public static byte[] Table(double white)
    {
        var table = new byte[65536];
        for (int i = 0; i < table.Length; i++) table[i] = ToSdr((double)BitConverter.UInt16BitsToHalf((ushort)i), white);
        return table;
    }

    /// <summary>One row: red, green, blue, alpha as 16-bit floats in; blue, green, red, unused as bytes out.</summary>
    public static void Row(ReadOnlySpan<ushort> from, Span<byte> to, byte[] table)
    {
        for (int i = 0; i + 3 < from.Length; i += 4)
        {
            to[i] = table[from[i + 2]];
            to[i + 1] = table[from[i + 1]];
            to[i + 2] = table[from[i]];
            to[i + 3] = 255;
        }
    }
}
