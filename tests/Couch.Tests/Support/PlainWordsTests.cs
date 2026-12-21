using Couch.Core.Support;

namespace Couch.Tests.Support;

public class PlainWordsTests
{
    [Theory]
    [InlineData(@"G:\SteamLibrary\steamapps\common\assettocorsa", "Installed on drive G")]
    [InlineData(@"d:\Games\Deadlock", "Installed on drive D")]
    [InlineData(@"\\nas\games\x", "Installed")]
    [InlineData("", "Installed")]
    public void A_game_folder_is_said_as_its_drive(string folder, string shown)
    {
        Assert.Equal(shown, PlainWords.InstalledOn(folder));
    }

    [Theory]
    [InlineData(@"D:\Films", "Films on drive D")]
    [InlineData(@"E:\Shows\", "Shows on drive E")]
    [InlineData(@"D:\", "Drive D")]
    [InlineData(@"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe", "adb.exe")]
    [InlineData("%LOCALAPPDATA%", "A folder")]
    [InlineData(@"\\homeserver\maru-releases", "maru-releases")]
    public void Places_are_said_by_name_and_drive(string path, string shown)
    {
        Assert.Equal(shown, PlainWords.Place(path));
    }

    [Theory]
    [InlineData(0, "No apps")]
    [InlineData(1, "1 app")]
    [InlineData(17, "17 apps")]
    public void Counts_name_what_they_count(int n, string shown)
    {
        Assert.Equal(shown, PlainWords.Count(n, "app", "apps"));
    }

    [Theory]
    [InlineData("RETURNING TO DESKTOP", "Returning to desktop")]
    [InlineData("STARTING", "Starting")]
    [InlineData("IT'S STARTING", "It's starting")]
    [InlineData("Starting Steam", "Starting Steam")]
    [InlineData("", "")]
    [InlineData("42", "42")]
    public void Capitals_become_sentence_case(string text, string shown)
    {
        Assert.Equal(shown, PlainWords.SentenceCase(text));
    }

    [Theory]
    [InlineData("VID_045E&PID_0B13", "Xbox Wireless Controller")]
    [InlineData("vid_045e&pid_02ea", "Xbox controller")]
    [InlineData("VID_054C&PID_0CE6", "PlayStation controller")]
    [InlineData("VID_1234&PID_5678", "Another controller")]
    public void A_controller_is_named_never_shown_as_its_hardware_id(string id, string expected) =>
        Assert.Equal(expected, Couch.Core.Support.PlainWords.Controller(id));

    [Theory]
    [InlineData(@"D:\Films", "the Films folder on drive D")]
    [InlineData(@"E:\Media\Shows\", "the Shows folder on drive E")]
    [InlineData(@"D:\", "drive D")]
    [InlineData(@"\\homeserver\films", "the films folder")]
    public void A_folder_in_a_question_is_named_never_shown_as_a_path(string path, string expected) =>
        Assert.Equal(expected, Couch.Core.Support.PlainWords.FolderPhrase(path));

    [Theory]
    [InlineData("kodi", "Kodi")]
    [InlineData("EpicGamesLauncher", "Epic Games Launcher")]
    [InlineData("EADesktop", "EA app")]
    [InlineData("RockstarLauncher.exe", "Rockstar Launcher")]
    [InlineData("vlc", "Vlc")]
    [InlineData("NVIDIA Overlay", "NVIDIA Overlay")]
    public void Process_names_become_program_names(string process, string shown) =>
        Assert.Equal(shown, PlainWords.ProgramName(process));

    [Theory]
    [InlineData("", "")]
    [InlineData("adb.exe", "Usual place")]
    [InlineData("C:/Tools/adb.exe", "On drive C")]
    public void A_program_file_says_where_it_is_never_its_name(string path, string shown) =>
        Assert.Equal(shown, PlainWords.ProgramPlace(path));

    [Theory]
    [InlineData("https://github.com/someone/maru", "GitHub")]
    [InlineData("http://www.example.com/releases", "example.com")]
    [InlineData("", "")]
    public void An_update_source_says_the_kind_of_place(string source, string shown) =>
        Assert.Equal(shown, PlainWords.UpdateSource(source));

    [Fact]
    public void A_network_share_is_a_network_folder()
    {
        Assert.Equal("Network folder", PlainWords.UpdateSource(@"\\homeserver\maru-releases"));
        Assert.Equal("Folder on drive E", PlainWords.UpdateSource(@"E:\Releases"));
    }
}
