using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Audio;

/// <summary>One app's media session as Windows lists it (Spotify, a browser tab, a music player).</summary>
/// <param name="Id">The app's id in Windows' media list (its AppUserModelId), stable while it runs.</param>
/// <param name="Changes">How many times it has started playing since it was first listed (by anyone). Pauses, stops and other changes are not counted: a pause often arrives late or twice.</param>
public sealed record MediaSessionInfo(string Id, bool Playing, long Changes = 0);

/// <summary>What Maru paused, kept on disk so an agent restart mid-session still plays it again (MusicPause.Restore).</summary>
/// <param name="SessionTicks">The couch session it belongs to (CouchState.CouchSinceTicks).</param>
/// <param name="Paused">Each session's id and its count of plays when Maru paused it.</param>
public sealed record SavedMusicPause(long SessionTicks, DateTime SavedUtc, IReadOnlyDictionary<string, long> Paused);

/// <summary>Where the paused list is kept (a small file of its own, never state.json: that is CouchSession's, under its lock).</summary>
public interface IMusicPauseStore
{
    SavedMusicPause? Load();
    void Save(SavedMusicPause saved);
    void Clear();
}

/// <summary>Windows' own media sessions (the ones its volume flyout shows): list, pause, play. The agent implements it.</summary>
public interface IMediaSessions
{
    Task<IReadOnlyList<MediaSessionInfo>> ListAsync();

    /// <summary>Pauses that app's session; false when it is gone or refused.</summary>
    Task<bool> PauseAsync(string id);

    /// <summary>Plays that app's session again; false when it is gone or refused.</summary>
    Task<bool> PlayAsync(string id);
}

/// <summary>
/// Music follows you, the part that needs no account: when
/// a game or a film starts from Maru (a web app counts as a game), whatever is playing on the PC
/// (Spotify, a browser) is paused, and when the last of them ends, exactly what Maru paused plays
/// again. Never anything else: a session that was not playing is left alone; one that was played
/// by anyone after Maru paused it (even if paused again since) is left as it is;
/// one that closed is gone; nothing is started that was not playing. Maru's own sessions are never
/// touched. The sound itself already follows the TV (couch mode moves the default device).
/// The shell going away is not the end by itself: a crashed shell comes back (ShellRestartsAfterCrash)
/// while its game still runs, so the music waits <see cref="RestartWindow"/>; with no shell back it
/// plays again (the user left), with one back it waits for the next game or film to end.
/// Behind the setting PauseMusicForPlay; with <c>live</c> off (a dry run) it only logs.
/// Work runs in order on one chain, off the caller's thread (the pipe's reader).
/// </summary>
public sealed class MusicPause(IMediaSessions sessions, Func<bool> enabled, bool live, ILogger log,
    IReadOnlyCollection<string>? ownApps = null, Func<TimeSpan, Task>? delay = null,
    IMusicPauseStore? store = null, Func<long>? sessionTicks = null, Func<DateTime>? utcNow = null)
{
    /// <summary>A paused list older than this is never played again (an agent that stayed away).</summary>
    public static readonly TimeSpan SavedFor = TimeSpan.FromHours(12);

    /// <summary>The wait between tries when the paused list is held at the agent's start (five tries).</summary>
    public TimeSpan RestoreRetry { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long after the shell went a new one may come (a crash restart) before the music plays again.</summary>
    public static readonly TimeSpan RestartWindow = TimeSpan.FromSeconds(20);

    /// <summary>After pausing, how long before the sessions' change counts are read, so Maru's own pause is counted in them.</summary>
    public static readonly TimeSpan PauseSettle = TimeSpan.FromMilliseconds(600);

    private readonly IReadOnlyCollection<string> _own = ownApps ?? [Brand.ShellProcess, Brand.AgentProcess];
    private readonly Func<TimeSpan, Task> _delay = delay ?? Task.Delay;
    private readonly object _gate = new();
    private readonly HashSet<string> _games = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _paused = new(StringComparer.Ordinal); // id -> its change count after Maru's pause
    private bool _player, _busy, _shellBack;
    private int _goneGeneration;
    private Task _chain = Task.CompletedTask;

    /// <summary>The work asked for so far, done (tests wait on it).</summary>
    public Task Idle { get { lock (_gate) return _chain; } }

    /// <summary>What Maru paused and will play again (tests and the log).</summary>
    public IReadOnlyList<string> Paused { get { lock (_gate) return [.. _paused.Keys]; } }

    public void GameStarted(string id) { lock (_gate) { _games.Add(id); Update($"{id} started"); } }

    /// <summary>
    /// The person pressed a music button for this session (the quick menu's Now playing): it is
    /// theirs from now on, so Maru never plays it again at the game's end against their choice.
    /// </summary>
    public void TookOver(string sessionId)
    {
        lock (_gate)
        {
            if (!_paused.Remove(sessionId))
            {
                // Held sessions are matched by Windows' own id (SourceAppUserModelId, "Spotify.exe"): say so when none matched.
                if (_paused.Count > 0) log.Line($"music: a button was pressed for {sessionId}; the pause holds {string.Join(", ", _paused.Keys)}, none of them that one, so they still play again after");
                return;
            }
            Keep();
        }
        log.Line($"music: the person took over {NowPlayingWords.App(sessionId)}; Maru leaves it as they choose");
    }

    /// <summary>
    /// The person pressed a button on the Music page for this app ("Spotify"): as
    /// <see cref="TookOver"/>, for whatever id Windows gives it (its installer's and the Store's differ).
    /// </summary>
    public void TookOverApp(string app)
    {
        List<string> held;
        lock (_gate) held = [.. _paused.Keys.Where(id => string.Equals(NowPlayingWords.App(id), app, StringComparison.OrdinalIgnoreCase))];
        foreach (string id in held) TookOver(id);
    }

    public void GameEnded(string id) { lock (_gate) { _games.Remove(id); Update($"{id} ended"); } }

    public void PlayerChanged(bool open) { lock (_gate) { _player = open; Update(open ? "the player opened" : "the player closed"); } }

    /// <summary>A shell connected (Maru starting, or a crashed one restarted).</summary>
    public void ShellConnected() { lock (_gate) _shellBack = true; }

    /// <summary>
    /// The shell went: what it said runs is no longer known. Nothing plays again yet: after
    /// <see cref="RestartWindow"/> with no shell back (the user left), what Maru paused plays again.
    /// </summary>
    public void ShellGone()
    {
        int gen;
        lock (_gate)
        {
            _games.Clear();
            _player = false;
            _busy = false;
            _shellBack = false;
            gen = ++_goneGeneration;
            if (_paused.Count == 0) return;
        }
        log.Line($"music: the shell went; what was paused plays again in {RestartWindow.TotalSeconds:0} s unless a shell comes back");
        _ = WaitForShellAsync(gen);
    }

    private async Task WaitForShellAsync(int gen)
    {
        await _delay(RestartWindow).ConfigureAwait(false);
        lock (_gate)
        {
            if (gen != _goneGeneration || _busy) return;
            if (_shellBack) { log.Line("music: a shell came back (a restart); what was paused stays paused until the next game or film ends"); return; }
            _chain = _chain.ContinueWith(_ => ResumeAsync("the shell did not come back"), TaskScheduler.Default).Unwrap();
        }
    }

    // Under _gate.
    private void Update(string why)
    {
        bool busy = _games.Count > 0 || _player;
        if (busy == _busy) return;
        _busy = busy;
        _goneGeneration++; // a game or film after the shell went: the wait for it is over
        _chain = _chain.ContinueWith(_ => (busy ? PauseAsync(why) : ResumeAsync(why)), TaskScheduler.Default).Unwrap();
    }

    private bool Own(string id) => _own.Any(o => id.Contains(o, StringComparison.OrdinalIgnoreCase));

    private async Task PauseAsync(string why)
    {
        try
        {
            if (!enabled()) { log.Line($"music: {why}; not pausing what plays (PauseMusicForPlay is off)"); return; }
            var all = await sessions.ListAsync().ConfigureAwait(false);
            var playing = all.Where(s => s.Playing && !Own(s.Id)).ToList();
            log.Line($"music: before: {Describe(all)}");
            if (playing.Count == 0) { log.Line($"music: {why}; nothing playing, nothing paused"); return; }
            var mine = new List<string>();
            foreach (var s in playing)
            {
                bool ok = !live || await sessions.PauseAsync(s.Id).ConfigureAwait(false);
                if (ok) mine.Add(s.Id);
                log.Line($"music: {why}; {(live ? "paused" : "would pause (dry run)")} {s.Id}{(ok ? "" : ": it refused")}");
            }
            // The counts of plays are taken once Maru's pause has settled; any later play is someone else's.
            if (live) await _delay(PauseSettle).ConfigureAwait(false);
            var after = await sessions.ListAsync().ConfigureAwait(false);
            // Windows can say a pause was done while the app plays on (Spotify's session answering
            // for a moment, or coming back): one that still plays is paused once more, once.
            var still = live ? mine.Where(id => after.FirstOrDefault(s => s.Id == id)?.Playing == true).ToList() : [];
            if (still.Count > 0)
            {
                foreach (var id in still)
                {
                    bool again = await sessions.PauseAsync(id).ConfigureAwait(false);
                    log.Line($"music: {id} still played {PauseSettle.TotalMilliseconds:0} ms after the pause; paused once more{(again ? "" : ": it refused")}");
                }
                await _delay(PauseSettle).ConfigureAwait(false);
                after = await sessions.ListAsync().ConfigureAwait(false);
                foreach (var id in still.Where(id => after.FirstOrDefault(s => s.Id == id)?.Playing == true))
                    log.Warn($"music: {id} still plays after a second pause; left as it is");
            }
            lock (_gate)
            {
                foreach (var id in mine)
                    _paused[id] = after.FirstOrDefault(s => s.Id == id)?.Changes ?? 0;
                Keep();
            }
            if (live) log.Line($"music: after: {Describe(after)}");
        }
        catch (Exception ex) { log.Warn($"music: pausing failed ({ex.Message}); nothing more is done"); }
    }

    private async Task ResumeAsync(string why)
    {
        Dictionary<string, long> mine;
        lock (_gate) { mine = new(_paused, StringComparer.Ordinal); _paused.Clear(); Keep(); }
        if (mine.Count == 0) return;
        try
        {
            var all = await sessions.ListAsync().ConfigureAwait(false);
            log.Line($"music: before: {Describe(all)}");
            var played = new List<string>();
            foreach (var (id, changesAtPause) in mine)
            {
                var now = all.FirstOrDefault(s => s.Id == id);
                if (now is null) { log.Line($"music: {why}; {id} has closed, nothing to play again"); continue; }
                if (now.Playing || (changesAtPause != Unknown && now.Changes != changesAtPause))
                {
                    log.Line($"music: {why}; {id} was played by hand meanwhile, left as it is");
                    continue;
                }
                bool ok = !live || await sessions.PlayAsync(id).ConfigureAwait(false);
                if (ok) played.Add(id);
                log.Line($"music: {why}; {(live ? "playing again" : "would play again (dry run)")} {id}{(ok ? "" : ": it refused")}");
            }
            if (!live) return;
            // As for the pause: one Windows said it played but that is still paused is played once more, once.
            if (played.Count > 0) await _delay(PauseSettle).ConfigureAwait(false);
            var after = await sessions.ListAsync().ConfigureAwait(false);
            var still = played.Where(id => after.FirstOrDefault(s => s.Id == id) is { Playing: false }).ToList();
            if (still.Count > 0)
            {
                foreach (var id in still)
                {
                    bool again = await sessions.PlayAsync(id).ConfigureAwait(false);
                    log.Line($"music: {id} was still paused {PauseSettle.TotalMilliseconds:0} ms after playing it again; played once more{(again ? "" : ": it refused")}");
                }
                await _delay(PauseSettle).ConfigureAwait(false);
                after = await sessions.ListAsync().ConfigureAwait(false);
                foreach (var id in still.Where(id => after.FirstOrDefault(s => s.Id == id) is { Playing: false }))
                    log.Warn($"music: {id} is still paused after a second play; left as it is");
            }
            log.Line($"music: after: {Describe(after)}");
        }
        catch (Exception ex) { log.Warn($"music: playing again failed ({ex.Message})"); }
    }

    // Under _gate: what is paused now, on disk (or nothing there).
    private void Keep()
    {
        if (store is null || !live) return;
        try
        {
            if (_paused.Count == 0) store.Clear();
            else store.Save(new SavedMusicPause(sessionTicks?.Invoke() ?? 0, (utcNow ?? (() => DateTime.UtcNow))(), new Dictionary<string, long>(_paused, StringComparer.Ordinal)));
        }
        catch (Exception ex) { log.Warn($"music: keeping the paused list failed ({ex.Message})"); }
    }

    /// <summary>
    /// The agent started: what an earlier agent paused. Its own couch session still on: kept, and
    /// played again when this session ends (<see cref="CouchLeft"/>) or the next game or film does.
    /// That session over (put back at this start): played again now. Another session's, or older
    /// than <see cref="SavedFor"/>: dropped, never played days later.
    /// </summary>
    public void Restore(bool inCouch, long couchSessionTicks)
    {
        SavedMusicPause? saved;
        saved = null;
        for (int tries = 1; ; tries++)
        {
            try { saved = store?.Load(); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by another program for a moment (a scan): tried again, never dropped for it.
                if (tries < 5) { Thread.Sleep(RestoreRetry); continue; }
                log.Warn($"music: the paused list could not be read ({ex.Message}); left in place, nothing plays");
                return;
            }
            catch (Exception ex)
            {
                log.Warn($"music: the paused list is unreadable ({ex.Message}); dropped");
                try { store?.Clear(); } catch { }
                break;
            }
        }
        if (saved is null || saved.Paused.Count == 0) return;
        var now = (utcNow ?? (() => DateTime.UtcNow))();
        if (saved.SessionTicks != couchSessionTicks || now - saved.SavedUtc > SavedFor)
        {
            log.Line($"music: an earlier paused list ({string.Join(", ", saved.Paused.Keys)}) belongs to another couch session or is too old; dropped, nothing plays");
            store?.Clear();
            return;
        }
        lock (_gate)
        {
            // The saved counts are the old agent's; this process counts from 0. So each restored
            // session is measured again now (Rebaseline): a play after this is seen. A play by hand
            // in the gap while no agent ran cannot be seen; that session plays again as if untouched.
            foreach (var id in saved.Paused.Keys) _paused[id] = Unknown;
            _chain = _chain.ContinueWith(_ => RebaselineAsync(), TaskScheduler.Default).Unwrap();
            if (inCouch) { log.Line($"music: kept from before the agent restarted: {string.Join(", ", saved.Paused.Keys)}; they play again when this session ends"); return; }
            _chain = _chain.ContinueWith(_ => ResumeAsync("the couch session ended while the agent was away"), TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>A play count not measured yet in this process (a list restored from an earlier agent).</summary>
    private const long Unknown = -1;

    /// <summary>Restored sessions get this process's current play counts as their baseline.</summary>
    private async Task RebaselineAsync()
    {
        try
        {
            var all = await sessions.ListAsync().ConfigureAwait(false);
            lock (_gate)
            {
                foreach (var id in _paused.Keys.ToList())
                    if (_paused[id] == Unknown) _paused[id] = all.FirstOrDefault(s => s.Id == id)?.Changes ?? 0;
                Keep();
            }
        }
        catch (Exception ex) { log.Warn($"music: measuring the restored sessions failed ({ex.Message}); they count as untouched"); }
    }

    /// <summary>Couch mode ended (Leave, or the desk put back): what Maru paused plays again.</summary>
    public void CouchLeft()
    {
        lock (_gate)
        {
            _games.Clear();
            _player = false;
            _busy = false;
            _goneGeneration++;
            if (_paused.Count == 0) return;
            _chain = _chain.ContinueWith(_ => ResumeAsync("couch mode ended"), TaskScheduler.Default).Unwrap();
        }
    }

    private static string Describe(IReadOnlyList<MediaSessionInfo> all) =>
        all.Count == 0 ? "no media sessions" : string.Join(", ", all.Select(s => $"{s.Id} {(s.Playing ? "playing" : "not playing")}"));
}

/// <summary>The paused list in a small JSON file of its own (music-paused.json, next to state.json; never state.json itself).</summary>
public sealed class FileMusicPauseStore(Couch.Core.IO.IFileSystem files, string path) : IMusicPauseStore
{
    public const string FileName = "music-paused.json";

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    private sealed record Saved(long SessionTicks, DateTime SavedUtc, Dictionary<string, long> Paused);

    public SavedMusicPause? Load()
    {
        if (!files.FileExists(path)) return null;
        var s = System.Text.Json.JsonSerializer.Deserialize<Saved>(files.ReadAllText(path), Json);
        return s is null ? null : new SavedMusicPause(s.SessionTicks, s.SavedUtc, s.Paused ?? []);
    }

    public void Save(SavedMusicPause saved)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) files.CreateDirectory(dir);
        files.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new Saved(saved.SessionTicks, saved.SavedUtc, new(saved.Paused)), Json));
    }

    public void Clear() { if (files.FileExists(path)) files.Delete(path); }
}
