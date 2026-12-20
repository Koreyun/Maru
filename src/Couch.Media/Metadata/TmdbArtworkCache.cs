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
/// first. "Used" is the file's last-write time, refreshed on every read.
/// </summary>
public sealed class TmdbArtworkCache(string directory, ILogger log, long maxBytes = TmdbArtworkCache.DefaultMaxBytes, Func<DateTime>? utcNow = null)
{
    public const long DefaultMaxBytes = 300L * 1024 * 1024;

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly object _gate = new();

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
        lock (_gate)
        {
            try
            {
                if (!File.Exists(p)) return null;
                byte[] bytes = File.ReadAllBytes(p);
                File.SetLastWriteTimeUtc(p, _now());
                return bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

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
                string temp = p + ".part";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, p, overwrite: true);
                File.SetLastWriteTimeUtc(p, _now());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"media: artwork cache could not keep an image: {ex.Message}");
                return;
            }
            Evict(keep: p);
        }
    }

    /// <summary>Removes the least recently used images until the folder is within the cap. Returns how many went.</summary>
    public int Evict(string? keep = null)
    {
        lock (_gate)
        {
            if (!System.IO.Directory.Exists(Directory)) return 0;
            var files = new DirectoryInfo(Directory).GetFiles().Where(f => !f.Name.EndsWith(".part", StringComparison.Ordinal))
                .OrderBy(f => f.LastWriteTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            int removed = 0;
            foreach (var f in files)
            {
                if (total <= MaxBytes) break;
                if (keep is not null && string.Equals(f.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                try { long len = f.Length; f.Delete(); total -= len; removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (removed > 0) log.Line($"media: artwork cache over {MaxBytes / (1024 * 1024)} MB; removed {removed} image(s) used longest ago");
            return removed;
        }
    }

    public long SizeBytes => System.IO.Directory.Exists(Directory) ? new DirectoryInfo(Directory).GetFiles().Sum(f => f.Length) : 0;
}
