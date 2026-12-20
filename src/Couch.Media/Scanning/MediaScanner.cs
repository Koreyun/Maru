using Couch.Core.Logging;
using Couch.Core.Shares;
using Serilog;

namespace Couch.Media.Scanning;

/// <summary>A file the library already knows, as it was at the last scan.</summary>
public sealed record KnownFile(string Path, long Size, DateTime LastWriteUtc);

public sealed record ScanResult(
    IReadOnlyList<MediaFileInfo> Added,
    IReadOnlyList<MediaFileInfo> Changed,
    IReadOnlyList<string> Removed,
    int Unchanged,
    IReadOnlyList<string> MissingFolders)
{
    public bool HasChanges => Added.Count > 0 || Changed.Count > 0 || Removed.Count > 0;
}

/// <summary>
/// How long a network share may take (settings ShareTimeoutSeconds and ShareScanTimeoutMinutes):
/// to say whether a folder is there, and to list it. A share that takes longer is left as it
/// was, like one that is not connected. <paramref name="IsShare"/> tells a share (Core
/// ShareRules.IsShare); local folders are asked without a limit, as before.
/// </summary>
public sealed record ShareLimits(Func<string, bool> IsShare, TimeSpan Answer, TimeSpan Listing)
{
    public static readonly ShareLimits Default = new(p => ShareRules.IsShare(p), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(10));

    /// <summary>
    /// Runs a call on a share within a time limit: true when it finished. Default: on a worker,
    /// waited for at most the limit (the worker is left to finish on its own). Tests run calls in
    /// place, so a busy machine's thread pool can never make a quick call count as late.
    /// </summary>
    public Func<Action, TimeSpan, bool>? Run { get; init; }

    /// <summary>Runs <paramref name="work"/> within <paramref name="limit"/> (<see cref="Run"/>, or on a worker).</summary>
    public bool Within(Action work, TimeSpan limit)
    {
        if (Run is { } run) return run(work, limit);
        var task = Task.Run(work);
        try { return task.Wait(limit); }
        catch (AggregateException) { return true; }
    }
}

/// <summary>
/// Walks the media folders and compares what is there with what the library knows, by path,
/// size and last-write time. Nothing is opened or hashed, so a rescan of a large library is
/// a folder listing.
/// A media folder that cannot be reached (a NAS that is asleep, a USB drive unplugged) is
/// reported as missing, and its files are NOT counted as removed: losing a whole library's
/// watched state because a drive was off would be worse than a stale entry. A network share
/// that does not answer in time (<see cref="ShareLimits"/>), or a folder that fails part-way
/// through its listing, is missing in the same way: nothing under it counts as removed.
/// </summary>
public sealed class MediaScanner(IMediaFileSystem files, ILogger log, ShareLimits? shares = null)
{
    private readonly ShareLimits _shares = shares ?? ShareLimits.Default;

    public ScanResult Scan(IEnumerable<string> folders, IReadOnlyCollection<KnownFile> known)
    {
        var roots = folders.Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(NormalizeFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var knownByPath = new Dictionary<string, KnownFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in known) knownByPath[k.Path] = k;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = new List<MediaFileInfo>();
        var changed = new List<MediaFileInfo>();
        var missing = new List<string>();
        int unchanged = 0;

        foreach (var root in roots)
        {
            if (List(root) is not { } listed)
            {
                missing.Add(root);
                continue;
            }

            foreach (var file in listed)
            {
                if (!VideoFiles.IsVideo(file.Path)) continue;
                if (!seen.Add(file.Path)) continue; // nested media folders list a file twice

                if (!knownByPath.TryGetValue(file.Path, out var before))
                {
                    added.Add(file);
                }
                else if (before.Size != file.Size || !SameTime(before.LastWriteUtc, file.LastWriteUtc))
                {
                    changed.Add(file);
                }
                else
                {
                    unchanged++;
                }
            }
        }

        // A media folder that held several films, none of which is there now: another disk given the
        // same letter, most likely, with or without videos of its own (the last film or two deleted
        // by hand still go). Files whose own folders are gone too are kept, not removed.
        var foreign = roots.Where(r => !missing.Contains(r, StringComparer.OrdinalIgnoreCase)
                && known.Count(k => IsUnder(k.Path, r)) >= ForeignAtLeast && !known.Any(k => IsUnder(k.Path, r) && seen.Contains(k.Path)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in foreign)
            log.Warn($"media: none of the films known in {r} is there now; it may be another disk with the same letter, so files whose folders are gone are kept");
        _foreign = foreign;

        var removed = new List<string>();
        int kept = 0;
        var silentShares = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in known)
        {
            if (seen.Contains(k.Path)) continue;
            bool underReachableRoot = roots.Any(r => IsUnder(k.Path, r) && !missing.Contains(r, StringComparer.OrdinalIgnoreCase));
            bool underMissingRoot = missing.Any(r => IsUnder(k.Path, r));
            // A file outside every configured folder (the folder was taken out of the settings)
            // is removed; a file under an unreachable folder is kept.
            if (!underReachableRoot && underMissingRoot) continue;
            // Under a reachable folder, a file is removed only when the scan could see it is gone:
            // a folder skipped as access-denied, or a junction to a disk that is off, hides its files
            // from the listing, and removing them would wipe their watched state and resume points.
            if (underReachableRoot && !SeenGone(k.Path, roots, silentShares)) { kept++; continue; }
            removed.Add(k.Path);
        }

        log.Line($"media: scanned {roots.Count} folder(s): {added.Count} new, {changed.Count} changed, {removed.Count} removed, {unchanged} unchanged" +
                 (missing.Count > 0 ? $", {missing.Count} folder(s) unreachable" : "") +
                 (kept > 0 ? $", {kept} not seen but kept (their folder could not be listed)" : ""));
        return new ScanResult(added, changed, removed, unchanged, missing);
    }

    /// <summary>
    /// True when the file is really gone: it does not exist, and the nearest folder above it that
    /// does exist (up to its media folder) can be listed. A deleted film folder counts as gone;
    /// a folder that exists but cannot be listed does not, and neither does anything on a share
    /// that stops answering or is offline: there every check runs under the share's answer time,
    /// and a share that misses it once is not asked again in this scan.
    /// </summary>
    private bool SeenGone(string path, IReadOnlyList<string> roots, HashSet<string> silentShares)
    {
        string? root = roots.Where(r => IsUnder(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();
        if (root is null) return true;
        if (!_shares.IsShare(root)) return Gone(path, root);
        if (silentShares.Contains(root)) return false;
        bool? gone = null;
        if (_shares.Within(() => gone = Gone(path, root), _shares.Answer) && gone is { } answer) return answer;
        silentShares.Add(root);
        log.Warn($"media: share {root} stopped answering while missing files were checked; they are kept as they were");
        return false;
    }

    private HashSet<string> _foreign = [];

    /// <summary>Known files a folder must have held before an empty listing is taken for another disk.</summary>
    internal const int ForeignAtLeast = 3;

    private bool Gone(string path, string root)
    {
        try
        {
            if (files.FileExists(path)) return false;
            string? dir = Path.GetDirectoryName(path);
            while (dir is not null && IsUnder(dir, root) && !Same(dir, root))
            {
                if (files.DirectoryExists(dir)) return files.CanList(dir);
                dir = Path.GetDirectoryName(dir);
            }
            // Up to the media folder itself: gone only if it can still be listed now, and holds
            // something of what was known there.
            return !_foreign.Contains(root) && files.CanList(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The files under a root, or null (logged) when it cannot be reached or listed in time.</summary>
    private IReadOnlyList<MediaFileInfo>? List(string root)
    {
        bool share = _shares.IsShare(root);
        if (share)
        {
            var state = ShareProbe.Check(root, files.DirectoryExists, _shares.Answer, _shares.Run);
            if (state != ShareState.Reachable)
            {
                log.Warn(state == ShareState.TimedOut
                    ? $"media: share {root} did not answer within {_shares.Answer.TotalSeconds:0} s; its files are kept as they were"
                    : $"media: share {root} is not connected; its files are kept as they were");
                return null;
            }
        }
        else if (!files.DirectoryExists(root))
        {
            log.Warn($"media: folder {root} cannot be reached; its files are kept as they were");
            return null;
        }

        if (!share) return Listing(root);
        // A share can stop answering part-way: the listing runs on a worker with a time limit.
        IReadOnlyList<MediaFileInfo>? listed = null;
        if (!_shares.Within(() => listed = Listing(root), _shares.Listing))
        {
            log.Warn($"media: share {root} took longer than {_shares.Listing.TotalMinutes:0} min to list; its files are kept as they were and it is looked at again later");
            return null;
        }
        return listed;
    }

    private IReadOnlyList<MediaFileInfo>? Listing(string root)
    {
        try { return files.EnumerateFiles(root).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Half a listing must not read as files removed.
            log.Warn($"media: folder {root} could not be listed ({ex.GetType().Name}: {ex.Message}); its files are kept as they were");
            return null;
        }
    }

    // File systems store times at different precision (FAT: 2 s, SMB can round); a sub-second
    // difference is not a change.
    private static bool SameTime(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) < 1;

    internal static string NormalizeFolder(string folder)
    {
        var f = Environment.ExpandEnvironmentVariables(folder.Trim()).Replace('/', '\\');
        return f.Length > 3 ? f.TrimEnd('\\', '/') : f;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    internal static bool IsUnder(string path, string root)
    {
        var r = root.TrimEnd('\\', '/');
        return path.Length > r.Length
            && path.StartsWith(r, StringComparison.OrdinalIgnoreCase)
            && (path[r.Length] == '\\' || path[r.Length] == '/');
    }
}
