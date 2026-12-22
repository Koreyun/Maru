using Couch.Core.IO;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Shell.Pages.Settings;
using Couch.Tests.Fakes;

namespace Couch.Tests.Settings;

public class LiveSettingsTests
{
    private readonly FakeWorld _w = new();
    private readonly FakeFileSystem _files = new();
    private readonly AppPaths _paths = new(@"C:\Users\test\AppData\Local"); // never the real settings.json
    private bool _couch;

    private LiveSettings Live(CouchSettings current, CouchSettings? startedWith = null) =>
        new(current, startedWith ?? current, () => _couch, _w.Log);

    /// <summary>What the settings screen does: settings.json written through SettingsWriter, then read as the agent reads it.</summary>
    private SettingsLoadResult Saved(CouchSettings s)
    {
        new SettingsWriter(_files, _paths).Save(s);
        return new SettingsLoader(_files, _paths).Load();
    }

    [Fact]
    public void A_held_file_is_read_again_a_bounded_number_of_times_and_a_damaged_one_is_not()
    {
        var held = new SettingsLoadResult(TestPc.Settings, new Dictionary<string, SettingSource>(), [], []) { FileUnreadable = true, ReadFailed = true };
        Assert.True(LiveSettings.ReadAgain(held, 0));
        Assert.False(LiveSettings.ReadAgain(held, LiveSettings.MostTries));
        Assert.False(LiveSettings.ReadAgain(held with { ReadFailed = false }, 0));
    }

    [Fact]
    public void Safe_settings_are_put_in_place_in_the_object_the_agent_reads()
    {
        var running = TestPc.Settings;
        var live = Live(running);
        IReadOnlyList<SettingDescriptor>? applied = null;
        live.Applied += a => applied = a;

        var changes = live.Reload(Saved(TestPc.After(new CouchSettings { TvOnExit = "sleep", SplashSoundVolume = 10, DeskReturnGraceSeconds = 30, Hotkey = "Ctrl+Alt+F9" })));

        Assert.Equal("sleep", running.TvOnExit);
        Assert.Equal(10, running.SplashSoundVolume);
        Assert.Equal(30, running.DeskReturnGraceSeconds);
        Assert.Equal("Ctrl+Alt+F9", running.Hotkey);
        Assert.All(changes, c => Assert.Equal(LiveOutcome.Applied, c.Outcome));
        Assert.Equal(new[] { "TvOnExit", "Hotkey", "DeskReturnGraceSeconds", "SplashSoundVolume" }.Order(), applied!.Select(d => d.Name).Order());
        Assert.Contains("settings: TvOnExit Go to the home screen -> Go to sleep: applied now", _w.LogLines());
    }

    [Fact]
    public void Settings_that_need_a_restart_are_only_logged_once()
    {
        var running = TestPc.Settings;
        var live = Live(running);
        var changes = live.Reload(Saved(TestPc.After(new CouchSettings { TvAdbClient = "builtin" })));

        Assert.Equal("adb.exe", running.TvAdbClient); // the TV driver was built at start
        var c = Assert.Single(changes);
        Assert.Equal(LiveOutcome.NeedsRestart, c.Outcome);
        Assert.Contains("settings: TvAdbClient Google's Android tool -> Built in: applies after Maru restarts", _w.LogLines());

        // Another save that changes something else does not say it again.
        live.Reload(Saved(TestPc.After(new CouchSettings { TvAdbClient = "builtin", SplashSoundVolume = 20 })));
        Assert.Single(_w.LogLines(), l => l.StartsWith("settings: TvAdbClient"));
    }

    [Fact]
    public void The_frontend_fallback_is_not_mistaken_for_a_change()
    {
        // settings.json says couch; this run fell back to no frontend (shell missing). A later save that leaves
        // Frontend alone must not report "Frontend changed".
        var fromFile = TestPc.Settings;
        var run = FrontendChoice.Resolve(fromFile, null).Settings;
        var live = new LiveSettings(run, fromFile, () => false, _w.Log);

        var changes = live.Reload(Saved(TestPc.After(new CouchSettings { SplashSoundVolume = 20 })));

        Assert.Equal("none", run.Frontend);
        Assert.DoesNotContain(changes, c => c.Setting.Name == "Frontend");
    }

    [Fact]
    public void Display_settings_wait_for_the_desk_during_couch_mode()
    {
        var running = TestPc.Settings;
        var live = Live(running);
        _couch = true;

        var changes = live.Reload(Saved(TestPc.After(new CouchSettings { DeskMonitorIds = ["GSM5CE9"], TvOnExit = "none" })));

        Assert.Equal(["GSM5CE9", "AOC2590"], running.DeskMonitorIds); // the session leaves with what it entered with
        Assert.Equal("none", running.TvOnExit);                       // not a display setting: now
        Assert.Contains(changes, c => c.Setting.Name == "DeskMonitorIds" && c.Outcome == LiveOutcome.WaitsForDesk);
        Assert.Equal(1, live.Waiting);

        Assert.Empty(live.ApplyWaiting()); // still on the couch
        _couch = false;
        Assert.Equal(["DeskMonitorIds"], live.ApplyWaiting().Select(d => d.Name));
        Assert.Equal(["GSM5CE9"], running.DeskMonitorIds);
        Assert.Equal(0, live.Waiting);
        Assert.Contains(_w.LogLines(), l => l.StartsWith("settings: DeskMonitorIds") && l.EndsWith("applied now that the desk is back"));
    }

    [Fact]
    public void A_held_change_that_is_undone_is_dropped()
    {
        var running = TestPc.Settings;
        var live = Live(running);
        _couch = true;
        live.Reload(Saved(TestPc.After(new CouchSettings { CouchDisplay = "layout" })));
        live.Reload(Saved(TestPc.Settings));
        Assert.Equal(0, live.Waiting);
    }

    [Fact]
    public void A_half_written_file_changes_nothing()
    {
        var running = TestPc.After(new CouchSettings { TvOnExit = "sleep" });
        var live = Live(running);
        _files.Files[_paths.SettingsFile] = "{ \"TvOnExit\": \"ho";
        var load = new SettingsLoader(_files, _paths).Load();
        Assert.True(load.FileUnreadable);

        Assert.Empty(live.Reload(load));
        Assert.Equal("sleep", running.TvOnExit); // not put back to the default
    }

    [Fact]
    public void Lists_are_copied_not_shared()
    {
        var running = TestPc.Settings;
        var fresh = TestPc.After(new CouchSettings { NeverCoverApps = ["steam"] });
        Live(running).Reload(new SettingsLoadResult(fresh, new Dictionary<string, SettingSource>(), [], []));
        fresh.NeverCoverApps[0] = "changed later";
        Assert.Equal(["steam"], running.NeverCoverApps);
    }

    [Fact]
    public void Exactly_these_settings_need_a_restart()
    {
        // Read once when the agent or the shell starts. Every other setting is read when it is used.
        Assert.Equal(
            ["AgentLostNoticeSeconds", "AutoRefreshLibrary", "CountCreditsAsWatched", "CrashReportsKept", "DoNotDisturbApplyLive", "EndLingeringAfterSeconds", "EndLingeringGames", "FastControllerReading", "Frontend", "GameEndSettleSeconds", "GameFolders", "KeepPostersReady",
             "LibraryRefreshGapMinutes", "LibraryRefreshMinutes", "MediaFolders", "OnlineRequestsPerHour", "OnlineRequestsPerLook", "PadBluetoothBattery", "PlexInWatch",
             "QuickMenuChord", "QuickMenuChordHoldMs", "QuickMenuTapAltForFocus", "ShareLookMinutes", "ShellArtworkMemoryMb", "ShellExe", "ShellGpuPictureMemoryMb", "ShellStageRowTiles", "ShellStepsAsideForGames", "ShellWarmGpuAtStart", "ShellWarmPage", "ShellWarmTabs", "ShowAppsInLibrary", "TvAdbClient", "TvAdbUseSdkKey",
             "UseOnlineGameArtwork", "UseSteamStoreMetadata", "WatchLibraryFolders", "WatchSharesByTimer"],
            LiveSettings.RestartOnes.Select(d => d.Name).Order());
        Assert.Equal(SettingsCatalog.All.Count, LiveSettings.RestartOnes.Count + LiveSettings.LiveOnes.Count);
    }

    [Fact]
    public void The_idle_threshold_follows_a_live_change()
    {
        var watcher = new ControllerWatcher(_w.Settings, _w.Ports, _w.Session(), _w.Log);
        Assert.Equal(20, watcher.Threshold);
        Live(_w.Settings).Reload(Saved(TestPc.After(new CouchSettings { CouchIdleSeconds = 120 })));
        Assert.Equal(120, watcher.Threshold);
    }

    // ---- the settings screen ----

    [Fact]
    public void The_settings_screen_says_applies_after_restart_only_where_it_is_true()
    {
        var frontend = new SettingItem(SettingsCatalog.Get("Frontend"), "couch");
        var volume = new SettingItem(SettingsCatalog.Get("SplashSoundVolume"), 35);
        var hdr = new SettingItem(SettingsCatalog.Get("RefreshHdrOnReturn"), true);

        Assert.True(frontend.AppliesAfterRestart);
        Assert.EndsWith("Applies after restart.", frontend.FullHelp);
        Assert.False(volume.AppliesAfterRestart);
        Assert.Equal(volume.Help, volume.FullHelp);
        Assert.EndsWith("Switch it off if it causes trouble.", hdr.FullHelp);
    }
}
