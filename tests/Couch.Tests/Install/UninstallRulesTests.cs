using Couch.Core.Install;

namespace Couch.Tests.Install;

public class UninstallRulesTests
{
    private const string Root = @"C:\Users\test\AppData\Local\MaruApp";
    private const string Installed = @"conhost.exe --headless ""C:\Users\test\AppData\Local\MaruApp\current\maru-agent.exe"" tray --live";

    [Fact]
    public void Autostart_of_the_installed_copy_belongs_to_it() =>
        Assert.True(UninstallRules.AutostartBelongsToInstall(Installed, Root));

    [Fact]
    public void Install_root_with_a_trailing_slash() =>
        Assert.True(UninstallRules.AutostartBelongsToInstall(Installed, Root + @"\"));

    [Fact]
    public void Autostart_of_a_source_build_is_left_alone() =>
        Assert.False(UninstallRules.AutostartBelongsToInstall(
            @"conhost.exe --headless ""C:\src\couch\src\Couch.Agent\bin\Release\maru-agent.exe"" tray --live", Root));

    [Fact]
    public void A_folder_whose_name_only_starts_the_same_is_not_the_install() =>
        Assert.False(UninstallRules.AutostartBelongsToInstall(
            @"conhost.exe --headless ""C:\Users\test\AppData\Local\MaruAppOld\maru-agent.exe"" tray --live", Root));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void No_autostart_means_nothing_to_remove(string? command) =>
        Assert.False(UninstallRules.AutostartBelongsToInstall(command, Root));
}
