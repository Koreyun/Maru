namespace Couch.Media.Subtitles;

/// <summary>
/// What to look for: the file (its moviehash and name), what TMDB says it is, and the languages.
/// The client asks by hash first, then by TMDB id, then by name (OpenSubtitles' own order of
/// confidence), and stops at the first way that finds something.
/// </summary>
public sealed record SubtitleQuery
{
    /// <summary>The video file (its name is the query of last resort).</summary>
    public required string FilePath { get; init; }

    /// <summary>The file's <see cref="OpenSubtitlesHash"/>, or null (too small, or unreadable).</summary>
    public string? MovieHash { get; init; }

    /// <summary>The film's TMDB id; for an episode, the show's (sent as parent_tmdb_id with the season and episode).</summary>
    public int? TmdbId { get; init; }

    /// <summary>The title, for the query search ("Alien"; the show's name for an episode).</summary>
    public string? Title { get; init; }

    public int? Year { get; init; }

    /// <summary>Set for an episode.</summary>
    public int? Season { get; init; }
    public int? Episode { get; init; }

    public bool IsEpisode => Season is not null && Episode is not null;

    /// <summary>Ask by the hash only (auto-fetch): never by id or name, which can give another cut's timing.</summary>
    public bool HashOnly { get; init; }

    /// <summary>OpenSubtitles language codes ("en", "pt-br"), in the order the person prefers them.</summary>
    public required IReadOnlyList<string> Languages { get; init; }
}

/// <summary>One subtitle the search found: one file of one upload.</summary>
public sealed record SubtitleResult
{
    /// <summary>The file's id, what /download takes.</summary>
    public required long FileId { get; init; }

    /// <summary>OpenSubtitles' language code ("en", "pt-br").</summary>
    public required string Language { get; init; }

    /// <summary>The release it was made for, as the uploader wrote it ("Alien.1979.Directors.Cut.1080p.BluRay.x264").</summary>
    public string? Release { get; init; }

    public string? FileName { get; init; }

    /// <summary>Made for this exact file (the moviehash matched).</summary>
    public bool HashMatch { get; init; }

    public long DownloadCount { get; init; }

    /// <summary>With sound descriptions for the deaf and hard of hearing (SDH).</summary>
    public bool HearingImpaired { get; init; }

    public bool MachineTranslated { get; init; }
    public bool AiTranslated { get; init; }
    public bool ForeignPartsOnly { get; init; }
}

/// <summary>Why a search or download did not give what was asked for.</summary>
public enum SubtitleProblem
{
    None,
    /// <summary>No OpenSubtitles key in the key store or user-secrets.</summary>
    NoKey,
    /// <summary>The service could not be reached (no network, DNS, a timeout).</summary>
    Offline,
    /// <summary>The key (or the sign-in) was refused: 401 or 403.</summary>
    KeyRefused,
    /// <summary>Asked to slow down (429) more times than it is worth waiting for.</summary>
    RateLimited,
    /// <summary>Today's downloads are used up.</summary>
    QuotaReached,
    /// <summary>Anything else the service answered (5xx, a body that is not what the docs say).</summary>
    ServiceError,
    /// <summary>The subtitle could not be written anywhere.</summary>
    CannotSave,
}

/// <summary>What a search gave: results (possibly none), or the problem that stopped it.</summary>
public sealed record SubtitleSearchOutcome(SubtitleProblem Problem, IReadOnlyList<SubtitleResult> Results, string How)
{
    public static SubtitleSearchOutcome Failed(SubtitleProblem problem) => new(problem, [], "");
}

/// <summary>What a download gave: the subtitle's text, and the quota as the service reported it.</summary>
public sealed record SubtitleDownload(SubtitleProblem Problem, byte[]? Content, SubtitleQuota? Quota)
{
    public static SubtitleDownload Failed(SubtitleProblem problem, SubtitleQuota? quota = null) => new(problem, null, quota);
}

/// <summary>The subtitle search service (OpenSubtitles; a fake in tests).</summary>
public interface ISubtitleSearch
{
    /// <summary>True when a key is set (the search can be tried at all).</summary>
    bool HasKey { get; }

    Task<SubtitleSearchOutcome> SearchAsync(SubtitleQuery query, CancellationToken ct = default);

    Task<SubtitleDownload> DownloadAsync(SubtitleResult result, CancellationToken ct = default);

    /// <summary>The downloads left today as last reported, or null before the first download.</summary>
    SubtitleQuota? Quota { get; }
}
