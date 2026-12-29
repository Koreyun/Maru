using System.Text.Json.Nodes;
using Couch.Core.IO;
using Couch.Core.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

public class SettingsLoaderTests
{
    private readonly FakeFileSystem _files = new();
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local");

    private SettingsLoadResult Load() => new SettingsLoader(_files, _paths).Load();


    [Fact]
    public void Paths_match_the_planned_layout()
    {
        Assert.Equal(@"C:\Users\test\AppData\Local\Maru\settings.json", _paths.SettingsFile);
        Assert.Equal(@"C:\Users\test\AppData\Local\Maru\logs", _paths.LogDirectory);
    }

    // ---- defaults ----


    [Fact]
    public void Every_setting_is_covered()
    {
        // The first settings, by name (from the old scripts' SETTINGS block). If a setting is added
        // to or dropped from CouchSettings, this list has to change with it on purpose. Dropped:
        // SettingsLoader.Retired (MultiMonitorTool, RestoreFrontendEarly, PlayniteFullscreenExe,
        // BigPictureWindowTitle).
        string[] prototype =
        [
            "CouchDisplay", "TvMonitorId", "DeskMonitorIds",
            "DisableWindowAnimationsInCouchMode", "RefreshHdrOnReturn", "TvControl", "TvHdmiPort",
            "TvOnExit", "TvInputShellCommand", "AdbPath", "RestoreWindowPositions", "TvInDeskLayout",
            "DeskDisplayFallback", "ControllerHardwareId", "CouchIdleSeconds", "ShowSplash",
            "SplashStartText", "SplashLeaveText", "SplashLoadingText", "SplashSoundVolume",
            "CoverDesktopInCouchMode", "LauncherRevealSeconds",
            "BringToFrontApps", "EndLingeringGames", "EndLingeringAfterSeconds", "NeverCoverApps",
            "DeskReturnGraceSeconds", "ControllerWaitSeconds", "Frontend",
            "RestoreDeskWhenFrontendCloses", "CouchAudioDevice",
        ];
        // Workarounds the prototype did without a switch; CLAUDE.md wants each one named.
        string[] namedWorkarounds = ["WindowRecheckSeconds", "TvResendInputFromStandby", "QuickMenuChord", "ReadXboxButton", "QuickMenuTapAltForFocus", "QuickMenuKeepsGamePicture"];
        // New settings Couch needs that the prototype did not have.
        string[] added = ["CurtainOverlapsEnter", "ShellStartsDuringSwitch", "KeepLoadingScreenReady", "DeskAudioDevice", "DeskAudioWaitSeconds", "CouchAudioSettleSeconds", "TvBrand", "TvAdbClient", "TvAdbUseSdkKey", "ShellExe", "MediaFolders", "UpdateSource", "GetTestVersions", "GameFolders", "QuickMenuChordHoldMs", "CouchChord", "Hotkey", "UseSteamStoreMetadata", "SubtitleSize", "RatingCountry", "TvAudioPassthrough",
            "UiSoundVolume", "Theme", "AccentColor", "FocusTilt", "ControllerRumble", "PadNavigationBeyondXbox", "ShellGpuPictureMemoryMb", "ShellArtworkMemoryMb", "CrashReportsKept", "ShellWarmGpuAtStart", "ShellStageRowTiles", "ShellWarmTabs", "ShellWarmPage", "KeepPostersReady", "FastControllerReading", "PadBluetoothBattery",
            "TextSize", "ReduceMotion", "HighContrast", // CouchSettings.Accessibility.cs
            "TvWebOsInputId", "TvWebOsHomeAppId", "TvWebOsWakeSeconds"]; // the LG webOS driver
        // Desk safety (CouchSettings.Recovery.cs).
        string[] recovery = ["RecoverDeskOnStart", "ShellRestartsAfterCrash", "AgentLostNoticeSeconds", "RestoreDeskOnAgentCrash"];
        // The uninstaller (CouchSettings.Install.cs, package 6).
        string[] install = ["RemoveDataOnUninstall"];
        // The library keeps itself up to date (CouchSettings.Library.cs, parity package P1).
        string[] library = ["AutoRefreshLibrary", "ShowAppsInLibrary", "WatchLibraryFolders", "LibraryRefreshMinutes", "LibraryRefreshGapMinutes", "ShellStepsAsideForGames"];
        // Online game artwork (CouchSettings.GameArtwork.cs, parity package P2).
        string[] gameArtwork = ["UseOnlineGameArtwork", "OnlineRequestsPerLook", "OnlineRequestsPerHour"];
        // Player comfort (CouchSettings.Player.cs).
        string[] player = ["PreferredAudioLanguage", "PreferredSubtitleLanguage", "NightMode", "VoiceBoost", "SurroundUpmixFilms", "SkipIntros", "FindIntros", "AskStillWatchingAfterEpisodes", "RememberTracksPerFile", "PlayerOverlayInVideo", "PlayerVideoReadyAtFullSize"];
        // Scrub thumbnails and the quick menu over a film (CouchSettings.Player.cs).
        string[] trickplay = ["Trickplay", "TrickplayIntervalSeconds", "TrickplayDiskBudgetMb", "PlayerPauseForQuickMenu", "PlayerPauseForOptions"];
        // Subtitles from OpenSubtitles (CouchSettings.Subtitles.cs, P6).
        string[] subtitles = ["SubtitleDownloadLanguages", "PreferHearingImpairedSubtitles", "SaveSubtitlesNextToFilm", "AutoFetchSubtitles"];
        // The TV matched to the film (CouchSettings.Display.cs, P8).
        string[] display = ["MatchRefreshRate", "RefreshMatchAllowMultiples", "RefreshMatchPauseSeconds", "RefreshMatchWhitelist", "CouchTvRateForFilms"];
        // A quiet couch and the power menu (CouchSettings.Quiet.cs).
        string[] quiet = ["DoNotDisturbInCouchMode", "DoNotDisturbApplyLive", "HoldUpdateRestartsInCouchMode", "UpdateHoldHours", "StopTaskbarFlashesInCouchMode", "KeepTvSignalInCouchMode", "AutoHdrInCouchMode", "SleepTimerOffAction", "PowerTvOffWaitSeconds"];
        // The screensaver (CouchSettings.ArtMode.cs).
        string[] artMode = ["ScreensaverMinutes", "ScreensaverDimMinutes", "ScreensaverDimPercent", "ScreensaverTvOffMinutes"];
        // Web apps and mouse mode (CouchSettings.WebApps.cs).
        string[] webApps = ["WebAppsOnHome", "WebAppWindow", "WebAppReturn", "EdgePath", "WebAppTvUserAgent", "WebAppTvFullPicture", "WebAppHideDeviceNotice", "WebAppHideFullScreenBox", "WebAppAwakeUnderMenu", "WebAppKeepsEdgeSignedOut", "WebAppReturnSettleMs", "WebAppIconsAuto", "WebAppControllerKeys",
            "MouseModeShortcut", "MouseModeStick", "MouseModeSpeed", "MouseModeAcceleration", "MouseModeDeadZone"];
        // Network shares as media folders (CouchSettings.Shares.cs).
        string[] shares = ["ShareTimeoutSeconds", "ShareScanTimeoutMinutes", "WatchSharesByTimer", "ShareLookMinutes"];
        // The phone remote and ambient previews (CouchSettings.RemoteAndPreviews.cs).
        string[] remoteAndPreviews = ["PhoneRemote", "PhoneRemotePort", "OndolLink", "OndolLinkPort", "Previews", "PreviewSound", "PreviewCacheMb",
            "BlurCacheMb"]; // the frosted backdrops' disk budget (CouchSettings.Caches.cs)
        // Sound to a receiver, the TV's volume and RTX Video (CouchSettings.cs).
        string[] audio = ["AudioPassthroughDevices", "PassthroughExclusiveForHd", "PassthroughFallbackToPcm", "ControlTvVolume", "RtxVideoSuperResolution", "RtxVideoHdr",
            "MusicTab", "PauseMusicForPlay", // the Music tab; music pauses for a game or a film (CouchSettings.Music.cs, FEATURE-GAPS-2026-11-19 batch item 2)
            // Surround from several sound devices (CouchSettings.cs).
            "SurroundAuto", "SurroundUpmix", "SurroundFront", "SurroundLeft", "SurroundRight", "SurroundSwapPair", "SurroundVirtualDevice", "SurroundDelays", "SurroundDolbyDigital",
            "SurroundFfmpeg", "SurroundLipSyncMs", "SurroundSteadyDolbyDigital", "SurroundLevels", "SurroundChannelLevels", "SurroundFollowTv", "SurroundTvVolumeAt", "SurroundDbPerTvStep"]; // music pauses for a game or a film (CouchSettings.Music.cs, FEATURE-GAPS-2026-11-19 batch item 2)
        // A title's own picture and sound, profiles and save backups (CouchSettings.Profiles.cs).
        string[] profiles = ["ApplyTitleProfiles", "TitleProfilePauseSeconds", "AskWhoIsWatching", "KidsAllowUnrated", "BackUpSavesAfterPlay", "LudusaviPath"];
        // The short settle after quitting a game (CouchSettings.cs, the overnight UX sweep).
        string[] uxSweep = ["GameEndSettleSeconds"];
        // The time of day on couch screens (CouchSettings.Clock.cs).
        string[] clock = ["ShowEndTime", "MoreMediaSortOrders"];
        // Home's clock and intros skipped by themselves.
        string[] overnight1209 = ["HomeShowsClock", "EpisodesInPlayerPanel", "ResumeAFewSecondsEarlier",
            "HideSpoilers", "ShuffleShows", // round three
            "CountCreditsAsWatched", // round one's credits fix as a named setting
            "UseImdbRatings", // film and show scores from IMDb's public list (Couch.Media.Metadata.ImdbScores)
            "PlexInWatch", // Plex servers' films and shows in Watch (Pages/Plex/CombinedMediaLibrary.cs)
            "QuietPlayback", "QuietPlaybackLowestProcessorPercent", // the processor kept quiet while a film plays (Couch.Core.Power.QuietPlayback)
            "KeepCouchWhenDeskNotBack", "StayAtDeskWhenTvMissing", // the outside review of rc.44 (CouchSettings.Recovery.cs)
            "RestoreIconsAndPointer", "TvWaitSeconds", "AskOnNewTv", "CouchButtons", "QuickMenuButtons", "DeskButtons", // chosen 2026-12-22: icons, new and slow TVs, own buttons
            "OpenLinks", "SessionStartAction", "SessionEndAction"]; // links and actions (CouchSettings.Links.cs)
        Assert.Equal(prototype.Concat(namedWorkarounds).Concat(added).Concat(recovery).Concat(install).Concat(library).Concat(gameArtwork).Concat(player).Concat(subtitles).Concat(display).Concat(quiet).Concat(webApps).Concat(trickplay).Concat(artMode).Concat(shares).Concat(audio).Concat(remoteAndPreviews).Concat(profiles).Concat(uxSweep).Concat(clock).Concat(overnight1209).Order(), SettingsLoader.Properties.Select(p => p.Name).Order());
        Assert.Equal("", new CouchSettings().DeskAudioDevice);
        Assert.Equal("androidtv", new CouchSettings().TvBrand); // lg is chosen in settings.json until tested at the TV
        Assert.Equal("HDMI_1", new CouchSettings().TvWebOsInputId);
        Assert.Equal("adb.exe", new CouchSettings().TvAdbClient); // the built-in client waits for the owner's TV test
        Assert.False(new CouchSettings().TvAdbUseSdkKey);
        Assert.Empty(new CouchSettings().MediaFolders);
        Assert.True(new CouchSettings().TvResendInputFromStandby); // default = the prototype's behaviour
    }


    // ---- settings.json ----


    [Fact]
    public void Unknown_keys_are_ignored_and_reported()
    {
        _files.Files[_paths.SettingsFile] = """{ "SplashSoundVolume": 10, "TurboMode": true }""";

        var result = Load();

        Assert.Equal(10, result.Settings.SplashSoundVolume);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("TurboMode", warning);
    }

    [Fact]
    public void A_dropped_setting_is_passed_over_quietly()
    {
        // MultiMonitorTool's path is no longer needed: an old settings file still loads cleanly.
        _files.Files[_paths.SettingsFile] = """{ "SplashSoundVolume": 10, "MultiMonitorTool": "C:\\Tools\\MultiMonitorTool.exe" }""";

        var result = Load();

        Assert.Equal(10, result.Settings.SplashSoundVolume);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("""{ "TvHdmiPort": "3" }""", "TvHdmiPort")]
    [InlineData("""{ "RefreshHdrOnReturn": 1 }""", "RefreshHdrOnReturn")]
    [InlineData("""{ "TvOnExit": null }""", "TvOnExit")]
    [InlineData("""{ "DeskMonitorIds": "GSM5CE9" }""", "DeskMonitorIds")]
    [InlineData("""{ "DeskMonitorIds": ["GSM5CE9", 5] }""", "DeskMonitorIds")]
    [InlineData("""{ "SplashSoundVolume": 99999999999 }""", "SplashSoundVolume")]
    [InlineData("""{ "SplashSoundVolume": 3.5 }""", "SplashSoundVolume")]
    [InlineData("""{ "SplashSoundVolume": 1e2 }""", "SplashSoundVolume")]
    [InlineData("""{ "SplashSoundVolume": -2147483649 }""", "SplashSoundVolume")]
    public void A_wrong_type_keeps_the_default_for_that_key(string json, string key)
    {
        _files.Files[_paths.SettingsFile] = json;

        var result = Load();

        var defaults = new CouchSettings();
        var prop = typeof(CouchSettings).GetProperty(key)!;
        Assert.Equal(prop.GetValue(defaults), prop.GetValue(result.Settings));
        Assert.Equal(SettingSource.Default, result.Sources[key]);
        Assert.Contains(result.Warnings, w => w.Contains(key));
    }

    [Fact]
    public void A_name_written_twice_loads_and_a_later_good_value_wins()
    {
        // A pasted line used to throw ArgumentException out of Load (JsonObject refuses a repeated
        // name), which stopped the agent and the shell from starting at all.
        _files.Files[_paths.SettingsFile] = """
            { "TvHdmiPort": 2, "SplashSoundVolume": 10, "TvHdmiPort": 4, "SplashSoundVolume": "loud",
              "DeskMonitorIds": ["AOC2590"], "DeskMonitorIds": ["GSM5CE9"] }
            """;

        var result = Load();

        Assert.Equal(4, result.Settings.TvHdmiPort);
        Assert.Equal(10, result.Settings.SplashSoundVolume); // the later value is refused, the earlier one stays
        Assert.Equal(["GSM5CE9"], result.Settings.DeskMonitorIds);
        Assert.Equal(SettingSource.SettingsJson, result.Sources["TvHdmiPort"]);
        Assert.Contains(result.Warnings, w => w.Contains("SplashSoundVolume"));
        Assert.False(result.FileUnreadable);
    }

    [Theory]
    [InlineData("{ \"SplashSoundVolume\": 10 ")]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("[1, 2, 3]")]
    public void Bad_json_means_all_defaults_and_the_file_is_left_alone(string json)
    {
        _files.Files[_paths.SettingsFile] = json;

        var result = Load();

        Assert.Equal(35, result.Settings.SplashSoundVolume);
        Assert.All(result.Sources.Values, v => Assert.Equal(SettingSource.Default, v));
        Assert.Single(result.Warnings);
        Assert.Empty(_files.Writes);
        Assert.Equal(json, _files.Files[_paths.SettingsFile]);
    }

    // ---- what older versions left behind ----


    [Theory]
    [InlineData("playnite")]
    [InlineData("steam")]
    [InlineData("Playnite")]
    public void A_settings_json_from_before_the_cleanup_still_loads(string frontend)
    {
        // Settings 1.0.0-rc.48 and older could write, and the library app they could pick.
        _files.Files[_paths.SettingsFile] = $$"""
            {
              "TvHdmiPort": 4,
              "Frontend": "{{frontend}}",
              "RestoreFrontendEarly": true,
              "PlayniteFullscreenExe": "D:\\Playnite\\Playnite.FullscreenApp.exe",
              "BigPictureWindowTitle": "Steam Big Picture Mode",
              "BringToFrontApps": ["kodi"],
              "MultiMonitorTool": "%LOCALAPPDATA%\\CouchMode\\MultiMonitorTool.exe"
            }
            """;

        var result = Load();

        Assert.False(result.FileUnreadable);
        Assert.Equal(4, result.Settings.TvHdmiPort);
        Assert.Equal("couch", result.Settings.Frontend);
        Assert.Equal(["kodi"], result.Settings.BringToFrontApps); // still the person's own list
        Assert.Empty(result.NotValid);                            // no notice on the settings screens
        Assert.DoesNotContain(result.Warnings, w => w.Contains("unknown setting"));
        Assert.Contains(result.Warnings, w => w.Contains("Frontend") && w.Contains("no longer offered"));
        Assert.Empty(_files.Writes);                              // the file is left as it is
    }


}
