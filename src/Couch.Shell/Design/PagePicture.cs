using System.IO;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design;

/// <summary>
/// A picture that fills the page. Most are 1920 wide (a game's screenshots, its hero), half the
/// TV's: enlarging one while decoding cost 33 MB, and a texture of that size sent to the graphics
/// card in the frame it first showed. Such a picture is decoded at its own size instead, and the
/// graphics card enlarges it with the same kind of filter. Larger ones are still made smaller
/// while decoding, and tiles still get exactly the pixels they ask for.
/// </summary>
public static class PagePicture
{
    /// <summary>The page's width in the TV's pixels.</summary>
    public static int Pixels { get; } = (int)System.Math.Ceiling(T.ReferenceWidth * T.ScaleAt4K);

    /// <summary>Decodes to <paramref name="width"/> pixels; a page's picture is never enlarged here.</summary>
    public static Bitmap Decode(Stream stream, int width) =>
        Bitmap.DecodeToWidth(stream, WidthFor(stream, width), BitmapInterpolationMode.HighQuality);

    /// <summary>The width to decode to: the picture's own when it is a page's and smaller than the page, else the one asked for.</summary>
    public static int WidthFor(Stream stream, int width) =>
        width == Pixels && stream.CanSeek && SourceWidth(stream) is > 0 and var own ? System.Math.Min(own, width) : width;

    /// <summary>The filter for a control that shows one: smooth when the graphics card enlarges it.</summary>
    public static Image Smooth(Image image)
    {
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    /// <summary>The picture's own width, read from its header alone; 0 when it cannot be read.</summary>
    private static int SourceWidth(Stream stream)
    {
        long at = stream.Position;
        try
        {
            using var managed = new SKManagedStream(stream, disposeManagedStream: false);
            using var codec = SKCodec.Create(managed);
            return codec?.Info.Width ?? 0;
        }
        finally { stream.Position = at; }
    }
}
