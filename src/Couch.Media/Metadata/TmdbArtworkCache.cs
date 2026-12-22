using System.Security.Cryptography;
using System.Text;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Metadata;

/// <summary>
/// TMDB's posters, fanart and stills kept on disk under %LOCALAPPDATA%\Maru\cache\tmdb, so
/// each image is downloaded once rather than on every visit. Only image.tmdb.org addresses are
/// kept; local artwork next to the films is never copied here (with no TMDB key there are no
/// TMDB addresses, so nothing is ever downloaded). The folder is capped at
/// <see cref="MaxBytes"/>: when a new image takes it over, the images used longest ago go
/// first, a tenth of the folder at a time, full-page pictures before posters (one is worth eight
/// posters, and is seen one at a time). "Used" is the file's last-write time, refreshed on
/// every read. Reads do not wait for each other or for a write: a screen of posters is read by
/// several threads at once.
/// </summary>
public sealed class TmdbArtworkCache(string directory, ILogger log, long maxBytes = TmdbArtworkCache.DefaultMaxBytes, Func<DateTime>? utcNow = null)
{
    /// <summary>
    /// Room for every poster of a large library (1,270 films and shows: about 150 MB) and a few hundred
    /// full-page pictures. At 300 MB a Plex library's did not fit: scrolling through Films removed
    /// posters and downloaded them again, one for one (the owner's log, 2026-12-22).
    /// </summary>
    public const long DefaultMaxBytes = 600L * 1024 * 1024;

    /// <summary>An image from this size up is a full-page picture.</summary>
    private const long PageBytes = 300L * 1024;

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly object _gate = new();

    // What the folder holds, counted once and kept up with each new image: listing a thousand files
    // for every poster that arrived was most of the work of keeping it. Under _gate; -1: not counted.
    private long _total = -1;

    /// <summary>How full the folder is left once it went over the cap, so the next images do not each remove one.</summary>
    private const double KeptWhenOver = 0.9;

    public string Directory { get; } = directory;
    public long MaxBytes { get; } = maxBytes;

    public static bool IsCacheable(string? source) =>
        source is not null && (source.StartsWith(TmdbClient.ImageBase, StringComparison.OrdinalIgnoreCase)
            // Spotify's covers (kept in a folder of their own, Pages/Music).
            || source.StartsWith(Spotify.SpotifyClient.ImageBase, StringComparison.OrdinalIgnoreCase)
            // A Plex server's pictures (kept in a folder of their own, Pages/Plex).
            || source.StartsWith(Plex.PlexPlayback.ArtScheme + "://", StringComparison.Ordinal));

    public string PathFor(string url)
    {
        string ext = Path.GetExtension(new Uri(url).AbsolutePath) is { Length: > 1 and <= 5 } e ? e.ToLowerInvariant() : ".img";
        return Path.Combine(Directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32].ToLowerInvariant() + ext);
    }

    /// <summary>The cached bytes, or null. A hit counts as a use (it moves to the back of the eviction line).</summary>
    public byte[]? TryGet(string url)
    {
        if (!IsCacheable(url)) return null;
        string p = PathFor(url);
        byte[] bytes;
        try
        {
            if (!File.Exists(p)) return null;
            bytes = File.ReadAllBytes(p);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        try { File.SetLastWriteTimeUtc(p, _now()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // read by another thread too: it counts as used
        return bytes;
    }

    /// <summary>The image is kept (its bytes are not read, and it does not count as used).</summary>
    public bool Has(string url) => IsCacheable(url) && File.Exists(PathFor(url));

    /// <summary>Keeps an image, then trims the folder to the cap. Never throws: a full disk only means no caching.</summary>
    public void Put(string url, byte[] bytes)
    {
        if (!IsCacheable(url) || bytes.Length == 0 || bytes.Length > MaxBytes) return;
        string p = PathFor(url);
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                long before = _total >= 0 && new FileInfo(p) is { Exists: true } old ? old.Length : 0;
                string temp = p + ".part";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, p, overwrite: true);
                File.SetLastWriteTimeUtc(p, _now());
                if (_total >= 0) _total += bytes.Length - before;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"media: artwork cache could not keep an image: {ex.Message}");
                return;
            }
            if (_total < 0 || _total > MaxBytes) Evict(keep: p);
        }
    }

    /// <summary>Over the cap: removes the least recently used images until a tenth of it is free. Returns how many went.</summary>
    public int Evict(string? keep = null)
    {
        lock (_gate)
        {
            if (!System.IO.Directory.Exists(Directory)) return 0;
            var files = new DirectoryInfo(Directory).GetFiles().Where(f => !f.Name.EndsWith(".part", StringComparison.Ordinal))
                .OrderBy(f => f.Length < PageBytes).ThenBy(f => f.LastWriteTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            int removed = 0;
            long until = total > MaxBytes ? (long)(MaxBytes * KeptWhenOver) : MaxBytes;
            foreach (var f in files)
            {
                if (total <= until) break;
                if (keep is not null && string.Equals(f.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                try { long len = f.Length; f.Delete(); total -= len; removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _total = total;
            if (removed > 0) log.Line($"media: artwork cache over {MaxBytes / (1024 * 1024)} MB; removed {removed} image(s) used longest ago");
            return removed;
        }
    }

    public long SizeBytes => System.IO.Directory.Exists(Directory) ? new DirectoryInfo(Directory).GetFiles().Sum(f => f.Length) : 0;
}
