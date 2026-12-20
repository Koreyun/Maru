using System;
using System.Collections.Generic;
using Couch.Core.Logging;
using Couch.Library.Data;
using Couch.Library.Games;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The person's completion status and rating for every game, as the games screens see them: a
/// snapshot read once and again after each change. Writes go to <see cref="IGameMarks"/>
/// (library.db's game_marks side table in the shell, memory in tests and screenshots). A change
/// asks the library to read itself again (<see cref="GameLibraryState.Reload"/>), so every page
/// that rebuilds on the library rebuilds on a mark too. No Avalonia: tested without a window.
/// </summary>
public sealed class GameMarksState
{
    private IGameMarks _store;
    private readonly ILogger _log;

    public GameMarksState(IGameMarks store, ILogger? log = null)
    {
        _store = store;
        _log = log ?? Serilog.Core.Logger.None;
        All = Read();
    }

    /// <summary>Marks kept in memory (screenshots, tests, a library that could not be opened).</summary>
    public static GameMarksState InMemory(IReadOnlyDictionary<string, GameMark>? start = null) => new(new InMemoryGameMarks(start));

    /// <summary>
    /// The marks beside the saved library: library.db's side table for the SQLite library, memory
    /// for anything else, and memory (logged) when the table cannot be opened, so marks never stop
    /// the games screens.
    /// </summary>
    public static GameMarksState For(IGameLibrary library, ILogger log)
    {
        if (library is SqliteGameLibrary sqlite)
        {
            try { return new GameMarksState(new SqliteGameMarks(sqlite.DatabasePath, log), log); }
            catch (Exception ex) { log.Warn($"library: completion and rating could not be opened ({ex.Message}); kept in memory this time"); }
        }
        return new GameMarksState(new InMemoryGameMarks(), log);
    }

    /// <summary>The saved library opened after all (GameLibraryState.Reopened): its marks from now on, with the ones made meanwhile put in it.</summary>
    public void Use(IGameMarks store)
    {
        var meanwhile = All;
        _store = store;
        foreach (var (id, mark) in meanwhile)
        {
            try
            {
                if (mark.Completion is { } c) store.SetCompletion(id, c);
                if (mark.Rating is { } r) store.SetRating(id, r);
            }
            catch (Exception ex) { _log.Warn($"games: {id}'s mark could not be saved: {ex.Message}"); }
        }
        All = Read();
        Changed?.Invoke();
    }

    /// <summary>The marks beside this library (<see cref="For"/>'s rule).</summary>
    public void Use(IGameLibrary library)
    {
        if (library is not SqliteGameLibrary sqlite) return;
        try { Use(new SqliteGameMarks(sqlite.DatabasePath, _log)); }
        catch (Exception ex) { _log.Warn($"library: completion and rating could not be opened ({ex.Message}); kept in memory this time"); }
    }

    /// <summary>Every game with a mark, by id (case-insensitive).</summary>
    public IReadOnlyDictionary<string, GameMark> All { get; private set; }

    public GameMark Of(string gameId) => GameMarks.Of(All, gameId);

    /// <summary>Raised after a mark changed and <see cref="All"/> was read again.</summary>
    public event Action? Changed;

    public void SetCompletion(string gameId, CompletionStatus? status) =>
        Change(gameId, $"completion {status?.ToString() ?? "none"}", () => _store.SetCompletion(gameId, status));

    public void SetRating(string gameId, int? stars) =>
        Change(gameId, $"rating {GameMarks.ClampRating(stars)?.ToString() ?? "none"}", () => _store.SetRating(gameId, stars));

    private void Change(string gameId, string what, Action write)
    {
        try { write(); }
        catch (Exception ex) { _log.Warn($"games: {gameId} {what} could not be saved: {ex.Message}"); return; }
        _log.Line($"games: {gameId} {what}");
        All = Read();
        Changed?.Invoke();
    }

    private IReadOnlyDictionary<string, GameMark> Read()
    {
        try { return _store.Marks(); }
        catch (Exception ex)
        {
            _log.Warn($"games: completion and rating could not be read: {ex.Message}");
            return new Dictionary<string, GameMark>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
