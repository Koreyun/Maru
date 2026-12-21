using System.Text.RegularExpressions;
using Couch.Core.Logging;

namespace Couch.Tests.Logging;

public class CouchLogTests
{
    [Fact]
    public void Writes_a_daily_file_in_the_prototype_line_format()
    {
        string dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = CouchLog.Create(dir, "tests"))
            {
                log.Information("display: desk arrangement captured ({Bytes} bytes)", 408);
                log.Warning("settings: unknown setting 'X' ignored");
            }

            string file = Assert.Single(Directory.GetFiles(dir));
            Assert.Matches(@"maru-\d{8}\.log$", file);

            string[] lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);
            // Prototype: "2026-11-15 12:12:39  [36160] display: ..." plus the level.
            Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}  \[\d+\] INF display: desk arrangement captured \(408 bytes\)$"), lines[0]);
            Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}  \[\d+\] WRN settings: unknown setting 'X' ignored$"), lines[1]);
            Assert.Contains($"[{Environment.ProcessId}]", lines[0]);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
