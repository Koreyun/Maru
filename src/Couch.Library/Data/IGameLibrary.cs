using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Library.Data;

/// <summary>The saved library, as the Shell and the agent use it.</summary>
public interface IGameLibrary
{
    IReadOnlyList<Game> All();

    Game? Find(string id);

    /// <summary>Adds or replaces one game as given (manual entries, artwork updates).</summary>
    void Save(Game game);

    /// <summary>Brings the library up to date with a scan (see <see cref="LibraryMerge"/>).</summary>
    LibraryMergeSummary Merge(IReadOnlyList<ImportResult> results, DateTime nowUtc);

    /// <summary>Adds a finished play session: play time and last played.</summary>
    void RecordPlay(string id, DateTime startedUtc, TimeSpan duration);

    /// <summary>Play sessions, newest first.</summary>
    IReadOnlyList<PlaySession> Sessions(string id, int max = 50);

    /// <summary>Hide from the library, or show again (software shown again stays shown: <see cref="Game.ShownAnyway"/>).</summary>
    void SetHidden(string id, bool hidden);
    void SetFavourite(string id, bool favourite);
}

/// <summary>
/// A group of games the person made (X on a game: Add to collection), shown as a row in the
/// Games space and as a filter on the games grid. Games are kept by id, in the order added.
/// </summary>
public sealed record GameCollection(long Id, string Name, IReadOnlyList<string> GameIds, DateTime CreatedUtc)
{
    public bool Contains(string gameId) => GameIds.Contains(gameId, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The person's collections. Its own interface (not on <see cref="IGameLibrary"/>), so a library
/// without them (an older file opened read only, a test fake) simply has none.
/// </summary>
public interface IGameCollections
{
    /// <summary>Every collection, oldest first.</summary>
    IReadOnlyList<GameCollection> Collections();

    /// <summary>A new, empty collection. Names need not be unique; blank names are refused.</summary>
    GameCollection CreateCollection(string name, DateTime nowUtc);

    /// <summary>Adds a game (once; adding it again changes nothing).</summary>
    void AddToCollection(long collectionId, string gameId, DateTime nowUtc);

    void RemoveFromCollection(long collectionId, string gameId);

    /// <summary>Removes the collection, never its games.</summary>
    void DeleteCollection(long collectionId);
}

/// <summary>
/// Changes the person makes by hand: a game's edits
/// (<see cref="GameOverride"/>, applied whenever the library is read) and removing a game they
/// added. Its own interface, as <see cref="IGameCollections"/>, so a library without it (a test
/// fake, an older file) simply offers no editing.
/// </summary>
public interface IGameEdits
{
    /// <summary>The game's edits, or null when it has none.</summary>
    GameOverride? EditsOf(string gameId);

    /// <summary>The game as the stores and online details left it, without the edits (null when there is no such game).</summary>
    Game? FindAutomatic(string gameId);

    /// <summary>Saves the game's edits in place of any before; empty edits are the same as <see cref="ResetEdits"/>.</summary>
    void SaveEdits(string gameId, GameOverride edits, DateTime nowUtc);

    /// <summary>Reset to automatic: forgets every edit, so the stores and online details decide again.</summary>
    void ResetEdits(string gameId);

    /// <summary>Removes a game the person added (<see cref="GameStore.Manual"/>); any other is refused (false).</summary>
    bool RemoveManual(string gameId);
}

public sealed record PlaySession(string GameId, DateTime StartedUtc, TimeSpan Duration);

public sealed record LibraryMergeSummary(int Added, int Updated, int NoLongerInstalled, int Unchanged, int Offline = 0)
{
    public override string ToString() =>
        $"{Added} added, {Updated} updated, {NoLongerInstalled} no longer installed, {Unchanged} unchanged"
        + (Offline > 0 ? $", {Offline} kept as they were (their drive or share could not be reached)" : "");
}

/// <summary>
/// How a scan updates the saved library. What the store says (name, folders, launch) is
/// taken from the scan; what the person did (Couch's own play time, hidden, favourite, when it
/// was added) is kept; last played is the later of the two; images already saved are kept
/// where the scan found none. The store's own play time replaces the saved store figure when
/// the scan read one (it only grows) and is never added to Couch's sessions: the screens show
/// the larger of the two (<see cref="Game.TotalPlayTime"/>). The store's details
/// (<see cref="Game.Info"/>) are filled field by field: what the scan read wins, the rest stays. Genres come from the scan, or stay
/// as saved when this scan found none (appinfo.vdf can be briefly missing while Steam writes it). A game a store no longer lists is marked not installed, never deleted,
/// and only when that store was found at all (a store that could not be read changes nothing).
/// The games given are as the stores left them, without the person's edits (<see cref="GameOverride"/>):
/// the edits live apart and are put over the result when it is read, so a scan never touches them.
/// </summary>
/// <summary>The library as the stores and online details left it.</summary>
public static class AutomaticGames
{
    /// <summary>
    /// Every game without the person's edits: what a scan's online look may fill from. Filling
    /// from <see cref="IGameLibrary.All"/> copied a cover chosen by hand into the automatic
    /// columns on the next scan, so Reset to automatic kept it and the real art was never asked for.
    /// </summary>
    public static IReadOnlyList<Game> AllAutomatic(this IGameLibrary library) => library switch
    {
        SqliteGameLibrary sql => sql.AllAutomatic(),
        IGameEdits edits => [.. library.All().Select(g => edits.FindAutomatic(g.Id) ?? g)],
        _ => library.All(),
    };
}

public static class LibraryMerge
{
    /// <param name="folderReachable">
    /// Whether a game's install folder could be looked at at all: false when its drive or network
    /// share is not there (unplugged, asleep, offline). A game the scan did not see is marked no
    /// longer installed only when its folder could be looked at and was not under a root the
    /// importer could not reach (<see cref="ImportResult.UnreachableRoots"/>); otherwise it is kept
    /// exactly as it was, so an unplugged drive never empties the library. Null: every folder counts
    /// as reachable (the tests' fake paths).
    /// </param>
    public static (IReadOnlyList<Game> Changed, LibraryMergeSummary Summary) Apply(
        IReadOnlyList<Game> existing, IReadOnlyList<ImportResult> results, DateTime nowUtc,
        Func<string, bool>? folderReachable = null)
    {
        var byId = existing.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        var changed = new List<Game>();
        int added = 0, updated = 0, gone = 0, same = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            foreach (var imported in result.Games)
            {
                if (!seen.Add(imported.Id)) continue;
                if (!byId.TryGetValue(imported.Id, out var old))
                {
                    changed.Add(imported with { AddedUtc = imported.AddedUtc == default ? nowUtc : imported.AddedUtc, Installed = true });
                    added++;
                    continue;
                }
                var merged = imported with
                {
                    Artwork = imported.Artwork.FillFrom(old.Artwork),
                    Installed = true,
                    PlayTime = old.PlayTime,
                    StorePlayTime = imported.StorePlayTime > TimeSpan.Zero ? imported.StorePlayTime : old.StorePlayTime,
                    Genres = imported.Genres.Count > 0 ? imported.Genres : old.Genres,
                    // The store's synopsis, rating and the rest: what this scan read, the saved rest kept
                    // (a plain scan reads none of it; only the online details do).
                    Info = imported.Info.FillFrom(old.Info),
                    LastPlayedUtc = Later(old.LastPlayedUtc, imported.LastPlayedUtc),
                    AddedUtc = old.AddedUtc,
                    Hidden = old.Hidden,
                    ShownAnyway = old.ShownAnyway,
                    Favourite = old.Favourite,
                };
                if (merged == old) { same++; continue; }
                changed.Add(merged);
                updated++;
            }
        }
        var scannedStores = results.Where(r => r.StoreFound || r.NothingLeft).Select(r => r.Store).ToHashSet();
        int offline = 0;
        foreach (var old in existing)
        {
            if (seen.Contains(old.Id) || !old.Installed || !scannedStores.Contains(old.Store)) continue;
            if (Unreachable(old, results, folderReachable)) { offline++; continue; }
            changed.Add(old with { Installed = false });
            gone++;
        }
        return (changed, new LibraryMergeSummary(added, updated, gone, same, offline));
    }

    private static bool Unreachable(Game game, IReadOnlyList<ImportResult> results, Func<string, bool>? folderReachable)
    {
        if (results.Any(r => r.Store == game.Store && (r.Incomplete || r.UnreadIds.Contains(game.StoreId, StringComparer.OrdinalIgnoreCase)))) return true;
        string? dir = game.InstallDirectory;
        if (string.IsNullOrWhiteSpace(dir)) return false;
        foreach (var r in results)
        {
            if (r.Store != game.Store) continue;
            foreach (string root in r.UnreachableRoots)
                if (Under(dir, root)) return true;
        }
        if (folderReachable is null) return false;
        try { return !folderReachable(dir); }
        catch { return true; }
    }

    private static bool Under(string path, string root)
    {
        string p = path.Replace('/', '\\').TrimEnd('\\');
        string r = root.Replace('/', '\\').TrimEnd('\\');
        return p.Equals(r, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? Later(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;
}
