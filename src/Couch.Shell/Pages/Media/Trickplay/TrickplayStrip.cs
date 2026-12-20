using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Couch.Core.Logging;
using Couch.Media.Trickplay;
using Serilog;

namespace Couch.Shell.Pages.Media.Trickplay;

/// <summary>
/// One film's scrub thumbnails for the player: the strip's index, and its sheets decoded off the
/// interface thread, at most <see cref="KeepSheets"/> at a time (the one under the playhead and
/// its neighbours; a 100-thumbnail sheet is about 23 MB decoded). <see cref="Image"/> never waits:
/// a sheet not decoded yet answers null and starts its decode, and <see cref="SheetLoaded"/> says
/// when to ask again, so a held scrub never stalls a frame on a JPEG (perf budget
/// "player-scrub-thumbs", docs/perf/budgets.json).
/// </summary>
public sealed class TrickplayStrip
{
    public const int KeepSheets = 3;

    private readonly string _folder;
    private readonly Func<string, IImage?> _decode;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Dictionary<int, IImage> _sheets = new();
    private readonly HashSet<int> _loading = new();
    private readonly LinkedList<int> _used = new();
    private (int Index, IImage Image)? _lastCrop;
    private int _uiThread = -1;

    /// <param name="decode">Decodes a sheet file (Avalonia's Bitmap; tests count calls). Runs on the
    /// thread pool.</param>
    /// <param name="post">Runs an action on the interface thread (where <see cref="SheetLoaded"/> is
    /// raised).</param>
    public TrickplayStrip(TrickplayIndex index, string folder, Action<Action> post, ILogger log, Func<string, IImage?>? decode = null)
    {
        Index = index;
        _folder = folder;
        _post = post;
        _log = log;
        _decode = decode ?? (path => new Bitmap(path));
    }

    public TrickplayIndex Index { get; }

    /// <summary>A sheet finished decoding (on the interface thread): what was null may now be
    /// drawn.</summary>
    public event Action? SheetLoaded;

    /// <summary>Sheets decoded on the thread that asks for pictures (the interface thread): always 0
    /// (tests).</summary>
    public int DecodesOnAskingThread { get; private set; }

    /// <summary>Sheets decoded so far.</summary>
    public int Decodes { get; private set; }

    public TrickplayTile? TileAt(TimeSpan position) => Index.TileAt(position);

    /// <summary>The thumbnail's picture, or null while its sheet is still being decoded (the decode
    /// is started, with the sheets either side).</summary>
    public IImage? Image(TrickplayTile tile)
    {
        _uiThread = Environment.CurrentManagedThreadId;
        if (_lastCrop is { } last && last.Index == tile.Index) return last.Image;
        IImage? sheet;
        lock (_gate)
        {
            _sheets.TryGetValue(tile.Sheet, out sheet);
            if (sheet is not null) { _used.Remove(tile.Sheet); _used.AddFirst(tile.Sheet); }
        }
        Prefetch(tile.Sheet);
        if (sheet is not Bitmap bitmap) return sheet;
        var crop = new CroppedBitmap(bitmap, new PixelRect(tile.X, tile.Y, tile.Width, tile.Height));
        _lastCrop = (tile.Index, crop);
        return crop;
    }

    /// <summary>Starts decoding a sheet and the ones either side of it (a scrub runs into them
    /// next).</summary>
    public void Prefetch(int sheet)
    {
        foreach (int s in new[] { sheet, sheet + 1, sheet - 1 })
        {
            if (s < 0 || s >= Index.SheetCount) continue;
            lock (_gate)
            {
                if (_sheets.ContainsKey(s) || !_loading.Add(s)) continue;
            }
            int which = s;
            Task.Run(() => Load(which));
        }
    }

    private void Load(int sheet)
    {
        string path = Path.Combine(_folder, TrickplayIndex.SheetName(sheet));
        IImage? image = null;
        try
        {
            if (Environment.CurrentManagedThreadId == _uiThread) DecodesOnAskingThread++;
            image = _decode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            _log.Warn($"trickplay: sheet {path} could not be decoded ({ex.Message})");
        }
        lock (_gate)
        {
            _loading.Remove(sheet);
            if (image is null) return;
            Decodes++;
            _sheets[sheet] = image;
            _used.Remove(sheet);
            _used.AddFirst(sheet);
            while (_used.Count > KeepSheets)
            {
                int old = _used.Last!.Value;
                _used.RemoveLast();
                _sheets.Remove(old);
            }
        }
        _post(() => SheetLoaded?.Invoke());
    }

    /// <summary>Waits until the sheets asked for so far are decoded.</summary>
    public bool WaitForDecodes(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            lock (_gate) if (_loading.Count == 0) return true;
            Thread.Sleep(10);
        }
        return false;
    }
}
