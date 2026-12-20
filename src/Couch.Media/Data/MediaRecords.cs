namespace Couch.Media.Data;

/// <summary>Where media.db's contents stand (<see cref="MediaDatabase.ChangeStamp"/>): equal stamps, nothing changed.</summary>
public readonly record struct MediaChangeStamp(long DataVersion, long TotalChanges);

public sealed record Film(
    long Id, string Title, int? Year, int? TmdbId, string? Overview, string? Poster, string? Fanart,
    DateTime? MatchCheckedUtc, DateTime AddedUtc)
{
    /// <summary>TMDB's genres once matched online; empty otherwise (file names carry none).</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>TMDB's certification, runtime, cast and collection, and IMDb's score, once asked for (media_extras).</summary>
    public MediaExtras Extras { get; init; } = MediaExtras.None;
}

public sealed record Show(
    long Id, string Title, int? Year, int? TmdbId, string? Overview, string? Poster, string? Fanart,
    DateTime? MatchCheckedUtc, DateTime AddedUtc)
{
    /// <summary>TMDB's genres once matched online; empty otherwise.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>TMDB's certification, episode length and cast, and IMDb's score, once asked for (media_extras).</summary>
    public MediaExtras Extras { get; init; } = MediaExtras.None;
}

/// <summary>
/// What TMDB's full record adds to a match (one more request per film or show, once): the
/// certification for the viewer's country, the runtime (a show: a typical episode), the leading
/// cast, the IMDb id and, for a film, the collection (series) it belongs to. <see cref="Rating"/>
/// is IMDb's score out of 10, found by that id (Metadata.ImdbScores).
/// Kept in media.db's media_extras side table; <see cref="CheckedUtc"/> null means never asked.
/// </summary>
public sealed record MediaExtras(
    int? RuntimeMinutes = null, Couch.Core.Browse.AgeRating? Certification = null, double? Rating = null,
    IReadOnlyList<string>? Cast = null, int? CollectionId = null, string? CollectionName = null, DateTime? CheckedUtc = null,
    string? LogoUrl = null, string? ImdbId = null)
{
    /// <summary>
    /// The title's logo (TMDB, transparent art with its name; visual upgrade 3): null when never
    /// asked (extras checked before logos were), "" when TMDB has none.
    /// </summary>
    public bool LogoAsked => LogoUrl is not null;

    /// <summary>The logo's address, or null when there is none (or it was never asked for).</summary>
    public string? Logo => string.IsNullOrEmpty(LogoUrl) ? null : LogoUrl;

    /// <summary>The IMDb id: null when never asked (extras checked before scores came from IMDb), "" when TMDB knows none.</summary>
    public bool ImdbAsked => ImdbId is not null;

    public static readonly MediaExtras None = new();

    public IReadOnlyList<string> CastNames => Cast ?? [];
}

public sealed record Season(long Id, long ShowId, int Number, string? Poster);

public sealed record Episode(
    long Id, long ShowId, long SeasonId, int Season, int Number, string? Title, string? Overview,
    string? Thumb, DateOnly? Aired, long? FileId);

public sealed record MediaFile(long Id, string Path, long Size, DateTime LastWriteUtc, long? FilmId, int? Part, DateTime AddedUtc);

/// <summary>Where playback of one file stands. Kept per file, as Kodi does.</summary>
public sealed record PlayState(double? ResumeSeconds, double? DurationSeconds, int PlayCount, DateTime? LastPlayedUtc)
{
    public static readonly PlayState None = new(null, null, 0, null);

    public bool Watched => PlayCount > 0;
}

/// <summary>Details for a film or show, from TMDB or from local files. Null fields are left as they are.</summary>
public sealed record MediaDetails(
    int? TmdbId = null, string? Overview = null, string? Poster = null, string? Fanart = null, IReadOnlyList<string>? Genres = null)
{
    public bool IsEmpty => TmdbId is null && Overview is null && Poster is null && Fanart is null && Genres is not { Count: > 0 };
}

public sealed record EpisodeDetails(string? Title = null, string? Overview = null, string? Thumb = null, DateOnly? Aired = null);
