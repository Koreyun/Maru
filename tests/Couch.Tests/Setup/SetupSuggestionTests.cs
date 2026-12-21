using Couch.Core.Setup;
using Couch.Core.Support;

namespace Couch.Tests.Setup;

/// <summary>What setup ticks for a new person, and the report's address.</summary>
public class SetupSuggestionTests
{
    [Theory]
    [InlineData("GSM5CE9", "LG TV", "lg")]
    [InlineData("SNY1234", null, "androidtv")]
    [InlineData("TCL0001", null, "androidtv")]
    [InlineData("HEC002F", "HISENSE", "androidtv")]
    [InlineData("XXX0001", "SONY TV", "androidtv")] // an unknown code: its own name
    [InlineData("SAM7066", "SAMSUNG", "none")]
    [InlineData("XXX0001", null, "none")]
    [InlineData("", null, "none")]
    public void The_kind_of_TV_is_guessed_from_who_made_it(string id, string? name, string brand) =>
        Assert.Equal(brand, SetupRules.SuggestTvBrand(id, name));

    [Theory]
    [InlineData("SAMSUNG", "DELL U2720Q", "SAMSUNG")]
    [InlineData("LG TV", "LG ULTRAGEAR", "LG TV")]
    [InlineData("LG", "DELL U2720Q", "")] // too short to look for
    [InlineData("SAMSUNG", "SAMSUNG ODYSSEY", "")] // the monitor's sound would be taken for the TV's
    [InlineData(null, "DELL U2720Q", "")]
    public void The_TVs_sound_is_suggested_only_when_its_name_is_its_own(string? tv, string desk, string sound) =>
        Assert.Equal(sound, SetupRules.SuggestTvSound(tv, [desk]));

    [Fact]
    public void A_report_opens_the_project_page_and_says_only_the_versions()
    {
        string url = ProblemReport.Url("1.0.1", new Version(10, 0, 26300));
        Assert.StartsWith("https://github.com/Koreyun/Maru/issues/new?body=", url);
        string body = Uri.UnescapeDataString(url[(url.IndexOf("body=", StringComparison.Ordinal) + 5)..]);
        Assert.Contains("Maru 1.0.1, Windows build 26300", body);
        Assert.DoesNotContain(Environment.UserName, body);
        Assert.DoesNotContain(Environment.MachineName, body);
        string short_ = ProblemReport.Url("1.0.1", new Version(10, 0, 26300), forQrCode: true);
        Assert.True(short_.Length < 150, $"{short_.Length} characters: too fine a QR code to scan from the couch");
    }
}
