namespace Couch.Core.Settings;

// Package P6: which languages are
// looked for, where downloaded subtitles go, and the optional automatic fetch. Read each time a
// search starts or a film opens, so a change applies at once.
public sealed partial class CouchSettings
{
    /// <summary>
    /// The languages "Find subtitles" asks OpenSubtitles for, comma-separated ISO 639-2 codes
    /// ("eng,fra"); "auto" follows PreferredSubtitleLanguage, and English when that names none.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Subtitle download languages", "Which languages Find subtitles looks for. Automatic follows your subtitle language.",
        Choices = ["auto|Automatic", "eng|English", "fra|French", "deu|German", "spa|Spanish", "ita|Italian", "jpn|Japanese", "kor|Korean", "eng,fra|English and French", "eng,spa|English and Spanish"], Tier = SettingTier.More)]
    public string SubtitleDownloadLanguages { get; init; } = "auto";

    /// <summary>Rank subtitles with sound descriptions for the deaf and hard of hearing (SDH) first among equals.</summary>
    [SettingInfo(SettingGroup.Watching, "Prefer subtitles with sound descriptions", "Put subtitles for the deaf and hard of hearing first when two are otherwise equal.", Tier = SettingTier.More)]
    public bool PreferHearingImpairedSubtitles { get; init; }

    /// <summary>
    /// Write a downloaded subtitle beside the film as "film.en.srt" (other players find it too).
    /// Off: it is kept in Maru's own folder and only Maru's player uses it. Off by default: the
    /// film folders are the person's, and Maru writes nothing there unless allowed.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Save subtitles beside films", "Keep downloaded subtitles next to the film, where other players find them too. Off: they stay in " + Brand.AppName + "'s own folder.", Tier = SettingTier.More)]
    public bool SaveSubtitlesNextToFilm { get; init; }

    /// <summary>
    /// When a film or episode starts without a subtitle in the chosen language, fetch the best
    /// one made for that exact file (a hash match) in the background. Never a guess. Off by
    /// default: each download counts against OpenSubtitles' daily limit.
    /// </summary>
    [SettingInfo(SettingGroup.Watching, "Fetch missing subtitles", "When a film starts without subtitles in your language, get ones made for that exact file. Uses a daily download.")]
    public bool AutoFetchSubtitles { get; init; }
}
