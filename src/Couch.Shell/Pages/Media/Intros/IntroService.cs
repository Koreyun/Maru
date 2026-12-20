using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Couch.Core.Logging;
using Couch.Media.Intros;
using Couch.Media.Trickplay;
using Serilog;

namespace Couch.Shell.Pages.Media.Intros;

/// <summary>
/// Finds the openings of the library's seasons in the background (the FindIntros setting), one
/// season at a time, on a worker thread of its own at the lowest priority. The season of the
/// episode being played goes first (<see cref="Request"/>); then the library's seasons
/// (<see cref="SetLibrary"/>). Before each episode it reads it asks <see cref="IntroSchedule"/>,
/// so it never runs during a game, looks only at the playing episode's season during play (and
/// not while the player is busy), and does the rest only when idle. Like TrickplayService.
/// </summary>
public sealed class IntroService : IDisposable
{
    private readonly IntroFinder _finder;
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _gameRunning;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly Func<long> _tick;
    private readonly Func<long>? _lastInput;
    private readonly object _gate = new();
    private List<IntroSeason> _library = [];
    private IntroSeason? _onDemand;
    private readonly HashSet<string> _done = [];

    // Seasons with a file that could not be reached (a drive that was off) and when they were
    // looked at, and when mpv could not be started: looked at again after TrickplayService.MissingWait.
    private readonly Dictionary<string, long> _missing = [];
    private long? _noPlayerTick;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread? _worker;
    private long? _playing;
    private volatile bool _busy;
    private long _lastInputTick;
    private string? _lastWaitWhy;

    public IntroService(IntroFinder finder, Func<bool> enabled, Func<bool> gameRunning, Action<Action> post, ILogger log,
        TrickplayRules? rules = null, Func<long>? tick = null, Func<long>? lastInput = null, bool startWorker = true)
    {
        _finder = finder;
        _enabled = enabled;
        _gameRunning = gameRunning;
        _post = post;
        _log = log;
        Rules = rules ?? TrickplayRules.Default;
        _tick = tick ?? (() => Environment.TickCount64);
        _lastInput = lastInput;
        _lastInputTick = _tick();
        if (startWorker)
        {
            _worker = new Thread(Loop) { IsBackground = true, Name = "intros", Priority = ThreadPriority.Lowest };
            _worker.Start();
        }
        _log.Line($"intros: ready; seasons looked at only after {Rules.IdleAfter.TotalSeconds:0} s idle, never during a game, the playing episode's season one episode every {IntroSchedule.PaceWhilePlaying.TotalSeconds:0} s and not while the player is busy");
    }

    public TrickplayRules Rules { get; }

    /// <summary>An episode's opening was found, moved or lost (raised on the interface thread with the file id).</summary>
    public event Action<long>? Changed;

    /// <summary>A press anywhere in the shell (the idle clock starts again).</summary>
    public void NoteInput() => Interlocked.Exchange(ref _lastInputTick, _tick());

    /// <summary>What the player is doing: the file it has open (null when none) and whether it is busy.</summary>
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

    /// <summary>The library's seasons with two or more episodes, in the order they should be looked at.</summary>
    public void SetLibrary(IReadOnlyList<IntroSeason> seasons)
    {
        lock (_gate)
        {
            _library = seasons.Where(s => s.Episodes.Count >= 2).ToList();
            // A season whose episodes changed is a new key, and so looked at again.
            _done.IntersectWith(_library.Select(Key));
        }
        _wake.Set();
    }

    /// <summary>The episode just opened in the player: its season is looked at first (if it needs it).</summary>
    public void Request(long fileId)
    {
        IntroSeason? season;
        lock (_gate)
        {
            season = _library.FirstOrDefault(s => s.Contains(fileId));
            if (season is null || _done.Contains(Key(season))) return;
            _missing.Remove(Key(season));
            _noPlayerTick = null;
            _onDemand = season;
        }
        _log.Line($"intros: {season.Name} asked for by the player");
        _wake.Set();
    }

    /// <summary>The opening found for a file, or null (none found, not looked at yet, or the setting is off).</summary>
    public IntroSpan? Found(long fileId, string path) => _enabled() ? _finder.Found(fileId, path) : null;

    public TrickplayConditions Conditions()
    {
        long? playing;
        lock (_gate) playing = _playing;
        return new TrickplayConditions
        {
            Enabled = _enabled(),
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
                _log.Warn($"intros: the finder stopped on {ex.GetType().Name}: {ex.Message}; it tries again in a minute");
                worked = false;
                _wake.WaitOne(TimeSpan.FromMinutes(1));
            }
            if (!worked) WaitHandle.WaitAny([_wake, ct.WaitHandle], _nothingToDo ? Trickplay.TrickplayService.NothingToDoWait : Trickplay.TrickplayService.WaitingWait);
        }
    }

    private volatile bool _nothingToDo;

    /// <summary>The last look found nothing to do.</summary>
    public bool NothingToDo => _nothingToDo;

    /// <summary>Looks at the next season if the rules allow; false when there was nothing to do or not now.</summary>
    public bool RunOnce(CancellationToken ct)
    {
        _nothingToDo = true;
        if (!_enabled()) return false;
        lock (_gate) if (_noPlayerTick is { } at && _tick() - at < Trickplay.TrickplayService.MissingWait.TotalMilliseconds) return false;
        if (Next() is not { } season) return false;
        _nothingToDo = false;
        bool Playing() { lock (_gate) return _playing is { } p && season.Contains(p); }
        var first = IntroSchedule.Decide(Conditions(), Playing(), Rules);
        if (first.Go != TrickplayGo.Run)
        {
            if (first.Why != _lastWaitWhy) _log.Line($"intros: waiting ({first.Why})");
            _lastWaitWhy = first.Why;
            return false;
        }
        _lastWaitWhy = null;
        var result = _finder.Run(season, () => IntroSchedule.Decide(Conditions(), Playing(), Rules), ct);
        if (result.Outcome == IntroOutcome.NoPlayer) lock (_gate) _noPlayerTick = _tick();
        if (result.Outcome != IntroOutcome.Done) return false;
        bool missing = _finder.Missing(season);
        lock (_gate)
        {
            LookedAt(Key(season), missing);
            if (_onDemand is { } d && Key(d) == Key(season)) _onDemand = null;
        }
        foreach (long id in result.Changed) _post(() => Changed?.Invoke(id));
        return true;
    }

    /// <summary>The next season not looked at against its episodes as they are: the player's first, then the library's.</summary>
    private IntroSeason? Next()
    {
        List<IntroSeason> candidates;
        lock (_gate) candidates = _onDemand is { } d ? [d, .. _library] : [.. _library];
        foreach (var season in candidates)
        {
            string key = Key(season);
            lock (_gate)
                if (_done.Contains(key) || (_missing.TryGetValue(key, out long at) && _tick() - at < Trickplay.TrickplayService.MissingWait.TotalMilliseconds)) continue;
            if (!_finder.IsDone(season)) return season;
            bool missing = _finder.Missing(season);
            lock (_gate) LookedAt(key, missing);
        }
        return null;
    }

    /// <summary>Done for good, or (a file away) until it is worth another look. Under the gate.</summary>
    private void LookedAt(string key, bool missing)
    {
        if (missing) _missing[key] = _tick();
        else { _done.Add(key); _missing.Remove(key); }
    }

    private static string Key(IntroSeason s) => $"{s.ShowId}:{s.Season}:{IntroRecord.Key(s.Episodes.Select(e => e.FileId))}";

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
        _worker?.Join(TimeSpan.FromSeconds(3));
        _stop.Dispose();
        _wake.Dispose();
    }
}
