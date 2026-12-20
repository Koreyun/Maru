namespace Couch.Core.Settings;

// Package P1: the library keeps itself up to date. A game
// installed in Steam, a folder game copied in or a film dropped into a media folder shows up
// without anyone choosing Refresh library. Couch.Core.Browse.RefreshRule decides when; each
// switch is logged by the shell when it starts (LibraryAutoRefresh).
public sealed partial class CouchSettings
{
    /// <summary>
    /// Look for new and removed games, films and shows by itself: when the shell starts, when it
    /// comes to the front for a new couch session (at most every LibraryRefreshGapMinutes), and
    /// every LibraryRefreshMinutes as a backstop. Never while a game or film plays. Off: only
    /// Refresh library, and the first start, look.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Keep the library up to date", "Look for new and removed games, films and shows by itself. Never while something is playing.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool AutoRefreshLibrary { get; init; } = true;

    /// <summary>
    /// Steam apps and tools that are not games (Wallpaper Engine, Lossless Scaling: Steam's own
    /// type, or software genres only) are left out of the library, Continue, the rows, Surprise me
    /// and what Ondol is sent, unless shown one by one. On: they are listed like games (Surprise me
    /// still never picks one).
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Show apps and tools", "List Steam software that is not a game, such as Wallpaper Engine or Lossless Scaling, with your games.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool ShowAppsInLibrary { get; init; }

    /// <summary>
    /// Notice changes in Steam's library files, the GameFolders and the MediaFolders as they
    /// happen (a short wait first, so a copy in progress is looked at once). Off: only the
    /// times AutoRefreshLibrary names.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Watch the library folders", "Notice a game installed or a film added as soon as it happens.", RequiresRestart = true, Tier = SettingTier.More)]
    public bool WatchLibraryFolders { get; init; } = true;

    /// <summary>The backstop: look again after this long without any other look. 0: no backstop.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Look for new games and films every", "Even when nothing seems to change, look again after this long. 0: never.", Min = 0, Max = 240, Step = 15, Unit = "min", RequiresRestart = true, Tier = SettingTier.More)]
    public int LibraryRefreshMinutes { get; init; } = 60;

    /// <summary>Coming to the front looks again only when the last look is at least this old.</summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Look again on coming back after", "When the TV screen comes back, look for new games and films only if the last look is older than this.", Min = 0, Max = 60, Unit = "min", RequiresRestart = true, Tier = SettingTier.More)]
    public int LibraryRefreshGapMinutes { get; init; } = 5;

    /// <summary>
    /// Workaround: Maru hides its window while a game runs (on), or waits directly behind the game
    /// (off, the default). Hidden, Maru is not there when the game's window closes, and Windows
    /// gave the front to a desk app over the loading screen for a frame or two: the desktop flash
    /// as a game closes.
    /// A game that never takes the front is still let through by hiding.
    /// </summary>
    [SettingInfo(SettingGroup.GamesAndApps, "Hide Maru while a game runs", "Workaround: Maru's window steps aside while a game plays. Off, it waits behind the game, so it is what shows the moment the game closes.", RequiresRestart = true, Workaround = true, Tier = SettingTier.Tester)]
    public bool ShellStepsAsideForGames { get; init; } = false;
}
