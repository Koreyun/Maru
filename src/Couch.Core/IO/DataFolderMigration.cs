namespace Couch.Core.IO;

/// <summary>The few folder operations the data-folder migration needs; faked in tests.</summary>
public interface IFolderFileSystem
{
    bool DirectoryExists(string path);
    bool FileExists(string path);

    /// <summary>Every file under the folder, at any depth, as full paths.</summary>
    IEnumerable<string> EnumerateFiles(string directory);

    /// <summary>The folder's direct subfolders, as full paths.</summary>
    IEnumerable<string> EnumerateDirectories(string directory);

    /// <summary>Copies one file; never overwrites (throws if the target exists).</summary>
    void CopyFile(string from, string to);

    void CreateDirectory(string path);

    /// <summary>Renames a folder; throws if the target exists.</summary>
    void MoveDirectory(string from, string to);

    /// <summary>Deletes a folder and everything in it. Only ever used on the migration's own staging copy.</summary>
    void DeleteDirectory(string path);

    void WriteAllText(string path, string text);

    string ReadAllText(string path);
}

/// <summary>The real disk, through System.IO (portable .NET, no Windows calls).</summary>
public sealed class PhysicalFolderFileSystem : IFolderFileSystem
{
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
    public IEnumerable<string> EnumerateFiles(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories);
    public IEnumerable<string> EnumerateDirectories(string directory) => Directory.EnumerateDirectories(directory);
    public void CopyFile(string from, string to) => File.Copy(from, to, overwrite: false);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void MoveDirectory(string from, string to) => Directory.Move(from, to);
    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);
    public void WriteAllText(string path, string text) => File.WriteAllText(path, text);
    public string ReadAllText(string path) => File.ReadAllText(path);
}

/// <summary>What the migration decided, and what it did.</summary>
/// <param name="Copied">Relative paths copied (empty when nothing ran).</param>
/// <param name="Lines">Log lines, written by the caller once its log is open (in the new folder).</param>
public sealed record MigrationResult(bool Ran, bool Succeeded, IReadOnlyList<string> Copied, IReadOnlyList<string> Lines);

/// <summary>
/// Moving from Couch to Maru: the data folder %LOCALAPPDATA%\Couch becomes %LOCALAPPDATA%\Maru.
/// On the first start of the agent or the shell, if there is no Maru folder yet (or only the logs
/// a failed earlier try left) and there is a Couch folder, the files that matter are COPIED into
/// a staging folder beside it, which is then renamed to Maru in one step, so a half-done copy is
/// never taken for the real thing and two programs starting together cannot both win.
///
/// Rules: copy only, never move, never overwrite, never delete anything of Couch's (its folder
/// stays exactly as it was, so the old programs and a way back keep working). DPAPI-protected
/// keys.dat stays readable: it is copied for the same Windows user. Logs, the dry-run folder and
/// the session's short-lived markers are not copied; new logs start in the new folder.
/// </summary>
public static class DataFolderMigration
{
    /// <summary>The files carried over, relative to the data folder (SQLite's -wal and -shm with their database).</summary>
    public static readonly IReadOnlyList<string> Files =
    [
        "settings.json", "keys.dat",
        "library.db", "library.db-wal", "library.db-shm",
        "media.db", "media.db-wal", "media.db-shm",
        "tv-address.txt", "adbkey", "adbkey.pub",
        "state.json", "couch-layout.cfg", "desk-layout.cfg", "tv-only.cfg",
        "desk-snapshot.bin", "tv-snapshot.bin", "tv-snapshot.bin.boot", "windows.txt",
        // What the legacy-scripts guard paused, so the old scheduled tasks can be put back as they were.
        "legacy-tasks.json",
    ];

    /// <summary>The folders carried over whole: downloaded artwork, caches, and a libmpv put there by hand.</summary>
    public static readonly IReadOnlyList<string> Folders = ["artwork", "cache", "mpv"];

    /// <summary>The note left in the new folder saying what was copied from where.</summary>
    public const string NoteFile = "migrated-from-couch.txt";

    public static string NewFolder(string localAppData) => Path.Combine(localAppData, Brand.DataFolder);
    public static string OldFolder(string localAppData) => Path.Combine(localAppData, Brand.FormerDataFolder);

    /// <summary>Whether a migration is due, and why (or why not).</summary>
    public static (bool Due, string Reason) Decide(IFolderFileSystem fs, string localAppData)
    {
        string to = NewFolder(localAppData), from = OldFolder(localAppData);
        if (!fs.DirectoryExists(from))
            return (false, $"data folder: {to} (no {from} to carry over)");
        if (fs.DirectoryExists(to) && !OnlyLogs(fs, to))
            return (false, $"data folder: {to} (already there; {from} is left alone)");
        return (true, $"data folder: {to} is new and {from} exists: copying Couch's data over (Couch's folder is left as it is)");
    }

    /// <summary>The copies to make, as (from, relative path) pairs, for what exists in the old folder.</summary>
    public static IReadOnlyList<(string From, string Relative)> Plan(IFolderFileSystem fs, string localAppData)
    {
        string from = OldFolder(localAppData);
        var list = new List<(string, string)>();
        foreach (var f in Files)
        {
            string p = Path.Combine(from, f);
            if (fs.FileExists(p)) list.Add((p, f));
        }
        foreach (var d in Folders)
        {
            string dir = Path.Combine(from, d);
            if (!fs.DirectoryExists(dir)) continue;
            foreach (var p in fs.EnumerateFiles(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                list.Add((p, Path.GetRelativePath(from, p)));
        }
        return list;
    }

    /// <summary>
    /// Runs the migration if it is due. Never throws: a failure leaves Couch's folder untouched,
    /// removes the staging copy and says so; the next start tries again.
    /// </summary>
    public static MigrationResult Run(IFolderFileSystem fs, string localAppData, int processId, Func<DateTime>? now = null)
    {
        var lines = new List<string>();
        var (due, reason) = Decide(fs, localAppData);
        lines.Add(reason);
        if (!due) return new(false, true, [], lines);

        string to = NewFolder(localAppData), from = OldFolder(localAppData);
        string staging = Path.Combine(localAppData, $"{Brand.DataFolder}.migrating-{processId}");
        var copied = new List<string>();
        try
        {
            if (fs.DirectoryExists(staging)) fs.DeleteDirectory(staging);
            fs.CreateDirectory(staging);
            foreach (var (src, rel) in Plan(fs, localAppData))
            {
                string dst = Path.Combine(staging, rel);
                fs.CreateDirectory(Path.GetDirectoryName(dst)!);
                fs.CopyFile(src, dst);
                copied.Add(rel);
            }
            var top = copied.Where(c => !c.Contains(Path.DirectorySeparatorChar)).ToList();
            var inFolders = Folders.Select(f => (f, copied.Count(c => c.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Item2 > 0).Select(x => $"{x.f}\\ ({x.Item2} files)").ToList();
            string what = string.Join(", ", top.Concat(inFolders));
            lines.Add($"data folder: copied {copied.Count} files from {from}: {(what.Length > 0 ? what : "nothing to copy")}");

            // A note for whoever looks in the folder later. Written into staging, so it moves with the rest.
            fs.WriteAllText(Path.Combine(staging, NoteFile), $"Copied from {from} on {(now ?? (() => DateTime.Now))():yyyy-MM-dd HH:mm} when Couch became Maru.\r\n" +
                $"{from} was left exactly as it was; nothing there was moved or deleted.\r\n\r\n" + string.Join("\r\n", copied) + "\r\n");

            if (fs.DirectoryExists(to))
            {
                // Only logs are there (a failed earlier try, or another program's log opened first),
                // and an open log cannot be moved aside: copy the staged files in beside them, the note last.
                foreach (var p in fs.EnumerateFiles(staging).OrderBy(p => p.EndsWith(NoteFile, StringComparison.OrdinalIgnoreCase)))
                {
                    string dst = Path.Combine(to, Path.GetRelativePath(staging, p));
                    fs.CreateDirectory(Path.GetDirectoryName(dst)!);
                    if (!fs.FileExists(dst)) fs.CopyFile(p, dst);
                }
                fs.DeleteDirectory(staging);
                lines.Add($"data folder: now using {to} (it held only logs; they stay); {from} is still there, unchanged");
                return new(true, true, copied, lines);
            }
            try { fs.MoveDirectory(staging, to); }
            catch when (fs.DirectoryExists(to) && !OnlyLogs(fs, to))
            {
                // Another Maru program finished the same copy first: use its folder.
                fs.DeleteDirectory(staging);
                lines.Add($"data folder: another Maru program copied the data first; using {to}");
                return new(true, true, copied, lines);
            }
            lines.Add($"data folder: now using {to}; {from} is still there, unchanged");
            return new(true, true, copied, lines);
        }
        catch (Exception ex)
        {
            try { if (fs.DirectoryExists(staging)) fs.DeleteDirectory(staging); } catch { }
            lines.Add($"data folder: could not copy Couch's data ({ex.GetType().Name}: {ex.Message}); {from} is untouched, the next start tries again");
            return new(true, false, [], lines);
        }
    }

    /// <summary>The marker that says the one-time repair below has run.</summary>
    public const string RepairNoteFile = "repaired-from-couch.txt";

    /// <summary>
    /// The durable data the repair may fill in. Session files (state.json, the desk and TV
    /// snapshots, windows.txt, legacy-tasks.json) are left out on purpose: a stale one would make
    /// Maru think a session or a pause is still open, and restore the wrong things.
    /// </summary>
    public static readonly IReadOnlyList<string> RepairFiles =
        ["settings.json", "keys.dat", "library.db", "media.db", "tv-address.txt", "adbkey", "adbkey.pub"];

    /// <summary>
    /// Once, on a start after the migration: fills in what Maru is missing from Couch. Seen on
    /// 2026-11-15: the first copy took an older, partial Couch folder (no keys.dat or artwork,
    /// and settings without the game and film folders), so the folders' games and films vanished.
    ///
    /// Rules: never overwrite. A file Maru lacks is copied (a database with its -wal and -shm,
    /// and only when the database itself was missing, so a side file never meets the wrong
    /// database). A file in artwork\, cache\ or mpv\ that Maru lacks is copied. A top-level
    /// setting in Couch's settings.json that Maru's lacks is added; Maru's own values win. Couch's
    /// folder is only read. Never throws; on failure no marker is written and the next start tries again.
    /// </summary>
    public static MigrationResult Repair(IFolderFileSystem fs, string localAppData)
    {
        var lines = new List<string>();
        string to = NewFolder(localAppData), from = OldFolder(localAppData);
        string marker = Path.Combine(to, RepairNoteFile);
        if (!fs.DirectoryExists(from) || !fs.DirectoryExists(to) || fs.FileExists(marker))
            return new(false, true, [], lines);

        var done = new List<string>();
        try
        {
            foreach (var f in RepairFiles)
            {
                string src = Path.Combine(from, f), dst = Path.Combine(to, f);
                if (!fs.FileExists(src) || fs.FileExists(dst)) continue;
                fs.CopyFile(src, dst);
                done.Add(f);
                if (!f.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var side in new[] { f + "-wal", f + "-shm" })
                {
                    string s = Path.Combine(from, side), d = Path.Combine(to, side);
                    if (fs.FileExists(s) && !fs.FileExists(d)) { fs.CopyFile(s, d); done.Add(side); }
                }
            }
            foreach (var folder in Folders)
            {
                string dir = Path.Combine(from, folder);
                if (!fs.DirectoryExists(dir)) continue;
                int n = 0;
                foreach (var src in fs.EnumerateFiles(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string dst = Path.Combine(to, Path.GetRelativePath(from, src));
                    if (fs.FileExists(dst)) continue;
                    fs.CreateDirectory(Path.GetDirectoryName(dst)!);
                    fs.CopyFile(src, dst);
                    n++;
                }
                if (n > 0) done.Add($"{folder}\\ ({n} files)");
            }
            var added = MergeSettings(fs, Path.Combine(from, "settings.json"), Path.Combine(to, "settings.json"), lines);
            if (added.Count > 0) done.Add("settings: " + string.Join(", ", added));

            lines.Add(done.Count == 0
                ? $"data folder: checked {to} against {from}: nothing missing"
                : $"data folder: filled in what {to} was missing from {from} (nothing overwritten): {string.Join("; ", done)}");
            fs.WriteAllText(marker, $"Checked against {from} once, filling in only what was missing.\r\n" +
                (done.Count == 0 ? "Nothing was missing.\r\n" : string.Join("\r\n", done) + "\r\n"));
            return new(true, true, done, lines);
        }
        catch (Exception ex)
        {
            lines.Add($"data folder: could not fill in from {from} ({ex.GetType().Name}: {ex.Message}); the next start tries again");
            return new(true, false, done, lines);
        }
    }

    // Adds Couch's top-level settings that Maru's file lacks. Returns their names.
    private static List<string> MergeSettings(IFolderFileSystem fs, string couchFile, string maruFile, List<string> lines)
    {
        if (!fs.FileExists(couchFile) || !fs.FileExists(maruFile)) return [];
        System.Text.Json.Nodes.JsonObject? couch, maru;
        try
        {
            couch = System.Text.Json.Nodes.JsonNode.Parse(fs.ReadAllText(couchFile)) as System.Text.Json.Nodes.JsonObject;
            maru = System.Text.Json.Nodes.JsonNode.Parse(fs.ReadAllText(maruFile)) as System.Text.Json.Nodes.JsonObject;
        }
        catch (Exception ex)
        {
            lines.Add($"data folder: settings not merged (could not read one of the files: {ex.Message})");
            return [];
        }
        if (couch is null || maru is null) return [];
        var missing = couch.Where(kv => !maru.ContainsKey(kv.Key)).Select(kv => kv.Key).ToList();
        if (missing.Count == 0) return [];
        foreach (var key in missing) maru[key] = couch[key]?.DeepClone();
        fs.WriteAllText(maruFile, maru.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return missing;
    }

    // A folder that holds nothing but logs\ was made by a log opened before (or after a failed) migration.
    private static bool OnlyLogs(IFolderFileSystem fs, string folder) =>
        fs.EnumerateFiles(folder).All(p => Path.GetRelativePath(folder, p).StartsWith("logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        && fs.EnumerateDirectories(folder).All(d => string.Equals(Path.GetFileName(d), "logs", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Which folder stands in for %LOCALAPPDATA% (isolated test copies only): MARU_DATA_ROOT, or
/// COUCH_DATA_ROOT from before the rename, or else the real %LOCALAPPDATA%.
/// </summary>
public static class DataRoot
{
    public const string Variable = "MARU_DATA_ROOT";
    public const string FormerVariable = "COUCH_DATA_ROOT";

    public static string Resolve(Func<string, string?> environment, string localAppData)
    {
        foreach (var name in new[] { Variable, FormerVariable })
            if (environment(name) is { Length: > 0 } root) return Path.GetFullPath(root);
        return localAppData;
    }
}
