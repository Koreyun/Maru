namespace Couch.Core.Settings;

// Package P2: online details and artwork for games.
public sealed partial class CouchSettings
{
    /// <summary>
    /// After a library scan, ask SteamGridDB (covers, heroes, logos) and IGDB (covers, synopsis,
    /// age rating) for what a game still lacks, using the person's own keys from the API keys
    /// page. Nothing is asked without a key, and an image already there is never replaced.
    /// Off: only the Steam store (UseSteamStoreMetadata) goes online for games.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "SteamGridDB and IGDB artwork", "After a library scan, fill missing covers, logos, synopses and age ratings from SteamGridDB and IGDB. Needs their keys. Never replaces a picture already there.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool UseOnlineGameArtwork { get; init; } = true;

    /// <summary>
    /// The most requests one library look may send to the Steam store, SteamGridDB, IGDB and
    /// the Twitch sign-in together. Looks are automatic, so this is a hard stop against a bug
    /// or an odd answer spending the person's key; games not reached wait for a later look.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Online questions a look", "The most questions one library look may ask the online services. Games not reached are asked on a later look.", Min = 5, Max = 500, Step = 5, RequiresRestart = true, Tier = SettingTier.Tester)]
    public int OnlineRequestsPerLook { get; init; } = 30;

    /// <summary>The most online requests in any hour, across every look (see <see cref="OnlineRequestsPerLook"/>).</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Online questions an hour", "The most questions the library may ask the online services in any hour, across every look.", Min = 10, Max = 2000, Step = 10, RequiresRestart = true, Tier = SettingTier.Tester)]
    public int OnlineRequestsPerHour { get; init; } = 120;
}
