using Couch.Core.Install;
using B = Couch.Core.Brand;

namespace Couch.Tests.Branding;

public class BrandTests
{
    [Fact]
    public void The_install_folder_never_overlaps_the_data_folders()
    {
        // Velopack empties %LOCALAPPDATA%\<PackId> on uninstall: it must never be a data folder.
        string local = @"C:\Users\me\AppData\Local";
        foreach (var data in new[] { B.DataFolder, B.FormerDataFolder, "CouchMode" })
        {
            Assert.NotEqual(B.PackId, data, StringComparer.OrdinalIgnoreCase);
            Assert.False(UpdateRules.Overlaps(Path.Combine(local, B.PackId), Path.Combine(local, data)));
        }
    }

    [Fact]
    public void The_packaging_script_uses_the_same_names()
    {
        string script = File.ReadAllText(Path.Combine(Repo.Root, "scripts", "package.ps1"));
        Assert.Contains($"$PackId = '{B.PackId}'", script);
        Assert.Contains($"$PackTitle = '{B.AppName}'", script);
        Assert.Contains($"$MainExe = '{B.AgentExe}'", script);
        Assert.Contains($"$ShellExe = '{B.ShellExe}'", script);
        Assert.Contains(@"src\Couch.Agent\maru.ico", script);
    }

    [Fact]
    public void The_programs_are_built_under_their_new_names()
    {
        string agent = File.ReadAllText(Path.Combine(Repo.Root, "src", "Couch.Agent", "Couch.Agent.csproj"));
        string shell = File.ReadAllText(Path.Combine(Repo.Root, "src", "Couch.Shell", "Couch.Shell.csproj"));
        Assert.Contains($"<AssemblyName>{B.AgentProcess}</AssemblyName>", agent);
        Assert.Contains($"<AssemblyName>{B.ShellProcess}</AssemblyName>", shell);
        Assert.Equal(B.ShellProcess, Couch.Core.Session.FrontendChoice.ShellProcess);
    }

    [Fact]
    public void Named_objects_and_logs_carry_the_new_name()
    {
        Assert.StartsWith("Maru.", B.PipePrefix);
        Assert.All(new[] { B.TrayMutex, B.SessionMutex, B.CurtainSignal }, n => Assert.StartsWith(@"Local\Maru.", n));
        Assert.Equal("maru-.log", Couch.Core.Logging.CouchLog.FileNamePattern);
        Assert.NotEqual(B.TrayMutex, B.FormerTrayMutex);
    }
}
