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
/// TV shows them (design size x2 at 4K), kept in a cache bounded by memory; what is on screen goes
/// before what is near it, and a cover scrolled past is not loaded at all (<see cref="PictureQueue"/>).
/// TMDB's images are also kept on disk (<see cref="Couch.Media.Metadata.TmdbArtworkCache"/>). A missing or
/// broken image gives null and the control's placeholder stays.
/// </summary>
public sealed class ArtworkLoader(ILogger log, HttpClient? http = null, long cacheBytes = 512L * 1024 * 1024,
    Couch.Media.Metadata.TmdbArtworkCache? diskCache = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, int), LinkedListNode<Entry>> _cache = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly Dictionary<(string, int), (Task<Bitmap?> Task, PictureTicket Ticket)> _loading = new();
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

    // Reading and decoding keep to a few threads, so the interface has its own; the network to a few
    // requests at once, as a browser does. Both serve what is on screen first (PictureQueue).
    private readonly PictureQueue _work = new(Math.Clamp(Environment.ProcessorCount - 2, 2, 6)), _net = new(8);

    /// <summary>The picture, decoded to <paramref name="decodeWidth"/>; null when there is none or it could not be read.</summary>
    public Task<Bitmap?> LoadAsync(string? source, int decodeWidth) => Load(source, decodeWidth, PictureNeed.Now, out _);

    private Task<Bitmap?> Load(string? source, int decodeWidth, PictureNeed need, out PictureTicket? ticket)
    {
        ticket = null;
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
            if (_loading.TryGetValue(key, out var running))
            {
                ticket = running.Ticket;
                ticket.Wanted++;
                PictureQueue.Ask(ticket, need > ticket.Need ? need : ticket.Need);
                return running.Task;
            }
            var mine = ticket = new PictureTicket();
            PictureQueue.Ask(mine, need);
            Interlocked.Increment(ref _pending);
            Interlocked.Increment(ref _decodes);
            var task = Task.Run(() => Decode(source, decodeWidth, mine));
            _loading[key] = (task, mine);
            task.ContinueWith(t =>
            {
                lock (_gate)
                {
                    if (_loading.TryGetValue(key, out var now) && ReferenceEquals(now.Ticket, mine)) _loading.Remove(key);
                    if (t.Result is { } bmp) Add(key, bmp);
                    else if (!mine.Dropped) _failed[source] = Environment.TickCount64;
                }
                Interlocked.Decrement(ref _pending);
            }, TaskScheduler.Default);
            return task;
        }
    }

    /// <summary>One of those who asked no longer wants it: with nobody left it leaves the line, or, already being fetched, goes last.</summary>
    private void LetGo(string source, int decodeWidth, PictureTicket ticket)
    {
        lock (_gate)
        {
            if (--ticket.Wanted > 0) return;
            if (ticket.Started) { ticket.Need = PictureNeed.Later; return; }
            ticket.Dropped = true;
            if (_loading.TryGetValue((source, decodeWidth), out var now) && ReferenceEquals(now.Ticket, ticket)) _loading.Remove((source, decodeWidth));
        }
    }

    /// <summary>Waits for a place; false when nobody wants the picture any more (no place is held then).</summary>
    /// <param name="last">What comes now is worth finishing even when nobody waits for it any more (a download, a decode of one).</param>
    private async Task<bool> Place(PictureQueue queue, PictureTicket ticket, bool last = true)
    {
        if (!await queue.Enter(ticket).ConfigureAwait(false)) return false;
        lock (_gate)
        {
            if (!ticket.Dropped) { ticket.Started |= last; return true; }
        }
        queue.Leave();
        return false;
    }

    private async Task<Bitmap?> Decode(string source, int width, PictureTicket ticket)
    {
        try
        {
            var get = From(source);
            if (!await Place(_work, ticket, last: false).ConfigureAwait(false)) return null;
            try
            {
                if (get is null)
                {
                    if (!File.Exists(source)) return null;
                    await using var fs = File.OpenRead(source);
                    return Picture(fs, width);
                }
                if (diskCache?.TryGet(source) is { } kept) return Picture(kept, width);
            }
            finally { _work.Leave(); }
            if (await Download(source, get, ticket).ConfigureAwait(false) is not { } bytes) return null;
            if (!await Place(_work, ticket).ConfigureAwait(false)) return null;
            try { return Picture(bytes, width); }
            finally { _work.Leave(); }
        }
        catch (Exception ex)
        {
            log.Warn($"media: artwork {source} could not be loaded: {ex.Message}");
            return null;
        }
    }

    private Bitmap Picture(byte[] bytes, int width)
    {
        using var ms = new MemoryStream(bytes);
        return Picture(ms, width);
    }

    private Bitmap Picture(Stream stream, int width)
    {
        return Couch.Shell.Design.PagePicture.Decode(stream, width);
    }

    /// <summary>How a picture that is not a file on this PC is fetched, or null for one that is.</summary>
    private Func<Task<byte[]?>>? From(string source) =>
        Fetch is { } fetch && source.StartsWith(fetch.Prefix, StringComparison.Ordinal) ? () => fetch.Get(source, CancellationToken.None)
        : source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? async () => http is null ? null : await http.GetByteArrayAsync(source).ConfigureAwait(false)
        : null;

    /// <summary>Fetched, and kept on disk; null when there is none or nobody wants it any more.</summary>
    private async Task<byte[]?> Download(string source, Func<Task<byte[]?>> get, PictureTicket ticket)
    {
        if (!await Place(_net, ticket).ConfigureAwait(false)) return null;
        byte[]? bytes;
        try { bytes = await get().ConfigureAwait(false); }
        finally { _net.Leave(); }
        if (bytes is not null) diskCache?.Put(source, bytes);
        return bytes;
    }

    /// <summary>The picture has to be fetched before it can be shown: it is neither a file nor kept on disk.</summary>
    public bool NeedsDownload(string? source) => !string.IsNullOrWhiteSpace(source) && From(source) is not null && diskCache is { } disk && !disk.Has(source);

    /// <summary>Fetches a picture to the disk only, after everything a page asks for (<see cref="CoverKeeper"/>). False when it could not be had.</summary>
    public async Task<bool> KeepAsync(string source)
    {
        if (!NeedsDownload(source)) return true;
        var ticket = new PictureTicket();
        PictureQueue.Ask(ticket, PictureNeed.Later);
        try { return await Download(source, From(source)!, ticket).ConfigureAwait(false) is not null; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { return false; }
    }

    private void Add((string, int) key, Bitmap bmp)
    {
        if (_cache.ContainsKey(key)) return; // let go while it was read, and asked for again meanwhile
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
    /// so a row of hundreds of posters holds only what is near the screen. What is on screen loads first.
    /// </summary>
    public void Lazy(Layoutable target, string? source, double designWidth, Action<IImage?> set)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        PictureAsk? asked = null;
        target.EffectiveViewportChanged += (_, e) =>
        {
            var vp = e.EffectiveViewport;
            var self = new Rect(target.Bounds.Size);
            bool near = vp.Width > 0 && vp.Height > 0 && self.Intersects(vp.Inflate(new Thickness(T.ReferenceWidth, T.ReferenceHeight)));
            var need = near && self.Intersects(vp) ? PictureNeed.Now : PictureNeed.Near;
            if (near && asked is null) asked = Ask(source, PixelsFor(designWidth), need, set);
            else if (near) asked!.Need = need;
            else if (asked is not null && !self.Intersects(vp.Inflate(new Thickness(ReleaseScreens * T.ReferenceWidth, ReleaseScreens * T.ReferenceHeight))))
            {
                asked.Dispose();
                asked = null;
                set(null);
            }
        };
    }

    /// <summary>
    /// Asks for a picture that may stop being wanted before it is there (a cover scrolled past):
    /// <paramref name="set"/> is called with it, on this (the interface) thread, unless the answer has
    /// been let go by then.
    /// </summary>
    public PictureAsk Ask(string? source, int width, PictureNeed need, Action<IImage?> set) => new(this, source, width, need, set);

    /// <summary>A picture somebody waits for: dispose it when they no longer do.</summary>
    public sealed class PictureAsk : IDisposable
    {
        private readonly ArtworkLoader _loader;
        private readonly string? _source;
        private readonly int _width;
        private readonly PictureTicket? _ticket;
        private bool _gone, _here;

        internal PictureAsk(ArtworkLoader loader, string? source, int width, PictureNeed need, Action<IImage?> set)
        {
            (_loader, _source, _width) = (loader, source, width);
            var ui = Dispatcher.UIThread; // read here, on the interface thread (see Now)
            var task = loader.Load(source, width, need, out _ticket);
            _ = task.ContinueWith(t => ui.Post(() =>
            {
                _here = true;
                Couch.Shell.Host.PictureSteps.Give(t.Result, () => { if (!_gone) set(t.Result); }, () => !_gone);
            }), TaskScheduler.Default);
        }

        /// <summary>How soon it is needed now.</summary>
        public PictureNeed Need
        {
            set
            {
                if (_ticket is null || _here || _gone || _ticket.Need == value) return;
                if (value > _ticket.Need) PictureQueue.Ask(_ticket, value);
                else _ticket.Need = value;
            }
        }

        public void Dispose()
        {
            if (_gone) return;
            _gone = true;
            if (_ticket is not null && !_here) _loader.LetGo(_source!, _width, _ticket);
        }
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
