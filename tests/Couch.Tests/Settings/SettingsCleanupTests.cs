using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Shell.Desk;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

/// <summary>
/// The settings clean-up (2026-12-20): six pages and Profiles, Everyday rows with the rest under
/// More options, a Tester page only in a tester build, rows that show only when they apply, and
/// merged switches whose old values in settings.json are carried over.
/// </summary>
public class SettingsCleanupTests
{
    private static readonly AppPaths Paths = new(@"C:\Users\test\AppData\Local"); // never the real settings.json
    private static readonly SettingsEnvironment Public = new(Tester: false);
    private static readonly SettingsEnvironment TesterBuild = new(Tester: true);

    private static SettingsLoadResult Load(string json)
    {
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = json;
        return new SettingsLoader(files, Paths).Load();
    }

    private static bool Shown(string name, CouchSettings s, SettingsEnvironment? env = null) => SettingsCatalog.Get(name).Shown(s, env ?? Public);

    // ---- Tiers ----

    [Fact]
    public void Every_workaround_is_a_tester_setting()
    {
        var workarounds = SettingsCatalog.All.Where(d => d.Info.Workaround).ToList();
        Assert.NotEmpty(workarounds);
        Assert.All(workarounds, d => Assert.True(d.Tier == SettingTier.Tester, d.Name));
    }

    [Fact]
    public void Each_page_opens_on_a_short_list()
    {
        var vm = new SettingsViewModel(new MemorySettingsStore(new CouchSettings())) { Env = Public };
        foreach (var g in vm.Groups)
        {
            Assert.InRange(vm.PageRows(g).Count + (vm.MoreRows(g).Count > 0 ? 1 : 0), 1, 5); // five fit on the TV without scrolling
            Assert.InRange(vm.MoreRows(g).Count, 0, 10);
            Assert.All(vm.Items(g), i => Assert.Equal(SettingTier.Everyday, i.Setting.Tier));
            Assert.All(vm.MoreItems(g), i => Assert.Equal(SettingTier.More, i.Setting.Tier));
        }
        // Far fewer rows at first sight than the 201 settings there were.
        Assert.InRange(vm.Groups.Sum(g => vm.PageRows(g).Count), 20, 30);
    }

    [Fact]
    public void Tester_settings_show_only_in_a_tester_build()
    {
        var s = new CouchSettings();
        var tester = SettingsCatalog.All.Where(d => d.Tier == SettingTier.Tester).ToList();
        Assert.All(tester, d => Assert.False(d.Shown(s, Public), d.Name));
        Assert.Contains(tester, d => d.Shown(s, TesterBuild));

        var pub = new SettingsViewModel(new MemorySettingsStore(s)) { Env = Public };
        Assert.False(pub.HasTesterPage);
        Assert.Empty(pub.TesterItems());
        var dev = new SettingsViewModel(new MemorySettingsStore(s)) { Env = TesterBuild };
        Assert.True(dev.HasTesterPage);
        Assert.Contains(dev.TesterItems(), i => i.Name == nameof(CouchSettings.WindowRecheckSeconds));
        Assert.DoesNotContain(dev.Groups.SelectMany(g => dev.Items(g).Concat(dev.MoreItems(g))).Concat(SettingSections.All.SelectMany(dev.SectionItems)), i => i.Setting.Tier == SettingTier.Tester);
    }

    [Fact]
    public void Find_a_setting_says_where_a_more_or_tester_setting_is()
    {
        Assert.Equal("Sound › More options", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.AudioPassthroughDevices))));
        Assert.Equal("Watching › Subtitles", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.SubtitleSize))));
        Assert.Equal("Watching › More options › Scrub thumbnails", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.TrickplayIntervalSeconds))));
        Assert.Equal("Tester", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.WindowRecheckSeconds))));
        Assert.Equal("Look", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.HomeShowsClock))));
        Assert.Equal("Look › Colours", SettingsCatalog.Place(SettingsCatalog.Get(nameof(CouchSettings.Theme))));
    }

    [Fact]
    public void Waiting_for_the_desk_is_the_screens_list_it_always_was()
    {
        // Before the clean-up these were the Displays group, and DeskDisplayFallback (LiveSettings).
        string[] expected =
        [
            "CouchDisplay", "TvMonitorId", "DeskMonitorIds", "DisableWindowAnimationsInCouchMode", "RefreshHdrOnReturn", "TvInDeskLayout",
            "RestoreWindowPositions", "WindowRecheckSeconds", "MatchRefreshRate", "RefreshMatchAllowMultiples", "CouchTvRateForFilms",
            "RefreshMatchPauseSeconds", "RefreshMatchWhitelist", "ApplyTitleProfiles", "TitleProfilePauseSeconds", "DeskDisplayFallback",
            "RestoreIconsAndPointer", "TvWaitSeconds", // later
        ];
        Assert.Equal(expected.Order(), SettingsCatalog.All.Where(LiveSettings.WaitsForDesk).Select(d => d.Name).Order());
    }

    // ---- Rows that show only when they apply ----

    [Fact]
    public void Each_kind_of_tv_shows_only_its_own_rows()
    {
        var android = new CouchSettings { TvControl = true, TvBrand = "androidtv" };
        var lg = new CouchSettings { TvControl = true, TvBrand = "lg" };
        var none = new CouchSettings { TvControl = true, TvBrand = "none" };
        var off = new CouchSettings { TvControl = false, TvBrand = "lg" };

        Assert.True(Shown(nameof(CouchSettings.TvHdmiPort), android));
        Assert.False(Shown(nameof(CouchSettings.TvWebOsInputId), android));
        Assert.True(Shown(nameof(CouchSettings.TvWebOsInputId), lg));
        Assert.False(Shown(nameof(CouchSettings.TvHdmiPort), lg));
        Assert.False(Shown(nameof(CouchSettings.AdbPath), lg));
        foreach (var s in new[] { none, off })
        {
            foreach (var name in new[] { "TvHdmiPort", "TvWebOsInputId", "TvOnExit", "ControlTvVolume", "TvInputShellCommand", "TvWebOsHomeAppId" })
                Assert.False(Shown(name, s, TesterBuild), name);
            Assert.True(Shown(nameof(CouchSettings.TvBrand), s)); // to choose one again
        }
    }

    [Fact]
    public void Tv_type_none_stands_for_tv_control_off()
    {
        var d = SettingsCatalog.Get(nameof(CouchSettings.TvBrand));
        Assert.Contains(d.Info.Choices, c => c.StartsWith("none|", StringComparison.Ordinal));
        Assert.True(SettingsCatalog.Get(nameof(CouchSettings.TvControl)).Info.NoLongerShown);
        Assert.Equal("none", d.Shows(new CouchSettings { TvControl = false, TvBrand = "lg" }));
        Assert.Equal("lg", d.Shows(new CouchSettings { TvControl = true, TvBrand = "lg" }));

        var store = new MemorySettingsStore(new CouchSettings { TvControl = true, TvBrand = "androidtv" });
        var vm = new SettingsViewModel(store) { Env = Public };
        vm.SetChoice(nameof(CouchSettings.TvBrand), "none");
        Assert.False(store.Current.TvControl);
        vm.SetChoice(nameof(CouchSettings.TvBrand), "lg");
        Assert.True(store.Current.TvControl);
        Assert.Equal("lg", store.Current.TvBrand);
    }

    [Fact]
    public void A_switchs_fine_tuning_shows_while_it_is_on()
    {
        Assert.False(Shown(nameof(CouchSettings.MouseModeSpeed), new CouchSettings { MouseModeShortcut = false }));
        Assert.True(Shown(nameof(CouchSettings.MouseModeSpeed), new CouchSettings { MouseModeShortcut = true }));
        Assert.False(Shown(nameof(CouchSettings.ScreensaverDimMinutes), new CouchSettings { ScreensaverMinutes = 0 }));
        Assert.True(Shown(nameof(CouchSettings.ScreensaverDimMinutes), new CouchSettings { ScreensaverMinutes = 10 }));
        Assert.False(Shown(nameof(CouchSettings.PhoneRemotePort), new CouchSettings { PhoneRemote = false }));
        Assert.False(Shown(nameof(CouchSettings.LudusaviPath), new CouchSettings { BackUpSavesAfterPlay = false }));
        Assert.True(Shown(nameof(CouchSettings.LudusaviPath), new CouchSettings { BackUpSavesAfterPlay = true }));
    }

    [Fact]
    public void Share_settings_show_only_with_a_share_among_the_folders()
    {
        Assert.False(Shown(nameof(CouchSettings.ShareTimeoutSeconds), new CouchSettings { MediaFolders = [@"D:\Films"] }));
        Assert.True(Shown(nameof(CouchSettings.ShareTimeoutSeconds), new CouchSettings { MediaFolders = [@"D:\Films", @"\\nas\films"] }));
    }

    [Fact]
    public void Rtx_rows_hide_only_when_there_is_surely_no_rtx_card()
    {
        var s = new CouchSettings();
        Assert.True(SettingsCatalog.Get(nameof(CouchSettings.RtxVideoHdr)).Shown(s, Public with { HasRtxGpu = null }));
        Assert.True(SettingsCatalog.Get(nameof(CouchSettings.RtxVideoHdr)).Shown(s, Public with { HasRtxGpu = true }));
        Assert.False(SettingsCatalog.Get(nameof(CouchSettings.RtxVideoHdr)).Shown(s, Public with { HasRtxGpu = false }));
    }

    [Fact]
    public void Receiver_workarounds_wait_for_a_receiver()
    {
        Assert.False(Shown(nameof(CouchSettings.PassthroughFallbackToPcm), new CouchSettings(), TesterBuild));
        Assert.True(Shown(nameof(CouchSettings.PassthroughFallbackToPcm), new CouchSettings { AudioPassthroughDevices = ["dev|ac3"] }, TesterBuild));
    }

    [Fact]
    public void Surround_rows_wait_for_surround_but_its_own_page_shows_them()
    {
        var off = new CouchSettings { SurroundAuto = false };
        var surround = SettingsCatalog.All.First(d => d.OnSurroundPage && d.Tier != SettingTier.Tester && !SettingVisibility.RuledSettings.Contains(d.Name));
        Assert.False(surround.Shown(off, Public));
        Assert.True(surround.Shown(off, Public with { SurroundPage = true }));
        Assert.True(surround.Shown(new CouchSettings { SurroundAuto = true }, Public));
    }

    [Fact]
    public void Retired_rows_are_gone_from_the_screens_but_still_load()
    {
        foreach (var name in new[] { nameof(CouchSettings.Frontend), nameof(CouchSettings.RestoreDeskWhenFrontendCloses), nameof(CouchSettings.TvControl) })
            Assert.True(SettingsCatalog.Get(name).Info.NoLongerShown, name);
        Assert.False(Shown(nameof(CouchSettings.OndolLink), new CouchSettings()));
    }

    // ---- Merges and settings.json carried over ----

    [Theory]
    [InlineData("""{ "SkipIntro": false }""", "off")]
    [InlineData("""{ "SkipIntro": true, "SkipIntroAutomatically": true }""", "auto")]
    [InlineData("""{ "SkipIntroAutomatically": true }""", "auto")]
    [InlineData("""{ "SkipIntro": true }""", "offer")]
    [InlineData("""{ "SkipIntro": false, "SkipIntros": "auto" }""", "auto")] // the new one wins
    [InlineData("""{ }""", "offer")]
    public void Skip_intro_switches_become_the_one_choice(string json, string expected)
    {
        var r = Load(json);
        Assert.Equal(expected, r.Settings.SkipIntros);
        Assert.Equal(expected != "off", r.Settings.SkipIntro);
        Assert.Equal(expected == "auto", r.Settings.SkipIntroAutomatically);
        Assert.Empty(r.Warnings);
    }

    [Theory]
    [InlineData("""{ "SurroundAiSplit": false }""", "off")]
    [InlineData("""{ "SurroundAiSplit": true, "SurroundUpmixStyle": "ai" }""", "ai")]
    [InlineData("""{ "SurroundAiSplit": true, "SurroundUpmixStyle": "receiver" }""", "receiver")]
    [InlineData("""{ "SurroundMusic": true }""", "receiver")]
    [InlineData("""{ "SurroundAiSplit": false, "SurroundUpmix": "ai" }""", "ai")]
    [InlineData("""{ }""", "receiver")]
    public void Surround_music_switches_become_the_one_choice(string json, string expected)
    {
        var r = Load(json);
        Assert.Equal(expected, r.Settings.SurroundUpmix);
        Assert.Equal(expected != "off", r.Settings.SurroundAiSplit);
        Assert.Equal(expected == "ai" ? "ai" : "receiver", r.Settings.SurroundUpmixStyle);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void Interface_sounds_off_becomes_a_volume_of_nought()
    {
        var off = Load("""{ "UiSounds": false, "UiSoundVolume": 70 }""");
        Assert.Equal(0, off.Settings.UiSoundVolume);
        Assert.False(off.Settings.UiSounds);
        Assert.Empty(off.Warnings);
        var on = Load("""{ "UiSounds": true, "UiSoundVolume": 70 }""");
        Assert.Equal(70, on.Settings.UiSoundVolume);
        Assert.True(on.Settings.UiSounds);
    }

    [Fact]
    public void The_quick_menus_clock_follows_show_the_clock()
    {
        var r = Load("""{ "QuickMenuShowsTime": true, "HomeShowsClock": false }""");
        Assert.False(r.Settings.QuickMenuShowsTime);
        Assert.Empty(r.Warnings); // passed over quietly, not "unknown setting"
        Assert.True(new CouchSettings { HomeShowsClock = true }.QuickMenuShowsTime);
    }

    [Fact]
    public void The_merged_names_are_gone_from_the_catalog()
    {
        foreach (var name in SettingsLoader.Merged)
            Assert.DoesNotContain(SettingsCatalog.All, d => d.Name == name);
        Assert.Equal(SettingTier.Everyday, SettingsCatalog.Get(nameof(CouchSettings.SkipIntros)).Tier);
        Assert.Equal(["off", "offer", "auto"], SettingsCatalog.Get(nameof(CouchSettings.SkipIntros)).Info.Choices.Select(c => c.Split('|')[0]));
        Assert.Equal(["off", "receiver", "ai"], SettingsCatalog.Get(nameof(CouchSettings.SurroundUpmix)).Info.Choices.Select(c => c.Split('|')[0]));
    }

    [Fact]
    public void A_carried_over_value_is_saved_under_its_new_name()
    {
        var files = new FakeFileSystem();
        files.Files[Paths.SettingsFile] = """{ "SkipIntro": false, "UiSounds": false }""";
        var vm = new SettingsViewModel(new FileSettingsStore(files, Paths));
        vm.Toggle(nameof(CouchSettings.ReduceMotion)); // any save
        var text = files.Files[Paths.SettingsFile];
        Assert.Contains("\"SkipIntros\": \"off\"", text);
        Assert.Contains("\"UiSoundVolume\": 0", text);
        Assert.DoesNotContain("\"SkipIntro\":", text);
        Assert.DoesNotContain("\"UiSounds\"", text);
    }

    [Fact]
    public void The_rating_country_follows_the_windows_region()
    {
        Assert.Contains(new CouchSettings().RatingCountry, new[] { "CA", "US", "GB", "IE", "AU", "NZ", "DE", "FR" });
    }

    // ---- The desk window ----

    [Fact]
    public void The_desk_window_puts_more_settings_under_more_options_and_tester_ones_on_their_own_page()
    {
        var store = new MemorySettingsStore(new CouchSettings());
        var pub = new DeskSettingsModel(store, env: Public);
        var sound = pub.Section(nameof(SettingGroup.Sound));
        Assert.Contains(pub.More(sound), s => s.Name == nameof(CouchSettings.AudioPassthroughDevices));
        Assert.DoesNotContain(pub.In(sound), s => s.Name == nameof(CouchSettings.AudioPassthroughDevices));
        Assert.DoesNotContain(pub.Sections, s => s.Key == DeskSection.TesterKey);

        var dev = new DeskSettingsModel(store, env: TesterBuild);
        Assert.Contains(dev.In(dev.Section(DeskSection.TesterKey)), s => s.Name == nameof(CouchSettings.WindowRecheckSeconds));
        Assert.Equal(DeskSection.TesterKey, dev.SectionKeyFor(SettingsCatalog.Get(nameof(CouchSettings.WindowRecheckSeconds))));
    }
}
