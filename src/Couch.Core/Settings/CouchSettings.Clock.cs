namespace Couch.Core.Settings;

// The time of day on couch screens. On Home and Games and in the quick menu it is part of the
// approved "Floor, lamplight" design, so those two are on by default.
public sealed partial class CouchSettings
{
    /// <summary>
    /// "Ends at 10:42 PM" beside the remaining time on the player's bar (counted at the playing
    /// speed) and in a film's meta line on its page (Couch.Core.Support.ClockWords). Plex, Kodi
    /// and Infuse show it. Off by default.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Show when it ends", "The player and a film's page say when it will be over, such as \"Ends at 10:42 PM\".", Tier = SettingTier.More)]
    public bool ShowEndTime { get; init; }

    /// <summary>
    /// The time of day under the quick menu's title, and how long the game has been running
    /// ("9:42 PM · Playing for 1 h 12 min"), as the Xbox guide and the PS5's control centre show
    /// it. Follows HomeShowsClock since 2026-12-20: one "Show the clock" setting for both.
    /// </summary>
    public bool QuickMenuShowsTime => HomeShowsClock;

    /// <summary>
    /// The time of day in Home's and Games' top-right corner, beside the pads' batteries, as the
    /// Xbox, PS5 and Google TV homes show it. On by default.
    /// </summary>
    [SettingInfo(SettingGroup.Look, "Show the clock", "The time in the top corner of Home and Games, and in the quick menu with how long the game has run.")]
    public bool HomeShowsClock { get; init; } = true;
}
