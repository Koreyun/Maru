using Couch.Core.Settings;

namespace Couch.Tests.Settings;

public class SettingsCatalogTests
{
    [Fact]
    public void Every_setting_has_metadata()
    {
        // A new setting without [SettingInfo] would be missing from the settings screen.
        Assert.Empty(SettingsCatalog.Missing);
        Assert.Equal(SettingsLoader.Properties.Count, SettingsCatalog.All.Count);
    }

    [Fact]
    public void Every_label_and_help_is_written_and_labels_are_unique()
    {
        foreach (var d in SettingsCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Label), d.Name);
            Assert.False(string.IsNullOrWhiteSpace(d.Help), d.Name);
            Assert.EndsWith(".", d.Help);
        }
        // One shared label: the TV's input is HDMI for an Android TV and a webOS input for an LG,
        // and the two rows never show together (SettingVisibility).
        string[] sharesItsLabel = ["TvWebOsInputId"];
        var labels = SettingsCatalog.All.Where(d => !sharesItsLabel.Contains(d.Name)).Select(d => d.Label).ToList();
        Assert.Equal(labels.Count, labels.Distinct().Count());
        Assert.Equal(SettingsCatalog.Get("TvHdmiPort").Label, SettingsCatalog.Get("TvWebOsInputId").Label);
    }

    [Fact]
    public void Every_group_has_settings_a_label_and_help()
    {
        foreach (var g in SettingsCatalog.Groups)
        {
            Assert.NotEmpty(SettingsCatalog.InGroup(g));
            Assert.False(string.IsNullOrWhiteSpace(SettingsCatalog.GroupLabel(g)));
            Assert.False(string.IsNullOrWhiteSpace(SettingsCatalog.GroupHelp(g)));
        }
    }

    [Fact]
    public void Numbers_have_limits_that_hold_the_default()
    {
        foreach (var d in SettingsCatalog.All.Where(d => d.Kind == SettingKind.Number))
        {
            Assert.NotEqual(int.MinValue, d.Info.Min);
            Assert.NotEqual(int.MaxValue, d.Info.Max);
            Assert.True(d.Info.Min < d.Info.Max, d.Name);
            Assert.True(d.Info.Step > 0, d.Name);
            Assert.InRange((int)d.DefaultValue!, d.Info.Min, d.Info.Max);
        }
    }

    [Fact]
    public void Only_numbers_have_limits_and_only_text_has_choices()
    {
        foreach (var d in SettingsCatalog.All.Where(d => d.Kind != SettingKind.Number))
        {
            Assert.Equal(int.MinValue, d.Info.Min);
            Assert.Equal(int.MaxValue, d.Info.Max);
        }
        foreach (var d in SettingsCatalog.All.Where(d => d.Info.Choices.Length > 0))
            Assert.Equal(SettingKind.Choice, d.Kind);
    }

    [Fact]
    public void Choices_hold_the_default_and_have_no_repeats()
    {
        foreach (var d in SettingsCatalog.All.Where(d => d.Kind == SettingKind.Choice))
        {
            Assert.Contains(d.Choices, c => string.Equals(c.Value, (string)d.DefaultValue!, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(d.Choices.Count, d.Choices.Select(c => c.Value.ToLowerInvariant()).Distinct().Count());
            Assert.All(d.Choices, c => Assert.False(string.IsNullOrWhiteSpace(c.Label)));
        }
    }

    [Theory]
    [InlineData(nameof(CouchSettings.CouchDisplay), "tv", "layout", "external", "internal", "clone", "extend", "none")]
    [InlineData(nameof(CouchSettings.TvOnExit), "home", "sleep", "none")]
    [InlineData(nameof(CouchSettings.Frontend), "couch", "none")]
    [InlineData(nameof(CouchSettings.TvBrand), "lg", "androidtv", "none")]
    [InlineData(nameof(CouchSettings.TvWebOsInputId), "HDMI_1", "HDMI_2", "HDMI_3", "HDMI_4")]
    [InlineData(nameof(CouchSettings.TvAdbClient), "adb.exe", "builtin")]
    [InlineData(nameof(CouchSettings.DeskDisplayFallback), "extend", "clone", "internal", "external")]
    public void Choice_settings_offer_exactly_what_the_engine_understands(string name, params string[] values)
    {
        var d = SettingsCatalog.Get(name);
        Assert.Equal(SettingKind.Choice, d.Kind);
        Assert.Equal(values.OrderBy(v => v), d.Choices.Select(c => c.Value).OrderBy(v => v));
    }

    [Fact]
    public void Workarounds_are_marked()
    {
        var marked = SettingsCatalog.All.Where(d => d.Info.Workaround).Select(d => d.Name).ToArray();
        Assert.Equal(
            [nameof(CouchSettings.RefreshHdrOnReturn), nameof(CouchSettings.TvResendInputFromStandby), nameof(CouchSettings.WindowRecheckSeconds), nameof(CouchSettings.ReadXboxButton),
             nameof(CouchSettings.QuickMenuTapAltForFocus), nameof(CouchSettings.QuickMenuKeepsGamePicture), nameof(CouchSettings.GameEndSettleSeconds), nameof(CouchSettings.DeskAudioWaitSeconds), nameof(CouchSettings.CouchAudioSettleSeconds),
             nameof(CouchSettings.PassthroughExclusiveForHd), nameof(CouchSettings.PassthroughFallbackToPcm), nameof(CouchSettings.SurroundSteadyDolbyDigital), nameof(CouchSettings.ShellGpuPictureMemoryMb),
             nameof(CouchSettings.RefreshMatchPauseSeconds), nameof(CouchSettings.ShellStepsAsideForGames), nameof(CouchSettings.PlayerOverlayInVideo),
             nameof(CouchSettings.PlayerVideoReadyAtFullSize), nameof(CouchSettings.PlayerPauseForQuickMenu),
             nameof(CouchSettings.TitleProfilePauseSeconds), nameof(CouchSettings.DoNotDisturbApplyLive),
             nameof(CouchSettings.StopTaskbarFlashesInCouchMode), nameof(CouchSettings.PowerTvOffWaitSeconds), nameof(CouchSettings.KeepCouchWhenDeskNotBack), nameof(CouchSettings.WatchSharesByTimer),
             nameof(CouchSettings.WebAppTvUserAgent), nameof(CouchSettings.WebAppTvFullPicture), nameof(CouchSettings.WebAppHideDeviceNotice), nameof(CouchSettings.WebAppHideFullScreenBox), nameof(CouchSettings.WebAppAwakeUnderMenu), nameof(CouchSettings.WebAppKeepsEdgeSignedOut), nameof(CouchSettings.WebAppReturnSettleMs)],
            marked);
        Assert.All(SettingsCatalog.All.Where(d => d.Info.Workaround), d => Assert.StartsWith("Workaround", d.Help));
    }

    [Fact]
    public void Kinds_follow_the_types()
    {
        Assert.Equal(SettingKind.Toggle, SettingsCatalog.Get("TvControl").Kind);
        Assert.Equal(SettingKind.Number, SettingsCatalog.Get("TvHdmiPort").Kind);
        Assert.Equal(SettingKind.Text, SettingsCatalog.Get("SplashStartText").Kind);
        Assert.Equal(SettingKind.List, SettingsCatalog.Get("MediaFolders").Kind);
        Assert.Equal(SettingKind.Choice, SettingsCatalog.Get("Frontend").Kind);
    }

    [Fact]
    public void The_lists_named_in_the_brief_are_lists()
    {
        foreach (var n in new[] { "DeskMonitorIds", "NeverCoverApps", "MediaFolders" })
            Assert.Equal(SettingKind.List, SettingsCatalog.Get(n).Kind);
    }



    [Fact]
    public void With_refuses_the_wrong_type()
    {
        Assert.Throws<ArgumentException>(() => SettingsCatalog.With(new CouchSettings(), "TvControl", "yes"));
    }

    [Fact]
    public void Differences_lists_changed_settings_in_order()
    {
        var a = new CouchSettings();
        var b = SettingsCatalog.With(SettingsCatalog.With(a, "TvOnExit", "sleep"), "CouchDisplay", "extend");
        Assert.Equal(["CouchDisplay", "TvOnExit"], SettingsCatalog.Differences(a, b).Select(d => d.Name));
    }

    [Theory]
    [InlineData("TvControl", true, "On")]
    [InlineData("TvHdmiPort", 3, "3")]
    [InlineData("CouchIdleSeconds", 20, "20 s")]
    [InlineData("SplashSoundVolume", 35, "35%")]
    [InlineData("TvOnExit", "sleep", "Go to sleep")]
    [InlineData("TvOnExit", "odd", "odd")]
    [InlineData("CouchAudioDevice", "", "Not switched")]
    [InlineData("DeskAudioDevice", "", "Not set")]
    [InlineData("ShellExe", "", "Automatic")]
    [InlineData("Hotkey", "", "Off")]
    [InlineData("SplashLeaveText", "RETURNING TO DESKTOP", "Returning to desktop")]
    [InlineData("SplashLeaveText", "Returning to desk", "Returning to desk")]
    [InlineData("SplashStartText", "It's starting", "It's starting")]
    [InlineData("AdbPath", @"%LOCALAPPDATA%\Maru\tools\platform-tools\adb.exe", "Usual place")]
    [InlineData("ShellExe", @"D:\Maru\Maru.exe", "On drive D")]
    [InlineData("ShellExe", @"C:\Users\x\AppData\Local\MaruApp\current\Maru.exe", "On drive C")]
    [InlineData("UpdateSource", @"\\homeserver\maru-releases", "Network folder")]
    [InlineData("UpdateSource", "https://github.com/someone/maru", "GitHub")]
    [InlineData("UpdateSource", "https://www.example.com/maru/", "example.com")]
    [InlineData("UpdateSource", @"E:\Releases", "Folder on drive E")]
    [InlineData("CouchAudioDevice", "HISENSE", "Hisense")]
    [InlineData("CouchAudioDevice", "LG ULTRAGEAR+ (NVIDIA High Definition Audio)", "LG UltraGear+")]
    [InlineData("TvAdbClient", "adb.exe", "Google's Android tool")]
    [InlineData("TvMonitorId", "HEC002F", "Hisense screen")]
    public void Values_are_shown_in_words(string name, object value, string shown)
    {
        Assert.Equal(shown, SettingsCatalog.Get(name).Format(value));
    }

    [Fact]
    public void Lists_are_shown_by_count()
    {
        var d = SettingsCatalog.Get("MediaFolders");
        Assert.Equal("None", d.Format(Array.Empty<string>()));
        Assert.Equal("Films on drive D", d.Format(new[] { @"D:\Films" }));
        Assert.Equal("2 folders", d.Format(new[] { "a", "b" }));
        Assert.Equal("16 apps", SettingsCatalog.Get("NeverCoverApps").Format(new CouchSettings().NeverCoverApps));
    }

    [Fact]
    public void Every_list_says_what_it_holds()
    {
        // "17 items" says nothing; every list names its items ("17 apps", "2 folders").
        Assert.All(SettingsCatalog.All.Where(d => d.Kind == SettingKind.List && !d.Info.IsScreen),
            d => Assert.NotEqual("", d.Info.ItemNoun));
    }

    [Fact]
    public void Screens_are_shown_by_name_never_by_id()
    {
        var names = new Dictionary<string, string> { ["GSM5CE9"] = "LG Ultragear", ["AOC2590"] = "AOC screen" };
        Assert.Equal("LG Ultragear and AOC screen", SettingsCatalog.Get("DeskMonitorIds").Format(new[] { "GSM5CE9", "AOC2590" }, names));
        Assert.Equal("3 screens", SettingsCatalog.Get("DeskMonitorIds").Format(new[] { "GSM5CE9", "AOC2590", "DEL1234" }, names));
        Assert.Equal("LG Ultragear", SettingsCatalog.Get("TvMonitorId").Format("GSM5CE9", names));
        Assert.Equal("Screen", SettingsCatalog.Get("TvMonitorId").Format("ZZZ0001", names));
    }


    [Fact]
    public void The_log_keeps_the_stored_value()
    {
        Assert.Equal("[GSM5CE9, AOC2590]", SettingsCatalog.Get("DeskMonitorIds").LogText(new[] { "GSM5CE9", "AOC2590" }));
        Assert.Equal(@"D:\Maru\M.exe", SettingsCatalog.Get("ShellExe").LogText(@"D:\Maru\M.exe"));
    }

    [Fact]
    public void Get_reads_what_the_property_holds_for_every_setting()
    {
        // Get reads through a delegate made from the getter (speed, 2026-12-09): the same values
        // as reflection, on the defaults and on settings where every value has been changed.
        var changed = new CouchSettings();
        foreach (var d in SettingsCatalog.All)
        {
            object? other = d.Property.PropertyType == typeof(bool) ? !(bool)d.Get(changed)!
                : d.Property.PropertyType == typeof(int) ? (int)d.Get(changed)! + 1
                : d.Property.PropertyType == typeof(string) ? d.Get(changed) + "x"
                : d.Property.PropertyType == typeof(string[]) ? new[] { "a", d.Name }
                : d.Get(changed);
            d.Property.SetValue(changed, other);
        }
        foreach (var settings in new[] { new CouchSettings(), changed })
            foreach (var d in SettingsCatalog.All)
            {
                Assert.Equal(d.Property.GetValue(settings), d.Get(settings));
                Assert.Equal(d.Get(settings), d.Get(settings)); // the second read (the kept delegate) too
            }
        Assert.All(SettingsCatalog.All, d => Assert.False(d.IsDefault(changed), d.Name));
    }
}
