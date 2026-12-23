using S = Couch.Core.Settings.CouchSettings;

namespace Couch.Core.Settings;

/// <summary>
/// A few settings that belong together, on a small page of their own behind one row: "Subtitles",
/// with "English, Medium" beside it. On the desk the same settings stand under the same title.
/// </summary>
/// <param name="Key">Its name in code, for tags and tests.</param>
/// <param name="Group">The settings page its row is on.</param>
/// <param name="InMore">Its row is under that page's More options, not on the page itself.</param>
/// <param name="Names">Its settings, in the order they are shown.</param>
/// <param name="Value">What the row says beside the title: how it is set now.</param>
public sealed record SettingSection(string Key, SettingGroup Group, bool InMore, string Title, string Help, string[] Names, Func<CouchSettings, string> Value)
{
    /// <summary>Its settings that show now: each applies (SettingDescriptor.Shown), and none is a Tester one.</summary>
    public IReadOnlyList<SettingDescriptor> Shown(Func<SettingDescriptor, bool> shown) =>
        [.. Names.Select(SettingsCatalog.Get).Where(d => d.Tier != SettingTier.Tester && shown(d))];
}

/// <summary>One row of a settings page: a setting, or a section that opens a page of its own.</summary>
public sealed record SettingPageRow(SettingDescriptor? Setting, SettingSection? Section)
{
    /// <summary>The row's name: the setting's, or "section:Subtitles".</summary>
    public string Key => Setting?.Name ?? SettingSections.RowKey(Section!);
}

/// <summary>
/// The sections (sub pages) of the settings pages, and the order of every page's rows. The TV's
/// settings screen and the desk window are both laid out from here, so they always match.
/// </summary>
public static class SettingSections
{
    private static string Show(CouchSettings s, string name) => SettingsCatalog.Get(name) is var d ? d.Format(d.Get(s)) : "";

    private static string OnCount(CouchSettings s, params string[] names) =>
        $"{names.Count(n => SettingsCatalog.Get(n).Get(s) is true)} of {names.Length} on";

    public static IReadOnlyList<SettingSection> All { get; } =
    [
        // Picture and TV
        new("MatchTheFilm", SettingGroup.PictureAndTv, false, "Match the TV to the film", "The TV runs at the film's own frame rate, so pans are smooth.",
            [nameof(S.MatchRefreshRate), nameof(S.CouchTvRateForFilms), nameof(S.RefreshMatchAllowMultiples), nameof(S.RefreshMatchWhitelist)],
            s => Show(s, nameof(S.MatchRefreshRate))),
        new("Screens", SettingGroup.PictureAndTv, true, "Screens", "Which screens are used, and how long the TV gets.",
            [nameof(S.CouchDisplay), nameof(S.TvMonitorId), nameof(S.DeskMonitorIds), nameof(S.TvInDeskLayout), nameof(S.DeskDisplayFallback),
             nameof(S.TvWaitSeconds), nameof(S.AskOnNewTv)],
            s => Show(s, nameof(S.CouchDisplay))),
        new("TheDesk", SettingGroup.PictureAndTv, true, "Windows and icons", "What is put back as it was on the desktop.",
            [nameof(S.RestoreWindowPositions), nameof(S.RestoreIconsAndPointer), nameof(S.DisableWindowAnimationsInCouchMode)],
            s => OnCount(s, nameof(S.RestoreWindowPositions), nameof(S.RestoreIconsAndPointer), nameof(S.DisableWindowAnimationsInCouchMode))),

        // Watching
        new("FilmSound", SettingGroup.Watching, false, "Sound of films", "Which language they start in, quieter loud moments, clearer voices.",
            [nameof(S.PreferredAudioLanguage), nameof(S.NightMode), nameof(S.VoiceBoost)],
            s => Show(s, nameof(S.PreferredAudioLanguage))),
        new("Subtitles", SettingGroup.Watching, false, "Subtitles", "Language, size, and where missing ones come from.",
            [nameof(S.PreferredSubtitleLanguage), nameof(S.SubtitleSize), nameof(S.AutoFetchSubtitles), nameof(S.SubtitleDownloadLanguages),
             nameof(S.PreferHearingImpairedSubtitles), nameof(S.SaveSubtitlesNextToFilm)],
            s => $"{Show(s, nameof(S.PreferredSubtitleLanguage))}, {Show(s, nameof(S.SubtitleSize))}"),
        new("Skipping", SettingGroup.Watching, false, "Skipping and autoplay", "Openings, the next episode, and picking up where you stopped.",
            [nameof(S.SkipIntros), nameof(S.FindIntros), nameof(S.AskStillWatchingAfterEpisodes), nameof(S.ResumeAFewSecondsEarlier)],
            s => Show(s, nameof(S.SkipIntros))),
        new("Lists", SettingGroup.Watching, true, "Lists and scores", "What Watch lists, and what it says about each title.",
            [nameof(S.RatingCountry), nameof(S.UseImdbRatings), nameof(S.PlexInWatch), nameof(S.HideSpoilers), nameof(S.CountCreditsAsWatched),
             nameof(S.MoreMediaSortOrders), nameof(S.ShuffleShows)],
            s => Show(s, nameof(S.RatingCountry))),
        new("Player", SettingGroup.Watching, true, "Player", "What the player shows and remembers.",
            [nameof(S.ShowEndTime), nameof(S.EpisodesInPlayerPanel), nameof(S.RememberTracksPerFile), nameof(S.PlayerPauseForOptions)],
            s => OnCount(s, nameof(S.ShowEndTime), nameof(S.EpisodesInPlayerPanel), nameof(S.RememberTracksPerFile), nameof(S.PlayerPauseForOptions))),
        new("Thumbnails", SettingGroup.Watching, true, "Scrub thumbnails", "Small pictures of the film while you scrub.",
            [nameof(S.Trickplay), nameof(S.TrickplayIntervalSeconds), nameof(S.TrickplayDiskBudgetMb)],
            s => Show(s, nameof(S.Trickplay))),
        new("Shares", SettingGroup.Watching, true, "Network shares", "How long to wait for films kept on another computer.",
            [nameof(S.ShareTimeoutSeconds), nameof(S.ShareScanTimeoutMinutes), nameof(S.ShareLookMinutes)],
            s => "Every " + Show(s, nameof(S.ShareLookMinutes))),

        // Games and apps
        new("WebApps", SettingGroup.GamesAndApps, false, "Web apps", "Netflix, YouTube and the other sites on Home.",
            [nameof(S.WebAppsOnHome), nameof(S.WebAppWindow), nameof(S.WebAppReturn), nameof(S.WebAppControllerKeys), nameof(S.WebAppIconsAuto), nameof(S.EdgePath)],
            s => Show(s, nameof(S.WebAppsOnHome))),
        new("LibraryUpdates", SettingGroup.GamesAndApps, true, "Library updates", "When new games and films are looked for.",
            [nameof(S.AutoRefreshLibrary), nameof(S.WatchLibraryFolders), nameof(S.LibraryRefreshMinutes), nameof(S.LibraryRefreshGapMinutes)],
            s => Show(s, nameof(S.AutoRefreshLibrary))),

        // Controllers and remote
        new("PhoneRemote", SettingGroup.ControllersAndRemote, false, "Phone remote", "A phone on your Wi-Fi, as a remote.",
            [nameof(S.PhoneRemote), nameof(S.PhoneRemotePort)],
            s => Show(s, nameof(S.PhoneRemote))),
        new("MouseMode", SettingGroup.ControllersAndRemote, true, "Mouse mode", "Move a pointer with the stick, for launchers and sites that need a mouse.",
            [nameof(S.MouseModeShortcut), nameof(S.MouseModeStick), nameof(S.MouseModeSpeed), nameof(S.MouseModeAcceleration), nameof(S.MouseModeDeadZone)],
            s => Show(s, nameof(S.MouseModeShortcut))),
        new("Screensaver", SettingGroup.ControllersAndRemote, false, "Screensaver and sleep", "What happens when nobody presses anything.",
            [nameof(S.ScreensaverMinutes), nameof(S.ScreensaverDimMinutes), nameof(S.ScreensaverDimPercent), nameof(S.ScreensaverTvOffMinutes), nameof(S.SleepTimerOffAction)],
            s => s.ScreensaverMinutes > 0 ? "After " + Show(s, nameof(S.ScreensaverMinutes)) : "Off"),
        new("TheController", SettingGroup.ControllersAndRemote, true, "The controller", "Which controller starts couch mode, and how it feels.",
            [nameof(S.ControllerHardwareId), nameof(S.PadNavigationBeyondXbox), nameof(S.ControllerRumble), nameof(S.ControllerWaitSeconds)],
            s => Show(s, nameof(S.ControllerHardwareId))),
        new("Buttons", SettingGroup.ControllersAndRemote, true, "Button combinations", "Which buttons start it, open the quick menu, or leave.",
            [nameof(S.CouchChord), nameof(S.CouchButtons), nameof(S.QuickMenuButtons), nameof(S.QuickMenuChordHoldMs), nameof(S.DeskButtons)],
            s => Show(s, nameof(S.QuickMenuButtons))),
        new("OtherPrograms", SettingGroup.ControllersAndRemote, true, "Links and actions", "Start from a shortcut, and run something of your own.",
            [nameof(S.OpenLinks), nameof(S.SessionStartAction), nameof(S.SessionEndAction)],
            s => Show(s, nameof(S.OpenLinks))),
        new("NoInterruptions", SettingGroup.ControllersAndRemote, true, "No interruptions", "Windows kept quiet while you are on the couch.",
            [nameof(S.DoNotDisturbInCouchMode), nameof(S.HoldUpdateRestartsInCouchMode), nameof(S.UpdateHoldHours)],
            s => OnCount(s, nameof(S.DoNotDisturbInCouchMode), nameof(S.HoldUpdateRestartsInCouchMode))),

        // Look
        new("Colours", SettingGroup.Look, false, "Colours", "The theme of every screen, and the colour of what is selected.",
            [nameof(S.Theme), nameof(S.AccentColor)],
            s => $"{Show(s, nameof(S.Theme))}, {Show(s, nameof(S.AccentColor))}"),
        new("TextAndMotion", SettingGroup.Look, false, "Text and motion", "Bigger words, stronger contrast, less movement.",
            [nameof(S.TextSize), nameof(S.HighContrast), nameof(S.ReduceMotion), nameof(S.FocusTilt)],
            s => Show(s, nameof(S.TextSize)) + " text"),
        new("Previews", SettingGroup.Look, false, "Previews", "Trailers behind the art of a game or film you stay on.",
            [nameof(S.Previews), nameof(S.PreviewSound), nameof(S.PreviewCacheMb)],
            s => Show(s, nameof(S.Previews))),
        new("LoadingScreen", SettingGroup.Look, false, "Loading screen", "What covers the screens while they switch, and its words.",
            [nameof(S.ShowSplash), nameof(S.SplashStartText), nameof(S.SplashLeaveText), nameof(S.SplashLoadingText)],
            s => Show(s, nameof(S.ShowSplash))),
    ];

    /// <summary>
    /// Pages whose rows are not simply in the order the settings are declared in: these first, in
    /// this order. A page shows five rows on the TV before it scrolls, More options included.
    /// </summary>
    private static readonly string[] First =
    [
        nameof(S.MediaFolders), "section:Subtitles", "section:FilmSound", "section:Skipping",
        "section:PhoneRemote", "section:Screensaver",
        "section:Colours", nameof(S.HomeShowsClock), "section:TextAndMotion", "section:Previews", "section:LoadingScreen",
    ];

    private static readonly Dictionary<string, SettingSection> BySetting =
        All.SelectMany(s => s.Names.Select(n => (n, s))).ToDictionary(x => x.n, x => x.s, StringComparer.Ordinal);

    public static string RowKey(SettingSection section) => "section:" + section.Key;

    public static SettingSection Get(string key) => All.First(s => s.Key == key);

    /// <summary>The section a setting is in, or null when it is a row of its page itself (or on the Tester page).</summary>
    public static SettingSection? Of(SettingDescriptor d) => d.Tier == SettingTier.Tester ? null : BySetting.GetValueOrDefault(d.Name);

    /// <summary>
    /// The rows of a page, or of its More options: its own settings of that tier, and its sections
    /// with a setting to show. Surround has a page of its own and the updates settings sit on Updates.
    /// </summary>
    public static IReadOnlyList<SettingPageRow> Rows(SettingGroup group, bool more, Func<SettingDescriptor, bool> shown)
    {
        var rows = new List<(int At, SettingPageRow Row)>();
        var all = SettingsCatalog.All;
        for (int i = 0; i < all.Count; i++)
        {
            var d = all[i];
            if (d.Group == group && d.Tier == (more ? SettingTier.More : SettingTier.Everyday) && Of(d) is null
                && !d.OnSurroundPage && !d.OnUpdatesPage && shown(d)) rows.Add((i, new(d, null)));
            // A section stands where its first setting is declared.
            if (Of(d) is { } section && section.Group == group && section.InMore == more && section.Names[0] == d.Name
                && section.Shown(shown).Count > 0) rows.Add((i, new(null, section)));
        }
        return [.. rows.OrderBy(r => Array.IndexOf(First, r.Row.Key) is >= 0 and var at ? at : First.Length).ThenBy(r => r.At).Select(r => r.Row)];
    }
}
