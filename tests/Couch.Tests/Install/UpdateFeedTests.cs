using Couch.Core.Install;
using Couch.Core.Settings;

namespace Couch.Tests.Install;

public class UpdateFeedTests
{
    [Fact]
    public void Default_setting_means_no_update_checks()
    {
        var feed = UpdateFeed.From(TestPc.Settings.UpdateSource);
        Assert.Equal(UpdateFeedKind.Off, feed.Kind);
        Assert.False(feed.CanCheck);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_is_off(string? setting) => Assert.Equal(UpdateFeedKind.Off, UpdateFeed.From(setting).Kind);

    [Theory]
    [InlineData("https://github.com/owner/couch", "https://github.com/owner/couch")]
    [InlineData("https://github.com/owner/couch/", "https://github.com/owner/couch")]
    [InlineData("https://github.com/owner/couch.git", "https://github.com/owner/couch")]
    [InlineData("https://github.com/owner/couch/releases", "https://github.com/owner/couch")]
    public void GitHub_repository_addresses_are_normalised(string setting, string repo)
    {
        var feed = UpdateFeed.From(setting);
        Assert.Equal(UpdateFeedKind.GitHub, feed.Kind);
        Assert.Equal(repo, feed.Location);
        Assert.True(feed.CanCheck);
    }

    [Fact]
    public void GitHub_without_a_repository_is_invalid() =>
        Assert.Equal(UpdateFeedKind.Invalid, UpdateFeed.From("https://github.com/owner").Kind);

    [Fact]
    public void Https_web_folder() =>
        Assert.Equal(UpdateFeedKind.Web, UpdateFeed.From("https://example.org/couch/releases").Kind);

    [Fact]
    public void Plain_http_is_refused()
    {
        var feed = UpdateFeed.From("http://example.org/couch");
        Assert.Equal(UpdateFeedKind.Invalid, feed.Kind);
        Assert.False(feed.CanCheck);
    }

    [Theory]
    [InlineData(@"C:\src\couch\artifacts\releases")]
    [InlineData(@"\\nas\couch\releases")]
    public void Full_folder_paths_are_folders(string setting) =>
        Assert.Equal(UpdateFeedKind.Folder, UpdateFeed.From(setting).Kind);

    [Theory]
    [InlineData("releases")]
    [InlineData("ftp://example.org/couch")]
    public void Anything_else_is_invalid(string setting)
    {
        var feed = UpdateFeed.From(setting);
        Assert.Equal(UpdateFeedKind.Invalid, feed.Kind);
        Assert.False(feed.CanCheck);
    }
}
