using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Couch.Tests.Install;

/// <summary>
/// The version is set in one place, Directory.Build.props &lt;Version&gt;: every program carries it
/// and scripts/package.ps1 packs it.
/// </summary>
public class VersionSourceTests
{
    private static string PropsVersion()
    {
        var props = XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props"));
        var versions = props.Descendants("Version").Select(v => v.Value.Trim()).ToList();
        Assert.Single(versions);
        return versions[0];
    }


    [Theory]
    [InlineData(typeof(Couch.Core.Brand))]
    [InlineData(typeof(Couch.Shell.App))]
    [InlineData(typeof(Couch.Platform.Windows.WindowsAppPaths))]
    public void Every_program_carries_it(Type inAssembly)
    {
        var asm = inAssembly.Assembly;
        string? informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        Assert.Equal(PropsVersion(), informational);
        // The assembly version has no room for a pre-release label ("-rc.1"): only the numbers.
        Assert.Equal(PropsVersion().Split('-')[0], asm.GetName().Version!.ToString(3));
        Assert.Equal(PropsVersion(), Couch.Shell.Pages.Settings.AboutInfo.Version());
    }

    [Fact]
    public void Nothing_else_sets_a_version()
    {
        // No project file sets its own <Version>; package.ps1 reads Directory.Build.props.
        foreach (var proj in Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain("<Version>", File.ReadAllText(proj));
        string script = File.ReadAllText(Path.Combine(Repo.Root, "scripts", "package.ps1"));
        Assert.Contains("Directory.Build.props", script);
        Assert.Matches(new Regex(@"\[string\]\$Version\s*=\s*''"), script);
        Assert.DoesNotMatch(new Regex(@"--packVersion\s+\d"), script);
    }

    [Fact]
    public void The_package_script_keeps_earlier_releases_unless_told_to_clean()
    {
        string script = File.ReadAllText(Path.Combine(Repo.Root, "scripts", "package.ps1"));
        // The releases folder is removed only under -Clean, and the script checks what vpk wrote.
        var removes = Regex.Matches(script, @"Remove-Item\s+\$releases").Count;
        Assert.Equal(1, removes);
        Assert.Matches(new Regex(@"if \(\$Clean -and \(Test-Path \$releases\)\) \{ Remove-Item \$releases"), script);
        Assert.Contains("releases.win.json", script);
        Assert.Contains("-full.nupkg", script);
    }
}
