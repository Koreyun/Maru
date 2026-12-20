using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Platform.Windows.IO;

/// <summary>
/// <see cref="IFolderChanges"/> on Windows' own change notifications (FileSystemWatcher). Arming
/// a watcher runs off the caller's thread, because asking a network share that is down can take
/// seconds. Changes close together are reported once per folder after <see cref="Settle"/> (a
/// copy of a thousand files is one report). Windows dropping changes (its buffer overflowed) is
/// reported as <see cref="FolderChangeKind.Overflow"/>, so the library is looked through whole. A
/// folder that is missing, offline or stops answering never throws: it is logged, listed in
/// <see cref="NotConnected"/>, tried again every <see cref="RetryInterval"/> while any is missing
/// (no timer runs otherwise), and armed again with a <see cref="FolderChangeKind.Reconnected"/>
/// report once it is back. Every arm, loss and return is logged.
/// </summary>
public sealed class FolderChangeWatcher : IFolderChanges
{
    private readonly object _gate = new();
    private readonly ILogger _log;
    private readonly Func<string, bool> _exists;
    private readonly Dictionary<string, Armed> _armed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FolderWatch> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Tag, string Folder), Pending> _pending = [];
    private readonly Timer _flush;
    private readonly Timer _retry;
    private IReadOnlyList<FolderWatch> _wanted = [];
    private int _generation;
    private bool _retrying;
    private bool _disposed;

    /// <param name="exists">Whether a folder is there (Directory.Exists; tests pass their own).</param>
    public FolderChangeWatcher(ILogger log, Func<string, bool>? exists = null)
    {
        _log = log;
        _exists = exists ?? Directory.Exists;
        _flush = new Timer(_ => Flush());
        _retry = new Timer(_ => Retry());
    }

    /// <summary>Changes are gathered this long, then reported once per folder.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often folders that could not be watched are tried again.</summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Windows' buffer for changes per watcher (64 KB is its largest for network paths).</summary>
    public int BufferBytes { get; init; } = 64 * 1024;

    public event Action<FolderChange>? Changed;

    public IReadOnlyList<string> NotConnected
    {
        get { lock (_gate) return [.. _missing.Values.Select(w => w.Path).Distinct(StringComparer.OrdinalIgnoreCase)]; }
    }

    /// <summary>The folders armed now, as "path|tag" (tests).</summary>
    public IReadOnlyList<string> Watching
    {
        get { lock (_gate) return [.. _armed.Keys]; }
    }

    public void Watch(IReadOnlyList<FolderWatch> folders)
    {
        int generation;
        lock (_gate)
        {
            if (_disposed) return;
            _wanted = folders;
            generation = ++_generation;
        }
        // Off the caller's thread: Directory.Exists on a share that is down blocks.
        _ = Task.Run(() => Apply(generation));
    }

    /// <summary>Arms what is wanted and not armed, drops what is armed and no longer wanted.</summary>
    private void Apply(int generation)
    {
        List<FolderWatch> wanted;
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            wanted = [.. _wanted];
            foreach (var key in _armed.Keys.ToList())
            {
                if (wanted.Any(w => Key(w) == key && w.Same(_armed[key].Watch))) continue;
                _armed[key].Dispose();
                _armed.Remove(key);
                _log.Line($"watch: stopped watching {key}");
            }
            foreach (var key in _missing.Keys.ToList())
                if (!wanted.Any(w => Key(w) == key)) _missing.Remove(key);
        }
        foreach (var w in wanted)
        {
            lock (_gate) if (_disposed || _armed.ContainsKey(Key(w))) continue;
            TryArm(w, reconnect: false);
        }
        UpdateRetry();
    }

    private static string Key(FolderWatch w) => w.Path.TrimEnd('\\', '/') + "|" + w.Tag;

    /// <summary>Arms one folder. Never throws: a folder that cannot be watched goes on the missing list.</summary>
    private bool TryArm(FolderWatch w, bool reconnect)
    {
        string why;
        try
        {
            if (_exists(w.Path))
            {
                var fsw = new FileSystemWatcher(w.Path)
                {
                    IncludeSubdirectories = w.Subfolders,
                    InternalBufferSize = BufferBytes,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | (w.Writes ? NotifyFilters.LastWrite | NotifyFilters.Size : 0),
                };
                foreach (var p in w.Patterns ?? []) fsw.Filters.Add(p);
                var armed = new Armed(w, fsw);
                fsw.Created += (_, e) => Note(w, FolderChangeKind.Changed, e.Name);
                fsw.Deleted += (_, e) => Note(w, FolderChangeKind.Changed, e.Name);
                fsw.Renamed += (_, e) => Note(w, FolderChangeKind.Changed, e.Name);
                fsw.Changed += (_, e) => Note(w, FolderChangeKind.Changed, e.Name);
                fsw.Error += (_, e) => OnError(armed, e.GetException());
                fsw.EnableRaisingEvents = true;
                lock (_gate)
                {
                    if (_disposed || !_wanted.Any(x => Key(x) == Key(w)) || _armed.ContainsKey(Key(w))) { fsw.Dispose(); return false; }
                    _armed[Key(w)] = armed;
                    _missing.Remove(Key(w));
                }
                _log.Line($"watch: {(reconnect ? "watching again" : "watching")} {w}");
                if (reconnect) Note(w, FolderChangeKind.Reconnected, null);
                return true;
            }
            why = "not found or not connected";
        }
        catch (Exception ex) { why = $"{ex.GetType().Name}: {ex.Message}"; }
        bool firstTime;
        lock (_gate)
        {
            if (_disposed || !_wanted.Any(x => Key(x) == Key(w))) return false;
            firstTime = _missing.TryAdd(Key(w), w);
        }
        if (firstTime) _log.Line($"watch: cannot watch {w.Path} ({why}); trying again every {RetryInterval.TotalSeconds:0} s");
        return false;
    }

    private void OnError(Armed armed, Exception? ex)
    {
        var w = armed.Watch;
        if (ex is InternalBufferOverflowException)
        {
            // Windows dropped some changes: say so, and the library is looked through whole.
            _log.Line($"watch: too many changes at once in {w.Path}; the library will be looked through whole");
            Note(w, FolderChangeKind.Overflow, null);
            return;
        }
        // The folder went away (a drive unplugged, a share down): stop, and try again later.
        lock (_gate)
        {
            if (_armed.TryGetValue(Key(w), out var current) && ReferenceEquals(current, armed)) _armed.Remove(Key(w));
            if (!_disposed) _missing[Key(w)] = w;
        }
        armed.Dispose();
        _log.Line($"watch: lost {w.Path} ({ex?.GetType().Name}: {ex?.Message}); trying again every {RetryInterval.TotalSeconds:0} s");
        Raise(new FolderChange(w.Tag, w.Path, FolderChangeKind.Lost));
        UpdateRetry();
    }

    private void Note(FolderWatch w, FolderChangeKind kind, string? name)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var key = (w.Tag, w.Path);
            bool first = _pending.Count == 0;
            if (_pending.TryGetValue(key, out var p))
            {
                p.Count++;
                // The weightiest kind wins: an overflow or a reconnect means look through everything.
                if (kind > p.Kind) p.Kind = kind;
            }
            else _pending[key] = new Pending { Kind = kind, Count = 1, Example = name };
            if (first) _flush.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        List<FolderChange> changes;
        lock (_gate)
        {
            if (_disposed) return;
            changes = [.. _pending.Select(p => new FolderChange(p.Key.Tag, p.Key.Folder, p.Value.Kind, p.Value.Count, p.Value.Example))];
            _pending.Clear();
        }
        foreach (var c in changes) Raise(c);
    }

    private void Raise(FolderChange change)
    {
        try { Changed?.Invoke(change); }
        catch (Exception ex) { _log.Warn($"watch: a listener failed on {change.Folder}: {ex.Message}"); }
    }

    private void UpdateRetry()
    {
        lock (_gate)
        {
            if (_disposed) return;
            bool want = _missing.Count > 0;
            if (want == _retrying) return;
            _retrying = want;
            _retry.Change(want ? RetryInterval : Timeout.InfiniteTimeSpan, want ? RetryInterval : Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Tries the missing folders again (the retry timer; tests call it directly).</summary>
    public void Retry()
    {
        List<FolderWatch> missing;
        lock (_gate)
        {
            if (_disposed) return;
            missing = [.. _missing.Values];
        }
        foreach (var w in missing) TryArm(w, reconnect: true);
        UpdateRetry();
    }

    public void Dispose()
    {
        List<Armed> armed;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            armed = [.. _armed.Values];
            _armed.Clear();
            _missing.Clear();
            _pending.Clear();
        }
        _flush.Dispose();
        _retry.Dispose();
        foreach (var a in armed) a.Dispose();
        _log.Line("watch: stopped");
    }

    private sealed class Pending
    {
        public FolderChangeKind Kind;
        public int Count;
        public string? Example;
    }

    private sealed class Armed(FolderWatch watch, FileSystemWatcher watcher) : IDisposable
    {
        public FolderWatch Watch { get; } = watch;

        public void Dispose()
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch (Exception) { /* a watcher on a folder that has gone can fail to stop; it is dropped either way */ }
        }
    }
}
