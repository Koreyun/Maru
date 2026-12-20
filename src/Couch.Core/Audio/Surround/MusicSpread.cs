using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Audio.Surround;

/// <summary>
/// One app's sound sent to a device of its own (Windows' Volume mixer does the same by hand), and back.
/// Where it was is kept on disk before anything changes, so it is put back after a crash too.
/// </summary>
public interface IAppSoundRoute
{
    /// <summary>The app is making sound now (an open, running stream), on any device.</summary>
    bool Playing { get; }

    /// <summary>Sends the app's sound to this device; false with the reason when Windows refused (nothing is changed then).</summary>
    bool MoveTo(string deviceId, out string why);

    /// <summary>Puts the app's sound back where it was. True when nothing is left to put back.</summary>
    bool PutBack();
}

/// <summary>Where the shell is, for <see cref="MusicSpread"/>.</summary>
/// <param name="InCouch">Couch mode is on: at the desk nothing is spread.</param>
/// <param name="InFront">The app whose sound is spread is in front: Maru for Spotify (its quick menu counts), the YouTube tile for YouTube.</param>
/// <param name="Busy">A game, a web app or a film has the sound.</param>
public readonly record struct MusicSpreadWhere(bool InCouch, bool InFront, bool Busy);

/// <summary>
/// Spotify on every speaker (setting SurroundMusic), and the YouTube tile's sound (setting
/// SurroundAiSplit, one of these for each, told apart by their app): while music plays in couch mode and nothing else
/// needs the sound, Spotify's sound goes to the surround router, which spreads the stereo
/// (<see cref="StereoUpmix"/>). The router holds the TV's device for itself, so it lets go the moment
/// a game, a film or the Speaker sync page wants it, when Maru is left, and after a minute of silence.
/// <see cref="Tick"/> is called about once a second, off the interface thread.
/// </summary>
public sealed class MusicSpread : IDisposable
{
    /// <summary>How long a pause may last before the speakers are let go.</summary>
    public static readonly TimeSpan PauseFor = TimeSpan.FromSeconds(60);

    /// <summary>Something else in front for this long is not a passing notice.</summary>
    public static readonly TimeSpan AwayFor = TimeSpan.FromSeconds(3);

    /// <summary>After a start that failed (a speaker that is off), how long before the next try.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly ISurroundSessions _sessions;
    private readonly IAppSoundRoute _route;
    private readonly Func<SurroundSetup?> _setup;
    private readonly Func<MusicSpreadWhere> _where;
    private readonly ILogger _log;
    private readonly Func<DateTime> _now;
    private readonly string _app, _tag;
    private readonly Func<bool>? _split;
    private readonly object _gate = new();
    private ISurroundSession? _session;
    private DateTime _heard, _front, _notBefore;
    private bool _own, _disposed, _toPutBack;
    private volatile bool _taken;

    /// <param name="setup">The speakers, or null while surround or the setting is off.</param>
    /// <param name="app">Whose sound it is, for the log.</param>
    /// <param name="split">Whether the voices go to the centre now (setting SurroundAiSplit), or null for the plain spread.</param>
    public MusicSpread(ISurroundSessions sessions, IAppSoundRoute route, Func<SurroundSetup?> setup, Func<MusicSpreadWhere> where, ILogger log, Func<DateTime>? utcNow = null,
        string app = "Spotify", Func<bool>? split = null)
    {
        (_sessions, _route, _setup, _where, _log) = (sessions, route, setup, where, log);
        _now = utcNow ?? (() => DateTime.UtcNow);
        (_app, _split) = (app, split);
        _tag = app == "Spotify" ? "music" : app;
        SurroundNow.Claiming += OnClaiming;
        SurroundNow.Released += OnReleased;
    }

    public bool Running { get { lock (_gate) return _session is not null; } }

    /// <summary>How much later than before the sound plays while it is spread (the voice split's delay); zero while it is not.</summary>
    public TimeSpan AddedDelay { get { lock (_gate) return _session?.AddedDelay ?? TimeSpan.Zero; } }

    /// <summary>Looks at what plays and starts or stops; cheap while there is nothing to do.</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = _now();
            var where = _where();
            if (where.InFront) _front = now;
            var setup = _setup();
            string? no = setup is null ? "it is off in Settings"
                : !where.InCouch ? "couch mode ended"
                : where.Busy ? "a game or a film has the sound"
                : _taken ? "the speakers are used by something else"
                : now - _front >= AwayFor ? (_app == "Spotify" ? "Maru is not in front" : $"{_app} is not in front")
                : null;
            if (no is not null) { Stop(no); if (_toPutBack) _toPutBack = !_route.PutBack(); return; }
            if (_route.Playing) _heard = now;
            if (_session is not null)
            {
                if (now - _heard >= PauseFor) Stop("the music has been paused for a while");
                return;
            }
            if (_heard == now && now >= _notBefore) Start(setup!);
        }
    }

    /// <summary>Lets go of the speakers now and puts the music back on Windows' device; returns once it is done.</summary>
    public void StopNow(string why) { lock (_gate) Stop(why); }

    private void Start(SurroundSetup setup)
    {
        string? device = _sessions.FindVirtualDevice(setup);
        string why = $"no playback device matching '{setup.Virtual}' (the virtual device)";
        // Spotify leaves the TV's device first: the router opens it for itself, which fails while any stream is open there.
        if (device is null || !_route.MoveTo(device, out why)) { Failed(why); return; }
        _toPutBack = true;
        _own = true;
        try { SurroundNow.Claim(); } finally { _own = false; }
        var session = _split is null ? _sessions.StartMusic(setup, out why) : _sessions.StartMusic(setup, _split, out why);
        if (session is null)
        {
            _toPutBack = !_route.PutBack();
            Release();
            Failed(why);
            return;
        }
        _session = session;
        _log.Line($"{_tag}: spread to all speakers ({setup.Describe()}); setting {(_app == "Spotify" ? "SurroundMusic" : "SurroundAiSplit")}" +
                  (session.AddedDelay > TimeSpan.Zero ? $"; {session.AddedDelay.TotalMilliseconds:0} ms later for the upmix" : ""));
        SurroundNow.Started(session);
    }

    private void Failed(string why)
    {
        _notBefore = _now() + RetryAfter;
        _log.Line($"{_tag}: not spread to all speakers ({why}); it plays as before, next try in {RetryAfter.TotalSeconds:0} s");
    }

    /// <param name="handedOn">Stopped for whoever claimed the speakers: they hold the TV's device now,
    /// so nothing says it is free (interface sounds would open a stream on it).</param>
    private void Stop(string why, bool handedOn = false)
    {
        if (_session is not { } session) return;
        _session = null;
        // The router lets go of the TV's device before Spotify comes back to it.
        session.Dispose();
        SurroundNow.Stopped(session);
        _toPutBack = !_route.PutBack();
        if (!handedOn) Release();
        _log.Line($"{_tag}: no longer spread ({why}); {_app} is {(_toPutBack ? "still to be put back on" : "back on")} Windows' device");
    }

    private void Release()
    {
        _own = true;
        try { SurroundNow.Release(); } finally { _own = false; }
    }

    // A film's surround or the Speaker sync page wants the speakers: they are free when this returns.
    // _own is only ever set under the gate, by the thread that raises the event.
    private void OnClaiming()
    {
        lock (_gate)
        {
            if (_own) return;
            _taken = true;
            Stop("the speakers are wanted by something else", handedOn: true);
        }
    }

    private void OnReleased() { lock (_gate) if (!_own) _taken = false; }

    public void Dispose()
    {
        SurroundNow.Claiming -= OnClaiming;
        SurroundNow.Released -= OnReleased;
        lock (_gate)
        {
            if (_disposed) return;
            Stop("Maru closes");
            _disposed = true;
        }
    }
}
