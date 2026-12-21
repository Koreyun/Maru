using Couch.Core;
using Couch.Core.Install;
using Couch.Core.IO;
using Couch.Core.Settings;

namespace Couch.Tests.Install;

/// <summary>
/// RemoveDataOnUninstall (A-18): the uninstaller keeps %LOCALAPPDATA%\Maru unless the person opted
/// in, and even then deletes only that exact folder. On a fake disk; nothing real is deleted.
/// </summary>
public class DataRemovalTests
{
    private const string Local = @"C:\Users\me\AppData\Local";
    private static readonly string Data = Path.Combine(Local, Brand.DataFolder);
    private static readonly string InstallRoot = Path.Combine(Local, Brand.PackId);

    private sealed class FakeFolders : IFolderFileSystem
    {
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Deleted = [];
        public bool FailDelete;

        public FakeFolders(params string[] files) { foreach (var f in files) Files.Add(f); }
        private static bool Under(string path, string dir) => path.StartsWith(dir.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
        public bool DirectoryExists(string path) => Files.Any(f => Under(f, path));
        public bool FileExists(string path) => Files.Contains(path);
        public IEnumerable<string> EnumerateFiles(string directory) => Files.Where(f => Under(f, directory)).ToList();
        public IEnumerable<string> EnumerateDirectories(string directory) => [];
        public void CopyFile(string from, string to) => throw new NotSupportedException();
        public void CreateDirectory(string path) { }
        public void MoveDirectory(string from, string to) => throw new NotSupportedException();
        public void DeleteDirectory(string path)
        {
            if (FailDelete) throw new IOException("a file is in use");
            Deleted.Add(path);
            Files.RemoveWhere(f => Under(f, path));
        }
        public void WriteAllText(string path, string text) => Files.Add(path);
        public string ReadAllText(string path) => "";
    }

    private static FakeFolders Disk() => new(
        Path.Combine(Data, "settings.json"), Path.Combine(Data, "library.db"), Path.Combine(Data, "logs", "maru-20261116.log"),
        Path.Combine(InstallRoot, "current", "maru-agent.exe"),
        Path.Combine(Local, "CouchMode", "settings.ps1"), Path.Combine(Local, "Couch", "settings.json"));

    [Fact]
    public void The_setting_is_off_by_default_and_in_the_catalog()
    {
        Assert.False(TestPc.Settings.RemoveDataOnUninstall);
        var info = Assert.Single(SettingsCatalog.All, d => d.Name == nameof(CouchSettings.RemoveDataOnUninstall));
        Assert.Equal(SettingGroup.ControllersAndRemote, info.Info.Group);
    }

    [Fact]
    public void Off_keeps_everything()
    {
        var fs = Disk();
        var plan = UninstallRules.PlanDataRemoval(false, Data, Local, InstallRoot);
        Assert.False(plan.Remove);
        var lines = UninstallRules.RemoveData(fs, plan);
        Assert.Empty(fs.Deleted);
        Assert.Contains("kept", Assert.Single(lines));
    }

    [Fact]
    public void On_deletes_the_data_folder_and_nothing_else()
    {
        var fs = Disk();
        var plan = UninstallRules.PlanDataRemoval(true, Data, Local, InstallRoot);
        Assert.True(plan.Remove);
        var lines = UninstallRules.RemoveData(fs, plan);
        Assert.Equal([Data], fs.Deleted);
        Assert.DoesNotContain(fs.Files, f => f.StartsWith(Data + @"\", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Path.Combine(InstallRoot, "current", "maru-agent.exe"), fs.Files);
        Assert.Contains(Path.Combine(Local, "CouchMode", "settings.ps1"), fs.Files);
        Assert.Contains(Path.Combine(Local, "Couch", "settings.json"), fs.Files);
        Assert.Contains(lines, l => l.Contains("deleted") && l.Contains("3 files") && l.EndsWith("gone"));
    }

    [Fact]
    public void A_test_data_root_works_the_same() =>
        Assert.True(UninstallRules.PlanDataRemoval(true, @"D:\scratch\Maru", @"D:\scratch", InstallRoot).Remove);

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\MaruApp")]           // the install folder
    [InlineData(@"C:\Users\me\AppData\Local\CouchMode")]         // the prototype's
    [InlineData(@"C:\Users\me\AppData\Local\Couch")]             // Couch's old data
    [InlineData(@"C:\Users\me\AppData\Local")]                   // the whole of LOCALAPPDATA
    [InlineData(@"C:\Users\me\AppData\Local\Maru\logs")]         // inside it
    [InlineData(@"C:\Users\me\AppData\Local\Other\Maru")]        // a Maru somewhere else
    [InlineData(@"C:\Users\me\AppData\Local\Maru\..\CouchMode")] // dots
    [InlineData(@"Maru")]                                        // not a full path
    [InlineData(@"\\server\share\Maru")]                         // not a drive path
    [InlineData("")]
    public void On_never_deletes_anything_but_the_exact_data_folder(string folder)
    {
        var fs = Disk();
        var plan = UninstallRules.PlanDataRemoval(true, folder, Local, InstallRoot);
        Assert.False(plan.Remove);
        UninstallRules.RemoveData(fs, plan);
        Assert.Empty(fs.Deleted);
    }

    [Fact]
    public void Never_when_the_install_folder_is_inside_the_data_folder()
    {
        var plan = UninstallRules.PlanDataRemoval(true, Data, Local, Path.Combine(Data, "app"));
        Assert.False(plan.Remove);
        Assert.Contains("overlaps", plan.Reason);
    }

    [Fact]
    public void Never_without_an_install_folder() =>
        Assert.False(UninstallRules.PlanDataRemoval(true, Data, Local, "").Remove);

    [Fact]
    public void A_folder_already_gone_is_reported_not_an_error()
    {
        var fs = new FakeFolders();
        var lines = UninstallRules.RemoveData(fs, UninstallRules.PlanDataRemoval(true, Data, Local, InstallRoot));
        Assert.Empty(fs.Deleted);
        Assert.Contains(lines, l => l.Contains("not there"));
    }

    [Fact]
    public void A_folder_that_cannot_be_deleted_is_reported_and_left()
    {
        var fs = Disk();
        fs.FailDelete = true;
        var lines = UninstallRules.RemoveData(fs, UninstallRules.PlanDataRemoval(true, Data, Local, InstallRoot));
        Assert.Contains(lines, l => l.Contains("could not delete"));
        Assert.Contains(Path.Combine(Data, "settings.json"), fs.Files);
    }
}
