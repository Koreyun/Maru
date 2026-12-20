using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Couch.Core.Design;
using SkiaSharp;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Design.Glass;

/// <summary>
/// Frosted art: the blurred, darkened version of a page's artwork that glass panels and the
/// ambient backdrop show (Core BlurPlan says how). Made off the interface thread with Skia's
/// blur, kept in memory and on disk under %LOCALAPPDATA%\Maru\cache\blur (keyed by the art and
/// the layout), so the same art is blurred once. Null when the art cannot be read: glass then
/// shows its translucent fill alone.
/// </summary>
public sealed class BlurCache
{
    /// <summary>How many blurred bitmaps stay in memory (each is small: a quarter of the design size).</summary>
    public const int MemoryEntries = 32;

    private readonly string? _directory;
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<Bitmap?>> _memory = new();
    private readonly LinkedList<string> _order = new();
    private readonly SemaphoreSlim _work = new(2);

    private readonly Func<Stream, Bitmap?> _decode;

    /// <param name="directory">Where blurred files are kept; null keeps them in memory only.</param>
    /// <param name="decode">Turns the PNG into a bitmap (tests, which have no Avalonia renderer, pass their own).</param>
    public BlurCache(string? directory, Func<Stream, Bitmap?>? decode = null)
    {
        _directory = directory;
        _decode = decode ?? (s => new Bitmap(s));
    }

    /// <summary>The shell's cache, in %LOCALAPPDATA%\Maru\cache\blur.</summary>
    public static BlurCache Shared { get; set; } = new(DefaultDirectory());

    public static string DefaultDirectory() =>
        Path.Combine(new Couch.Core.IO.AppPaths(Couch.Core.IO.DataRoot.Resolve(Environment.GetEnvironmentVariable,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))).DataDirectory, "cache", "blur");

    /// <summary>
    /// Keeps the frosted backdrops on disk within <paramref name="budgetBytes"/> (setting
    /// BlurCacheMb), the ones used longest ago first (Core FolderBudget). Run on a worker once a
    /// start, after the first frame; logged when it removed anything.
    /// </summary>
    public void TrimDisk(long budgetBytes, Serilog.ILogger log)
    {
        if (_directory is null) return;
        var removed = Couch.Core.IO.FolderBudget.Trim(_directory, budgetBytes);
        if (removed.Count > 0)
            Couch.Core.Logging.LogExtensions.Line(log, $"blur: removed {removed.Count} frosted backdrops used longest ago, to keep within {budgetBytes / 1048576} MB (setting BlurCacheMb)");
    }

    /// <summary>Files written and memory hits, for the log and tests.</summary>
    public int Made { get; private set; }
    public int FromDisk { get; private set; }

    /// <summary>
    /// The frosted version of the art file laid out in <paramref name="frame"/> on a canvas
    /// (design pixels; normally the 1920 x 1080 page).
    /// </summary>
    public Task<Bitmap?> FromFile(string path, double canvasWidth, double canvasHeight, DesignRect frame) =>
        FromFileIfThere(path, canvasWidth, canvasHeight, frame) ?? Task.FromResult<Bitmap?>(null);

    /// <summary>
    /// <see cref="FromFile"/>, or null when the file is not there (or cannot be read), so a caller
    /// with the art in memory can fall back to it without asking the disk about the file first:
    /// the top shelf asked twice on every change of art.
    /// </summary>
    public Task<Bitmap?>? FromFileIfThere(string path, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        long length = 0, ticks = 0;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            length = info.Length;
            ticks = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception)
        {
            return null;
        }
        string key = BlurPlan.Key(path, length, ticks, canvasWidth, canvasHeight, frame);
        return Get(key, () => DecodeFile(path, frame), canvasWidth, canvasHeight, frame);
    }

    /// <summary>
    /// The same for art already in memory (a film's TMDB art, the gallery's painted art), under a
    /// stable id. Nothing but the key is worked out on the caller's thread: the art is copied
    /// (at the size the blur needs) on a worker, and only when it is neither in memory nor on
    /// disk. It used to be encoded to a full-size PNG on the interface thread on every call,
    /// cached or not, which cost a 4K film backdrop a few hundred milliseconds per focus move.
    /// </summary>
    public Task<Bitmap?> FromBitmap(string id, Bitmap art, double canvasWidth, double canvasHeight, DesignRect frame) =>
        FromSource(id, art.PixelSize.Width, art.PixelSize.Height, () => Copy(art, frame), canvasWidth, canvasHeight, frame);

    /// <summary>
    /// The frosted version of art that <paramref name="copy"/> hands over as Skia pixels (on a
    /// worker thread, at most once per key and only when not cached), keyed by an id and the art's size.
    /// </summary>
    public Task<Bitmap?> FromSource(string id, int pixelWidth, int pixelHeight, Func<SKBitmap?> copy, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        string key = BlurPlan.Key(id, pixelWidth, pixelHeight, canvasWidth, canvasHeight, frame);
        return Get(key, () => { Interlocked.Increment(ref _copies); return copy(); }, canvasWidth, canvasHeight, frame);
    }

    /// <summary>The file the frosted version of this art file is kept in (it exists once <see cref="FromFile"/> has finished), or null.</summary>
    public string? FileFor(string path, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        if (_directory is null) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            string file = Path.Combine(_directory, BlurPlan.Key(path, info.Length, info.LastWriteTimeUtc.Ticks, canvasWidth, canvasHeight, frame) + ".png");
            return File.Exists(file) ? file : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private int _copies;

    /// <summary>How many times in-memory art was copied for blurring (tests: once per art, never on a cache hit).</summary>
    public int Copies => Volatile.Read(ref _copies);

    /// <summary>The art at about the size the blur needs, as Skia pixels (a PNG round trip, small, off the interface thread).</summary>
    private static SKBitmap? Copy(Bitmap art, DesignRect frame)
    {
        double needed = Math.Max(frame.Width, frame.Height) * T.Material.FrostScale * 2;
        double scale = Math.Min(1, needed / Math.Max(1, Math.Max(art.PixelSize.Width, art.PixelSize.Height)));
        var size = new Avalonia.PixelSize(Math.Max(1, (int)Math.Round(art.PixelSize.Width * scale)), Math.Max(1, (int)Math.Round(art.PixelSize.Height * scale)));
        using var small = scale < 1 ? art.CreateScaledBitmap(size, BitmapInterpolationMode.MediumQuality) : null;
        using var ms = new MemoryStream();
        (small ?? art).Save(ms, new PngBitmapEncoderOptions());
        return SKBitmap.Decode(ms.ToArray());
    }

    private Task<Bitmap?> Get(string key, Func<SKBitmap?> load, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        lock (_gate)
        {
            if (_memory.TryGetValue(key, out var hit))
            {
                _order.Remove(key);
                _order.AddLast(key);
                return hit;
            }
            var task = Task.Run(() => Make(key, load, canvasWidth, canvasHeight, frame));
            _memory[key] = task;
            _order.AddLast(key);
            while (_order.Count > MemoryEntries)
            {
                _memory.Remove(_order.First!.Value);
                _order.RemoveFirst();
            }
            return task;
        }
    }

    private async Task<Bitmap?> Make(string key, Func<SKBitmap?> load, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        string? file = _directory is null ? null : Path.Combine(_directory, key + ".png");
        try
        {
            if (file is not null && File.Exists(file))
            {
                using var stream = File.OpenRead(file);
                FromDisk++;
                Couch.Core.IO.FolderBudget.Touch(file); // used now: the last a trim removes
                return _decode(stream);
            }
        }
        catch (Exception)
        {
            // A damaged cache file: make it again below.
        }

        await _work.WaitAsync().ConfigureAwait(false);
        try
        {
            using var art = load();
            if (art is null) return null;
            using var frosted = FrostRenderer.Render(art, canvasWidth, canvasHeight, frame);
            using var data = frosted.Encode(SKEncodedImageFormat.Png, 100);
            byte[] bytes = data.ToArray();
            if (file is not null)
            {
                try
                {
                    Directory.CreateDirectory(_directory!);
                    string temp = file + ".tmp";
                    await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
                    File.Move(temp, file, overwrite: true);
                }
                catch (Exception)
                {
                    // Read-only or full disk: the memory copy is enough.
                }
            }
            Made++;
            using var ms = new MemoryStream(bytes);
            return _decode(ms);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            _work.Release();
        }
    }

    /// <summary>Decodes a file at about the size the blur needs (JPEG and WebP decode smaller directly).</summary>
    private static SKBitmap? DecodeFile(string path, DesignRect frame)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null) return null;
        var full = codec.Info;
        // The art never needs more pixels than its frame has in the blurred bitmap, times two for quality.
        double needed = Math.Max(frame.Width, frame.Height) * T.Material.FrostScale * 2;
        float scale = (float)Math.Min(1, needed / Math.Max(1, Math.Max(full.Width, full.Height)));
        var size = codec.GetScaledDimensions(scale);
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput) return bitmap;
        bitmap.Dispose();
        return SKBitmap.Decode(codec, codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Premul));
    }
}

/// <summary>The Skia steps of BlurPlan: lay out, continue the edges, blur with colour kept, darken.</summary>
public static class FrostRenderer
{
    public static SKImage Render(SKBitmap art, double canvasWidth, double canvasHeight, DesignRect frame)
    {
        var (w, h) = BlurPlan.OutputSize(canvasWidth, canvasHeight);
        double s = T.Material.FrostScale;
        var placed = BlurPlan.UniformToFill(art.Width, art.Height, frame).Scale(s);
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        // 1. The art where the page shows it; outside its frame, its own edges stretched outwards.
        using var laid = SKSurface.Create(info);
        var c = laid.Canvas;
        c.Clear(SKColors.Black);
        using var image = SKImage.FromBitmap(art);
        var frameRect = frame.Scale(s);
        var clip = SKRect.Create((float)frameRect.X, (float)frameRect.Y, (float)frameRect.Width, (float)frameRect.Height);
        // Edge strips: what the frame shows of the art, its outermost row or column of pixels.
        var visible = Visible(art, placed, frameRect);
        float fl = clip.Left, ft = clip.Top, fr = clip.Right, fb = clip.Bottom;
        if (fb < h) c.DrawImage(image, SKRect.Create(visible.Left, visible.Bottom - 1, visible.Width, 1), SKRect.Create(fl, fb, fr - fl, h - fb), sampling);
        if (ft > 0) c.DrawImage(image, SKRect.Create(visible.Left, visible.Top, visible.Width, 1), SKRect.Create(fl, 0, fr - fl, ft), sampling);
        if (fl > 0) c.DrawImage(image, SKRect.Create(visible.Left, visible.Top, 1, visible.Height), SKRect.Create(0, ft, fl, fb - ft), sampling);
        if (fr < w) c.DrawImage(image, SKRect.Create(visible.Right - 1, visible.Top, 1, visible.Height), SKRect.Create(fr, ft, w - fr, fb - ft), sampling);
        c.Save();
        c.ClipRect(clip);
        c.DrawImage(image, SKRect.Create((float)placed.X, (float)placed.Y, (float)placed.Width, (float)placed.Height), sampling);
        c.Restore();

        // 2. Blur (edges clamped, so the border never darkens) with the colour strengthened.
        using var laidImage = laid.Snapshot();
        using var blurred = SKSurface.Create(info);
        using (var saturate = SKColorFilter.CreateColorMatrix(BlurPlan.SaturationMatrix()))
        using (var blur = SKImageFilter.CreateBlur((float)BlurPlan.Sigma, (float)BlurPlan.Sigma, SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { ImageFilter = blur, ColorFilter = saturate })
            blurred.Canvas.DrawImage(laidImage, 0, 0, sampling, paint);

        // 3. Darken: after the colour step has been clamped to 8 bits, so nothing ends brighter than FrostBrightness.
        using var blurredImage = blurred.Snapshot();
        using var dark = SKSurface.Create(info);
        using (var darken = SKColorFilter.CreateColorMatrix(BlurPlan.BrightnessMatrix()))
        using (var paint = new SKPaint { ColorFilter = darken })
            dark.Canvas.DrawImage(blurredImage, 0, 0, sampling, paint);
        return dark.Snapshot();
    }

    /// <summary>The part of the art (in its own pixels) that the frame shows.</summary>
    private static SKRect Visible(SKBitmap art, DesignRect placed, DesignRect frame)
    {
        double sx = art.Width / placed.Width, sy = art.Height / placed.Height;
        double left = Math.Max(0, (frame.X - placed.X) * sx), top = Math.Max(0, (frame.Y - placed.Y) * sy);
        double right = Math.Min(art.Width, (frame.Right - placed.X) * sx), bottom = Math.Min(art.Height, (frame.Bottom - placed.Y) * sy);
        return new SKRect((float)left, (float)top, (float)Math.Max(left + 1, right), (float)Math.Max(top + 1, bottom));
    }
}
