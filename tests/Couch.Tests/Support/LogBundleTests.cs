using System.IO.Compression;
using Couch.Core.IO;
using Couch.Core.Support;

namespace Couch.Tests.Support;

public class LogBundleTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 21, 30, 0, DateTimeKind.Utc);
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local");
    private readonly FakeSource _source = new();

    private sealed class FakeSource : ILogBundleSource
    {
        public Dictionary<string, (string Text, DateTime Written)> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string path, string text, DateTime written) => Files[path] = (text, written);

        public IReadOnlyList<LogCandidate> ListFiles(string directory) => Files
            .Where(f => string.Equals(Path.GetDirectoryName(f.Key), directory, StringComparison.OrdinalIgnoreCase))
            .Select(f => new LogCandidate(f.Key, f.Value.Written, f.Value.Text.Length))
            .ToArray();

        public bool FileExists(string path) => Files.ContainsKey(path);

        public string ReadText(string path) =>
            Unreadable.Contains(path) ? throw new IOException("in use") : Files[path].Text;
    }

    private string Log(string name) => Path.Combine(_paths.LogDirectory, name);

    private LogBundleResult Collect(IReadOnlyList<(string, string)>? checks = null, string? tv = "192.168.1.50:5555") =>
        new LogBundle(_source, _paths).Collect(Now, LogBundle.DefaultDays, checks ?? [], new Redactor(tv, @"C:\Users\test"));

    // ---- which files ----

    [Fact]
    public void Only_logs_from_the_last_days_are_chosen_oldest_first()
    {
        var files = new[]
        {
            new LogCandidate(Log("couch-20261115.log"), Now.AddHours(-1), 10),
            new LogCandidate(Log("couch-20261101.log"), Now.AddDays(-14), 10),
            new LogCandidate(Log("couch-20261110.log"), Now.AddDays(-5), 10),
            new LogCandidate(Log("notes.txt"), Now.AddDays(-2), 10),
            new LogCandidate(Log("crash.dmp"), Now, 10),
        };
        var chosen = LogBundle.SelectLogs(files, Now, 7).Select(f => Path.GetFileName(f.Path));
        Assert.Equal(["couch-20261110.log", "notes.txt", "couch-20261115.log"], chosen);
    }

    [Fact]
    public void The_bundle_has_logs_curtain_settings_checks_and_a_readme()
    {
        _source.Add(Log("couch-20261115.log"), "today", Now);
        _source.Add(Log("couch-20261001.log"), "long ago", Now.AddDays(-40));
        _source.Add(Path.Combine(_paths.DataDirectory, "curtain.log"), "curtain", Now);
        _source.Add(Path.Combine(_paths.DataDirectory, "dry-run", "curtain.log"), "dry curtain", Now);
        _source.Add(_paths.SettingsFile, "{ \"TvHdmiPort\": 2 }", Now);

        var names = Collect([("displays", "two screens")]).Entries.Select(e => e.Name).ToArray();

        Assert.Equal(
            ["README.txt", "logs/couch-20261115.log", "curtain.log", "dry-run/curtain.log", "settings.json", "checks/displays.txt"],
            names);
    }

    [Fact]
    public void Private_files_are_never_included()
    {
        foreach (var name in new[] { "tv-address.txt", "adbkey", "adbkey.pub", "library.db", "state.json" })
            _source.Add(Path.Combine(_paths.DataDirectory, name), "secret", Now);
        _source.Add(Path.Combine(_paths.LogDirectory, "adbkey"), "secret", Now);

        var entries = Collect().Entries;

        Assert.DoesNotContain(entries, e => e.Name.Contains("adbkey") || e.Name.Contains("tv-address") || e.Name.EndsWith(".db"));
        Assert.DoesNotContain(entries, e => e.Text == "secret");
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_listed_as_left_out()
    {
        _source.Add(Log("couch-20261115.log"), "today", Now);
        _source.Unreadable.Add(Log("couch-20261115.log"));

        var result = Collect();

        Assert.Contains(result.Skipped, s => s.StartsWith("logs/couch-20261115.log"));
        Assert.Contains("Left out:", result.Entries[0].Text);
    }

    [Fact]
    public void The_readme_says_nothing_was_uploaded()
    {
        var readme = Collect().Entries[0];
        Assert.Equal("README.txt", readme.Name);
        Assert.Contains("Nothing was uploaded", readme.Text);
    }

    [Fact]
    public void The_read_only_checks_never_include_an_action()
    {
        Assert.Equal(["settings", "displays", "hdr", "audio", "controller", "idle", "tv"], LogBundle.ReadOnlyChecks);
        Assert.DoesNotContain("windows", LogBundle.ReadOnlyChecks); // window titles are private
    }

    [Fact]
    public void The_zip_holds_every_entry()
    {
        var entries = new[] { new BundleEntry("README.txt", "hello"), new BundleEntry("logs/a.log", "line ä") };
        using var ms = new MemoryStream();
        LogBundle.WriteZip(ms, entries);
        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.Equal(["README.txt", "logs/a.log"], zip.Entries.Select(e => e.FullName));
        using var r = new StreamReader(zip.GetEntry("logs/a.log")!.Open());
        Assert.Equal("line ä", r.ReadToEnd());
    }

    [Fact]
    public void Zip_name_has_the_date_and_time()
    {
        Assert.Equal("Maru logs 2026-11-15 2130.zip", LogBundle.ZipName(new DateTime(2026, 11, 15, 21, 30, 0)));
    }

    // ---- redaction ----

    [Fact]
    public void The_tv_address_is_taken_out_of_logs_and_checks()
    {
        _source.Add(Log("couch-20261115.log"), "tv: connected to 192.168.1.50:5555\nping 192.168.1.50: 3 ms\nother 192.168.1.500", Now);

        var result = Collect([("tv", "address: 192.168.1.50:5555  (from C:\\Users\\test\\AppData\\Local\\Maru\\tv-address.txt)")]);
        string log = result.Entries.Single(e => e.Name.StartsWith("logs/")).Text;
        string check = result.Entries.Single(e => e.Name == "checks/tv.txt").Text;

        Assert.Equal("tv: connected to <tv-address>\nping <tv-address>: 3 ms\nother 192.168.1.500", log);
        Assert.DoesNotContain("192.168.1.50", check);
        Assert.Contains(@"%USERPROFILE%\AppData\Local\Maru\tv-address.txt", check);
    }

    [Fact]
    public void Settings_json_loses_addresses_and_secrets_but_keeps_switches()
    {
        var r = new Redactor("", @"C:\Users\test");
        string json = """
            {
              "TvMonitorId": "HEC002F",
              "TvAdbUseSdkKey": true,
              "TmdbApiKey": "abc123",
              "SomeToken": ["t1", "t2"],
              "TvInputShellCommand": "connect 10.0.0.7:5555 now",
              "MediaFolders": ["\\\\192.168.1.20\\films", "C:\\Users\\test\\Videos"]
            }
            """;

        string clean = r.SettingsJson(json);

        Assert.Contains("\"HEC002F\"", clean);
        Assert.Contains("\"TvAdbUseSdkKey\": true", clean);
        Assert.DoesNotContain("abc123", clean);
        Assert.DoesNotContain("t1", clean);
        Assert.DoesNotContain("10.0.0.7", clean);
        Assert.DoesNotContain("192.168.1.20", clean);
        Assert.Contains("<address>", clean);
        Assert.Contains("%USERPROFILE%", clean);
        Assert.DoesNotContain(@"C:\\Users\\test", clean);
    }

    [Fact]
    public void Settings_with_a_name_written_twice_are_redacted_not_refused()
    {
        // The loader reads such a file (a later good value wins); the bundle threw ArgumentException on it.
        var r = new Redactor("", null);
        string clean = r.SettingsJson("""
            { "TmdbApiKey": "old-secret", "TvMonitorId": "HEC002F", "TmdbApiKey": "new-secret",
              "MediaFolders": ["\\192.168.1.20\films"], "MediaFolders": [] }
            """);

        Assert.DoesNotContain("old-secret", clean);
        Assert.DoesNotContain("new-secret", clean);
        Assert.DoesNotContain("192.168.1.20", clean);
        Assert.Contains("TmdbApiKey (again)", clean);
        Assert.Contains("\"HEC002F\"", clean);
    }

    [Fact]
    public void Settings_that_are_not_json_are_still_redacted()
    {
        var r = new Redactor("tv.local", null);
        string clean = r.SettingsJson("{ broken \"x\": \"192.168.0.9\", tv.local }");
        Assert.DoesNotContain("192.168.0.9", clean);
        Assert.DoesNotContain("tv.local", clean);
    }

    [Fact]
    public void A_host_name_without_a_port_is_redacted_whole()
    {
        var r = new Redactor("mytv:5555", null);
        Assert.Equal("at <tv-address> and <tv-address>, not mytvx", r.Text("at mytv:5555 and mytv, not mytvx"));
    }

    [Fact]
    public void No_tv_address_changes_nothing()
    {
        var r = new Redactor(null, null);
        Assert.Equal("ping 1.2.3.4", r.Text("ping 1.2.3.4"));
    }
}
