namespace Couch.Media.Metadata;

public sealed record RemoteFilm(int TmdbId, string Title, int? Year, string? Overview, string? PosterUrl, string? FanartUrl)
{
    public IReadOnlyList<string> Genres { get; init; } = [];
}

public sealed record RemoteShow(int TmdbId, string Title, int? Year, string? Overview, string? PosterUrl, string? FanartUrl)
{
    public IReadOnlyList<string> Genres { get; init; } = [];
}

/// <summary>TMDB's full record for a matched film or show (see Data.MediaExtras).</summary>
public sealed record RemoteExtras(int? RuntimeMinutes, Couch.Core.Browse.AgeRating? Certification,
    IReadOnlyList<string> Cast, int? CollectionId = null, string? CollectionName = null, string? LogoUrl = null, string? ImdbId = null);

public sealed record RemoteEpisode(int Season, int Number, string? Title, string? Overview, string? StillUrl, DateOnly? Aired);

/// <summary>
/// Details for films and shows from an online database. Returns null (or an empty list) when
/// nothing matches; throws <see cref="MetadataUnavailableException"/> when the service cannot
/// be asked (no network, key rejected, rate limited), so the caller can fall back to what the
/// files say and try again later.
/// </summary>
public interface IMetadataClient
{
    /// <summary>False when there is nothing to ask (no API key): the library uses names from files and local artwork.</summary>
    bool IsAvailable { get; }

    Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default);

    Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default);

    Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default);

    /// <summary>A matched film's certification, runtime, cast, collection and IMDb id; null when the service has none (or no such call).</summary>
    Task<RemoteExtras?> GetFilmExtrasAsync(int tmdbId, CancellationToken ct = default) => Task.FromResult<RemoteExtras?>(null);

    /// <summary>A matched show's certification, episode length, cast and IMDb id; null when the service has none.</summary>
    Task<RemoteExtras?> GetShowExtrasAsync(int tmdbId, CancellationToken ct = default) => Task.FromResult<RemoteExtras?>(null);

    // ---- fixing a match by hand (P4: Identify, and .nfo files) ----

    /// <summary>Every film the service finds for <paramref name="query"/>, best first (Identify's results); empty when none.</summary>
    Task<IReadOnlyList<RemoteFilm>> SearchFilmsAsync(string query, int? year, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteFilm>>([]);

    /// <summary>Every show the service finds for <paramref name="query"/>, best first; empty when none.</summary>
    Task<IReadOnlyList<RemoteShow>> SearchShowsAsync(string query, int? year, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteShow>>([]);

    /// <summary>One film by its TMDB id (a pinned match, a .nfo's id); null when there is no such film.</summary>
    Task<RemoteFilm?> GetFilmAsync(int tmdbId, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);

    /// <summary>One show by its TMDB id; null when there is no such show.</summary>
    Task<RemoteShow?> GetShowAsync(int tmdbId, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);

    /// <summary>The film an IMDb id ("tt0133093") names, through the service's own lookup; null when it knows none.</summary>
    Task<RemoteFilm?> FindFilmByImdbAsync(string imdbId, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);

    /// <summary>The show an IMDb id names; null when the service knows none.</summary>
    Task<RemoteShow?> FindShowByImdbAsync(string imdbId, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);
}

public sealed class MetadataUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>No online details: what a PC without a TMDB key, or offline, gets.</summary>
public sealed class OfflineMetadataClient : IMetadataClient
{
    public bool IsAvailable => false;

    public Task<RemoteFilm?> FindFilmAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteFilm?>(null);

    public Task<RemoteShow?> FindShowAsync(string title, int? year, CancellationToken ct = default) => Task.FromResult<RemoteShow?>(null);

    public Task<IReadOnlyList<RemoteEpisode>> GetSeasonAsync(int showId, int season, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteEpisode>>([]);
}
