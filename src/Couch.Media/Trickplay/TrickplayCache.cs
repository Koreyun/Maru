using System.Globalization;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Media.Trickplay;

/// <summary>One film's strip on disk, as the pruning sees it.</summary>
public sealed record TrickplayCacheEntry(long FileId, long Bytes, DateTime LastUsedUtc);

/// <summary>
/// Which strips go when the cache is over its disk budget (the TrickplayDiskBudgetMb setting):
/// the least recently used first, never one that is <paramref name="keep"/> (the film playing, the
/// one being made), until what is left fits. Pure, so tested on lists (TrickplayCacheTests).
/// </summary>
public static class TrickplayPrune
{
    public static IReadOnlyList<long> Plan(IReadOnlyList<TrickplayCacheEntry> entries, long budgetBytes, IReadOnlyCollection<long> keep)
    {
        long total = entries.Sum(e => e.Bytes);
        if (total <= budgetBytes) return [];
        var drop = new List<long>();
        foreach (var e in entries.Where(e => !keep.Contains(e.FileId)).OrderBy(e => e.LastUsedUtc).ThenBy(e => e.FileId))
        {
            if (total <= budgetBytes) break;
            drop.Add(e.FileId);
            total -= e.Bytes;
        }
        return drop;
    }
}

/// <summary>
/// The strips on disk: %LOCALAPPDATA%\Maru\cache\trickplay\&lt;file-id&gt;\ (index.json and the
/// sheets), with a "work" folder inside while one is being made (its loose frames, so a strip cut
/// short carries on where it stopped). A strip's last use is index.json's last write time, touched
/// when the player opens it. Only folders named by a file id are ever deleted.
/// </summary>
public sealed class TrickplayCache(string root, ILogger log, Func<DateTime>? utcNow = null)
{
    public const string WorkFolder = "work";

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);

    public string Root { get; } = root;

    public string FolderFor(long fileId) => Path.Combine(Root, fileId.ToString(CultureInfo.InvariantCulture));

    public string WorkFor(long fileId) => Path.Combine(FolderFor(fileId), WorkFolder);

    /// <summary>The finished strip for a file, or null (none, half made, unreadable, or made from another version of the file).</summary>
    public TrickplayIndex? Load(long fileId, long? sourceBytes = null, long? sourceWriteTicks = null)
    {
        string path = Path.Combine(FolderFor(fileId), TrickplayIndex.FileName);
        try
        {
            if (!File.Exists(path)) return null;
            var index = TrickplayIndex.FromJson(File.ReadAllText(path));
            if (index is null || index.FileId != fileId) return null;
            if (sourceBytes is { } b && sourceWriteTicks is { } t && !index.Matches(b, t)) return null;
            for (int s = 0; s < index.SheetCount; s++)
                if (!File.Exists(Path.Combine(FolderFor(fileId), TrickplayIndex.SheetName(s)))) return null;
            return index;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"trickplay: the strip for file {fileId} could not be read ({ex.Message})");
            return null;
        }
    }

    /// <summary>Marks a strip as just used (it is the last to be pruned).</summary>
    public void Touch(long fileId)
    {
        string path = Path.Combine(FolderFor(fileId), TrickplayIndex.FileName);
        try { if (File.Exists(path)) File.SetLastWriteTimeUtc(path, _now()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"trickplay: could not mark strip {fileId} as used ({ex.Message})"); }
    }

    /// <summary>Every strip folder (finished or not) with its size and last use.</summary>
    public IReadOnlyList<TrickplayCacheEntry> Entries()
    {
        var list = new List<TrickplayCacheEntry>();
        if (!Directory.Exists(Root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            if (!long.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out long id)) continue;
            try
            {
                long bytes = 0;
                DateTime last = Directory.GetLastWriteTimeUtc(dir);
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var info = new FileInfo(f);
                    bytes += info.Length;
                    if (info.LastWriteTimeUtc > last) last = info.LastWriteTimeUtc;
                }
                list.Add(new TrickplayCacheEntry(id, bytes, last));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"trickplay: could not measure {dir} ({ex.Message})"); }
        }
        return list;
    }

    /// <summary>Deletes the least recently used strips until the cache fits <paramref name="budgetBytes"/>; logs before and after.</summary>
    public IReadOnlyList<long> Prune(long budgetBytes, IReadOnlyCollection<long> keep)
    {
        var entries = Entries();
        long before = entries.Sum(e => e.Bytes);
        var drop = TrickplayPrune.Plan(entries, budgetBytes, keep);
        if (drop.Count == 0) return drop;
        foreach (var id in drop) Delete(id);
        long after = Entries().Sum(e => e.Bytes);
        log.Line($"trickplay: cache {Mb(before)} over its budget of {Mb(budgetBytes)}: {drop.Count} least recently used strip(s) removed ({string.Join(", ", drop)}); now {Mb(after)}");
        return drop;
    }

    public void Delete(long fileId)
    {
        string dir = FolderFor(fileId);
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Warn($"trickplay: could not remove {dir} ({ex.Message})"); }
    }

    private static string Mb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
}
