using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Couch.Core.Logging;
using Serilog;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// Loads posters, fanart and stills: local files next to the videos (what MediaMatcher found)
/// or, when a film only has TMDB's, its image URL. Decoded off the UI thread at the size the
/// TV shows them (design size x2 at 4K), kept in a cache bounded by memory; TMDB's images are
/// also kept on disk (<see cref="Couch.Media.Metadata.TmdbArtworkCache"/>). A missing or
/// broken image gives null and the control's placeholder stays.
/// </summary>
public sealed class ArtworkLoader(ILogger log, HttpClient? http = null, long cacheBytes = 512L * 1024 * 1024,
    Couch.Media.Metadata.TmdbArtworkCache? diskCache = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, int), LinkedListNode<Entry>> _cache = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<(string, int), Task<Bitmap?>> _loading = new();
    // A picture that failed (offline at start, a share asleep) is tried again after RetryFailedAfter,
    // not only after the shell restarts; within it, no retry on every redraw.
    private readonly Dictionary<string, long> _failed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly long RetryFailedAfterMs = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;
    private long _bytes;
    private int _pending;

    private sealed record Entry((string, int) Key, Bitmap Bitmap, long Bytes);

    /// <summary>Loads still running (capture mode waits for none).</summary>
    public int Pending => Volatile.Read(ref _pending);

    private int _decodes;

    /// <summary>Decodes started so far: each picture once per size, however often it is shown (tests
    /// measure moving about with it).</summary>
    public int Decodes => Volatile.Read(ref _decodes);

    /// <summary>The decoded pictures the cache keeps, in bytes (the navigation profile's soak reports
    /// it).</summary>
    public long BytesKept { get { lock (_gate) return _bytes; } }

    /// <summary>
    /// Pictures from a source of its own (a Plex server's: Couch.Media.Plex.PlexPlayback.ArtSource),
    /// fetched by <c>Get</c> for a source that starts with <c>Prefix</c> and kept on disk like
    /// TMDB's. The source names the picture without an address or a token, so it can be logged.
    /// </summary>
    public (string Prefix, Func<string, CancellationToken, Task<byte[]?>> Get)? Fetch { get; init; }

    /// <summary>Physical pixels for a width in design pixels, on a 4K TV.</summary>
    public static int PixelsFor(double designWidth) => (int)Math.Ceiling(designWidth * T.ScaleAt4K);

    /// <summary>This picture could not be loaded the last time it was asked for.</summary>
    public bool Failed(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        lock (_gate) return _failed.ContainsKey(source);
    }

    public Task<Bitmap?> LoadAsync(string? source, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(source)) return Task.FromResult<Bitmap?>(null);
        var key = (source, decodeWidth);
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return Task.FromResult<Bitmap?>(node.Value.Bitmap);
            }
            if (_failed.TryGetValue(source, out long failedAt))
            {
                if (Environment.TickCount64 - failedAt < RetryFailedAfterMs) return Task.FromResult<Bitmap?>(null);
                _failed.Remove(source);
            }
            if (_loading.TryGetValue(key, out var running)) return running;
            Interlocked.Increment(ref _pending);
            Interlocked.Increment(ref _decodes);
            var task = Task.Run(() => Decode(source, decodeWidth));
            _loading[key] = task;
            task.ContinueWith(t =>
            {
                lock (_gate)
                {
                    _loading.Remove(key);
                    if (t.Result is { } bmp) Add(key, bmp);
                    else _failed[source] = Environment.TickCount64;
                }
                Interlocked.Decrement(ref _pending);
            }, TaskScheduler.Default);
            return task;
        }
    }

    private async Task<Bitmap?> Decode(string source, int width)
    {
        try
        {
            if (Fetch is { } fetch && source.StartsWith(fetch.Prefix, StringComparison.Ordinal))
            {
                var bytes = diskCache?.TryGet(source);
                if (bytes is null)
                {
                    bytes = await fetch.Get(source, CancellationToken.None).ConfigureAwait(false);
                    if (bytes is null) return null;
                    diskCache?.Put(source, bytes);
                }
                using var ms = new MemoryStream(bytes);
                return Couch.Shell.Design.PagePicture.Decode(ms, width);
            }
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = diskCache?.TryGet(source);
                if (bytes is null)
                {
                    if (http is null) return null;
                    bytes = await http.GetByteArrayAsync(source).ConfigureAwait(false);
                    diskCache?.Put(source, bytes);
                }
                using var ms = new MemoryStream(bytes);
                return Couch.Shell.Design.PagePicture.Decode(ms, width);
            }
            if (!File.Exists(source)) return null;
            await using var fs = File.OpenRead(source);
            return Couch.Shell.Design.PagePicture.Decode(fs, width);
        }
        catch (Exception ex)
        {
            log.Warn($"media: artwork {source} could not be loaded: {ex.Message}");
            return null;
        }
    }

    private void Add((string, int) key, Bitmap bmp)
    {
        long bytes = (long)bmp.PixelSize.Width * bmp.PixelSize.Height * 4;
        _cache[key] = _lru.AddFirst(new Entry(key, bmp, bytes));
        _bytes += bytes;
        // Dropped from the cache only: a control still showing it keeps its reference.
        while (_bytes > cacheBytes && _lru.Last is { } last && last != _lru.First)
        {
            _lru.RemoveLast();
            _cache.Remove(last.Value.Key);
            _bytes -= last.Value.Bytes;
        }
    }

    /// <summary>A picture shown by <see cref="Lazy"/> is let go once its control is this many screens
    /// away (a screen early it loads).</summary>
    public const double ReleaseScreens = 3;

    /// <summary>
    /// Shows <paramref name="source"/> through <paramref name="set"/> once <paramref name="target"/>
    /// comes within a screen of the visible area, and lets it go again when it is far away,
    /// so a grid of hundreds of posters holds only what is near the screen.
    /// </summary>
    public void Lazy(Layoutable target, string? source, double designWidth, Action<IImage?> set)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        int width = PixelsFor(designWidth);
        bool shown = false;
        int generation = 0;
        target.EffectiveViewportChanged += (_, e) =>
        {
            var vp = e.EffectiveViewport;
            var self = new Rect(target.Bounds.Size);
            bool near = vp.Width > 0 && vp.Height > 0 && self.Intersects(vp.Inflate(new Thickness(T.ReferenceWidth, T.ReferenceHeight)));
            if (near && !shown)
            {
                shown = true;
                int g = ++generation;
                var ui = Dispatcher.UIThread; // read here, on the interface thread (see Now)
                _ = LoadAsync(source, width).ContinueWith(t =>
                    ui.Post(() => Couch.Shell.Host.PictureSteps.Give(t.Result, () => { if (g == generation && shown) set(t.Result); })), TaskScheduler.Default);
            }
            else if (!near && shown && !self.Intersects(vp.Inflate(new Thickness(ReleaseScreens * T.ReferenceWidth, ReleaseScreens * T.ReferenceHeight))))
            {
                shown = false;
                generation++;
                set(null);
            }
        };
    }

    /// <summary>
    /// Loads straight away (for a backdrop or poster that is always on screen). The picture is
    /// handed back on the interface thread that asked for it: its dispatcher is read here, never
    /// from the decoding thread (headless tests start a new one per test, and a worker reading
    /// Dispatcher.UIThread while the next test's is being made claims it for itself).
    /// </summary>
    public void Now(string? source, double designWidth, Action<IImage?> set)
    {
        if (string.IsNullOrWhiteSpace(source)) { set(null); return; }
        var ui = Dispatcher.UIThread;
        _ = LoadAsync(source, PixelsFor(designWidth)).ContinueWith(t => ui.Post(() => Couch.Shell.Host.PictureSteps.Give(t.Result, () => set(t.Result))), TaskScheduler.Default);
    }
}
