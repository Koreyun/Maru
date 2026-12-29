namespace Couch.Core.Settings;

// A quiet couch (no pop-ups, no update restarts, no
// taskbar flashes on the TV) and the power menu. Each part is a named setting that can be
// switched off, logged before, as it acts and after, and put back exactly as it was
// on leaving, in a rollback and after a crash (CouchState, RecoveryRule).
public sealed partial class CouchSettings
{
    /// <summary>
    /// Couch mode turns Windows' notification banners off (the per-user switches Windows'
    /// Settings, System, Notifications writes) and puts them back exactly as they were on
    /// leaving. Already off: left alone. See IDoNotDisturb for the mechanism.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Do not disturb on the TV", "Turn Windows notifications off while you are on the couch, so no pop-up covers a game or a film. They come back as they were at the desk.", Tier = SettingTier.More)]
    public bool DoNotDisturbInCouchMode { get; init; } = true;

    /// <summary>
    /// Workaround: Windows' notification platform reads the banner switches only when it starts,
    /// so after writing them (on entering and on leaving) this user's notification service
    /// (WpnUserService) is stopped and started again, logged. Off: the switches are written only,
    /// and take effect at the next sign-in.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Apply do not disturb at once", "Workaround: Windows reads the notification switch only when its notification service starts, so Maru restarts that service after changing it. Off: the change waits until you sign in again.", Workaround = true, RequiresRestart = true, Tier = SettingTier.Tester)]
    public bool DoNotDisturbApplyLive { get; init; } = true;

    /// <summary>
    /// Couch mode moves Windows Update's active hours (when it never restarts the PC by itself)
    /// to start now and run UpdateHoldHours, and puts the person's own hours back on leaving.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Hold update restarts", "While you are on the couch, Windows Update's active hours start now, so it never restarts the PC under a game or a film. Your own hours come back at the desk.", Tier = SettingTier.More)]
    public bool HoldUpdateRestartsInCouchMode { get; init; } = true;

    /// <summary>How long the active hours run from the start of couch mode (Windows allows at most
    /// 18).</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Update restarts held for", "How many hours from the start of a couch session Windows Update waits before it may restart the PC. Windows allows 18 at most.", Min = 1, Max = 18, Unit = "h", Tier = SettingTier.More)]
    public int UpdateHoldHours { get; init; } = 18;

    /// <summary>
    /// Workaround: a desk program that wants attention flashes its taskbar button, and Windows can
    /// bring the taskbar up over a full-screen game to show it. During couch mode each flash is
    /// stopped as it starts (a shell hook, FlashWindowEx with FLASHW_STOP). Nothing is changed
    /// in Windows, so nothing needs putting back.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Stop taskbar flashes", "Workaround: when a desk program flashes for attention while you are on the couch, stop the flash, so the taskbar never shows over the TV.", Workaround = true, Tier = SettingTier.Tester)]
    public bool StopTaskbarFlashesInCouchMode { get; init; } = true;

    /// <summary>
    /// Couch mode keeps Windows from turning the TV's signal off after its own "turn off the screen
    /// after" time (IScreenAwake). Off: Windows' time counts on the couch as at the desk.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Keep the TV's signal on", "While you are on the TV, Windows does not turn the picture off after a few minutes without a press, for example in a paused app. Some TVs do not come back from that. Your desk screens still turn off as usual.", Tier = SettingTier.More)]
    public bool KeepTvSignalInCouchMode { get; init; } = true;

    /// <summary>
    /// Workaround, off unless switched on: couch mode turns Windows' Auto HDR on (Settings, Display, HDR) and puts the
    /// person's own setting back on leaving. With Auto HDR off, a full-screen SDR game on the TV in
    /// HDR froze an LG OLED outright, remote and all, until it was unplugged (docs/LESSONS.md,
    /// 2026-12-13). Already on: left alone. It was on by default before 1.0.5; SettingsLoader keeps it on there. See IAutoHdr for the mechanism.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Auto HDR on the TV", "For a TV that goes black or freezes when a game starts. Turns on Windows' Auto HDR while you are on the TV: games without HDR are then shown in HDR, so their colours can look different. Your own setting comes back at the desk.", Tier = SettingTier.More)]
    public bool AutoHdrInCouchMode { get; init; }

    /// <summary>
    /// What the sleep timer does once couch mode has ended, the desk is back and the TV is off:
    /// sleep (the PC sleeps), shutdown, or desk (the PC stays on at the desk; its screens turn
    /// off by themselves).
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Sleep timer ends with", "When the sleep timer runs out, the desk comes back and the TV turns off. Then the PC sleeps, shuts down, or stays on.", Choices = ["sleep|PC sleeps", "shutdown|PC shuts down", "desk|PC stays on"])]
    public string SleepTimerOffAction { get; init; } = "sleep";

    /// <summary>
    /// Workaround: the TV's off command goes out over the network in the background, so the PC
    /// waits this long before it sleeps or shuts down; otherwise the command can be cut off with
    /// the network. 0: no wait.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Wait for the TV before power off", "Workaround: the PC waits this long after telling the TV to turn off, so the message reaches the TV before the PC sleeps or shuts down.", Min = 0, Max = 30, Unit = "s", Workaround = true, Tier = SettingTier.Tester)]
    public int PowerTvOffWaitSeconds { get; init; } = 5;
}
