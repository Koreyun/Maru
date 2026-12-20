using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Couch.Core.Design;

/// <summary>A rectangle in design pixels (or, scaled, in the pixels of a blurred bitmap).</summary>
public readonly record struct DesignRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public DesignRect Scale(double s) => new(X * s, Y * s, Width * s, Height * s);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X:0.##},{Y:0.##},{Width:0.##},{Height:0.##}");
}

/// <summary>
/// How frosted art is made (the shell's BlurCache follows this): the art is laid out on a
/// page-sized canvas exactly as the page shows it (UniformToFill into its frame, such as the
/// top shelf), the rest of the canvas continues the art's edges, and the whole is blurred and
/// darkened at Material.FrostScale of the design size. A glass panel anywhere on the page then
/// shows the blur of what is behind it, lined up.
/// </summary>
public static class BlurPlan
{
    /// <summary>Bump when the way blurred art is made changes, so old cached files are not used.</summary>
    public const int Version = 1;

    /// <summary>The blurred bitmap's size in pixels for a canvas in design pixels.</summary>
    public static (int Width, int Height) OutputSize(double canvasWidth, double canvasHeight) =>
        ((int)Math.Ceiling(canvasWidth * DesignTokens.Material.FrostScale), (int)Math.Ceiling(canvasHeight * DesignTokens.Material.FrostScale));

    /// <summary>The blur's sigma in the blurred bitmap's pixels.</summary>
    public static double Sigma => DesignTokens.Material.FrostBlur * DesignTokens.Material.FrostScale;

    /// <summary>Where art of this pixel size lands when it fills the frame (Stretch.UniformToFill: covers it, centred, aspect kept).</summary>
    public static DesignRect UniformToFill(double sourceWidth, double sourceHeight, DesignRect frame)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) return frame;
        double scale = Math.Max(frame.Width / sourceWidth, frame.Height / sourceHeight);
        double w = sourceWidth * scale, h = sourceHeight * scale;
        return new DesignRect(frame.X + (frame.Width - w) / 2, frame.Y + (frame.Height - h) / 2, w, h);
    }

    /// <summary>
    /// The cache key: the art (its path, size and time for a file; any stable id otherwise),
    /// the canvas, the frame and every material value, so a change to any of them makes a new file.
    /// </summary>
    public static string Key(string sourceId, long length, long modifiedTicks, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        string text = string.Create(CultureInfo.InvariantCulture,
            $"v{Version}|{sourceId.ToLowerInvariant()}|{length}|{modifiedTicks}|{canvasWidth:0.##}x{canvasHeight:0.##}|{frame}|" +
            $"{DesignTokens.Material.FrostBlur}|{DesignTokens.Material.FrostScale}|{DesignTokens.Material.FrostBrightness}|{DesignTokens.Material.FrostSaturation}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();
    }

    /// <summary>
    /// The colour matrix that strengthens colour by Material.FrostSaturation (Rec. 709 weights,
    /// so grey stays grey), as a 4 x 5 row-major matrix on 0-1 values (Skia's layout).
    /// </summary>
    public static float[] SaturationMatrix()
    {
        double s = DesignTokens.Material.FrostSaturation;
        double r = 0.2126 * (1 - s), g = 0.7152 * (1 - s), b = 0.0722 * (1 - s);
        return
        [
            (float)(r + s), (float)g, (float)b, 0, 0,
            (float)r, (float)(g + s), (float)b, 0, 0,
            (float)r, (float)g, (float)(b + s), 0, 0,
            0, 0, 0, 1, 0,
        ];
    }

    /// <summary>The matrix that darkens to Material.FrostBrightness (applied after saturation and clamping).</summary>
    public static float[] BrightnessMatrix()
    {
        float k = (float)DesignTokens.Material.FrostBrightness;
        return
        [
            k, 0, 0, 0, 0,
            0, k, 0, 0, 0,
            0, 0, k, 0, 0,
            0, 0, 0, 1, 0,
        ];
    }
}
