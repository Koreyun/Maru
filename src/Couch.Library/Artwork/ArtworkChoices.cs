using Couch.Core.Logging;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Artwork;

public enum ArtworkKind
{
    Cover,
    Hero,
    Logo,
    Icon,
}

/// <summary>One image a provider offers for a game: its address, who has it and, when known, its size and style.</summary>
public sealed record ArtworkChoice(ArtworkKind Kind, string Url, string Source, int? Width = null, int? Height = null, string? Style = null);

/// <summary>
/// Every cover, hero, logo and icon the online providers have for a game, for the "Edit game"
/// page's picker (P4). Only lists: choosing one, downloading it and saving it as the person's
/// own choice is the caller's.
/// </summary>
public interface IArtworkChoices
{
    /// <summary>All the choices, or only those of <paramref name="kind"/>; providers in order, each address once.</summary>
    Task<IReadOnlyList<ArtworkChoice>> FindAllAsync(Game game, ArtworkKind? kind = null, CancellationToken cancel = default);
}

/// <summary>A provider that can list every image it has (SteamGridDB, IGDB, the Steam store).</summary>
public interface IArtworkChoiceSource
{
    string Name { get; }
    bool IsAvailable { get; }
    Task<IReadOnlyList<ArtworkChoice>> ChoicesAsync(Game game, ArtworkKind? kind, CancellationToken cancel);
}

/// <summary>
/// The providers' choices together, in the order given (the Steam store, SteamGridDB, IGDB
/// in production). A provider without a key is skipped; one that fails is logged and skipped,
/// so the picker still shows the others.
/// </summary>
public sealed class ArtworkChoices(IEnumerable<IArtworkChoiceSource> sources, ILogger log) : IArtworkChoices
{
    private readonly IReadOnlyList<IArtworkChoiceSource> _sources = [.. sources];

    public async Task<IReadOnlyList<ArtworkChoice>> FindAllAsync(Game game, ArtworkKind? kind = null, CancellationToken cancel = default)
    {
        var all = new List<ArtworkChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in _sources)
        {
            if (!source.IsAvailable) continue;
            IReadOnlyList<ArtworkChoice> found;
            try { found = await source.ChoicesAsync(game, kind, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                log.Warn($"artwork: {source.Name} could not list choices for {game.Name}: {ex.Message}");
                continue;
            }
            foreach (var c in found)
                if ((kind is null || c.Kind == kind) && seen.Add(c.Url)) all.Add(c);
        }
        log.Line($"artwork: {all.Count} choice(s) for {game.Name}{(kind is null ? "" : " (" + kind + ")")}: "
                 + (all.Count == 0 ? "none" : string.Join(", ", all.GroupBy(c => c.Source).Select(g => $"{g.Key} {g.Count()}"))));
        return all;
    }
}
