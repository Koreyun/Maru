using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Couch.Core.Logging;
using Couch.Media.Trickplay;
using Serilog;

namespace Couch.Shell.Pages.Media.Trickplay;

/// <summary>The Trickplay settings as the maker reads them (read again before each film).</summary>
public sealed record TrickplaySettings(bool Enabled, int IntervalSeconds, int DiskBudgetMb)
{
    public static readonly TrickplaySettings Default = new(true, 10, 2000);

    public long BudgetBytes => Math.Max(1, DiskBudgetMb) * 1024L * 1024L;
}

/// <summary>
/// Makes the scrub thumbnails in the background, one film at a time, on a worker thread of its
/// own at the lowest priority. The film being played goes first (<see cref="Request"/>); then the
/// library's films and episodes (<see cref="SetLibrary"/>), most recent first. Before every
/// thumbnail it asks <see cref="TrickplaySchedule"/> with what is happening now (a game, the
/// film playing and whether the player is busy, the last press anywhere), so it never runs during
/// a game, makes only the playing film's strip during play and pauses while the player is busy,
/// and makes the rest only when idle. After each strip the cache is pruned to the disk budget,
/// never the film playing. Every decision that changes something is logged.
/// </summary>
public sealed class TrickplayService : IDisposable
{
    private readonly TrickplayCache _cache;
    private readonly TrickplayGenerator _generator;
    private readonly Func<TrickplaySettings> _settings;
    private readonly Func<bool> _gameRunning;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly Func<long> _tick;
    private readonly Func<long>? _lastInput;
    private readonly object _gate = new();
    private readonly LinkedList<(long Id, string Path)> _onDemand = new();
    private List<(long Id, string Path)> _library = [];
    private readonly HashSet<long> _done = new(), _failed = new();

    /// <summary>Files that could not be reached (a drive that is off), and when: looked for again after <see cref="MissingWait"/>.</summary>
    private readonly Dictionary<long, long> _missing = new();

    public static readonly TimeSpan MissingWait = TimeSpan.FromMinutes(30);

    /// <summary>When mpv could not be started (no film's fault): tried again after <see cref="MissingWait"/>, or when the player asks.</summary>
    private long? _noPlayerTick;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread? _worker;
    private long? _playing;
    private volatile bool _busy;
    private long _lastInputTick;
    private string? _lastWaitWhy;

    /// <param name="tick">Milliseconds on a steady clock (Environment.TickCount64; a fake in tests).</param>
    /// <param name="lastInput">When the shell last handled a press, on the same clock (InputRouter.LastInputTick).</param>
    /// <param name="startWorker">False in tests, which call <see cref="RunOnce"/> themselves.</param>
    public TrickplayService(TrickplayCache cache, TrickplayGenerator generator, Func<TrickplaySettings> settings, Func<bool> gameRunning,
        Action<Action> post, ILogger log, TrickplayRules? rules = null, Func<long>? tick = null, Func<long>? lastInput = null, bool startWorker = true)
    {
        _cache = cache;
        _generator = generator;
        _settings = settings;
        _gameRunning = gameRunning;
        _post = post;
        _log = log;
        Rules = rules ?? TrickplayRules.Default;
        _tick = tick ?? (() => Environment.TickCount64);
        _lastInput = lastInput;
        _lastInputTick = _tick();
        if (startWorker)
        {
            _worker = new Thread(Loop) { IsBackground = true, Name = "trickplay", Priority = ThreadPriority.Lowest };
            _worker.Start();
        }
        _log.Line($"trickplay: ready, strips in {cache.Root}; library only after {Rules.IdleAfter.TotalSeconds:0} s idle, never during a game, the film playing at most every {Rules.PaceWhilePlaying.TotalMilliseconds:0} ms and not while the player is busy");
    }

    public TrickplayRules Rules { get; }

    public TrickplayCache Cache => _cache;

    /// <summary>A strip was finished (raised on the interface thread with the file id).</summary>
    public event Action<long>? StripReady;

    /// <summary>A press anywhere in the shell (the idle clock starts again).</summary>
    public void NoteInput() => Interlocked.Exchange(ref _lastInputTick, _tick());

    /// <summary>What the player is doing: the file it has open (null when none) and whether it is busy. Called on every change.</summary>
    public void Player(long? playingFileId, bool busy)
    {
        bool woke;
        lock (_gate)
        {
            woke = _playing != playingFileId || (_busy && !busy);
            _playing = playingFileId;
        }
        _busy = busy;
        if (woke) _wake.Set();
    }

    /// <summary>The library's files in the order they should get strips (films first, most recent first).</summary>
    public void SetLibrary(IReadOnlyList<(long Id, string Path)> files)
    {
        lock (_gate) _library = files.ToList();
        _wake.Set();
    }

    /// <summary>The finished strip of this file, if it has one that still matches the file (the player opens it); touched as used.</summary>
    public TrickplayIndex? Ready(long fileId, string path)
    {
        var (bytes, ticks) = Stamp(path);
        var index = bytes is null ? null : _cache.Load(fileId, bytes, ticks);
        if (index is not null) _cache.Touch(fileId);
        return index;
    }

    /// <summary>The film just opened in the player: its strip is made first (if it has none yet).</summary>
    public void Request(long fileId, string path)
    {
        lock (_gate)
        {
            _noPlayerTick = null;
            _failed.Remove(fileId);
            _missing.Remove(fileId);
            _done.Remove(fileId);
            var existing = _onDemand.FirstOrDefault(j => j.Id == fileId);
            if (existing != default) _onDemand.Remove(existing);
            _onDemand.AddFirst((fileId, path));
        }
        _log.Line($"trickplay: file {fileId} asked for by the player");
        _wake.Set();
    }

    /// <summary>The scheduling inputs as they are now.</summary>
    public TrickplayConditions Conditions()
    {
        long? playing;
        lock (_gate) playing = _playing;
        return new TrickplayConditions
        {
            Enabled = _settings().Enabled,
            GameRunning = SafeGameRunning(),
            PlayingFileId = playing,
            PlayerBusy = _busy,
            SinceLastInput = TimeSpan.FromMilliseconds(Math.Max(0, _tick() - Math.Max(Interlocked.Read(ref _lastInputTick), _lastInput?.Invoke() ?? long.MinValue))),
        };
    }

    private bool SafeGameRunning()
    {
        try { return _gameRunning(); }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return true; } // unknown: treat as a game
    }

    private void Loop()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            bool worked;
            try { worked = RunOnce(ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _log.Warn($"trickplay: the maker stopped on {ex.GetType().Name}: {ex.Message}; it tries again in a minute");
                worked = false;
                _wake.WaitOne(TimeSpan.FromMinutes(1));
            }
            if (!worked) WaitHandle.WaitAny([_wake, ct.WaitHandle], _nothingToDo ? NothingToDoWait : WaitingWait);
        }
    }

    /// <summary>How long the worker waits when a film waits its turn (a game, a press in the last 30 s): it looks again soon.</summary>
    public static readonly TimeSpan WaitingWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the worker waits when there is nothing to make (every strip made, the cache at its
    /// budget, or Trickplay off): a new film, the player and a new library wake it at once, so it
    /// only looks again for a change of settings. It looked every 2 s, all day.
    /// </summary>
    public static readonly TimeSpan NothingToDoWait = TimeSpan.FromSeconds(60);

    private volatile bool _nothingToDo;

    /// <summary>The last look found nothing to make (tests: the worker then waits <see cref="NothingToDoWait"/>).</summary>
    public bool NothingToDo => _nothingToDo;

    /// <summary>Makes (or carries on) the next strip if the rules allow; false when there was nothing to do or not now.</summary>
    public bool RunOnce(CancellationToken ct)
    {
        _nothingToDo = true;
        var settings = _settings();
        if (!settings.Enabled) return false;
        lock (_gate) if (_noPlayerTick is { } at && _tick() - at < MissingWait.TotalMilliseconds) return false;
        if (Next(settings.BudgetBytes) is not { } job) return false;
        _nothingToDo = false;
        var first = TrickplaySchedule.Decide(Conditions(), job.FileId, Rules);
        if (first.Go != TrickplayGo.Run)
        {
            if (first.Why != _lastWaitWhy) _log.Line($"trickplay: waiting ({first.Why})");
            _lastWaitWhy = first.Why;
            return false;
        }
        _lastWaitWhy = null;
        var options = new TrickplayOptions { IntervalSeconds = Math.Clamp(settings.IntervalSeconds, 1, 600) };
        var result = _generator.Generate(job, options, () => TrickplaySchedule.Decide(Conditions(), job.FileId, Rules), ct);
        switch (result.Outcome)
        {
            case TrickplayOutcome.Done:
                lock (_gate)
                {
                    _done.Add(job.FileId);
                    var queued = _onDemand.FirstOrDefault(j => j.Id == job.FileId);
                    if (queued != default) _onDemand.Remove(queued);
                }
                long? playing;
                lock (_gate) playing = _playing;
                _cache.Prune(settings.BudgetBytes, playing is { } p ? [p, job.FileId] : [job.FileId]);
                _budgetCheckedTick = null; // measured again before the next library strip
                long id = job.FileId;
                _post(() => StripReady?.Invoke(id));
                return true;
            case TrickplayOutcome.NoPlayer:
                lock (_gate) _noPlayerTick = _tick();
                return false;
            case TrickplayOutcome.Failed:
                lock (_gate)
                {
                    _failed.Add(job.FileId);
                    var queued = _onDemand.FirstOrDefault(j => j.Id == job.FileId);
                    if (queued != default) _onDemand.Remove(queued);
                }
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The next film without a finished strip: the player's first, then the library's. Once the cache
    /// has reached its budget the rest of the library waits: making more only pruned the strips made
    /// first, which were made again on the next start, so it never settled. Films
    /// opened in the player still get theirs, and the prune after each keeps the most recently played.
    /// </summary>
    private TrickplayJob? Next(long budgetBytes)
    {
        List<(long Id, string Path)> candidates;
        int onDemand;
        lock (_gate)
        {
            candidates = [.. _onDemand, .. _library];
            onDemand = _onDemand.Count;
        }
        for (int i = 0; i < candidates.Count; i++)
        {
            var (id, path) = candidates[i];
            lock (_gate)
            {
                if (_done.Contains(id) || _failed.Contains(id)) continue;
                if (_missing.TryGetValue(id, out long at) && _tick() - at < MissingWait.TotalMilliseconds) continue;
            }
            var (bytes, ticks) = Stamp(path);
            if (bytes is null)
            {
                lock (_gate) _missing[id] = _tick();
                continue;
            }
            if (_cache.Load(id, bytes, ticks) is not null)
            {
                lock (_gate) _done.Add(id);
                continue;
            }
            if (i >= onDemand && AtBudget(budgetBytes)) return null;
            return new TrickplayJob(id, path, bytes.Value, ticks);
        }
        return null;
    }

    private long? _budgetCheckedTick;
    private bool _atBudget;

    /// <summary>The cache holds its budget or more (measured at most once a minute, and again after each strip).</summary>
    private bool AtBudget(long budgetBytes)
    {
        long now = _tick();
        if (_budgetCheckedTick is { } at && now - at < 60_000) return _atBudget;
        _budgetCheckedTick = now;
        bool was = _atBudget;
        long used = _cache.Entries().Sum(e => e.Bytes);
        if (used >= budgetBytes) used = DropStrangers(used);
        _atBudget = used >= budgetBytes;
        if (_atBudget && !was)
            _log.Line($"trickplay: the cache holds {used / (1024 * 1024)} MB of its {budgetBytes / (1024 * 1024)} MB budget (TrickplayDiskBudgetMb); the rest of the library waits, films opened in the player still get theirs");
        return _atBudget;
    }

    /// <summary>
    /// Strips of files that left the library, deleted when the cache is full: nothing else took them
    /// away, so in time they filled it and no new film got a strip. Never with an empty library list
    /// (it is empty too when the library could not be read).
    /// </summary>
    private long DropStrangers(long used)
    {
        HashSet<long> mine;
        lock (_gate)
        {
            if (_library.Count == 0) return used;
            mine = [.. _library.Select(f => f.Id), .. _onDemand.Select(f => f.Id)];
            if (_playing is { } p) mine.Add(p);
        }
        var strangers = _cache.Entries().Where(e => !mine.Contains(e.FileId)).ToList();
        if (strangers.Count == 0) return used;
        foreach (var e in strangers) _cache.Delete(e.FileId);
        _log.Line($"trickplay: the cache was full: {strangers.Count} strip(s) of files no longer in the library removed");
        return _cache.Entries().Sum(e => e.Bytes);
    }

    private static (long? Bytes, long Ticks) Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (null, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return (null, 0); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
        _worker?.Join(TimeSpan.FromSeconds(3));
        _stop.Dispose();
        _wake.Dispose();
    }
}
