using System.Text.Json;
using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

/// <summary>
/// A-11: every setting has a rule, the screens and settings.json obey the same one, and a hand
/// edit with a bad value loads as the default with one warning, the file left as it is.
/// </summary>
public class SettingValidationTests
{
    private static readonly AppPaths Paths = new(@"C:\Users\test\AppData\Local"); // never the real settings.json

    public static TheoryData<string> AllSettings()
    {
        var data = new TheoryData<string>();
        foreach (var d in SettingsCatalog.All) data.Add(d.Name);
        return data;
    }

    /// <summary>One value the rule must refuse, as it would be typed into settings.json.</summary>
    private static object Bad(SettingDescriptor d) => d.Kind switch
    {
        SettingKind.Toggle => "yes",
        SettingKind.Number => d.Info.Max + 1,
        SettingKind.Choice => "no-such-choice",
        SettingKind.List when d.Info.IsPath => new[] { "movies" },
        SettingKind.List when d.Info.IsScreen => new[] { "not a screen" },
        SettingKind.List when d.Info.IsProcess => new[] { @"C:\Games\game.exe" },
        SettingKind.List when d.Info.IsPassthroughDevices => new[] { "{receiver}|mp3" },
        SettingKind.List => new[] { "" },
        _ when d.Name == nameof(CouchSettings.Hotkey) => "Win+Banana",
        _ when d.Info.IsUpdateSource => "http://updates.example.com",
        _ when d.Info.IsPath => @"relative\file.exe",
        _ when d.Info.IsScreen => "HDMI1",
        _ when d.Info.IsController => "VID 045E PID 0B13",
        _ when d.Info.ShownInCapitals => new string('A', 41),
        _ => "two\nlines",
    };

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void Every_setting_has_a_rule(string name)
    {
        var d = SettingsCatalog.Get(name);
        Assert.False(string.IsNullOrWhiteSpace(SettingValidation.Rule(d)),
            $"{name} has no validation rule: give its SettingInfo a flag (IsPath, IsScreen, ...) or add it to SettingValidation.TextRules");
    }

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void The_default_is_allowed(string name)
    {
        var d = SettingsCatalog.Get(name);
        Assert.Null(SettingValidation.Problem(d, d.DefaultValue));
    }

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void A_bad_value_is_refused_with_a_sentence(string name)
    {
        var d = SettingsCatalog.Get(name);
        string? problem = SettingValidation.Problem(d, Bad(d));
        Assert.False(string.IsNullOrWhiteSpace(problem), $"{name} accepted {JsonSerializer.Serialize(Bad(d))}");
        Assert.EndsWith(".", problem);
    }

    [Theory]
    [MemberData(nameof(AllSettings))]
    public void A_bad_hand_edit_loads_as_the_default_with_one_warning(string name)
    {
        var d = SettingsCatalog.Get(name);
        var files = new FakeFileSystem();
        string json = "{ \"" + name + "\": " + JsonSerializer.Serialize(Bad(d)) + " }";
        files.Files[Paths.SettingsFile] = json;
        var result = new SettingsLoader(files, Paths).Load();
        Assert.True(SettingsCatalog.ValuesEqual(d.DefaultValue, d.Get(result.Settings)), $"{name} did not fall back to its default");
        Assert.Equal([name], result.NotValid);
        Assert.Single(result.Warnings, w => w.Contains(name, StringComparison.Ordinal));
        Assert.Equal(SettingSource.Default, result.Sources[name]);
        Assert.Equal(json, files.Files[Paths.SettingsFile]); // nothing rewritten
        Assert.Empty(files.Writes);
    }

    [Fact]
    public void Every_number_has_real_limits()
    {
        foreach (var d in SettingsCatalog.All.Where(d => d.Kind == SettingKind.Number))
        {
            Assert.NotEqual(int.MinValue, d.Info.Min);
            Assert.NotEqual(int.MaxValue, d.Info.Max);
            Assert.InRange((int)d.DefaultValue!, d.Info.Min, d.Info.Max);
        }
    }

    [Fact]
    public void The_warning_names_the_value_the_rule_and_the_default()
    {
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = """{ "CouchIdleSeconds": -5, "TvHdmiPort": 9, "Theme": "neon", "MediaFolders": [ "D:\\movies" ] }""";
        var result = new SettingsLoader(files, Paths).Load();
        Assert.Contains(result.Warnings, w => w.StartsWith("settings.json: CouchIdleSeconds = -5 is not allowed (a whole number from 0 to 3600", StringComparison.Ordinal) && w.EndsWith("; using 20 s", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("settings.json: TvHdmiPort = 9 is not allowed", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("settings.json: Theme = \"neon\" is not allowed", StringComparison.Ordinal) && w.EndsWith("using Ink", StringComparison.Ordinal));
        Assert.Equal(["CouchIdleSeconds", "TvHdmiPort", "Theme"], result.NotValid);
        Assert.Equal([@"D:\movies"], result.Settings.MediaFolders); // the good one is kept
    }

    [Fact]
    public void A_grace_period_of_zero_is_refused()
    {
        // 0 would take a key press while walking to the couch as "back at the desk".
        var d = SettingsCatalog.Get(nameof(CouchSettings.DeskReturnGraceSeconds));
        Assert.NotNull(SettingValidation.Problem(d, 0));
    }

    [Fact]
    public void The_allowed_TV_rates_must_be_rates()
    {
        var d = SettingsCatalog.Get(nameof(CouchSettings.RefreshMatchWhitelist));
        Assert.Null(SettingValidation.Problem(d, new[] { "23.976", "24", "50", "59.94" }));
        Assert.Equal("\"fast\" is not a refresh rate. Use numbers like 23.976, 24 or 50.", SettingValidation.Problem(d, new[] { "24", "fast" }));
    }

    [Fact]
    public void The_owners_settings_load_without_a_notice()
    {
        var files = new FakeFileSystem();
        // His file as File.ReadAllText returns it (the byte order mark is already gone).
        files.Files[Paths.SettingsFile] = "{\r\n  \"MediaFolders\": [ \"D:\\\\movies\" ],\r\n  \"GameFolders\": [ \"D:\\\\Games\" ]\r\n}";
        var result = new SettingsLoader(files, Paths).Load();
        Assert.Empty(result.NotValid);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void The_settings_screens_show_a_calm_notice_until_the_next_save()
    {
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = """{ "CouchIdleSeconds": -5, "Theme": "neon" }""";
        var vm = new SettingsViewModel(new FileSettingsStore(files, Paths));
        Assert.Equal("2 settings in settings.json were not valid and use their defaults.", vm.Notice);
        Assert.Equal(2, vm.NoticeDetails.Count(w => w.Contains("is not allowed")));
        vm.Toggle(nameof(CouchSettings.ReduceMotion));
        Assert.Equal("", vm.Notice);
        Assert.Equal("1 setting in settings.json was not valid and uses its default.", SettingValidation.NoticeText(1));
    }
}
