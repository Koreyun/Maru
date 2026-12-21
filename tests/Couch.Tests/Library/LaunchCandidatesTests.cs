using Couch.Library.Import;

namespace Couch.Tests.Library;

/// <summary>
/// Change launch file's list (FolderImporter.LaunchCandidates): every program a person might
/// start a game with, the automatic pick first, helpers last, never an installer. A made-up
/// game folder, read from an in-memory disk.
/// </summary>
public class LaunchCandidatesTests
{
    private const string Dir = @"D:\Games\Harbor Lights";

    private static FakeLibraryFiles Folder() => new FakeLibraryFiles()
        .Add($@"{Dir}\HarborLights.exe")
        .Add($@"{Dir}\Launcher.exe")
        .Add($@"{Dir}\bin\HarborLights_DX12.exe")
        .Add($@"{Dir}\bin\ModTool.exe")
        .Add($@"{Dir}\DedicatedServer.exe")
        .Add($@"{Dir}\unins000.exe")
        .Add($@"{Dir}\CrashReporter.exe")
        .Add($@"{Dir}\_Redist\vc_redist.x64.exe")
        .Add($@"{Dir}\Setup.exe");

    [Fact]
    public void The_automatic_pick_leads_and_launchers_and_helpers_are_listed_but_never_installers()
    {
        var files = Folder();
        var list = FolderImporter.LaunchCandidates(files, Dir);

        Assert.Equal(FolderImporter.PickMainExe(files, Dir).Exe, list[0]);
        Assert.Contains($@"{Dir}\Launcher.exe", list);
        Assert.Contains($@"{Dir}\bin\HarborLights_DX12.exe", list);
        Assert.Contains($@"{Dir}\bin\ModTool.exe", list);
        // A helper the automatic pick never considers comes after every program it would.
        Assert.Equal($@"{Dir}\DedicatedServer.exe", list[^1]);
        Assert.DoesNotContain(list, p => p.Contains("unins", StringComparison.OrdinalIgnoreCase)
            || p.Contains("Crash", StringComparison.OrdinalIgnoreCase)
            || p.Contains("redist", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_folder_with_no_programs_lists_none()
    {
        Assert.Empty(FolderImporter.LaunchCandidates(new FakeLibraryFiles().Add($@"{Dir}\readme.txt"), Dir));
        Assert.Empty(FolderImporter.LaunchCandidates(new FakeLibraryFiles(), @"D:\Games\Missing"));
    }
}
