using Couch.Core.Support;

namespace Couch.Tests.Crash;

/// <summary>docs/RELEASE-1.0.md A-05, A-06: what a crash leaves in the logs folder.</summary>
public class CrashReportTests
{
    private static readonly DateTime Time = new(2026, 11, 16, 2, 15, 30);

    private static Exception Thrown()
    {
        try
        {
            try { throw new InvalidOperationException("the library is gone"); }
            catch (Exception inner) { throw new IOException("could not draw Home", inner); }
        }
        catch (Exception ex) { return ex; }
    }

    [Fact]
    public void The_file_is_named_by_time_and_program()
    {
        Assert.Equal("crash-20261116-021530-maru-shell.txt", CrashReport.FileName(Time, "maru-shell"));
        Assert.Equal("crash-20261116-021530-maru-agent.txt", CrashReport.FileName(Time, "maru agent"));
    }

    [Fact]
    public void The_report_has_time_version_where_the_exception_and_the_log()
    {
        string text = CrashReport.Build(Time, "maru-shell", "0.1.1", "UI thread (Dispatcher)", fatal: false, Thrown(),
            ["2026-11-16 02:15:29  [100] INF shell: main menu opened", "2026-11-16 02:15:30  [100] INF shell: tab Home -> Games"],
            ["couch mode: on", "page: Games"]);
        var lines = text.Split(Environment.NewLine);
        Assert.Equal("Maru crash report", lines[0]);
        Assert.Equal("time:     2026-11-16 02:15:30", lines[1]);
        Assert.Equal("program:  maru-shell 0.1.1", lines[2]);
        Assert.Equal("caught:   UI thread (Dispatcher) (the program carries on)", lines[3]);
        Assert.Equal("error:    System.IO.IOException: could not draw Home", lines[4]);
        Assert.Equal("context:  couch mode: on", lines[5]);
        Assert.Contains("---- exception ----", lines);
        Assert.Contains("  inner: System.InvalidOperationException: the library is gone", lines);
        Assert.Contains(lines, l => l.TrimStart().StartsWith("at Couch.Tests.Crash.CrashReportTests.Thrown", StringComparison.Ordinal));
        Assert.Contains("---- the last 2 log lines ----", lines);
        Assert.Equal("2026-11-16 02:15:30  [100] INF shell: tab Home -> Games", lines.Last(l => l.Length > 0));
    }

    [Fact]
    public void A_fatal_crash_says_the_program_ends()
    {
        string text = CrashReport.Build(Time, "maru-agent", "0.1.1", "background thread", fatal: true, new InvalidOperationException("x"), []);
        Assert.Contains("caught:   background thread (the program ends)", text);
        Assert.Contains("---- the last 0 log lines ----", text);
    }

    [Fact]
    public void Every_exception_of_an_aggregate_is_described()
    {
        var agg = new AggregateException(new InvalidOperationException("one"), new TimeoutException("two"));
        string d = CrashReport.Describe(agg);
        Assert.Contains("inner: System.InvalidOperationException: one", d);
        Assert.Contains("inner: System.TimeoutException: two", d);
    }

    [Fact]
    public void A_message_on_several_lines_stays_on_one()
    {
        string text = CrashReport.Build(Time, "maru-shell", "1", "x", false, new InvalidOperationException("a\r\nb"), []);
        Assert.Contains("error:    System.InvalidOperationException: a  b", text);
    }

    [Fact]
    public void The_tail_keeps_the_newest_lines_in_order()
    {
        Assert.Equal(["8", "9", "10"], CrashReport.Tail(Enumerable.Range(1, 10).Select(i => i.ToString()), 3));
        Assert.Equal(["1"], CrashReport.Tail(["1"], 200));
    }

    [Fact]
    public void The_log_is_read_while_it_is_still_open_for_writing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "maru-crash-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "maru-20261116.log");
            using (var writer = new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
            using (var w = new StreamWriter(writer))
            {
                for (int i = 1; i <= 300; i++) w.WriteLine("line " + i);
                w.Flush();
                var tail = CrashReport.LastLogLines(dir);
                Assert.Equal(CrashReport.LogLines, tail.Count);
                Assert.Equal("line 300", tail[^1]);
            }
            string? file = CrashReport.Write(dir, Time, "maru-shell", "report");
            string? second = CrashReport.Write(dir, Time, "maru-shell", "report 2");
            Assert.Equal(Path.Combine(dir, "crash-20261116-021530-maru-shell.txt"), file);
            Assert.Equal(Path.Combine(dir, "crash-20261116-021530-maru-shell-2.txt"), second);
            Assert.Equal("report 2", File.ReadAllText(second!));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Only_the_newest_crash_reports_are_kept_and_the_logs_stay()
    {
        // 653 reports had piled up by 2026-12-08: nothing ever removed them.
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (int i = 0; i < 5; i++) CrashReport.Write(dir, Time.AddMinutes(i), "maru-shell", "r" + i);
            CrashReport.Write(dir, Time.AddMinutes(4), "maru-agent", "r4 agent");
            File.WriteAllText(Path.Combine(dir, "maru-20261116.log"), "log");

            Assert.Equal("", CrashReport.Prune(dir, 0)); // 0: keep them all
            Assert.Equal("", CrashReport.Prune(dir, 6));
            string line = CrashReport.Prune(dir, 3);

            Assert.StartsWith("crash reports: 6 in the logs folder; removed the 3 oldest, kept the newest 3", line);
            Assert.Equal(
                ["crash-20261116-021830-maru-shell.txt", "crash-20261116-021930-maru-agent.txt", "crash-20261116-021930-maru-shell.txt"],
                Directory.GetFiles(dir, "crash-*.txt").Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.True(File.Exists(Path.Combine(dir, "maru-20261116.log")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_missing_logs_folder_gives_no_lines_and_no_exception() =>
        Assert.Empty(CrashReport.LastLogLines(Path.Combine(Path.GetTempPath(), "maru-no-such-folder-" + Guid.NewGuid().ToString("N"))));

    [Theory]
    [InlineData("ui", @"C:\scratch", "ui", "", 0)]
    [InlineData("UI@5", @"C:\scratch", "ui", "", 5)]
    [InlineData("enter:displays", @"C:\scratch", "enter", "displays", 0)]
    [InlineData("watcher-always", @"C:\scratch", "watcher-always", "", 0)]
    public void The_crash_test_switch_is_read_only_beside_a_scratch_data_folder(string raw, string root, string kind, string arg, int delay)
    {
        var r = CrashTest.Parse(raw, root);
        Assert.NotNull(r);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(arg, r.Argument);
        Assert.Equal(TimeSpan.FromSeconds(delay), r.Delay);
    }

    [Theory]
    [InlineData("ui", null)]       // the installed Maru never reads it
    [InlineData("ui", "  ")]
    [InlineData("explode", @"C:\scratch")]
    [InlineData(null, @"C:\scratch")]
    public void Otherwise_there_is_no_crash_test(string? raw, string? root) => Assert.Null(CrashTest.Parse(raw, root));
}
