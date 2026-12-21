using Couch.Core.IO;

namespace Couch.Tests.IO;

/// <summary>Couch's data folder carried over to Maru's: on a fake disk (and one real temp folder), never the real profile.</summary>
public class DataFolderMigrationTests
{
    private const string Local = @"C:\Users\me\AppData\Local";
    private static readonly string Old = Path.Combine(Local, "Couch"), New = Path.Combine(Local, "Maru");

    /// <summary>Files by full path; folders are implied by their files, plus the empty ones created.</summary>
    private sealed class FakeFolders : IFolderFileSystem
    {
        public readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Deleted = [];
        public string? FailCopyOf;
        public Action? BeforeMove;

        public void Add(string path, string text = "x") { Files[path] = text; MakeParents(path); }
        private void MakeParents(string path)
        {
            for (string? d = Path.GetDirectoryName(path); d is not null && d.Length > Local.Length; d = Path.GetDirectoryName(d)) Dirs.Add(d);
        }
        private static bool Under(string path, string dir) => path.StartsWith(dir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);

        public bool DirectoryExists(string path) => Dirs.Contains(path);
        public bool FileExists(string path) => Files.ContainsKey(path);
        public IEnumerable<string> EnumerateFiles(string directory) => Files.Keys.Where(k => Under(k, directory)).ToList();
        public IEnumerable<string> EnumerateDirectories(string directory) =>
            Dirs.Where(d => string.Equals(Path.GetDirectoryName(d), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        public void CopyFile(string from, string to)
        {
            if (string.Equals(from, FailCopyOf, StringComparison.OrdinalIgnoreCase)) throw new IOException("in use");
            if (Files.ContainsKey(to)) throw new IOException("exists");
            if (!Dirs.Contains(Path.GetDirectoryName(to)!)) throw new DirectoryNotFoundException(to);
            Files[to] = Files[from];
        }
        public void CreateDirectory(string path) { Dirs.Add(path); MakeParents(path + @"\x"); }
        public void MoveDirectory(string from, string to)
        {
            BeforeMove?.Invoke();
            if (Dirs.Contains(to)) throw new IOException("target exists");
            foreach (var f in Files.Keys.Where(k => Under(k, from)).ToList()) { Files[to + f[from.Length..]] = Files[f]; Files.Remove(f); }
            foreach (var d in Dirs.Where(d => Under(d, from) || string.Equals(d, from, StringComparison.OrdinalIgnoreCase)).ToList()) { Dirs.Remove(d); Dirs.Add(to + d[from.Length..]); }
        }
        public void DeleteDirectory(string path)
        {
            Deleted.Add(path);
            foreach (var f in Files.Keys.Where(k => Under(k, path)).ToList()) Files.Remove(f);
            Dirs.RemoveWhere(d => Under(d, path) || string.Equals(d, path, StringComparison.OrdinalIgnoreCase));
        }
        public void WriteAllText(string path, string text) => Files[path] = text;
        public string ReadAllText(string path) => Files[path];
    }

    // Seen on 2026-11-15: Maru got an early, partial copy; Couch later had the real data.
    private static FakeFolders PartialMaru()
    {
        var fs = CouchInstall();
        fs.Files[Path.Combine(Old, "settings.json")] = """{ "theme": "Dark", "gameFolders": ["D:\\games"], "mediaFolders": ["D:\\movies"] }""";
        fs.Add(Path.Combine(Old, "library.db-wal"), "old wal");
        fs.Add(Path.Combine(Old, "legacy-tasks.json"), "stale record");
        fs.Add(Path.Combine(New, "settings.json"), """{ "theme": "Midnight" }""");
        fs.Add(Path.Combine(New, "library.db"), "maru's library");
        fs.Add(Path.Combine(New, "artwork", "123", "cover.jpg"), "maru's cover");
        return fs;
    }

    [Fact]
    public void Repair_fills_in_what_Maru_is_missing_and_overwrites_nothing()
    {
        var fs = PartialMaru();
        var couchBefore = fs.Files.Where(f => f.Key.StartsWith(Old + @"\")).ToDictionary(f => f.Key, f => f.Value);

        var r = DataFolderMigration.Repair(fs, Local);

        Assert.True(r.Ran);
        Assert.True(r.Succeeded);
        Assert.Equal("old keys.dat", fs.Files[Path.Combine(New, "keys.dat")]);
        Assert.Equal("old media.db", fs.Files[Path.Combine(New, "media.db")]);
        Assert.True(fs.FileExists(Path.Combine(New, "cache", "blur", "a.png")));
        Assert.True(fs.FileExists(Path.Combine(New, "mpv", "libmpv-2.dll")));
        // Maru's own files win.
        Assert.Equal("maru's library", fs.Files[Path.Combine(New, "library.db")]);
        Assert.Equal("maru's cover", fs.Files[Path.Combine(New, "artwork", "123", "cover.jpg")]);
        // Couch is only read.
        Assert.Equal(couchBefore, fs.Files.Where(f => f.Key.StartsWith(Old + @"\")).ToDictionary(f => f.Key, f => f.Value));
        Assert.True(fs.FileExists(Path.Combine(New, DataFolderMigration.RepairNoteFile)));
        Assert.Contains(r.Lines, l => l.Contains("keys.dat") && l.Contains("nothing overwritten"));
    }

    [Fact]
    public void Repair_adds_missing_settings_and_keeps_Maru_values()
    {
        var fs = PartialMaru();
        DataFolderMigration.Repair(fs, Local);
        var json = System.Text.Json.Nodes.JsonNode.Parse(fs.Files[Path.Combine(New, "settings.json")])!.AsObject();
        Assert.Equal("Midnight", (string?)json["theme"]);
        Assert.Equal(@"D:\games", (string?)json["gameFolders"]![0]);
        Assert.Equal(@"D:\movies", (string?)json["mediaFolders"]![0]);
    }

    [Fact]
    public void Repair_never_puts_a_wal_beside_a_different_database_or_brings_back_session_files()
    {
        var fs = PartialMaru();
        DataFolderMigration.Repair(fs, Local);
        Assert.False(fs.FileExists(Path.Combine(New, "library.db-wal")));
        Assert.False(fs.FileExists(Path.Combine(New, "legacy-tasks.json")));
        Assert.False(fs.FileExists(Path.Combine(New, "state.json")));
    }

    [Fact]
    public void Repair_runs_once()
    {
        var fs = PartialMaru();
        Assert.True(DataFolderMigration.Repair(fs, Local).Ran);
        fs.Files.Remove(Path.Combine(New, "keys.dat"));
        var second = DataFolderMigration.Repair(fs, Local);
        Assert.False(second.Ran);
        Assert.False(fs.FileExists(Path.Combine(New, "keys.dat")));
    }

    [Fact]
    public void Repair_after_a_fresh_migration_finds_nothing_missing()
    {
        var fs = CouchInstall();
        DataFolderMigration.Run(fs, Local, 42);
        var r = DataFolderMigration.Repair(fs, Local);
        Assert.True(r.Ran);
        Assert.Empty(r.Copied);
        Assert.Contains(r.Lines, l => l.Contains("nothing missing"));
    }

    [Fact]
    public void A_failed_repair_writes_no_marker_so_the_next_start_tries_again()
    {
        var fs = PartialMaru();
        fs.FailCopyOf = Path.Combine(Old, "keys.dat");
        var r = DataFolderMigration.Repair(fs, Local);
        Assert.False(r.Succeeded);
        Assert.False(fs.FileExists(Path.Combine(New, DataFolderMigration.RepairNoteFile)));
    }

    [Fact]
    public void Unreadable_settings_are_left_alone()
    {
        var fs = PartialMaru();
        fs.Files[Path.Combine(New, "settings.json")] = "{ not json";
        var r = DataFolderMigration.Repair(fs, Local);
        Assert.True(r.Succeeded);
        Assert.Equal("{ not json", fs.Files[Path.Combine(New, "settings.json")]);
        Assert.Contains(r.Lines, l => l.Contains("settings not merged"));
    }

    private static FakeFolders CouchInstall()
    {
        var fs = new FakeFolders();
        foreach (var f in new[] { "settings.json", "keys.dat", "library.db", "media.db", "tv-address.txt", "adbkey", "adbkey.pub", "state.json", "couch-layout.cfg" })
            fs.Add(Path.Combine(Old, f), "old " + f);
        fs.Add(Path.Combine(Old, "artwork", "123", "cover.jpg"));
        fs.Add(Path.Combine(Old, "cache", "blur", "a.png"));
        fs.Add(Path.Combine(Old, "mpv", "libmpv-2.dll"));
        fs.Add(Path.Combine(Old, "logs", "couch-20261115.log"));
        fs.Add(Path.Combine(Old, "dry-run", "state.json"));
        fs.Add(Path.Combine(Old, "splash.on"));
        fs.Add(Path.Combine(Old, "curtain.log"));
        return fs;
    }

    [Fact]
    public void Couch_data_is_copied_and_Couch_is_left_exactly_as_it_was()
    {
        var fs = CouchInstall();
        var before = fs.Files.Where(f => f.Key.StartsWith(Old + @"\")).ToDictionary(f => f.Key, f => f.Value);

        var r = DataFolderMigration.Run(fs, Local, 42, () => new DateTime(2026, 11, 15, 21, 30, 0));

        Assert.True(r.Ran);
        Assert.True(r.Succeeded);
        foreach (var f in new[] { "settings.json", "keys.dat", "library.db", "media.db", "tv-address.txt", "adbkey", "adbkey.pub", "state.json", "couch-layout.cfg" })
            Assert.Equal("old " + f, fs.Files[Path.Combine(New, f)]);
        Assert.True(fs.FileExists(Path.Combine(New, "artwork", "123", "cover.jpg")));
        Assert.True(fs.FileExists(Path.Combine(New, "cache", "blur", "a.png")));
        Assert.True(fs.FileExists(Path.Combine(New, "mpv", "libmpv-2.dll")));
        // Every file of Couch's is still there with the same contents; nothing of Couch's was deleted.
        Assert.Equal(before, fs.Files.Where(f => f.Key.StartsWith(Old + @"\")).ToDictionary(f => f.Key, f => f.Value));
        Assert.DoesNotContain(fs.Deleted, d => d.StartsWith(Old, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(r.Lines, l => l.Contains("copied 12 files") && l.Contains("settings.json") && l.Contains(@"artwork\ (1 files)"));
        Assert.Contains("Couch became Maru", fs.Files[Path.Combine(New, DataFolderMigration.NoteFile)]);
        Assert.DoesNotContain(fs.Dirs, d => d.Contains(".migrating-"));
    }

    [Fact]
    public void Logs_markers_and_the_dry_run_folder_are_not_copied()
    {
        var fs = CouchInstall();
        DataFolderMigration.Run(fs, Local, 42);
        Assert.False(fs.DirectoryExists(Path.Combine(New, "dry-run")));
        Assert.False(fs.FileExists(Path.Combine(New, "logs", "couch-20261115.log")));
        Assert.False(fs.FileExists(Path.Combine(New, "splash.on")));
        Assert.False(fs.FileExists(Path.Combine(New, "curtain.log")));
    }

    [Fact]
    public void Nothing_happens_without_a_Couch_folder()
    {
        var fs = new FakeFolders();
        var r = DataFolderMigration.Run(fs, Local, 42);
        Assert.False(r.Ran);
        Assert.Empty(fs.Files);
        Assert.Contains("no " + Old, r.Lines[0]);
    }

    [Fact]
    public void An_existing_Maru_folder_is_never_touched()
    {
        var fs = CouchInstall();
        fs.Add(Path.Combine(New, "settings.json"), "maru's own");
        var r = DataFolderMigration.Run(fs, Local, 42);
        Assert.False(r.Ran);
        Assert.Equal("maru's own", fs.Files[Path.Combine(New, "settings.json")]);
        Assert.False(fs.FileExists(Path.Combine(New, "keys.dat")));
        Assert.Contains("already there", r.Lines[0]);
    }

    [Fact]
    public void A_Maru_folder_holding_only_logs_still_gets_the_data_and_keeps_its_logs()
    {
        // The installer's hook (or another program) opened the log in Maru\ before the first start.
        var fs = CouchInstall();
        fs.Add(Path.Combine(New, "logs", "maru-20261115.log"), "install hook");
        var r = DataFolderMigration.Run(fs, Local, 42);
        Assert.True(r.Ran && r.Succeeded);
        Assert.Equal("old settings.json", fs.Files[Path.Combine(New, "settings.json")]);
        Assert.Equal("install hook", fs.Files[Path.Combine(New, "logs", "maru-20261115.log")]);
        Assert.DoesNotContain(fs.Deleted, d => string.Equals(d, New, StringComparison.OrdinalIgnoreCase));
        Assert.True(fs.FileExists(Path.Combine(New, DataFolderMigration.NoteFile)));
    }

    [Fact]
    public void A_failed_copy_leaves_no_Maru_folder_so_the_next_start_tries_again()
    {
        var fs = CouchInstall();
        fs.FailCopyOf = Path.Combine(Old, "library.db");
        var r = DataFolderMigration.Run(fs, Local, 42);
        Assert.True(r.Ran);
        Assert.False(r.Succeeded);
        Assert.False(fs.DirectoryExists(New));
        Assert.DoesNotContain(fs.Dirs, d => d.Contains(".migrating-"));
        Assert.Contains(r.Lines, l => l.Contains("could not copy") && l.Contains("next start tries again"));

        fs.FailCopyOf = null;
        Assert.True(DataFolderMigration.Run(fs, Local, 43).Succeeded);
        Assert.Equal("old library.db", fs.Files[Path.Combine(New, "library.db")]);
    }

    [Fact]
    public void When_another_program_finished_first_its_folder_is_used()
    {
        var fs = CouchInstall();
        // The other program's rename lands just before ours.
        fs.BeforeMove = () =>
        {
            fs.BeforeMove = null;
            fs.Add(Path.Combine(New, "settings.json"), "the other program's copy");
        };
        var r = DataFolderMigration.Run(fs, Local, 42);
        Assert.Equal("the other program's copy", fs.Files[Path.Combine(New, "settings.json")]);
        Assert.True(r.Succeeded);
        Assert.Contains(r.Lines, l => l.Contains("another Maru program copied the data first"));
        Assert.DoesNotContain(fs.Dirs, d => d.Contains(".migrating-"));
    }

    [Fact]
    public void The_legacy_guards_record_of_paused_tasks_is_carried_over()
    {
        // Without it, the old scheduled tasks the guard paused could not be put back as they were.
        var fs = CouchInstall();
        fs.Add(Path.Combine(Old, "legacy-tasks.json"), "paused");
        DataFolderMigration.Run(fs, Local, 42);
        Assert.Equal("paused", fs.Files[Path.Combine(New, "legacy-tasks.json")]);
    }

    [Fact]
    public void Sqlite_side_files_travel_with_their_database()
    {
        var fs = CouchInstall();
        fs.Add(Path.Combine(Old, "library.db-wal"));
        fs.Add(Path.Combine(Old, "library.db-shm"));
        DataFolderMigration.Run(fs, Local, 42);
        Assert.True(fs.FileExists(Path.Combine(New, "library.db-wal")));
        Assert.True(fs.FileExists(Path.Combine(New, "library.db-shm")));
    }

    [Fact]
    public void The_real_disk_copy_works_in_a_temp_folder()
    {
        string root = Path.Combine(Path.GetTempPath(), "maru-migration-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string old = Path.Combine(root, "Couch");
            Directory.CreateDirectory(Path.Combine(old, "artwork", "1"));
            File.WriteAllText(Path.Combine(old, "settings.json"), "{}");
            File.WriteAllText(Path.Combine(old, "artwork", "1", "a.jpg"), "jpg");
            var r = DataFolderMigration.Run(new PhysicalFolderFileSystem(), root, Environment.ProcessId);
            Assert.True(r.Succeeded);
            Assert.Equal("{}", File.ReadAllText(Path.Combine(root, "Maru", "settings.json")));
            Assert.Equal("jpg", File.ReadAllText(Path.Combine(root, "Maru", "artwork", "1", "a.jpg")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(old, "settings.json")));
            Assert.Empty(Directory.GetDirectories(root, "Maru.migrating-*"));
            // A second start does nothing.
            Assert.False(DataFolderMigration.Run(new PhysicalFolderFileSystem(), root, Environment.ProcessId).Ran);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Theory]
    [InlineData("D:\\maru", null, "D:\\maru")]
    [InlineData(null, "D:\\couch", "D:\\couch")]
    [InlineData("D:\\maru", "D:\\couch", "D:\\maru")]
    [InlineData(null, null, Local)]
    [InlineData("", "", Local)]
    public void The_data_root_override_accepts_the_new_and_the_old_name(string? maru, string? couch, string expected)
    {
        var env = new Dictionary<string, string?> { ["MARU_DATA_ROOT"] = maru, ["COUCH_DATA_ROOT"] = couch };
        Assert.Equal(expected, DataRoot.Resolve(n => env.GetValueOrDefault(n), Local));
    }

    [Fact]
    public void The_app_paths_are_in_the_Maru_folder() =>
        Assert.Equal(Path.Combine(Local, "Maru", "logs"), new AppPaths(Local).LogDirectory);
}
