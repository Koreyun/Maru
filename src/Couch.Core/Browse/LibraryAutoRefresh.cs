using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Browse;

/// <summary>The two libraries that keep themselves up to date.</summary>
public enum LibraryPart
{
    Games,
    Films,
}

/// <summary>
/// Keeps the games and the films and shows up to date by themselves: one <see cref="RefreshRule"/>
/// per library, fed by the shell (started, came to the front,
/// play ended) and by <see cref="IFolderChanges"/> (Steam's library files and the GameFolders for
/// games, the MediaFolders for films), and a runner per library that does the look and finishes
/// when it is done. Everything runs on the thread <c>post</c> leads to (the interface thread in
/// the shell); the watcher's reports are posted there. The shell keeps one timer and sets it to
/// <see cref="WakeAt"/> whenever <see cref="WakeChanged"/> says, so nothing polls while idle.
/// Every decision is logged with its reason.
/// </summary>
public sealed class LibraryAutoRefresh : IDisposable
{
    public static string TagOf(LibraryPart part) => part == LibraryPart.Games ? "games" : "films";

    private readonly Dictionary<LibraryPart, RefreshRule> _rules = [];
    private readonly Dictionary<LibraryPart, Func<RefreshReason, Task>> _runners = [];
    private readonly Dictionary<LibraryPart, IReadOnlyList<FolderWatch>> _folders = [];
    private readonly Func<TimeSpan> _now;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly IFolderChanges? _watcher;
    private bool _disposed;

    /// <param name="now">A monotonic clock (Stopwatch in the shell, a fake in tests).</param>
    /// <param name="post">Runs an action on the owning thread.</param>
    /// <param name="watcher">Null when folders are not watched (WatchLibraryFolders off).</param>
    public LibraryAutoRefresh(RefreshTimings timings, Func<TimeSpan> now, Action<Action> post, ILogger log, IFolderChanges? watcher = null)
    {
        Timings = timings;
        _now = now;
        _post = post;
        _log = log;
        _watcher = timings.WatchFolders ? watcher : null;
        foreach (var part in Enum.GetValues<LibraryPart>()) _rules[part] = new RefreshRule(timings);
        if (_watcher is not null) _watcher.Changed += OnFolderChange;
        _log.Line("library: keeping itself up to date: " + timings);
    }

    public RefreshTimings Timings { get; }

    /// <summary>Something plays now (a game or a film): due looks wait.</summary>
    public Func<bool> Playing { get; init; } = () => false;

    /// <summary>When the owning timer should next call <see cref="Check"/>, or null for never (until
    /// something happens).</summary>
    public TimeSpan? WakeAt { get; private set; }

    /// <summary>Raised when <see cref="WakeAt"/> changed.</summary>
    public event Action? WakeChanged;

    /// <summary>Raised after a look ended, with its library and reason.</summary>
    public event Action<LibraryPart, RefreshReason>? Looked;

    /// <summary>What does the look for <paramref name="part"/>; its task ends when the look has
    /// ended.</summary>
    public void SetRunner(LibraryPart part, Func<RefreshReason, Task> run) => _runners[part] = run;

    /// <summary>Watches these folders for <paramref name="part"/> (replacing its earlier list).</summary>
    public void Watch(LibraryPart part, IReadOnlyList<FolderWatch> folders)
    {
        if (_watcher is null || _disposed) return;
        if (_folders.TryGetValue(part, out var before) && before.Count == folders.Count && before.Zip(folders).All(p => p.First.Same(p.Second))) return;
        _folders[part] = folders;
        _log.Line($"library: {TagOf(part)}: watching {folders.Count} folder(s){(folders.Count == 0 ? "" : ": " + string.Join("; ", folders))}");
        _watcher.Watch([.. _folders.Values.SelectMany(f => f)]);
    }

    /// <summary>
    /// Looks at <paramref name="part"/> at least this often (null: no such timer): the network
    /// shares among the media folders, which are not watched (setting WatchSharesByTimer). Logged.
    /// </summary>
    public void PollEvery(LibraryPart part, TimeSpan? every)
    {
        if (_disposed || _rules[part].PollEvery == every) return;
        _rules[part].PollEvery = every;
        _log.Line(every is { } e
            ? $"library: {TagOf(part)}: network shares are looked at every {e.TotalMinutes:0} min (they are not watched)"
            : $"library: {TagOf(part)}: no network shares on a timer");
        Check();
    }

    /// <summary>The shell started: look through both libraries (after the saved ones are on
    /// screen).</summary>
    public void Started()
    {
        var now = _now();
        foreach (var (part, rule) in _rules)
            if (rule.Started(now)) _log.Line($"library: {TagOf(part)}: look on start");
        Check();
    }

    /// <summary>The shell came to the front (<paramref name="why"/> is logged): look again unless a
    /// look was recent.</summary>
    public void CameForward(string why)
    {
        var now = _now();
        foreach (var (part, rule) in _rules)
        {
            bool asked = rule.CameForward(now);
            if (Timings.Automatic) _log.Debug("{Line:l}", $"library: {TagOf(part)}: {why}: {(asked ? "look again" : "looked recently or looking now; not again")}");
        }
        Check();
    }

    /// <summary>A watched folder changed (also called by tests directly).</summary>
    public void FolderChanged(LibraryPart part, string what)
    {
        if (_disposed || !Timings.WatchFolders) return;
        bool first = !_rules[part].ChangesWaiting;
        _rules[part].FolderChanged(_now());
        if (first) _log.Line($"library: {TagOf(part)}: {what}; looking once it has been quiet for {Timings.Debounce.TotalSeconds:0} s");
        Check();
    }

    private void OnFolderChange(FolderChange change)
    {
        var part = change.Tag == TagOf(LibraryPart.Films) ? LibraryPart.Films : LibraryPart.Games;
        string what = change.Kind switch
        {
            FolderChangeKind.Overflow => $"too many changes in {change.Folder} to list",
            FolderChangeKind.Lost => $"{change.Folder} is not connected any more",
            FolderChangeKind.Reconnected => $"{change.Folder} is connected again",
            _ => $"{change.Count} change(s) in {change.Folder}{(change.Example is { } e ? " (" + e + ")" : "")}",
        };
        _post(() =>
        {
            // A folder going away changes nothing a look could fix until it is back.
            if (change.Kind == FolderChangeKind.Lost) { _log.Line($"library: {TagOf(part)}: {what}"); return; }
            FolderChanged(part, what);
        });
    }

    /// <summary>Starts every look that is due now, then works out the next wake. Cheap: call it
    /// whenever something may have changed.</summary>
    public void Check()
    {
        if (_disposed) return;
        var now = _now();
        bool playing = Playing();
        foreach (var (part, rule) in _rules)
        {
            if (!_runners.TryGetValue(part, out var run)) continue;
            if (rule.Due(now, playing: false) is { } held && playing && !rule.Running)
            {
                _log.Debug("{Line:l}", $"library: {TagOf(part)}: a look ({held}) waits while something plays");
                continue;
            }
            if (rule.Take(now, playing) is not { } reason) continue;
            _log.Line($"library: {TagOf(part)}: looking ({Describe(reason)})");
            Task task;
            try { task = run(reason); }
            catch (Exception ex) { task = Task.FromException(ex); }
            task.ContinueWith(t => _post(() =>
            {
                if (t.IsFaulted) _log.Warn($"library: {TagOf(part)}: the look failed: {t.Exception?.GetBaseException().Message}");
                rule.Finished(_now());
                Looked?.Invoke(part, reason);
                Check();
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        Reschedule(now, playing);
    }

    private void Reschedule(TimeSpan now, bool playing)
    {
        TimeSpan? next = null;
        foreach (var (part, rule) in _rules)
        {
            if (!_runners.ContainsKey(part)) continue;
            if (rule.NextCheck(now, playing) is { } at && (next is null || at < next)) next = at;
        }
        if (next == WakeAt) return;
        WakeAt = next;
        WakeChanged?.Invoke();
    }

    private static string Describe(RefreshReason reason) => reason switch
    {
        RefreshReason.Start => "the shell started",
        RefreshReason.Front => "came to the front",
        RefreshReason.Folders => "folders changed",
        RefreshReason.Shares => "the network shares' timer",
        _ => "nothing looked for a while",
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_watcher is not null)
        {
            _watcher.Changed -= OnFolderChange;
            _watcher.Dispose();
        }
        WakeAt = null;
    }
}
