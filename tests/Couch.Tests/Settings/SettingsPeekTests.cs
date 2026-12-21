using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

/// <summary>SettingsPeek reads one switch before the settings load, and must agree with the loader.</summary>
public class SettingsPeekTests
{
    private const string Name = nameof(CouchSettings.ShellWarmGpuAtStart);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("""{ }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": true }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": "false" }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": 0 }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": null }""")]
    [InlineData("""{ "Inner": { "ShellWarmGpuAtStart": false }, "List": [false, { "ShellWarmGpuAtStart": false }] }""")]
    [InlineData("""{ "TvHdmiPort": 3, /* note */ "ShellWarmGpuAtStart": false, }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false } trailing""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false""")]
    [InlineData("""[ false ]""")]
    [InlineData("not json")]
    [InlineData("""{ "shellwarmgpuatstart": false }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false, "ShellWarmGpuAtStart": true }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": true, "ShellWarmGpuAtStart": false }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false, "shellWarmGpuAtStart": true }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false, "ShellWarmGpuAtStart": "yes" }""")]
    [InlineData("""{ "ShellWarmGpuAtStart": false, "TvHdmiPort": 3, "TvHdmiPort": 4 }""")]
    [InlineData("﻿{ \"ShellWarmGpuAtStart\": false }")]
    public void Agrees_with_the_loader(string? json)
    {
        var files = new FakeFileSystem();
        var paths = new AppPaths(@"C:\Users\test\AppData\Local");
        if (json is not null) files.Files[paths.SettingsFile] = json;
        bool loaded = new SettingsLoader(files, paths).Load().Settings.ShellWarmGpuAtStart;

        Assert.Equal(loaded, SettingsPeek.Bool(json, Name, new CouchSettings().ShellWarmGpuAtStart));
    }

    [Fact]
    public void Off_in_the_file_is_off_and_an_unreadable_file_is_the_default()
    {
        Assert.False(SettingsPeek.Bool("""{ "ShellWarmGpuAtStart": false }""", Name, fallback: true));
        Assert.True(SettingsPeek.Bool(_ => throw new FileNotFoundException(), @"C:\nowhere\settings.json", Name, fallback: true));
        Assert.False(SettingsPeek.Bool(_ => """{ "ShellWarmGpuAtStart": false }""", "settings.json", Name, fallback: true));
    }
}
