using System.Globalization;

namespace Couch.Core.Design;

/// <summary>
/// One colour of the design system, as plain sRGB bytes so it can be used by the Avalonia shell,
/// the WinForms loading screen and tests alike. Also knows WCAG relative luminance and contrast.
/// </summary>
public readonly record struct DesignColor(byte A, byte R, byte G, byte B)
{
    public static DesignColor Rgb(byte r, byte g, byte b) => new(255, r, g, b);

    /// <summary>Parses "#RRGGBB" or "#AARRGGBB".</summary>
    public static DesignColor Parse(string hex)
    {
        var s = hex.TrimStart('#');
        uint v = uint.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return s.Length switch
        {
            6 => new DesignColor(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v),
            8 => new DesignColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v),
            _ => throw new FormatException("Expected #RRGGBB or #AARRGGBB: " + hex),
        };
    }

    /// <summary>The colour with a different opacity (0 to 1).</summary>
    public DesignColor WithOpacity(double opacity) =>
        this with { A = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255) };

    /// <summary>"#RRGGBB" when opaque, otherwise "#AARRGGBB".</summary>
    public string Hex => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    public uint Argb => ((uint)A << 24) | ((uint)R << 16) | ((uint)G << 8) | B;

    /// <summary>WCAG 2.x relative luminance of the opaque colour.</summary>
    public double RelativeLuminance
    {
        get
        {
            static double Lin(byte c)
            {
                double s = c / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(R) + 0.7152 * Lin(G) + 0.0722 * Lin(B);
        }
    }

    /// <summary>This colour painted over an opaque background.</summary>
    public DesignColor Over(DesignColor background)
    {
        double a = A / 255.0;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a));
        return Rgb(Mix(R, background.R), Mix(G, background.G), Mix(B, background.B));
    }

    /// <summary>WCAG contrast ratio (1 to 21) of this colour as text on the given background.</summary>
    public double ContrastOn(DesignColor background)
    {
        double l1 = Over(background).RelativeLuminance, l2 = background.RelativeLuminance;
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    public override string ToString() => Hex;
}
