using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Core.Support;
using Couch.Library;
using Couch.Library.Data;
using Couch.Library.Games;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>
/// The library as the games screens see it: a snapshot of every game, reloaded after anything
/// changes it, with a version number so a page knows when to rebuild. Reads and writes go to
/// <see cref="IGameLibrary"/> (normally %LOCALAPPDATA%\Maru\library.db). A refresh runs the
/// store scan (read only: store files in, Couch's own database out) off the interface thread.
/// No Avalonia, so it is tested with an in-memory library and a fake scan.
/// </summary>
public sealed class GameLibraryState
{
    private IGameLibrary _library;
    private bool _quiet; // the running refresh is a background one (RefreshInBackgroundAsync)
    private readonly Func<CancellationToken, LibraryScanResult>? _scan;
    private readonly Func<IGameLibrary>? _reopen;
    private bool _standIn; // the saved library could not be opened: games are kept in memory meanwhile
    private readonly Func<DateTime> _utcNow;
    private readonly ILogger _log;
    private Task<LibraryMergeSummary?>? _refreshing;

    /// <param name="scan">Reads the stores (LibraryScan.RunOnThisPc in the shell); null = refresh is not available.</param>
    /// <param name="reopen">Opens the saved library again (Try again after it could not be opened); null = only read it again.</param>
    public GameLibraryState(IGameLibrary library, Func<CancellationToken, LibraryScanResult>? scan, Func<DateTime> utcNow, ILogger log, Func<IGameLibrary>? reopen = null)
    {
        _library = library;
        _scan = scan;
        _reopen = reopen;
        _utcNow = utcNow;
        _log = log;
    }

    public IReadOnlyList<Game> Games { get; private set; } = [];

    /// <summary>The person's collections (none when the library keeps none: <see cref="CanCollect"/>).</summary>
    public IReadOnlyList<GameCollection> Collections { get; private set; } = [];

    /// <summary>The library can keep collections (SQLite and in-memory both can).</summary>
    public bool CanCollect => _library is IGameCollections;

    /// <summary>Goes up every time <see cref="Games"/> or <see cref="IsRefreshing"/> changes.</summary>
    public int Version { get; private set; }

    /// <summary>A refresh the screens show is running (a background one is not shown: <see cref="RefreshInBackgroundAsync"/>).</summary>
    public bool IsRefreshing => _refreshing is not null && !_quiet;

    public bool CanRefresh => _scan is not null;

    /// <summary>What the last refresh did, for a toast ("2 added, 1 updated…"), or its error.</summary>
    public string? LastRefresh { get; private set; }

    public DateTime UtcNow => _utcNow();

    /// <summary>Raised on the thread that made the change (the interface thread in the shell).</summary>
    public event Action? Changed;

    /// <summary>
    /// What is wrong with the library now, in the error screens' words (CouchErrors), or null:
    /// the last scan failed (<see cref="CouchErrorKind.LibraryScanFailed"/>) or the saved library
    /// could not be read (<see cref="CouchErrorKind.LibraryUnreadable"/>). A scan or read that
    /// works again clears its own problem.
    /// </summary>
    public CouchError? Problem { get; private set; }

    /// <summary>The saved library opened after all (Try again): whatever wrote to the stand-in in memory writes to this one from now on.</summary>
    public event Action<IGameLibrary>? Reopened;

    /// <summary>Raised (after logging) each time a problem is raised, before <see cref="Changed"/>.</summary>
    public event Action<CouchError>? ProblemRaised;

    private void Raise(CouchErrorKind kind, string detail)
    {
        Problem = CouchErrors.Describe(kind, detail);
        _log.Warn($"library: {kind}: {detail}");
        ProblemRaised?.Invoke(Problem);
    }

    private void Clear(CouchErrorKind kind)
    {
        if (Problem?.Kind != kind) return;
        _log.Line($"library: {kind} cleared");
        Problem = null;
    }

    /// <summary>The saved library could not be opened at all (the shell then keeps games in memory).</summary>
    public void ReportUnreadable(string detail)
    {
        _standIn = true;
        Raise(CouchErrorKind.LibraryUnreadable, detail);
        Version++;
        Changed?.Invoke();
    }

    /// <summary>
    /// Try again on the problem's notice: opens the saved library again when it could not be
    /// read (and keeps the games read so far if it still cannot), then scans the stores.
    /// </summary>
    public Task<LibraryMergeSummary?> TryAgainAsync()
    {
        _log.Line($"library: try again after {Problem?.Kind.ToString() ?? "no problem"}");
        if (Problem?.Kind == CouchErrorKind.LibraryUnreadable && _reopen is not null)
        {
            try
            {
                var opened = _reopen();
                var kept = Games;
                _library = opened;
                _standIn = false;
                Clear(CouchErrorKind.LibraryUnreadable);
                Reopened?.Invoke(opened);
                _log.Line($"library: opened again ({kept.Count} games read meanwhile are merged by the next scan)");
            }
            catch (Exception ex) { Raise(CouchErrorKind.LibraryUnreadable, ex.Message); }
        }
        Reload();
        return RefreshAsync();
    }

    public Game? Find(string id) => Games.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The profile in use: a Kids profile
    /// sees only the games its limits allow, and every profile but Everyone has its own favourites
    /// and last-played times, so every games screen, Search, Continue and the smart rows agree.
    /// Null: Everyone, as before profiles.
    /// </summary>
    public Func<Couch.Core.Profiles.ProfileScope>? Profile { get; set; }

    /// <summary>Saves a favourite for a profile other than Everyone (ProfilesShell.SetFavourite).</summary>
    public Action<string, bool>? ProfileFavourite { get; set; }

    /// <summary>The library as the profile in use sees it: filtered by its ratings, with its own favourites and last-played times.</summary>
    public IReadOnlyList<Game> View(IReadOnlyList<Game> all)
    {
        if (Profile?.Invoke() is not { IsEveryone: false } scope) return all;
        var list = new List<Game>(all.Count);
        foreach (var g in all)
        {
            if (!scope.AllowsGame(g.Info.AgeRating)) continue;
            list.Add(g with
            {
                Favourite = scope.IsFavourite(g.Id, g.Favourite),
                LastPlayedUtc = scope.LastPlayed(Couch.Core.Profiles.TitleKeys.Game(g.Id), g.LastPlayedUtc),
            });
        }
        return list;
    }

    /// <summary>Every play session the library holds, oldest first (the play stats); none for a library without them.</summary>
    public IReadOnlyList<PlaySession> AllSessions() => _library is IPlayHistory history ? history.AllSessions() : [];

    public void Reload()
    {
        try
        {
            Games = View(_library.All());
            if (!_standIn) Clear(CouchErrorKind.LibraryUnreadable);
        }
        catch (Exception ex) { Raise(CouchErrorKind.LibraryUnreadable, ex.Message); }
        try { Collections = _library is IGameCollections c ? c.Collections() : []; }
        catch (Exception ex) { _log.Warn($"library: could not read the collections: {ex.Message}"); }
        Version++;
        Changed?.Invoke();
    }

    /// <summary>Reads the saved library; when it is empty (first run), scans the stores and saves what they have.</summary>
    public async Task LoadAsync()
    {
        Reload();
        if (Games.Count == 0 && _scan is not null)
        {
            _log.Line("library: the saved library is empty; scanning the stores");
            await RefreshAsync().ConfigureAwait(true);
        }
        else _log.Line($"library: {Games.Count} games loaded");
    }

    /// <summary>Scans the stores and merges the result into the library. A second call while one runs joins it.</summary>
    public Task<LibraryMergeSummary?> RefreshAsync(CancellationToken cancel = default) => Refresh(quiet: false, cancel);

    /// <summary>
    /// The same scan, for the library keeping itself up to date (LibraryAutoRefresh): nothing on
    /// screen changes while it runs (no "Refreshing…", no rebuild), the saved library is read
    /// again off the interface thread, and <see cref="Changed"/> is raised only when a game or a
    /// collection actually differs, so a look at an unchanged library builds no tile. When games
    /// were added or went, <see cref="UpdatedInBackground"/> says so (the quiet toast). A Refresh
    /// library pressed meanwhile joins it and shows as usual.
    /// </summary>
    public Task<LibraryMergeSummary?> RefreshInBackgroundAsync(CancellationToken cancel = default) => Refresh(quiet: true, cancel);

    /// <summary>A background refresh added games or found some gone (on the interface thread).</summary>
    public event Action<LibraryMergeSummary>? UpdatedInBackground;

    /// <summary>The quiet toast's words for a background refresh, or null when nothing was added or went ("updated" alone is not news).</summary>
    public static string? QuietToast(LibraryMergeSummary? s)
    {
        if (s is null || (s.Added == 0 && s.NoLongerInstalled == 0)) return null;
        var parts = new List<string>();
        if (s.Added > 0) parts.Add($"{s.Added} added");
        if (s.NoLongerInstalled > 0) parts.Add($"{s.NoLongerInstalled} removed");
        return "Library updated: " + string.Join(", ", parts);
    }

    private Task<LibraryMergeSummary?> Refresh(bool quiet, CancellationToken cancel)
    {
        if (_scan is null) return Task.FromResult<LibraryMergeSummary?>(null);
        if (_refreshing is { } running)
        {
            if (!quiet && _quiet)
            {
                // Refresh library pressed during a background look: from now on it shows as a refresh.
                _quiet = false;
                _log.Line("library: Refresh library joins the background look");
                Version++;
                Changed?.Invoke();
            }
            return running;
        }
        var done = new TaskCompletionSource<LibraryMergeSummary?>();
        _refreshing = done.Task;
        _quiet = quiet;
        _ = RunRefresh(_scan, done, cancel);
        return done.Task;
    }

    private async Task RunRefresh(Func<CancellationToken, LibraryScanResult> scan, TaskCompletionSource<LibraryMergeSummary?> done, CancellationToken cancel)
    {
        if (!_quiet)
        {
            Version++;
            Changed?.Invoke();
        }
        LibraryMergeSummary? summary = null;
        var problemBefore = Problem;
        IReadOnlyList<Game>? readAfter = null;
        IReadOnlyList<GameCollection>? collectionsAfter = null;
        try
        {
            var library = _library;
            (summary, readAfter, collectionsAfter) = await Task.Run(() =>
            {
                var s = library.Merge(scan(cancel).Stores, _utcNow());
                // Read back here, off the interface thread (a big library takes a while to read).
                IReadOnlyList<Game>? games = null;
                IReadOnlyList<GameCollection>? collections = null;
                try
                {
                    games = library.All();
                    collections = library is IGameCollections c ? c.Collections() : [];
                }
                catch (Exception) { /* read again on the interface thread, where a failure is reported */ }
                return (s, games, collections);
            }, cancel).ConfigureAwait(true);
            LastRefresh = summary.ToString();
            _log.Line($"library: refreshed{(_quiet ? " in the background" : "")}: " + summary);
            Clear(CouchErrorKind.LibraryScanFailed);
        }
        catch (Exception ex)
        {
            LastRefresh = "The library could not be refreshed.";
            _log.Warn($"library: refresh failed: {ex.GetType().Name}: {ex.Message}");
            Raise(CouchErrorKind.LibraryScanFailed, ex.Message);
        }
        finally
        {
            bool quiet = _quiet;
            _refreshing = null;
            _quiet = false;
            if (!quiet) Reload();
            else if (readAfter is not null && collectionsAfter is not null && !_standIn) TakeIfChanged(readAfter, collectionsAfter, problemBefore);
            else if (!ReferenceEquals(problemBefore, Problem) || readAfter is null) Reload();
            // The toast before the task ends, so whoever awaits it finds the toast already said.
            if (quiet && QuietToast(summary) is not null) UpdatedInBackground?.Invoke(summary!);
            done.SetResult(summary);
        }
    }

    /// <summary>Takes a background read of the library, and tells the pages only when something differs.</summary>
    private void TakeIfChanged(IReadOnlyList<Game> games, IReadOnlyList<GameCollection> collections, CouchError? problemBefore)
    {
        games = View(games);
        bool same = games.SequenceEqual(Games) && SameCollections(collections, Collections) && ReferenceEquals(problemBefore, Problem);
        if (same)
        {
            _log.Debug("{Line:l}", $"library: nothing changed ({games.Count} games); the screens are left as they are");
            return;
        }
        Games = games;
        Collections = collections;
        Version++;
        Changed?.Invoke();
    }

    private static bool SameCollections(IReadOnlyList<GameCollection> a, IReadOnlyList<GameCollection> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Id == p.Second.Id && p.First.Name == p.Second.Name
            && p.First.CreatedUtc == p.Second.CreatedUtc && p.First.GameIds.SequenceEqual(p.Second.GameIds, StringComparer.OrdinalIgnoreCase));

    public void SetFavourite(string id, bool favourite)
    {
        if (Profile?.Invoke() is { IsEveryone: false } scope && ProfileFavourite is { } own)
        {
            Change($"favourite={favourite} for {scope.Profile.Name}", id, () => own(id, favourite));
            return;
        }
        Change($"favourite={favourite}", id, () => _library.SetFavourite(id, favourite));
    }

    public void SetHidden(string id, bool hidden) => Change($"hidden={hidden}", id, () => _library.SetHidden(id, hidden));

    private void Change(string what, string id, Action action)
    {
        try
        {
            action();
            _log.Line($"library: {id} {what}");
        }
        catch (Exception ex) { _log.Warn($"library: could not set {what} on {id}: {ex.Message}"); }
        Reload();
    }

    /// <summary>Makes a collection and puts the game in it (X on a game: Add to collection, New collection). Null when it could not.</summary>
    public GameCollection? CreateCollection(string name, string? firstGameId = null)
    {
        if (_library is not IGameCollections c || string.IsNullOrWhiteSpace(name)) return null;
        GameCollection? made = null;
        try
        {
            made = c.CreateCollection(name, _utcNow());
            if (firstGameId is not null) c.AddToCollection(made.Id, firstGameId, _utcNow());
            _log.Line($"library: collection '{made.Name}' made{(firstGameId is null ? "" : " with " + firstGameId)}");
        }
        catch (Exception ex) { _log.Warn($"library: could not make the collection '{name}': {ex.Message}"); }
        Reload();
        return made;
    }

    public void AddToCollection(long collectionId, string gameId) =>
        Collect($"added to collection {collectionId}", gameId, c => c.AddToCollection(collectionId, gameId, _utcNow()));

    public void RemoveFromCollection(long collectionId, string gameId) =>
        Collect($"removed from collection {collectionId}", gameId, c => c.RemoveFromCollection(collectionId, gameId));

    private void Collect(string what, string id, Action<IGameCollections> action)
    {
        if (_library is not IGameCollections c) return;
        try
        {
            action(c);
            _log.Line($"library: {id} {what}".Replace("  ", " ", StringComparison.Ordinal));
        }
        catch (Exception ex) { _log.Warn($"library: could not do '{what}' for {id}: {ex.Message}"); }
        Reload();
    }

    // ---- edits by hand (P4: Edit game, Add a game) ----

    /// <summary>The library keeps the person's edits (SQLite and in-memory both do).</summary>
    public bool CanEdit => _library is IGameEdits;

    /// <summary>The game without the person's edits (what Reset to automatic would show), or null.</summary>
    public Game? FindAutomatic(string id)
    {
        try { return (_library as IGameEdits)?.FindAutomatic(id) ?? Find(id); }
        catch (Exception ex) { _log.Warn($"library: could not read {id}: {ex.Message}"); return Find(id); }
    }

    /// <summary>The game's edits, or null (none, or a library that keeps none).</summary>
    public GameOverride? EditsOf(string id)
    {
        try { return (_library as IGameEdits)?.EditsOf(id); }
        catch (Exception ex) { _log.Warn($"library: could not read the edits of {id}: {ex.Message}"); return null; }
    }

    /// <summary>Saves the game's edits (they win over every scan and online look). False when they could not be saved.</summary>
    public bool SaveEdits(string id, GameOverride edits) => Edit($"edits saved ({edits.Normalized()})", id, e => e.SaveEdits(id, edits, _utcNow()));

    /// <summary>Reset to automatic: the stores and the online details decide again.</summary>
    public bool ResetEdits(string id) => Edit("reset to automatic", id, e => e.ResetEdits(id));

    /// <summary>Adds (or updates) a game the person added by hand (<see cref="ManualGames.Make"/>). False when it could not be saved.</summary>
    public bool AddManual(Game game)
    {
        if (game.Store != GameStore.Manual) return false;
        try
        {
            var before = _library.Find(game.Id);
            _library.Save(before is null ? game : game with
            {
                // Adding the same program again keeps what the person did with it.
                PlayTime = before.PlayTime, LastPlayedUtc = before.LastPlayedUtc, AddedUtc = before.AddedUtc,
                Hidden = before.Hidden, Favourite = before.Favourite, Artwork = game.Artwork.FillFrom(before.Artwork), Info = game.Info.FillFrom(before.Info),
            });
            _log.Line($"library: {game.Id} \"{game.Name}\" {(before is null ? "added" : "updated")} by hand: {game.Launch}");
            Reload();
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"library: could not add {game.Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Removes a game the person added; a store's game is refused (false).</summary>
    public bool RemoveManual(string id) => Edit("removed (added by hand)", id, e => { if (!e.RemoveManual(id)) throw new InvalidOperationException("only a game added by hand can be removed"); });

    private bool Edit(string what, string id, Action<IGameEdits> action)
    {
        if (_library is not IGameEdits e) return false;
        bool ok = true;
        try
        {
            action(e);
            _log.Line($"library: {id} {what}");
        }
        catch (Exception ex)
        {
            ok = false;
            _log.Warn($"library: {id}: could not do '{what}': {ex.Message}");
        }
        Reload();
        return ok;
    }
}
