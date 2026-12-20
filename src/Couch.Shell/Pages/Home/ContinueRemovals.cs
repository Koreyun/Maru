using System;
using System.Collections.Generic;
using Couch.Core.Browse;
using Couch.Core.Logging;
using Couch.Library.Data;
using Serilog;

namespace Couch.Shell.Pages.Home;

/// <summary>
/// "Remove from Continue" as Home sees it: a snapshot of the removals (Core ContinueRule keeps
/// each until the item is played again), read once and again after each change. Writes go to
/// <see cref="IContinueDismissals"/>: library.db's continue_dismissed side table in the shell,
/// memory in tests and screenshots. Never stops Home: a store that fails is logged and the row
/// shows everything. No Avalonia: tested without a window.
/// </summary>
public sealed class ContinueRemovals
{
    private IContinueDismissals _store;
    private readonly ILogger _log;

    public ContinueRemovals(IContinueDismissals store, ILogger? log = null)
    {
        _store = store;
        _log = log ?? Serilog.Core.Logger.None;
        All = Read();
    }

    /// <summary>Removals kept in memory (screenshots, tests, a library that could not be opened).</summary>
    public static ContinueRemovals InMemory() => new(new InMemoryContinueDismissals());

    /// <summary>The removals beside the saved library (library.db), else in memory, logged.</summary>
    /// <param name="wrap">Puts the store behind another (the profile in use's own removals, ProfilesShell.Dismissals); null: as it is.</param>
    public static ContinueRemovals For(Couch.Library.Data.IGameLibrary library, ILogger log, Func<IContinueDismissals, IContinueDismissals>? wrap = null)
    {
        wrap ??= s => s;
        if (library is SqliteGameLibrary sqlite)
        {
            try { return new ContinueRemovals(wrap(new SqliteContinueDismissals(sqlite.DatabasePath, log)), log); }
            catch (Exception ex) { log.Warn($"home: Continue removals could not be opened ({ex.Message}); kept in memory this time"); }
        }
        return new ContinueRemovals(wrap(new InMemoryContinueDismissals()), log);
    }

    /// <summary>Every removal: the item's key and when (UTC).</summary>
    public IReadOnlyDictionary<string, DateTime> All { get; private set; }

    /// <summary>Reads the removals again (another profile is in use now).</summary>
    public void Reload() => All = Read();

    /// <summary>The saved library opened after all (GameLibraryState.Reopened): its removals from now on.</summary>
    public void Use(Couch.Library.Data.IGameLibrary library, Func<IContinueDismissals, IContinueDismissals>? wrap = null)
    {
        _store = For(library, _log, wrap)._store;
        All = Read();
    }

    /// <summary>Raised after a removal, once <see cref="All"/> was read again.</summary>
    public event Action? Changed;

    /// <summary>How far past an item's last activity its removal reaches (see <see cref="Remove"/>).</summary>
    public static readonly TimeSpan ImportMargin = TimeSpan.FromHours(6);

    /// <summary>Puts an item aside until it is played again.</summary>
    public void Remove(ContinueCandidate item, DateTime nowUtc)
    {
        // Never before its own last activity, and never more than six hours past it: a store's own
        // "last played" a little after Maru's (imported later) does not bring it back, while a clock
        // that was ahead when it was removed (then put right) does not hide it after it is played.
        var at = nowUtc > item.ActivityUtc ? nowUtc : item.ActivityUtc;
        if (at > item.ActivityUtc + ImportMargin) at = item.ActivityUtc + ImportMargin;
        try { _store.Dismiss(item.Key, at); }
        catch (Exception ex) { _log.Warn($"home: {item.Key} could not be removed from Continue: {ex.Message}"); return; }
        _log.Line($"home: {item.Key} removed from Continue (last played {item.ActivityUtc:u}); it comes back when played again");
        All = Read();
        Changed?.Invoke();
    }

    /// <summary>Forgets removals whose item was played since (they hide nothing any more).</summary>
    public void ForgetSpent(Func<string, DateTime?> activity)
    {
        var spent = ContinueRule.Spent(All, activity);
        if (spent.Count == 0) return;
        try { _store.Forget(spent); }
        catch (Exception ex) { _log.Warn($"home: spent Continue removals could not be forgotten: {ex.Message}"); return; }
        All = Read();
    }

    private IReadOnlyDictionary<string, DateTime> Read()
    {
        try { return _store.All(); }
        catch (Exception ex)
        {
            _log.Warn($"home: Continue removals could not be read: {ex.Message}");
            return new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
