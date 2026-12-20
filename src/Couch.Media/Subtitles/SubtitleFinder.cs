using Couch.Core.Logging;
using Couch.Media.Playback;
using Serilog;

namespace Couch.Media.Subtitles;

/// <summary>The library file subtitles are wanted for, and what is known about it.</summary>
public sealed record SubtitleTarget(long FileId, string Path, string? Title)
{
    public int? Year { get; init; }

    /// <summary>The film's TMDB id, or for an episode the show's.</summary>
    public int? TmdbId { get; init; }

    public int? Season { get; init; }
    public int? Episode { get; init; }
}

/// <summary>The subtitle settings (CouchSettings.Subtitles.cs), read when a search starts.</summary>
public sealed record SubtitlePreferences
{
    /// <summary>OpenSubtitles codes to ask for, in order (<see cref="SubtitleLanguages.ToAskFor"/>).</summary>
    public IReadOnlyList<string> Languages { get; init; } = ["en"];

    public bool PreferHearingImpaired { get; init; }

    /// <summary>The person allows writing "&lt;film&gt;.&lt;lang&gt;.srt" beside the film (SaveSubtitlesNextToFilm).</summary>
    public bool SaveBesideFilm { get; init; }

    /// <summary>AutoFetchSubtitles: fetch the best hash match when a film opens without the wanted language.</summary>
    public bool AutoFetch { get; init; }

    /// <summary>The PreferredSubtitleLanguage setting ("eng", "auto", "none"): the language auto-fetch looks for.</summary>
    public string PreferredSubtitleLanguage { get; init; } = TrackChoice.Automatic;

    /// <summary>The SubtitleDownloadLanguages setting as written ("auto" or "eng,fra").</summary>
    public string DownloadLanguagesSetting { get; init; } = TrackChoice.Automatic;

    public static readonly SubtitlePreferences Default = new();
}

/// <summary>A downloaded and saved subtitle, or why not.</summary>
public sealed record SubtitleFetch(SubtitleProblem Problem, SavedSubtitle? Saved, SubtitleResult? Result, SubtitleQuota? Quota)
{
    public static SubtitleFetch Failed(SubtitleProblem problem, SubtitleQuota? quota = null) => new(problem, null, null, quota);
}

/// <summary>
/// Finding, downloading and keeping a subtitle for a library file: the file's hash is worked
/// out (128 KiB read, off the interface thread), the search asked (<see cref="ISubtitleSearch"/>),
/// results ranked (<see cref="SubtitleRanking"/>), the chosen one downloaded and written by
/// <see cref="SubtitleFiles"/>' rules. Used by the results list and by auto-fetch.
/// </summary>
public sealed class SubtitleFinder(ISubtitleSearch search, SubtitleFiles files, ILogger log, Func<string, string?>? hash = null)
{
    private readonly Func<string, string?> _hash = hash ?? OpenSubtitlesHash.OfFile;

    public ISubtitleSearch Search => search;

    public SubtitleFiles Files => files;

    public bool HasKey => search.HasKey;

    public SubtitleQuota? Quota => search.Quota;

    /// <summary>The query for a file: its hash, TMDB id, title and languages.</summary>
    public async Task<SubtitleQuery> QueryFor(SubtitleTarget target, IReadOnlyList<string> languages)
    {
        string? movieHash = await Task.Run(() => _hash(target.Path)).ConfigureAwait(false);
        return new SubtitleQuery
        {
            FilePath = target.Path, MovieHash = movieHash, TmdbId = target.TmdbId, Title = target.Title, Year = target.Year,
            Season = target.Season, Episode = target.Episode, Languages = languages,
        };
    }

    /// <summary>The results in the order to show them.</summary>
    public async Task<SubtitleSearchOutcome> FindAsync(SubtitleTarget target, SubtitlePreferences prefs, CancellationToken ct = default)
    {
        if (!search.HasKey) return SubtitleSearchOutcome.Failed(SubtitleProblem.NoKey);
        var query = await QueryFor(target, prefs.Languages).ConfigureAwait(false);
        log.Line($"subtitles: looking for {string.Join(",", query.Languages)} subtitles for file {target.FileId}" +
                 $" (hash {(query.MovieHash is null ? "none" : "yes")}, TMDB {(query.TmdbId is null ? "none" : "yes")}{(query.IsEpisode ? $", S{query.Season}E{query.Episode}" : "")})");
        var outcome = await search.SearchAsync(query, ct).ConfigureAwait(false);
        return outcome with { Results = SubtitleRanking.Rank(outcome.Results, prefs.PreferHearingImpaired) };
    }

    /// <summary>Downloads one result and keeps it by the path rules.</summary>
    public async Task<SubtitleFetch> FetchAsync(SubtitleTarget target, SubtitleResult result, SubtitlePreferences prefs, CancellationToken ct = default)
    {
        var download = await search.DownloadAsync(result, ct).ConfigureAwait(false);
        if (download.Problem != SubtitleProblem.None || download.Content is not { Length: > 0 } content)
            return SubtitleFetch.Failed(download.Problem == SubtitleProblem.None ? SubtitleProblem.ServiceError : download.Problem, download.Quota);
        var saved = await Task.Run(() => files.Save(target.Path, target.FileId, result.Language, content, prefs.SaveBesideFilm)).ConfigureAwait(false);
        return saved is null
            ? SubtitleFetch.Failed(SubtitleProblem.CannotSave, download.Quota)
            : new SubtitleFetch(SubtitleProblem.None, saved, result, download.Quota);
    }

    /// <summary>
    /// Auto-fetch: the best hash match in the wanted language, downloaded and kept; null when
    /// there is none (nothing is downloaded on a guess).
    /// </summary>
    public async Task<SubtitleFetch?> AutoFetchAsync(SubtitleTarget target, string language, SubtitlePreferences prefs, CancellationToken ct = default)
    {
        var query = await QueryFor(target, [language]).ConfigureAwait(false);
        if (query.MovieHash is null)
        {
            log.Line($"subtitles: auto-fetch: file {target.FileId} has no hash (too small or unreadable); nothing fetched");
            return null;
        }
        // Only the hash is asked: the one way that cannot give another cut's timing.
        var outcome = await search.SearchAsync(query with { HashOnly = true }, ct).ConfigureAwait(false);
        if (outcome.Problem != SubtitleProblem.None) return SubtitleFetch.Failed(outcome.Problem, search.Quota);
        if (SubtitleRanking.BestHashMatch(outcome.Results.Where(r => string.Equals(r.Language, language, StringComparison.OrdinalIgnoreCase)), prefs.PreferHearingImpaired) is not { } best)
        {
            log.Line($"subtitles: auto-fetch: no {language} subtitle made for this file; nothing fetched");
            return null;
        }
        log.Line($"subtitles: auto-fetch: taking file {best.FileId} ({best.DownloadCount} downloads)");
        return await FetchAsync(target, best, prefs, ct).ConfigureAwait(false);
    }
}

/// <summary>When a film or episode that just started gets a subtitle fetched by itself (AutoFetchSubtitles).</summary>
public static class AutoFetchRule
{
    /// <summary>
    /// The OpenSubtitles language to fetch, or null with the reason it is not (for the log).
    /// Fetches only when: the setting is on; it is a library film or episode (not a trailer);
    /// a subtitle language is wanted (the Subtitle language setting names one, or Download
    /// languages does); the file has no subtitle in that language (forced-only tracks do not
    /// count); a key is set; and today's downloads are not used up.
    /// </summary>
    public static (string? Language, string Why) Decide(SubtitlePreferences prefs, bool isExtra, IReadOnlyList<MediaTrack> subtitleTracks,
        bool hasKey, SubtitleQuota? quota, DateTime nowUtc)
    {
        if (!prefs.AutoFetch) return (null, "auto-fetch is off");
        if (isExtra) return (null, "not a library film or episode");
        if (prefs.PreferredSubtitleLanguage == TrackChoice.Off) return (null, "subtitles are set to Off");
        string? wanted = SubtitleLanguages.ToOpenSubtitles(prefs.PreferredSubtitleLanguage)
                         ?? (prefs.DownloadLanguagesSetting is { Length: > 0 } d && d != TrackChoice.Automatic
                             ? SubtitleLanguages.ToAskFor(d, null).FirstOrDefault() : null);
        if (wanted is null) return (null, "no subtitle language is chosen");
        if (subtitleTracks.Any(t => !t.IsForced && t.Language is { } l && SameLanguage(l, wanted)))
            return (null, $"the file already has {SubtitleLanguages.Name(wanted)} subtitles");
        if (!hasKey) return (null, "no OpenSubtitles key");
        if (quota is { } q && q.IsSpent(nowUtc)) return (null, "today's downloads are used up");
        return (wanted, $"no {SubtitleLanguages.Name(wanted)} subtitles in the file");
    }

    private static bool SameLanguage(string trackLanguage, string openSubtitlesCode) =>
        string.Equals(SubtitleLanguages.ToOpenSubtitles(trackLanguage), openSubtitlesCode, StringComparison.OrdinalIgnoreCase)
        || TrackChoice.SameLanguage(trackLanguage, openSubtitlesCode.Split('-')[0]);
}
