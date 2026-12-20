using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Couch.Core.Design;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Game artwork from local files, decoded off the interface thread at the size it is shown on a
/// 4K TV, and kept so moving back and forth does not decode again: the most recently shown, up
/// to the setting ShellArtworkMemoryMb (Core PictureMemory; it had no bound, and walking a big
/// library kept every shelf picture it passed, 33 MB each at 4K). A picture past the bound is
/// only let go by the cache, never disposed: a tile still showing it keeps it. A file that is
/// missing or cannot be read gives null, and the tile keeps the design system's no-artwork look.
/// </summary>
public sealed class ArtworkImages
{
    private readonly object _gate = new();
    private readonly LruByBytes<(string Path, int Width), Task<Bitmap?>> _kept;
    private readonly Dictionary<(string Path, int Width), Task<Bitmap?>> _loading = new();

    /// <param name="memoryBytes">The bound (null: none); the setting's default when left out.</param>
    public ArtworkImages(long? memoryBytes = (long)PictureMemory.DefaultMb * 1024 * 1024) => _kept = new(memoryBytes);

    /// <summary>With the bound the settings ask for (ShellArtworkMemoryMb; 0: no bound).</summary>
    public static ArtworkImages From(Couch.Core.Settings.CouchSettings settings) => new(PictureMemory.BytesFor(settings.ShellArtworkMemoryMb));

    /// <summary>The bound in bytes, or null for none.</summary>
    public long? MemoryBound => _kept.Bound;

    /// <summary>Decoded bytes the cache keeps now (pictures on screen may hold more).</summary>
    public long BytesKept => _kept.Bytes;

    /// <summary>Pictures the cache keeps now, and how many it let go for the bound.</summary>
    public (int Kept, int LetGo) Counts => (_kept.Count, _kept.Evicted);

    /// <summary>Pictures being decoded now.</summary>
    public int Loading { get { lock (_gate) return _loading.Count; } }

    /// <summary>Physical pixels for a width in design pixels.</summary>
    public static int PixelsFor(double designWidth) => (int)Math.Ceiling(designWidth * T.ScaleAt4K);

    public Task<Bitmap?> Load(string? path, double designWidth)
    {
        if (string.IsNullOrEmpty(path)) return Task.FromResult<Bitmap?>(null);
        var key = (Path: path, Width: PixelsFor(designWidth));
        lock (_gate)
        {
            if (_kept.TryGet(key, out var kept)) return kept;
            if (_loading.TryGetValue(key, out var running)) return running;
            Interlocked.Increment(ref _decoded);
            var task = Task.Run(() => Decode(key.Path, key.Width));
            _loading[key] = task;
            task.ContinueWith(t =>
            {
                lock (_gate)
                {
                    _loading.Remove(key);
                    // A missing file is kept too (0 bytes), so it is not looked for on every move.
                    _kept.Add(key, t, t.IsCompletedSuccessfully && t.Result is { } bmp ? PictureMemory.BytesOf(bmp.PixelSize.Width, bmp.PixelSize.Height) : 0);
                }
            }, TaskScheduler.Default);
            return task;
        }
    }

    /// <summary>Loads, then hands the image to <paramref name="apply"/> on the interface thread (only if there is one).</summary>
    public void LoadInto(string? path, double designWidth, Action<Bitmap> apply)
    {
        var task = Load(path, designWidth);
        if (task.IsCompletedSuccessfully)
        {
            if (task.Result is { } now) apply(now);
            return;
        }
        var ui = Dispatcher.UIThread; // read on the interface thread, not the decoder's (ArtworkLoader.Now)
        task.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } bmp) ui.Post(() => Couch.Shell.Host.PictureSteps.Give(bmp, () => apply(bmp)));
        }, TaskScheduler.Default);
    }

    /// <summary>Whether each logo reads on the dark, by file and size: kept when its picture is let go, so a logo decoded again is not judged again.</summary>
    private readonly ConcurrentDictionary<(string Path, int Width), bool> _logoReads = new();

    /// <summary>
    /// A game's logo for the dark shelf: the logo only if it reads there (Core LogoContrast),
    /// else null and the shelf shows the name as text. Decoded and judged off the interface
    /// thread, once: judging reads every pixel (a 4K logo is a few MB), which on the interface
    /// thread held up the frame in which the shelf changed game.
    /// </summary>
    public Task<Bitmap?> LoadLogo(string? path, double designWidth)
    {
        if (string.IsNullOrEmpty(path)) return Task.FromResult<Bitmap?>(null);
        var key = (path, PixelsFor(designWidth));
        var picture = Load(path, designWidth);
        if (picture.IsCompletedSuccessfully && _logoReads.TryGetValue(key, out bool reads))
            return Task.FromResult(reads ? picture.Result : null);
        return picture.ContinueWith(t =>
        {
            bool ok = t.IsCompletedSuccessfully && t.Result is { } bmp && ReadsOnDark(bmp);
            _logoReads[key] = ok;
            return ok ? t.Result : null;
        }, TaskScheduler.Default);
    }

    /// <summary>Loads a logo that reads on the dark (see <see cref="LoadLogo"/>) and hands it to <paramref name="apply"/> on the interface thread.</summary>
    public void LoadLogoInto(string? path, double designWidth, Action<Bitmap?> apply)
    {
        var task = LoadLogo(path, designWidth);
        if (task.IsCompletedSuccessfully)
        {
            apply(task.Result);
            return;
        }
        var ui = Dispatcher.UIThread; // read on the interface thread, not the decoder's (ArtworkLoader.Now)
        task.ContinueWith(t => ui.Post(() => apply(t.IsCompletedSuccessfully ? t.Result : null)), TaskScheduler.Default);
    }

    /// <summary>Each logo is judged once (reading its pixels on every focus move cost frames).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, object> Readable = new();

    private static int _checks, _checksOnUiThread;

    /// <summary>Logos judged so far, and how many of them on the interface thread (tests: none).</summary>
    public static (int All, int OnUiThread) LogoChecks => (Volatile.Read(ref _checks), Volatile.Read(ref _checksOnUiThread));

    /// <summary>True when the logo reads on the dark shelf (measured once per image).</summary>
    public static bool ReadsOnDark(Bitmap bmp) => (bool)Readable.GetValue(bmp, b => Measure(b));

    private static bool Measure(Bitmap bmp)
    {
        Interlocked.Increment(ref _checks);
        if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref _checksOnUiThread);
        var size = bmp.PixelSize;
        if (size.Width <= 0 || size.Height <= 0) return false;
        int stride = size.Width * 4, length = stride * size.Height;
        // A pooled buffer: a logo at the TV's size is a few MB, which would land on the large
        // object heap for every logo and bring on full collections while the stick is held.
        var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            bmp.CopyPixels(new Avalonia.PixelRect(size), handle.AddrOfPinnedObject(), length, stride);
            // The same read finds the logo's ink, so the shelf can lay it on the margin (Design/LogoTrim).
            if (Couch.Core.Design.LogoContrast.OpaqueBounds(pixels.AsSpan(0, length), size.Width, size.Height) is { } box)
                Couch.Shell.Design.LogoTrim.Record(bmp, new Avalonia.PixelRect(box.X, box.Y, box.Width, box.Height));
            return Couch.Core.Design.LogoContrast.Readable(pixels.AsSpan(0, length));
        }
        catch (Exception) { return false; }
        finally
        {
            handle.Free();
            System.Buffers.ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private int _decoded;

    /// <summary>Pictures this instance has decoded (each file once per size, however often it is shown).</summary>
    public int Decoded => Volatile.Read(ref _decoded);

    private static int _decodes;

    /// <summary>Pictures decoded so far by every instance (the navigation profile counts them per sequence).</summary>
    public static int Decodes => Volatile.Read(ref _decodes);

    private static Bitmap? Decode(string path, int width)
    {
        Interlocked.Increment(ref _decodes);
        try
        {
            using var stream = File.OpenRead(path);
            return Couch.Shell.Design.PagePicture.Decode(stream, width);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
