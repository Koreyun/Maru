namespace Couch.Core.Settings;

// The screensaver (art mode). After a while without a press on
// a Maru page in couch mode the TV shows the library's own artwork, dims later to protect the
// panel, and can turn the TV off. Never during a game or a film. Read by the shell when it starts
// and when it comes to the front, so a change applies the next time art mode is due.
public sealed partial class CouchSettings
{
    /// <summary>Minutes without a press on a Maru page in couch mode before art mode starts. 0:
    /// never.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Screensaver after", "After this long without a press on a Maru page, the TV shows slow artwork from your library and a small clock. Never during a game or a film. 0 turns it off.", EmptyText = "Off", Min = 0, Max = 120, Unit = "min")]
    public int ScreensaverMinutes { get; init; } = 10;

    /// <summary>Minutes of art mode before it dims to <see cref="ScreensaverDimPercent"/>.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Dim the screensaver after", "After this many more minutes, the screensaver dims to protect the TV's panel.", Min = 1, Max = 120, Unit = "min", Tier = SettingTier.More)]
    public int ScreensaverDimMinutes { get; init; } = 10;

    /// <summary>How bright the dimmed screensaver is, as a share of full.</summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Dimmed screensaver brightness", "How bright the screensaver stays once it has dimmed.", Min = 10, Max = 100, Step = 10, Unit = "%", Tier = SettingTier.More)]
    public int ScreensaverDimPercent { get; init; } = 40;

    /// <summary>
    /// Minutes after dimming before Maru turns the TV off (the Power menu's Turn off the TV,
    /// through the agent). 0: never (the default). Needs TV control.
    /// </summary>
    [SettingInfo(SettingGroup.ControllersAndRemote, "Turn the TV off after", "After the screensaver has dimmed, turn the TV off after this many more minutes. 0 leaves the TV on. Needs TV control.", EmptyText = "Never", Min = 0, Max = 240, Step = 5, Unit = "min", Tier = SettingTier.More)]
    public int ScreensaverTvOffMinutes { get; init; }
}
