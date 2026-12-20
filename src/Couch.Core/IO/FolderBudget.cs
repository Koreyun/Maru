namespace Couch.Core.IO;

/// <summary>
/// Keeps one of Maru's cache folders within a size budget, so Maru never fills the disk by
/// itself: over the budget, the files used longest ago go first (a file's last-write time is when
/// it was last used: the caches touch a file when they read it), never one in <c>keep</c>. A
/// half-written leftover (".part", ".tmp") older than <see cref="LeftoverAge"/> goes whatever the
/// budget. A file in use is skipped (the next trim takes it). Only the folder's own files, never
/// below it. Uses the disk directly (portable System.IO).
/// </summary>
public static class FolderBudget
{
    public static readonly TimeSpan LeftoverAge = TimeSpan.FromHours(1);

    /// <summary>The files removed, oldest first; nothing when the folder is missing or within budget.</summary>
    public static IReadOnlyList<string> Trim(string directory, long budgetBytes, IReadOnlyCollection<string>? keep = null, DateTime? utcNow = null)
    {
        var removed = new List<string>();
        if (!Directory.Exists(directory)) return removed;
        var now = utcNow ?? DateTime.UtcNow;
        var kept = new HashSet<string>((keep ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var files = new DirectoryInfo(directory).GetFiles().ToList();
        foreach (var f in files.Where(f => (f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                                            && now - f.LastWriteTimeUtc > LeftoverAge).ToList())
            if (Remove(f)) { removed.Add(f.FullName); files.Remove(f); }
        long total = files.Sum(f => f.Length);
        foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= budgetBytes) break;
            if (kept.Contains(f.FullName)) continue;
            long size = f.Length;
            if (Remove(f)) { total -= size; removed.Add(f.FullName); }
        }
        return removed;
    }

    /// <summary>Marks a file as just used (its last-write time), so it is the last a trim removes. Quiet when it cannot.</summary>
    public static void Touch(string file, DateTime? utcNow = null)
    {
        try { File.SetLastWriteTimeUtc(file, utcNow ?? DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Remove(FileInfo f)
    {
        try { f.Delete(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
