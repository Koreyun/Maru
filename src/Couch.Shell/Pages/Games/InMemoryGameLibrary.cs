using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// Whichever library is in use now, for what keeps one for as long as the shell runs (the games'
/// runner): a library.db that could not be opened at the start and opened on Try again still
/// gets every play session, instead of the stand-in in memory it was replaced by.
/// </summary>
public sealed class CurrentGameLibrary(Func<IGameLibrary> now) : IGameLibrary
{
    public IReadOnlyList<Game> All() => now().All();
    public Game? Find(string id) => now().Find(id);
    public void Save(Game game) => now().Save(game);
    public LibraryMergeSummary Merge(IReadOnlyList<ImportResult> results, DateTime nowUtc) => now().Merge(results, nowUtc);
    public void RecordPlay(string id, DateTime startedUtc, TimeSpan duration) => now().RecordPlay(id, startedUtc, duration);
    public IReadOnlyList<PlaySession> Sessions(string id, int max = 50) => now().Sessions(id, max);
    public void SetHidden(string id, bool hidden) => now().SetHidden(id, hidden);
    public void SetFavourite(string id, bool favourite) => now().SetFavourite(id, favourite);
}

/// <summary>
/// A library that lives only in memory: for the page screenshots (a read-only scan of this PC
/// that must not write anything) and for tests. Same merge rules as the SQLite library, and the
/// same edits (kept apart from the games and put over them when read).
/// </summary>
public sealed class InMemoryGameLibrary : IGameLibrary, IGameCollections, IGameEdits, IPlayHistory
{
    private readonly List<GameCollection> _collections = [];
    private long _nextCollection = 1;
    private readonly Dictionary<string, Game> _games = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GameOverride> _edits = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PlaySession> _plays = [];
    private readonly object _lock = new();

    public InMemoryGameLibrary(IEnumerable<Game>? games = null)
    {
        foreach (var g in games ?? []) _games[g.Id] = g;
    }

    public IReadOnlyList<Game> All()
    {
        lock (_lock) return [.. _games.Values.Select(Edited).OrderBy(g => g.Name, GameQueries.NameOrder)];
    }

    public Game? Find(string id)
    {
        lock (_lock) return _games.GetValueOrDefault(id) is { } g ? Edited(g) : null;
    }

    public void Save(Game game)
    {
        lock (_lock)
        {
            if (_edits.TryGetValue(game.Id, out var e) && _games.TryGetValue(game.Id, out var raw)) game = e.Unapply(game, raw);
            _games[game.Id] = game with { Edits = null };
        }
    }

    private Game Edited(Game raw) => _edits.TryGetValue(raw.Id, out var e) ? e.ApplyTo(raw) : raw;

    public Game? FindAutomatic(string gameId)
    {
        lock (_lock) return _games.GetValueOrDefault(gameId);
    }

    public GameOverride? EditsOf(string gameId)
    {
        lock (_lock) return _edits.GetValueOrDefault(gameId);
    }

    public void SaveEdits(string gameId, GameOverride edits, DateTime nowUtc)
    {
        var o = edits.Normalized();
        lock (_lock)
        {
            if (o.IsEmpty) _edits.Remove(gameId);
            else _edits[gameId] = o;
        }
    }

    public void ResetEdits(string gameId)
    {
        lock (_lock) _edits.Remove(gameId);
    }

    public bool RemoveManual(string gameId)
    {
        lock (_lock)
        {
            if (!_games.TryGetValue(gameId, out var g) || g.Store != GameStore.Manual) return false;
            _games.Remove(gameId);
            _edits.Remove(gameId);
            for (int i = 0; i < _collections.Count; i++)
                _collections[i] = _collections[i] with { GameIds = [.. _collections[i].GameIds.Where(x => !string.Equals(x, gameId, StringComparison.OrdinalIgnoreCase))] };
            return true;
        }
    }

    public LibraryMergeSummary Merge(IReadOnlyList<ImportResult> results, DateTime nowUtc)
    {
        lock (_lock)
        {
            var (changed, summary) = LibraryMerge.Apply([.. _games.Values], results, nowUtc);
            foreach (var g in changed) _games[g.Id] = g;
            return summary;
        }
    }

    public void RecordPlay(string id, DateTime startedUtc, TimeSpan duration)
    {
        lock (_lock)
        {
            _plays.Add(new PlaySession(id, startedUtc, duration));
            // As the SQLite library: last played is when the session started, if that is later.
            if (_games.TryGetValue(id, out var g))
                _games[id] = g with { PlayTime = g.PlayTime + duration, LastPlayedUtc = g.LastPlayedUtc is { } l && l > startedUtc ? l : startedUtc };
        }
    }

    public IReadOnlyList<PlaySession> Sessions(string id, int max = 50)
    {
        lock (_lock) return [.. _plays.Where(p => string.Equals(p.GameId, id, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.StartedUtc).Take(max)];
    }

    public IReadOnlyList<PlaySession> AllSessions()
    {
        lock (_lock) return [.. _plays.OrderBy(p => p.StartedUtc)];
    }

    public void SetHidden(string id, bool hidden) => Update(id, g => g with { Hidden = hidden, ShownAnyway = !hidden && g.IsSoftware });

    public void SetFavourite(string id, bool favourite) => Update(id, g => g with { Favourite = favourite });

    private void Update(string id, Func<Game, Game> change)
    {
        lock (_lock)
        {
            if (_games.TryGetValue(id, out var g)) _games[id] = change(g);
        }
    }

    public IReadOnlyList<GameCollection> Collections()
    {
        lock (_lock) return [.. _collections];
    }

    public GameCollection CreateCollection(string name, DateTime nowUtc)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("a collection needs a name", nameof(name));
        lock (_lock)
        {
            var c = new GameCollection(_nextCollection++, name, [], nowUtc);
            _collections.Add(c);
            return c;
        }
    }

    public void AddToCollection(long collectionId, string gameId, DateTime nowUtc) =>
        ChangeCollection(collectionId, c => c.Contains(gameId) ? c : c with { GameIds = [.. c.GameIds, gameId] });

    public void RemoveFromCollection(long collectionId, string gameId) =>
        ChangeCollection(collectionId, c => c with { GameIds = [.. c.GameIds.Where(g => !string.Equals(g, gameId, StringComparison.OrdinalIgnoreCase))] });

    public void DeleteCollection(long collectionId)
    {
        lock (_lock) _collections.RemoveAll(c => c.Id == collectionId);
    }

    private void ChangeCollection(long id, Func<GameCollection, GameCollection> change)
    {
        lock (_lock)
        {
            int i = _collections.FindIndex(c => c.Id == id);
            if (i >= 0) _collections[i] = change(_collections[i]);
        }
    }
}
