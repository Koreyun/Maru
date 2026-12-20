using System.Text.RegularExpressions;

namespace Couch.Core.Previews;

/// <summary>
/// The downloaded preview trailers, one file per game under
/// %LOCALAPPDATA%\Maru\cache\previews, kept within a size budget. A
/// file's last-write time is when it was last shown (<see cref="Touch"/>); over budget, the ones
/// shown longest ago go first, never the one playing. Downloads land as ".part" and are swapped
/// in whole, so a cut-off download is never played; a ".part" left by a crash is removed by the
/// next trim. Uses the disk directly (portable System.IO).
/// </summary>
public sealed partial class PreviewCache(string directory, long budgetBytes, Func<DateTime>? utcNow = null)
{
    public const string PartSuffix = ".part";

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly object _gate = new();

    public string Directory => directory;

    public long BudgetBytes => budgetBytes;

    /// <summary>%LOCALAPPDATA%\Maru\cache\previews (or the test copy's).</summary>
    public static string DefaultDirectory(Couch.Core.IO.IAppPaths paths) => Path.Combine(paths.DataDirectory, "cache", "previews");

    /// <summary>The file for an item ("steam:1145360" and ".webm" make "steam-1145360.webm"); only safe characters reach the disk.</summary>
    public string PathFor(string key, string extension)
    {
        string name = Unsafe().Replace(key, "-").Trim('-', '.');
        if (name.Length == 0) name = "item";
        if (name.Length > 80) name = name[..80];
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        if (ext is not (".webm" or ".mp4")) ext = ".bin";
        return Path.Combine(directory, name + ext);
    }

    /// <summary>The item's downloaded trailer, or null.</summary>
    public string? Find(string key)
    {
        foreach (var ext in new[] { ".webm", ".mp4" })
        {
            string p = PathFor(key, ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Marks a file as just shown, so it is the last to go.</summary>
    public void Touch(string path)
    {
        try { File.SetLastWriteTimeUtc(path, _now()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The bytes the finished trailers take now.</summary>
    public long TotalBytes
    {
        get
        {
            if (!System.IO.Directory.Exists(directory)) return 0;
            return new DirectoryInfo(directory).EnumerateFiles().Where(f => !f.Name.EndsWith(PartSuffix, StringComparison.Ordinal)).Sum(f => f.Length);
        }
    }

    /// <summary>
    /// Removes the trailers shown longest ago until the rest fit the budget, and any leftover
    /// ".part"; <paramref name="keep"/> (the one playing or just downloaded) is never removed.
    /// Returns the files removed.
    /// </summary>
    public IReadOnlyList<string> Trim(string? keep = null)
    {
        var removed = new List<string>();
        lock (_gate)
        {
            if (!System.IO.Directory.Exists(directory)) return removed;
            var files = new DirectoryInfo(directory).EnumerateFiles().ToList();
            foreach (var part in files.Where(f => f.Name.EndsWith(PartSuffix, StringComparison.Ordinal) && _now() - f.LastWriteTimeUtc > TimeSpan.FromMinutes(10)))
                if (Remove(part)) removed.Add(part.FullName);
            var done = files.Where(f => !f.Name.EndsWith(PartSuffix, StringComparison.Ordinal)).OrderBy(f => f.LastWriteTimeUtc).ToList();
            long total = done.Sum(f => f.Length);
            foreach (var f in done)
            {
                if (total <= budgetBytes) break;
                if (keep is not null && string.Equals(f.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
                long size = f.Length;
                if (Remove(f)) { total -= size; removed.Add(f.FullName); }
            }
        }
        return removed;
    }

    /// <summary>A download larger than the whole budget is never kept (it would push out everything else).</summary>
    public bool Fits(long bytes) => bytes <= budgetBytes;

    private static bool Remove(FileInfo f)
    {
        try { f.Delete(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // in use: next time
    }

    [GeneratedRegex("[^A-Za-z0-9_-]+")]
    private static partial Regex Unsafe();
}
