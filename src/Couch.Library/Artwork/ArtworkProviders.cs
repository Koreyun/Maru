using Couch.Core.Logging;
using Couch.Library.Games;
using Serilog;

namespace Couch.Library.Artwork;

/// <summary>
/// Finds images for a game. Local providers read files already on this PC; online ones
/// return image URLs (see <see cref="ArtworkCache"/> to download them). A provider that
/// cannot help returns null; it never throws for "no key", "no network" or "not found".
/// </summary>
public interface IArtworkProvider
{
    string Name { get; }

    /// <summary>Reads only files on this PC.</summary>
    bool IsLocal { get; }

    /// <summary>False when it cannot work at all (an online service without an API key).</summary>
    bool IsAvailable { get; }

    Task<GameArtwork?> FindAsync(Game game, CancellationToken cancel = default);
}

public sealed record ArtworkOptions
{
    /// <summary>Ask online services for images that no local source has.</summary>
    public bool UseOnlineArtwork { get; init; } = true;
}

/// <summary>
/// Local first: every local provider is asked before any online one, and online providers
/// are only asked while cover, hero or logo is still missing. Images the game already has
/// are never replaced.
/// </summary>
public sealed class ArtworkResolver
{
    private readonly IReadOnlyList<IArtworkProvider> _providers;
    private readonly ArtworkOptions _o;
    private readonly ILogger _log;

    public ArtworkResolver(IEnumerable<IArtworkProvider> providers, ArtworkOptions options, ILogger log)
    {
        // Stable order: local ones first, otherwise as given.
        _providers = [.. providers.Select((p, i) => (p, i)).OrderBy(x => x.p.IsLocal ? 0 : 1).ThenBy(x => x.i).Select(x => x.p)];
        _o = options;
        _log = log;
        foreach (var p in _providers.Where(p => !p.IsAvailable))
            _log.Line($"artwork: {p.Name} is not available (no API key set); skipped");
    }

    public async Task<GameArtwork> ResolveAsync(Game game, CancellationToken cancel = default)
    {
        var art = game.Artwork;
        foreach (var p in _providers)
        {
            if (art.IsComplete) break;
            if (!p.IsAvailable) continue;
            if (!p.IsLocal && !_o.UseOnlineArtwork) continue;
            GameArtwork? found;
            // Each provider sees what is already found, so it only asks for what is missing.
            try { found = await p.FindAsync(game with { Artwork = art }, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _log.Warn($"artwork: {p.Name} failed for {game.Name}: {ex.Message}");
                continue;
            }
            if (found is null || found.IsEmpty) continue;
            art = art.FillFrom(found);
        }
        return art;
    }
}
