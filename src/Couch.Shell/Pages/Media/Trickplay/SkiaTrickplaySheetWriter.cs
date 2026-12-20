using System.Collections.Generic;
using System.IO;
using Couch.Media.Trickplay;
using SkiaSharp;

namespace Couch.Shell.Pages.Media.Trickplay;

/// <summary>Puts a film's loose thumbnails into one JPEG sprite sheet with SkiaSharp (Avalonia's own drawing library).</summary>
public sealed class SkiaTrickplaySheetWriter : ITrickplaySheetWriter
{
    public void Write(IReadOnlyList<string?> tiles, int columns, int tileWidth, int tileHeight, int sheetWidth, int sheetHeight, string path, int jpegQuality)
    {
        var info = new SKImageInfo(sheetWidth, sheetHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(info) ?? throw new IOException($"no {sheetWidth} x {sheetHeight} drawing surface for {path}");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        for (int i = 0; i < tiles.Count; i++)
        {
            if (tiles[i] is not { } file || !File.Exists(file)) continue;
            using var bitmap = SKBitmap.Decode(file);
            if (bitmap is null) continue;
            using var image = SKImage.FromBitmap(bitmap);
            var to = SKRect.Create(i % columns * tileWidth, i / columns * tileHeight, tileWidth, tileHeight);
            canvas.DrawImage(image, to, sampling);
        }
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, jpegQuality) ?? throw new IOException($"the sheet {path} could not be encoded");
        string tmp = path + ".tmp";
        using (var file = File.Create(tmp)) data.SaveTo(file);
        File.Move(tmp, path, overwrite: true);
    }
}
