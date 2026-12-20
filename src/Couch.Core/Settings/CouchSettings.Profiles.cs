namespace Couch.Core.Settings;

// The profiles themselves are kept in
// profiles.json (Core ProfileList) and the titles' picture and sound in library.db's
// title_profiles side table; these are the named settings around them.
public sealed partial class CouchSettings
{
    /// <summary>
    /// Apply a game's or a film's own picture and sound (X, Picture and sound) before it starts in
    /// couch mode, on the TV only, and put the TV and the sound back when it ends, when couch mode
    /// ends and after a crash (TitleProfileSwitcher). Off: every title plays as the TV is.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Picture and sound per title", "Use the resolution, refresh rate, HDR and sound device set for a game or film while it plays. The TV comes back as it was afterwards.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool ApplyTitleProfiles { get; init; } = true;

    /// <summary>Seconds a title waits after its profile changed the TV's mode, while the TV finds the
    /// new signal. 0: at once.</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Wait after a title changes the TV", "Workaround: a game or film waits this long after its own picture settings change the TV, so nothing is lost while the picture comes back.", Min = 0, Max = 10, Unit = "s", Workaround = true, Tier = SettingTier.Tester, WaitsForDesk = true)]
    public int TitleProfilePauseSeconds { get; init; } = 2;

    /// <summary>"Who's watching?" when couch mode starts, if there is more than one profile.</summary>
    [SettingInfo(SettingGroup.Profiles, "Ask who's watching", "When couch mode starts and there is more than one profile, ask who is watching first.")]
    public bool AskWhoIsWatching { get; init; } = true;

    /// <summary>A Kids profile also shows games, films and shows with no rating at all.</summary>
    [SettingInfo(SettingGroup.Profiles, "Unrated titles for kids", "Show games, films and shows with no age rating in a Kids profile too. Off: only titles rated at or under its limits.")]
    public bool KidsAllowUnrated { get; init; }

    /// <summary>Back up a game's saves with Ludusavi when it ends (never while it runs). Off by
    /// default.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Back up saves after playing", "When a game ends, back up its saves with Ludusavi. Ludusavi must be installed.", Tier = SettingTier.More)]
    public bool BackUpSavesAfterPlay { get; init; }

    /// <summary>ludusavi.exe; empty: found on PATH and in its usual places.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Ludusavi", "The program that backs up game saves. Empty: found by itself.", IsPath = true, IsProgram = true, EmptyText = "Found by itself", Tier = SettingTier.More)]
    public string LudusaviPath { get; init; } = "";
}
