using System.Text.RegularExpressions;
using Couch.Core;

namespace Couch.Tests.Branding;

public class TestInstanceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Unset_means_the_normal_Maru(string? raw)
    {
        var (name, problem) = TestInstance.Parse(raw);
        Assert.Null(name);
        Assert.Null(problem);
        Assert.Equal(@"Local\Maru.Tray", TestInstance.Isolate(Brand.TrayMutex, name));
        Assert.Equal("", TestInstance.Describe(name, problem));
    }

    [Fact]
    public void A_test_instance_suffixes_every_name()
    {
        var (name, _) = TestInstance.Parse("test");
        Assert.Equal("test", name);
        Assert.Equal(@"Local\Maru.Tray.test", TestInstance.Isolate(Brand.TrayMutex, name));
        Assert.Equal(@"Local\Maru.Session.test", TestInstance.Isolate(Brand.SessionMutex, name));
        Assert.Equal("Maru.Agent.S-1-5-21-1.test", TestInstance.Isolate(Brand.PipePrefix + "S-1-5-21-1", name));
        Assert.Contains(".test", TestInstance.Describe(name, null));
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("te st")]
    [InlineData("a-b")]
    [InlineData("seventeen-chars-x")]
    [InlineData(@"..\x")]
    public void A_name_that_is_not_allowed_is_not_used_and_says_why(string raw)
    {
        var (name, problem) = TestInstance.Parse(raw);
        Assert.Null(name);
        Assert.NotNull(problem);
        Assert.Contains("normal Maru", TestInstance.Describe(name, problem));
    }

    [Fact]
    public void Only_a_test_instance_restricts_which_shell_it_tracks()
    {
        Assert.True(TestInstance.OwnsShell(@"C:\Users\me\AppData\Local\MaruApp\current\Maru.exe", null, null));
        Assert.True(TestInstance.OwnsShell(@"C:\dev\bin\Maru.exe", @"c:\DEV\bin\Maru.exe", "test"));
        Assert.False(TestInstance.OwnsShell(@"C:\Users\me\AppData\Local\MaruApp\current\Maru.exe", @"C:\dev\bin\Maru.exe", "test"));
        Assert.False(TestInstance.OwnsShell(null, @"C:\dev\bin\Maru.exe", "test"));
        Assert.False(TestInstance.OwnsShell(@"C:\dev\bin\Maru.exe", null, "test"));
    }

    [Fact]
    public void The_normal_Maru_leaves_a_developers_shell_alone()
    {
        // TV checks 2026-11-19: Desk mode on the installed Maru ended another worktree's Maru.exe.
        const string installed = @"C:\Users\me\AppData\Local\MaruApp\current\Maru.exe";
        Assert.True(TestInstance.OwnsShell(installed, installed, null));
        Assert.True(TestInstance.OwnsShell(@"c:\users\ME\appdata\local\maruapp\current\Maru.exe", installed, null));
        Assert.False(TestInstance.OwnsShell(@"C:\dev\night-bugs\src\Couch.Shell\bin\Release\net10.0\Maru.exe", installed, null));
        // Where either path is unknown (a process it may not read, no shell found), as before: its own.
        Assert.True(TestInstance.OwnsShell(null, installed, null));
        Assert.True(TestInstance.OwnsShell(@"C:\dev\bin\Maru.exe", null, null));
    }

    [Fact]
    public void The_test_tools_are_never_packaged()
    {
        // Maru.TestGame and Maru.LaunchProbe are for testing on the desk: nothing shipped may reference them.
        string root = Repo.Root;
        Assert.DoesNotContain("tools", File.ReadAllText(Path.Combine(root, "scripts", "package.ps1")).Replace("dotnet-tools", ""), StringComparison.OrdinalIgnoreCase);
        foreach (var csproj in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain("Maru.TestGame", File.ReadAllText(csproj));
    }

    [Fact]
    public void Every_named_object_goes_through_the_instance()
    {
        // A pipe, mutex or signal name used bare would let a test copy collide with the installed Maru.
        string root = Repo.Root;
        var bare = new Regex(@"Brand\.(PipePrefix|TrayMutex|SessionMutex|CurtainSignal|SettingsWindowSignal|SettingsWindowUpdatesSignal)\b");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.EndsWith("Brand.cs", StringComparison.Ordinal)) continue;
            foreach (var (line, i) in File.ReadLines(file).Select((l, i) => (l, i)))
            {
                string code = line.TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("///", StringComparison.Ordinal)) continue;
                foreach (Match m in bare.Matches(line))
                {
                    // Allowed: inside TestInstance.Isolate(...), or the pipe prefix that NameForCurrentUser isolates.
                    bool isolated = line.Contains("TestInstance.Isolate(", StringComparison.Ordinal) || line.Contains("const string Prefix = Couch.Core.Brand.PipePrefix", StringComparison.Ordinal);
                    if (!isolated) offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {code}");
                }
            }
        }
        Assert.Empty(offenders);
    }
}
