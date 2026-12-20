using Couch.Media.Data;

namespace Couch.Media.Playback;

/// <summary>
/// Which sound and subtitle tracks a file opens with: what was chosen for this file before
/// (<see cref="FileSettings"/>), else the language settings (PreferredAudioLanguage,
/// PreferredSubtitleLanguage), else what the file and mpv chose. Each answer is null when the
/// track playing is already the right one, so nothing is switched for nothing.
/// </summary>
public static class TrackChoice
{
    /// <summary>The language setting that leaves the choice to the file (its default track).</summary>
    public const string Automatic = "auto";

    /// <summary>The subtitle language setting for no subtitles (a forced track in the sound's language still shows).</summary>
    public const string Off = "none";

    /// <summary>"eng", "en" and "English" are the same language; "ger" and "deu" too. Blank never matches.</summary>
    /// <summary>
    /// A language the track really names: not empty, "und" or "zxx". Forced subtitles are often
    /// left untagged in the film's own language; those are never taken for another language.
    /// </summary>
    private static bool Known(string? language) =>
        language is { Length: > 0 } l && !l.Trim().Equals("und", StringComparison.OrdinalIgnoreCase) && !l.Trim().Equals("zxx", StringComparison.OrdinalIgnoreCase);

    public static bool SameLanguage(string? a, string? b) =>
        a is { Length: > 0 } && b is { Length: > 0 }
        && string.Equals(Name(a), Name(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The language's name; a tag with a region ("en-US", "es-419") is its language's.</summary>
    private static string Name(string code)
    {
        string c = code.Trim(), name = MediaTrack.LanguageName(c);
        return name == c && c.IndexOf('-') is var dash and > 0 ? MediaTrack.LanguageName(c[..dash]) : name;
    }

    /// <summary>The sound track to switch to, or null to keep the one playing.</summary>
    public static int? Audio(IReadOnlyList<MediaTrack> tracks, FileSettings? memory, string? preferred)
    {
        if (tracks.Count == 0) return null;
        var current = tracks.FirstOrDefault(t => t.IsSelected);
        MediaTrack? pick = null;
        if (memory?.AudioTrack is { } id) pick = Remembered(tracks, id, memory.AudioLanguage);
        if (pick is null && preferred is { Length: > 0 } lang && lang != Automatic && !SameLanguage(current?.Language, lang))
        {
            pick = tracks.Where(t => SameLanguage(t.Language, lang))
                .OrderBy(IsCommentary).ThenByDescending(t => t.IsDefault).ThenBy(t => t.Id)
                .FirstOrDefault();
        }
        // A film always plays with sound: with no track playing (mpv let one go), the file's own pick.
        if (pick is null && current is null) pick = Fallback(tracks);
        return pick is null || pick.Id == current?.Id ? null : pick.Id;
    }

    /// <summary>The sound track to play when nothing else says: the file's default, else the first that is not commentary.</summary>
    public static MediaTrack? Fallback(IReadOnlyList<MediaTrack> tracks) =>
        tracks.OrderByDescending(t => t.IsDefault).ThenBy(IsCommentary).ThenBy(t => t.Id).FirstOrDefault();

    /// <summary>A subtitle choice: <see cref="TrackId"/> null = subtitles off.</summary>
    public sealed record SubtitlePick(int? TrackId);

    /// <summary>The subtitle track to switch to (or off), or null to keep what is showing.</summary>
    /// <param name="audioLanguage">The sound's language: with subtitles off, a forced track in it still shows (signs, foreign lines).</param>
    public static SubtitlePick? Subtitle(IReadOnlyList<MediaTrack> tracks, FileSettings? memory, string? preferred, string? audioLanguage)
    {
        int? current = tracks.FirstOrDefault(t => t.IsSelected)?.Id;
        SubtitlePick? pick = null;
        if (memory is { SubtitleChosen: true })
        {
            if (memory.SubtitleTrack is not { } id) pick = new(null);
            else if (Remembered(tracks, id, memory.SubtitleLanguage) is { } t) pick = new(t.Id);
        }
        if (pick is null && preferred is { Length: > 0 } lang && lang != Automatic)
        {
            var forced = tracks.Where(t => t.IsForced && SameLanguage(t.Language, audioLanguage)).OrderBy(t => t.Id).FirstOrDefault();
            if (lang == Off) pick = new(forced?.Id);
            else
            {
                var full = tracks.Where(t => !t.IsForced && SameLanguage(t.Language, lang))
                    .OrderByDescending(t => t.IsDefault).ThenBy(t => IsHearingImpaired(t)).ThenBy(t => t.Id)
                    .FirstOrDefault();
                // "Film.srt" beside the film says no language: put there for this film, it is better than none.
                full ??= tracks.Where(t => !t.IsForced && t.IsExternal && !Known(t.Language)).OrderByDescending(t => t.IsSelected).ThenBy(t => t.Id).FirstOrDefault();
                pick = new((full ?? forced)?.Id);
            }
        }
        // Automatic (no setting, nothing remembered): mpv's own pick stands, except a forced track in
        // another language than the sound. Forced subtitles are the few lines a film leaves in a
        // foreign language for viewers of its own sound: Avengers Endgame Encore (Italian and
        // English sound, "Italian (forced)" flagged default) opened with English sound and forced
        // Italian lines over it. Then the forced track in the sound's language, else none.
        if (pick is null && memory is not { SubtitleChosen: true } && audioLanguage is { Length: > 0 }
            && tracks.FirstOrDefault(t => t.IsSelected) is { IsForced: true } shown && Known(shown.Language) && !SameLanguage(shown.Language, audioLanguage))
        {
            var forcedHere = tracks.Where(t => t.IsForced && SameLanguage(t.Language, audioLanguage)).OrderBy(t => t.Id).FirstOrDefault();
            pick = new(forcedHere?.Id);
        }
        return pick is null || pick.TrackId == current ? null : pick;
    }

    /// <summary>The number kept for subtitles Maru just downloaded: their own is only known once the player lists them.</summary>
    public const int Downloaded = int.MaxValue;

    /// <summary>
    /// The track kept by id when it still has the kept language; else the first in that language
    /// (a whole one before a forced one; after a download, the last added from a file); else null.
    /// </summary>
    private static MediaTrack? Remembered(IReadOnlyList<MediaTrack> tracks, int id, string? language)
    {
        var byId = tracks.FirstOrDefault(t => t.Id == id);
        if (byId is not null && (language is not { Length: > 0 } || SameLanguage(byId.Language, language))) return byId;
        if (language is not { Length: > 0 }) return null;
        var same = tracks.Where(t => SameLanguage(t.Language, language)).OrderBy(t => t.IsForced);
        return (id == Downloaded ? same.OrderByDescending(t => t.IsExternal).ThenBy(t => t.IsForced).ThenByDescending(t => t.IsExternal ? t.Id : -t.Id) : same).FirstOrDefault();
    }

    private static bool IsCommentary(MediaTrack t) => t.Title?.Contains("comment", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsHearingImpaired(MediaTrack t) =>
        t.Title is { } title && (title.Contains("SDH", StringComparison.OrdinalIgnoreCase) || title.Contains("hearing", StringComparison.OrdinalIgnoreCase)
                                 || title.Contains("CC", StringComparison.Ordinal));
}
