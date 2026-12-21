using Couch.Core.Install;

namespace Couch.Tests.Install;

public class WorkingFolderTests
{
    private const string Current = @"C:\Users\me\AppData\Local\MaruApp\current";
    private const string System32 = @"C:\Windows\System32";

    private static bool Installed(string path) => string.Equals(path, @"C:\Users\me\AppData\Local\MaruApp\Update.exe", StringComparison.OrdinalIgnoreCase);

    [Theory]
    // 2026-11-17: the tray ran in current\ (Velopack and conhost start it there), so the adb server it
    // started for "tv: home screen" kept current\ as its folder for good, and every update failed with
    // "being used by another process" when Velopack moved current\ aside.
    [InlineData(Current, System32)]
    [InlineData(Current + @"\", System32)]
    [InlineData(Current + @"\licenses", System32)]
    [InlineData(@"c:\users\ME\appdata\local\maruapp\CURRENT", System32)]
    // Somewhere else already: left alone.
    [InlineData(@"C:\Users\me", null)]
    [InlineData(@"C:\Users\me\AppData\Local\MaruApp", null)]
    [InlineData(@"C:\Users\me\AppData\Local\MaruApp\current2", null)]
    public void An_installed_copy_never_keeps_its_own_folder_as_the_working_folder(string working, string? expected) =>
        Assert.Equal(expected, WorkingFolder.MoveTo(working, Current, System32, Installed));

    [Fact]
    public void A_build_folder_is_left_alone_so_relative_paths_on_the_command_line_still_work()
    {
        const string bin = @"C:\src\couch\src\Couch.Agent\bin\Debug\net10.0";
        Assert.Null(WorkingFolder.MoveTo(bin, bin, System32, _ => false));
    }
}
