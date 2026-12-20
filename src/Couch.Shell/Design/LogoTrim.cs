using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Couch.Shell.Design;

/// <summary>
/// Logos shown by their ink, not their file's margins (Core LogoContrast.OpaqueBounds): the box
/// is found where the logo is judged anyway (off the interface thread, once per picture,
/// Pages/Games/ArtworkImages), and the shelf shows a crop of the same picture (no copy, no
/// decode). A logo never judged, or one with no margin worth trimming, shows as it is.
/// </summary>
public static class LogoTrim
{
    private static readonly ConditionalWeakTable<Bitmap, StrongBox<PixelRect>> Boxes = new();
    private static readonly ConditionalWeakTable<Bitmap, IImage> Crops = new();

    /// <summary>Records a picture's visible box (from any thread).</summary>
    public static void Record(Bitmap bitmap, PixelRect box) => Boxes.AddOrUpdate(bitmap, new StrongBox<PixelRect>(box));

    /// <summary>The logo to show: cropped to its visible box when one is known, else the picture itself.</summary>
    public static IImage? Of(IImage? logo)
    {
        if (logo is not Bitmap bitmap || !Boxes.TryGetValue(bitmap, out var box)) return logo;
        return Crops.GetValue(bitmap, b => new CroppedBitmap { Source = b, SourceRect = box.Value });
    }
}
