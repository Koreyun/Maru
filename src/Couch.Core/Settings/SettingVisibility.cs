namespace Couch.Core.Settings;

/// <summary>
/// What the settings screens know about this PC beyond settings.json, for <see cref="SettingVisibility"/>.
/// </summary>
/// <param name="Tester">A tester build (BuildFlavor.Tester): the Tester page and its settings are there.</param>
/// <param name="HasRtxGpu">An NVIDIA RTX graphics card was found; null when it could not be read (the RTX rows then show).</param>
/// <param name="SurroundPage">Rows for surround's own page, which shows them before surround is on.</param>
public sealed record SettingsEnvironment(bool Tester, bool? HasRtxGpu = null, bool SurroundPage = false)
{
    /// <summary>What the screens use unless told otherwise. The shell sets the graphics card once it has read it.</summary>
    public static SettingsEnvironment Current { get; set; } = new(BuildFlavor.Tester);
}

/// <summary>
/// Settings that only show when they apply (2026-12-20, the settings clean-up): a TV's own rows only
/// for that kind of TV, a switch's fine tuning only while the switch is on, and so on. A hidden
/// setting keeps its value and still works; it is only off the screen. Find a setting follows the
/// same rules.
/// </summary>
public static class SettingVisibility
{
    private static bool Same(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    /// <summary>TV control is on: TvControl, and a TV type other than None.</summary>
    public static bool TvControlled(CouchSettings s) => s.TvControl && !Same(s.TvBrand, "none");

    private static bool AndroidTv(CouchSettings s) => TvControlled(s) && Same(s.TvBrand, "androidtv");

    private static bool Lg(CouchSettings s) => TvControlled(s) && Same(s.TvBrand, "lg");

    /// <summary>A media folder on another computer (\\server\share).</summary>
    public static bool HasShares(CouchSettings s) => s.MediaFolders.Any(f => f.TrimStart().StartsWith(@"\\", StringComparison.Ordinal));

    private static bool Receiver(CouchSettings s) => s.TvAudioPassthrough || s.AudioPassthroughDevices.Length > 0;

    private static readonly Dictionary<string, Func<CouchSettings, SettingsEnvironment, bool>> Rules = new(StringComparer.Ordinal)
    {
        // The TV: each kind's own rows, and none of them with no TV control.
        [nameof(CouchSettings.TvHdmiPort)] = (s, _) => AndroidTv(s),
        [nameof(CouchSettings.TvInputShellCommand)] = (s, _) => AndroidTv(s),
        [nameof(CouchSettings.AdbPath)] = (s, _) => AndroidTv(s) && !Same(s.TvAdbClient, "builtin"),
        [nameof(CouchSettings.TvAdbClient)] = (s, _) => AndroidTv(s),
        [nameof(CouchSettings.TvAdbUseSdkKey)] = (s, _) => AndroidTv(s) && Same(s.TvAdbClient, "builtin"),
        [nameof(CouchSettings.TvResendInputFromStandby)] = (s, _) => AndroidTv(s),
        [nameof(CouchSettings.TvWebOsInputId)] = (s, _) => Lg(s),
        [nameof(CouchSettings.TvWebOsHomeAppId)] = (s, _) => Lg(s),
        [nameof(CouchSettings.TvWebOsWakeSeconds)] = (s, _) => Lg(s),
        [nameof(CouchSettings.TvOnExit)] = (s, _) => TvControlled(s),
        [nameof(CouchSettings.ControlTvVolume)] = (s, _) => TvControlled(s),
        [nameof(CouchSettings.ScreensaverTvOffMinutes)] = (s, _) => TvControlled(s) && s.ScreensaverMinutes > 0,
        [nameof(CouchSettings.PowerTvOffWaitSeconds)] = (s, _) => TvControlled(s),
        [nameof(CouchSettings.SurroundFollowTv)] = (s, e) => Surround(s, e) && Lg(s),
        // A receiver: its workarounds only once a device passes the sound through.
        [nameof(CouchSettings.PassthroughExclusiveForHd)] = (s, _) => Receiver(s),
        [nameof(CouchSettings.PassthroughFallbackToPcm)] = (s, _) => Receiver(s),
        // An NVIDIA RTX card (shown when it could not be read).
        [nameof(CouchSettings.RtxVideoSuperResolution)] = (_, e) => e.HasRtxGpu != false,
        [nameof(CouchSettings.RtxVideoHdr)] = (_, e) => e.HasRtxGpu != false,
        // A switch's fine tuning, while the switch is on.
        [nameof(CouchSettings.MouseModeStick)] = (s, _) => s.MouseModeShortcut,
        [nameof(CouchSettings.MouseModeSpeed)] = (s, _) => s.MouseModeShortcut,
        [nameof(CouchSettings.MouseModeAcceleration)] = (s, _) => s.MouseModeShortcut,
        [nameof(CouchSettings.MouseModeDeadZone)] = (s, _) => s.MouseModeShortcut,
        [nameof(CouchSettings.ScreensaverDimMinutes)] = (s, _) => s.ScreensaverMinutes > 0,
        [nameof(CouchSettings.ScreensaverDimPercent)] = (s, _) => s.ScreensaverMinutes > 0,
        [nameof(CouchSettings.RefreshMatchAllowMultiples)] = (s, _) => s.MatchRefreshRate,
        [nameof(CouchSettings.CouchTvRateForFilms)] = (s, _) => s.MatchRefreshRate,
        [nameof(CouchSettings.RefreshMatchPauseSeconds)] = (s, _) => s.MatchRefreshRate,
        [nameof(CouchSettings.RefreshMatchWhitelist)] = (s, _) => s.MatchRefreshRate,
        [nameof(CouchSettings.TrickplayIntervalSeconds)] = (s, _) => s.Trickplay,
        [nameof(CouchSettings.TrickplayDiskBudgetMb)] = (s, _) => s.Trickplay,
        [nameof(CouchSettings.QuickMenuChordHoldMs)] = (s, _) => s.QuickMenuChord,
        [nameof(CouchSettings.QuickMenuButtons)] = (s, _) => s.QuickMenuChord,
        [nameof(CouchSettings.CouchButtons)] = (s, _) => s.CouchChord,
        [nameof(CouchSettings.EndLingeringAfterSeconds)] = (s, _) => s.EndLingeringGames.Length > 0,
        [nameof(CouchSettings.UpdateHoldHours)] = (s, _) => s.HoldUpdateRestartsInCouchMode,
        [nameof(CouchSettings.DoNotDisturbApplyLive)] = (s, _) => s.DoNotDisturbInCouchMode,
        [nameof(CouchSettings.QuietPlaybackLowestProcessorPercent)] = (s, _) => s.QuietPlayback,
        [nameof(CouchSettings.PreviewSound)] = (s, _) => s.Previews,
        [nameof(CouchSettings.PreviewCacheMb)] = (s, _) => s.Previews,
        [nameof(CouchSettings.PhoneRemotePort)] = (s, _) => s.PhoneRemote,
        [nameof(CouchSettings.OndolLinkPort)] = (s, _) => s.OndolLink,
        [nameof(CouchSettings.LudusaviPath)] = (s, _) => s.BackUpSavesAfterPlay,
        [nameof(CouchSettings.WebAppReturnSettleMs)] = (s, _) => s.WebAppsOnHome,
        // Only GitHub marks a version as a test version.
        [nameof(CouchSettings.GetTestVersions)] = (s, _) => Install.UpdateFeed.From(s.UpdateSource).Kind == Install.UpdateFeedKind.GitHub,
        // Network shares: only with a share among the media folders.
        [nameof(CouchSettings.ShareTimeoutSeconds)] = (s, _) => HasShares(s),
        [nameof(CouchSettings.ShareScanTimeoutMinutes)] = (s, _) => HasShares(s),
        [nameof(CouchSettings.WatchSharesByTimer)] = (s, _) => HasShares(s),
        [nameof(CouchSettings.ShareLookMinutes)] = (s, _) => HasShares(s),
    };

    /// <summary>Surround's settings: while surround is on, and always on surround's own page.</summary>
    private static bool Surround(CouchSettings s, SettingsEnvironment e) => s.SurroundAuto || e.SurroundPage;

    /// <summary>Whether the setting applies now, by the rules above (tier and the hide flags aside).</summary>
    public static bool Applies(SettingDescriptor d, CouchSettings s, SettingsEnvironment e)
    {
        if (Rules.TryGetValue(d.Name, out var rule) && !rule(s, e)) return false;
        if (d.OnSurroundPage && !Surround(s, e)) return false;
        return true;
    }

    /// <summary>The settings with a rule of their own (tests).</summary>
    public static IReadOnlyCollection<string> RuledSettings => Rules.Keys;
}
