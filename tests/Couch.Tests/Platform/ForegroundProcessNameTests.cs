using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Platform.Windows.Desktop;

namespace Couch.Tests.Platform;

/// <summary>
/// WindowsForeground reads a process's name from its program's path (fast) instead of
/// Process.ProcessName (which lists every process): the names must be the same.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public class ForegroundProcessNameTests
{
    [Fact]
    public void This_process_has_the_name_Process_gives_it()
    {
        using var me = Process.GetCurrentProcess();
        Assert.Equal(me.ProcessName, WindowsForeground.ProcessName((uint)me.Id));
    }

    [Fact]
    public void Every_running_process_has_the_name_Process_gives_it()
    {
        int compared = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string expected;
                try { expected = p.ProcessName; }
                catch (InvalidOperationException) { continue; } // gone meanwhile
                string actual = WindowsForeground.ProcessName((uint)p.Id);
                if (actual == "") continue; // gone between the two reads
                Assert.Equal(expected, actual);
                compared++;
            }
        }
        Assert.True(compared > 0);
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", "explorer")]
    [InlineData(@"C:\Games\Foo.Bar.EXE", "Foo.Bar")]
    [InlineData(@"C:\Windows\System32\Bubbles.scr", "Bubbles.scr")] // Process keeps any extension but .exe
    [InlineData(@"C:\Tools\old.com", "old.com")]
    [InlineData(@"C:\Tools\v1.2\runner", "runner")]
    public void A_path_is_named_as_Process_names_it(string path, string expected)
    {
        // Review of 7297ddd (2026-12-09): Path.GetFileNameWithoutExtension took off ".scr" too.
        Assert.Equal(expected, WindowsForeground.ShortName(path));
    }

    [Fact]
    public void A_process_that_is_not_there_has_no_name()
    {
        Assert.Equal("", WindowsForeground.ProcessName(0xFFFFFFF0));
    }
}
