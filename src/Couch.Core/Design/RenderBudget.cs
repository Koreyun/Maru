namespace Couch.Core.Design;

/// <summary>
/// The shell renderer's picture memory on the graphics card (setting ShellGpuPictureMemoryMb):
/// Skia's GPU resource cache. Avalonia's own default is 28 MB, less than one 4K picture.
/// </summary>
public static class RenderBudget
{
    /// <summary>Avalonia's default (SkiaOptions.MaxGpuResourceSizeBytes): twelve 1024 x 600 screens.</summary>
    public const long AvaloniaDefaultBytes = 1024L * 600 * 4 * 12;

    /// <summary>One 3840 x 2160 picture, the size of the shelf's art on the TV.</summary>
    public const long FourKPictureBytes = 3840L * 2160 * 4;

    /// <summary>The cache size for the setting: null (Avalonia's default) when it is 0 or less, else that many MB.</summary>
    public static long? BytesFor(int megabytes) => megabytes <= 0 ? null : megabytes * 1024L * 1024L;
}
