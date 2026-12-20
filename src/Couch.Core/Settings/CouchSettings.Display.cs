namespace Couch.Core.Settings;

// Like Kodi's "Adjust display refresh rate". Off by default, because it changes the TV's mode:
// turn it on after trying it on your TV. Read each time a film
// opens, so a change applies to the next film.
public sealed partial class CouchSettings
{
    /// <summary>
    /// Before a film plays in couch mode, switch the TV (and only the TV) to the refresh rate that
    /// fits the film's frame rate (RefreshRateMatch), and put its own rate back when the film
    /// stops, when couch mode ends and after a crash. Never a change of size, never a desk screen.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Match the TV to the film", "Switch the TV to the film's own frame rate while it plays, so pans are smooth. The TV's usual rate comes back afterwards.", WaitsForDesk = true)]
    public bool MatchRefreshRate { get; init; }

    /// <summary>When the TV has no mode at the film's rate, use a whole multiple of it (47.952 or 119.88 for 23.976, 50 for 25).</summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Use a multiple of the film's rate", "When the TV has no mode at the film's rate, use twice it or more, which is just as smooth.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool RefreshMatchAllowMultiples { get; init; } = true;

    /// <summary>
    /// With MatchRefreshRate on: couch mode puts the TV at 119.88 Hz (a multiple of 23.976, 29.97
    /// and 59.94) when it offers it, so most films play with no switch and the TV never blanks
    /// as one starts or ends. 25 and 50 fps films still switch. RefreshRateSwitcher.UseFilmFriendlyRate.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Keep the TV at a rate films fit", "In couch mode the TV runs at 119.88 Hz, which most films and shows fit, so the screen doesn't go black for a few seconds as they start and end. Needs Match the TV to the film.", Tier = SettingTier.More, WaitsForDesk = true)]
    public bool CouchTvRateForFilms { get; init; } = true;

    /// <summary>
    /// Seconds the film waits after the switch, while the TV finds the new signal (an HDMI resync
    /// blanks the picture and can drop the first seconds of sound). 0: it plays at once.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Wait after switching the rate", "Workaround: the film waits this long after the TV changes rate, so its first seconds are not lost while the picture comes back.", Min = 0, Max = 10, Unit = "s", Workaround = true, Tier = SettingTier.Tester, WaitsForDesk = true)]
    public int RefreshMatchPauseSeconds { get; init; } = 2;

    /// <summary>
    /// The only rates the TV may be switched to ("23.976", "24", "50", "59.94"), like Kodi's
    /// whitelist. Empty: any rate the TV offers at its current size.
    /// </summary>
    [SettingInfo(SettingGroup.PictureAndTv, "Allowed TV rates", "The only rates the TV is switched to, for example 23.976, 24 and 50. Empty: any rate the TV offers.", ItemNoun = "rate|rates", EmptyText = "Any rate", IsRefreshRate = true, Tier = SettingTier.More, WaitsForDesk = true)]
    public string[] RefreshMatchWhitelist { get; init; } = [];
}
