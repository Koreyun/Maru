using Couch.Core.Logging;
using Couch.Media.Data;
using Couch.Media.Scanning;
using Serilog;

namespace Couch.Media.Metadata;

public enum IdentifyKind
{
    Film,
    Show,
}

/// <summary>One answer to an Identify search: what the person sees on its tile (poster, title, year, a line of synopsis).</summary>
public sealed record IdentifyChoice(int TmdbId, string Title, int? Year, string? Overview, string? PosterUrl)
{
    public static IdentifyChoice From(RemoteFilm f) => new(f.TmdbId, f.Title, f.Year, f.Overview, f.PosterUrl);

    public static IdentifyChoice From(RemoteShow s) => new(s.TmdbId, s.Title, s.Year, s.Overview, s.PosterUrl);
}

/// <summary>
/// Identify: search TMDB for the
/// right film or show, choose one, and the choice is pinned (<see cref="IdentifyPin"/>) so no
/// scan matches it by name again; its details and artwork are fetched at once, the same way a
/// scan fetches them (<see cref="MediaMatcher"/>). Undo forgets the pin and matches by name
/// again. Every step is logged with what was there before.
/// </summary>
public sealed class MediaIdentify(MediaDatabase db, IMetadataClient client, IMediaFileSystem files, ILogger log, Func<DateTime>? utcNow = null)
{
    /// <summary>The RatingCountry setting, for the full record fetched after a choice.</summary>
    public string? CertificationCountry { get; init; }

    /// <summary>False with no TMDB key: there is nothing to search (Identify says so).</summary>
    public bool IsAvailable => client.IsAvailable;

    private MediaMatcher Matcher => new(db, client, files, log, utcNow) { CertificationCountry = CertificationCountry };

    /// <summary>TMDB's answers for <paramref name="query"/>; throws <see cref="MetadataUnavailableException"/> when it cannot be asked.</summary>
    public async Task<IReadOnlyList<IdentifyChoice>> SearchAsync(IdentifyKind kind, string query, int? year, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        IReadOnlyList<IdentifyChoice> found = kind == IdentifyKind.Film
            ? [.. (await client.SearchFilmsAsync(query, year, ct).ConfigureAwait(true)).Select(IdentifyChoice.From)]
            : [.. (await client.SearchShowsAsync(query, year, ct).ConfigureAwait(true)).Select(IdentifyChoice.From)];
        log.Line($"media: identify: {kind.ToString().ToLowerInvariant()} search \"{query}\"{(year is { } y ? $" ({y})" : "")}: {found.Count} answer(s)");
        return found;
    }

    /// <summary>
    /// The person chose <paramref name="choice"/>: pins it, forgets the old match and fetches the
    /// new one's details and artwork. The pin stays even when TMDB cannot be reached now (the
    /// next scan fetches them).
    /// </summary>
    /// <param name="rows">
    /// For a film with versions filed under several names: every film row it stands for. Each row is
    /// pinned and matched again, so all of them keep one TMDB id and stay one film; pinning one row
    /// only left the others on their old match, and the film showed twice.
    /// </param>
    public async Task<MatchResult> ChooseAsync(IdentifyKind kind, long id, IdentifyChoice choice, CancellationToken ct = default, IReadOnlyCollection<long>? rows = null)
    {
        if (kind == IdentifyKind.Film && Others(id, rows) is { Count: > 0 } others)
        {
            foreach (long other in others)
            {
                if (db.PinFilm(other, choice.TmdbId, choice.Title, choice.Year))
                {
                    log.Line($"media: identify: film {other} is a version of film {id}; pinned with it");
                    await Rematch(kind, other, ct).ConfigureAwait(true);
                }
            }
        }
        bool pinned = kind == IdentifyKind.Film
            ? db.PinFilm(id, choice.TmdbId, choice.Title, choice.Year)
            : db.PinShow(id, choice.TmdbId, choice.Title, choice.Year);
        if (!pinned)
        {
            log.Warn($"media: identify: {kind.ToString().ToLowerInvariant()} {id} is no longer in the library");
            return new MatchResult(0, 0, 0, false);
        }
        return await Rematch(kind, id, ct).ConfigureAwait(true);
    }

    /// <summary>Undo identify: forgets the pin and matches by name (or a .nfo) again.</summary>
    public async Task<MatchResult> UndoAsync(IdentifyKind kind, long id, CancellationToken ct = default, IReadOnlyCollection<long>? rows = null)
    {
        if (kind == IdentifyKind.Film && Others(id, rows) is { Count: > 0 } others)
        {
            foreach (long other in others)
            {
                if (db.UnpinFilm(other))
                {
                    log.Line($"media: identify: film {other} is a version of film {id}; its pin is undone with it");
                    await Rematch(kind, other, ct).ConfigureAwait(true);
                }
            }
        }
        bool had = kind == IdentifyKind.Film ? db.UnpinFilm(id) : db.UnpinShow(id);
        if (!had) return new MatchResult(0, 0, 0, false);
        return await Rematch(kind, id, ct).ConfigureAwait(true);
    }

    private static List<long> Others(long id, IReadOnlyCollection<long>? rows) =>
        rows is null ? [] : [.. rows.Where(r => r != id).Distinct()];

    private async Task<MatchResult> Rematch(IdentifyKind kind, long id, CancellationToken ct)
    {
        if (kind == IdentifyKind.Film) db.ClearFilmMatch(id);
        else db.ClearShowMatch(id);
        var result = kind == IdentifyKind.Film
            ? await Matcher.MatchFilmAsync(id, ct).ConfigureAwait(true)
            : await Matcher.MatchShowAsync(id, ct).ConfigureAwait(true);
        log.Line($"media: identify: {kind.ToString().ToLowerInvariant()} {id} matched again: " +
                 (result.WentOffline ? "TMDB could not be reached; the next scan fetches the details" : $"{result.FilmsMatched + result.ShowsMatched} found online"));
        return result;
    }
}
