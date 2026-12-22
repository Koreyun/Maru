using Couch.Platform.Windows.Desktop;
using Couch.Shell.Pages.Settings;
using Serilog.Core;

namespace Couch.Tests.Shell;

/// <summary>Where Send logs shows its zip: in Explorer at the desk, never over Maru on the TV.</summary>
public class SendLogsShowTests
{
    [Fact]
    public void On_the_TV_no_window_opens_over_Maru()
    {
        var shown = new List<string>();
        SendLogsService.ShowZip(@"C:\Desk\Maru logs.zip", onTv: true, shown.Add, Logger.None);
        Assert.Empty(shown);
    }

    [Fact]
    public void At_the_desk_the_zip_is_shown_in_its_folder()
    {
        var shown = new List<string>();
        SendLogsService.ShowZip(@"C:\Desk\Maru logs.zip", onTv: false, shown.Add, Logger.None);
        Assert.Equal([@"C:\Desk\Maru logs.zip"], shown);
    }

    [Fact]
    public void Explorer_gets_a_path_with_spaces_in_quotes_of_its_own() =>
        Assert.Equal("/select,\"C:\\Desk\\Maru logs.zip\"", WindowsExplorer.SelectArgument(@"C:\Desk\Maru logs.zip"));
}
