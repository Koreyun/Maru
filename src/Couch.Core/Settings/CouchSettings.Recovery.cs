namespace Couch.Core.Settings;

// Package 1 (desk safety): what Maru does when something
// fails, so the desk is never left on the TV. Each is a named setting that can be switched off,
// and each is logged when it acts.
public sealed partial class CouchSettings
{
    /// <summary>
    /// When the agent starts and state.json says a session never finished leaving (a crash, a
    /// kill, a power cut), put the desk back from what was saved before couch mode (RecoveryRule).
    /// Off: the tray only offers it in a notification.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Put the desk back after a crash", $"If {Brand.AppName} stopped while on the TV, put the desk back as it was the next time it starts. Off: it asks first.", Tier = SettingTier.Tester)]
    public bool RecoverDeskOnStart { get; init; } = true;

    /// <summary>
    /// The shell ended by a crash (an exit code other than 0, or killed) during couch mode: start
    /// it again this many times in one session, then go back to the desk. 0: straight to the desk.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Restart after a crash", $"How many times {Brand.AppName} opens again on the TV after it crashed, before it exits to desktop by itself. 0: at once.", Min = 0, Max = 3, Tier = SettingTier.Tester)]
    public int ShellRestartsAfterCrash { get; init; } = 1;

    /// <summary>
    /// The shell lost the link to the agent during couch mode for this long: it shows a calm
    /// notice with Back to the desk (AgentWatchdog). 0: no notice.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Lost touch notice after", $"If the part of {Brand.AppName} that switches the screens stops answering on the TV, offer Exit to desktop after this long. 0: never.", Min = 0, Max = 60, Unit = "s", RequiresRestart = true, Tier = SettingTier.Tester)]
    public int AgentLostNoticeSeconds { get; init; } = 5;

    /// <summary>
    /// Leaving couch mode (or undoing a failed entry) ended without an error, yet Windows' report,
    /// which can be relied on, shows none of the desk monitors on: the state keeps saying couch
    /// (or keeps the displays step), so Desk mode, the watcher and the next start's recovery try the
    /// screens again (DisplaySwitcher.DeskCertainlyMissing). Off: the state says desk regardless, the
    /// old way.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Keep trying until the desk is back", $"Workaround: if the desk screens stay off after leaving the TV, {Brand.AppName} keeps the TV session open so Exit to desktop, or the next start, tries again.", Workaround = true, Tier = SettingTier.Tester)]
    public bool KeepCouchWhenDeskNotBack { get; init; } = true;

    /// <summary>
    /// Entering couch mode, Windows' report (which can be relied on) never showed the TV as a
    /// screen: what was begun is undone and the desk stays as it was, instead of couch mode opening
    /// on the desk's monitors as the prototype did. Off: the prototype's way.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Stay at the desk if the TV is missing", $"If the TV does not come on as a screen, {Brand.AppName} stays at the desk instead of opening on the desk's monitors.", Tier = SettingTier.Tester)]
    public bool StayAtDeskWhenTvMissing { get; init; } = true;

    /// <summary>
    /// How much longer than usual to wait for a TV that has not come on as a screen: a projector or a
    /// receiver can need a minute or two before Windows sees it. 0: about ten seconds, as before.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Wait for a slow TV", "For a projector, receiver or TV that takes long to turn on: keep waiting for it this long before staying at the desk.", Min = 0, Max = 120, Step = 15, Unit = "s", EmptyText = "Off", Tier = SettingTier.More, WaitsForDesk = true)]
    public int TvWaitSeconds { get; init; }

    /// <summary>
    /// The first time couch mode switches to a TV, ask on it "Can you see this?" and put the desk back
    /// when nobody answers (PictureCheck).
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Check the picture on a new TV", "The first time a TV is used, it asks whether you can see it. Without an answer, the desk comes back by itself.", Tier = SettingTier.More)]
    public bool AskOnNewTv { get; init; } = true;

    /// <summary>The agent itself crashes: before it ends, it puts the desk back if a session was on (AgentHost.RestoreDeskAfterCrash).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Put the desk back before closing", $"If {Brand.AppName}'s background part crashes while on the TV, it puts the desk back before it closes.", Tier = SettingTier.Tester)]
    public bool RestoreDeskOnAgentCrash { get; init; } = true;
}
