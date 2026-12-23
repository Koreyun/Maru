using System.Text.Json.Nodes;
using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

public class SettingsWriterTests
{
    // A made-up folder: these tests never touch the real %LOCALAPPDATA%\Maru\settings.json.
    private readonly FakeFileSystem _files = new();
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local");

    private SettingsWriter Writer() => new(_files, _paths);
    private SettingsLoadResult Load() => new SettingsLoader(_files, _paths).Load();

    [Fact]
    public void A_settings_file_that_could_not_be_read_survives_two_saves()
    {
        // Bug hunt 2026-11-17: the loader uses all defaults for a file it cannot read, so the next
        // change on a settings screen wrote defaults over it, and the change after that overwrote
        // the .bak too: everything written by hand was gone.
        string broken = "{ \"TvHdmiPort\": 2 \"MediaFolders\": [\"D:\\movies\"] }"; // a missing comma
        _files.Files[_paths.SettingsFile] = broken;
        Assert.True(Load().FileUnreadable);

        Writer().Save(SettingsCatalog.With(Load().Settings, "NightMode", true));
        Writer().Save(SettingsCatalog.With(Load().Settings, "TvHdmiPort", 4));

        Assert.Equal(broken, _files.Files[_paths.SettingsFile + ".unreadable"]);
    }

    [Fact]
    public void A_readable_settings_file_leaves_no_unreadable_copy()
    {
        _files.Files[_paths.SettingsFile] = "{ \"TvHdmiPort\": 2, }"; // a trailing comma is allowed
        Writer().Save(SettingsCatalog.With(Load().Settings, "TvHdmiPort", 4));
        Assert.False(_files.FileExists(_paths.SettingsFile + ".unreadable"));
    }

    [Fact]
    public void Defaults_write_only_the_settings_that_are_always_written()
    {
        var written = JsonNode.Parse(SettingsWriter.ToJson(new CouchSettings()))!.AsObject();
        Assert.Equal(SettingsLoader.AlwaysWritten.Order(), written.Select(p => p.Key).Order());
    }

    [Fact]
    public void Only_values_that_differ_from_the_defaults_are_written()
    {
        var s = SettingsCatalog.With(SettingsCatalog.With(new CouchSettings(), "TvHdmiPort", 2), "MediaFolders", new[] { @"D:\Films" });
        var json = JsonNode.Parse(SettingsWriter.ToJson(s))!.AsObject();
        Assert.Equal(["TvHdmiPort", "MediaFolders"], json.Select(p => p.Key).Except(SettingsLoader.AlwaysWritten));
        Assert.Equal(2, (int)json["TvHdmiPort"]!);
    }

    [Fact]
    public void Keys_come_in_the_order_the_settings_are_declared()
    {
        var s = SettingsCatalog.With(SettingsCatalog.With(new CouchSettings(), "MediaFolders", new[] { "x" }), "CouchDisplay", "extend");
        var keys = JsonNode.Parse(SettingsWriter.ToJson(s))!.AsObject().Select(p => p.Key).Except(SettingsLoader.AlwaysWritten).ToArray();
        Assert.Equal(["CouchDisplay", "MediaFolders"], keys);
    }

    [Fact]
    public void The_file_is_indented_readable_and_has_no_comments()
    {
        var s = SettingsCatalog.With(new CouchSettings(), "ControllerHardwareId", "VID_045E&PID_0B00");
        string json = SettingsWriter.ToJson(s);
        Assert.Contains("\n", json);
        Assert.Contains("\"VID_045E&PID_0B00\"", json); // not \u0026
        Assert.DoesNotContain("//", json);
    }

    [Fact]
    public void What_is_written_loads_back_the_same()
    {
        var s = new CouchSettings();
        foreach (var (name, value) in new (string, object)[]
        {
            ("CouchDisplay", "extend"), ("TvControl", false), ("TvHdmiPort", 1), ("SplashStartText", "HELLO \"THERE\""),
            ("NeverCoverApps", new[] { "steam" }), ("DeskMonitorIds", Array.Empty<string>()), ("CouchIdleSeconds", 0),
        })
            s = SettingsCatalog.With(s, name, value);

        var result = Writer().Save(s);
        Assert.True(result.Saved);
        var loaded = Load();
        Assert.Empty(loaded.Warnings);
        Assert.Empty(SettingsCatalog.Differences(s, loaded.Settings));
        Assert.Equal(SettingSource.SettingsJson, loaded.Sources["CouchDisplay"]);
        Assert.Equal(SettingSource.Default, loaded.Sources["TvOnExit"]);
    }

    [Fact]
    public void The_previous_file_is_kept_as_a_backup()
    {
        const string before = "{ // mine\n  \"TvHdmiPort\": 2, \"SomethingOld\": 1 }";
        _files.Files[_paths.SettingsFile] = before;

        var result = Writer().Save(SettingsCatalog.With(new CouchSettings(), "TvHdmiPort", 4));

        Assert.True(result.Changed);
        Assert.Equal(_paths.SettingsFile + ".bak", result.BackupFile);
        Assert.Equal(before, _files.Files[_paths.SettingsFile + ".bak"]);
        Assert.DoesNotContain("SomethingOld", _files.Files[_paths.SettingsFile]); // unknown keys are not carried over
        Assert.Equal(4, Load().Settings.TvHdmiPort);
    }

    [Fact]
    public void No_backup_when_there_was_no_file()
    {
        var result = Writer().Save(new CouchSettings());
        Assert.True(result.Saved);
        Assert.Null(result.BackupFile);
        Assert.False(_files.FileExists(_paths.SettingsFile + ".bak"));
        Assert.Contains(_paths.DataDirectory, _files.Directories);
    }

    [Fact]
    public void Saving_the_same_settings_again_writes_nothing()
    {
        var s = SettingsCatalog.With(new CouchSettings(), "TvOnExit", "none");
        Writer().Save(s);
        _files.Writes.Clear();

        var again = Writer().Save(s);

        Assert.True(again.Saved);
        Assert.False(again.Changed);
        Assert.Empty(_files.Writes);
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_reported_not_thrown()
    {
        _files.FailWrites = true;
        var result = Writer().Save(SettingsCatalog.With(new CouchSettings(), "TvOnExit", "none"));
        Assert.False(result.Saved);
        Assert.Contains("could not write", result.Message);
    }
}
