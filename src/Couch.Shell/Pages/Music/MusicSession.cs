using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Audio;
using Couch.Core.Logging;
using Couch.Media.Spotify;
using Serilog;

namespace Couch.Shell.Pages.Music;

/// <summary>
/// The music the Music page shows and controls: what plays now, the shelves, and every button.
/// A press shows at once; an answer from Spotify older than the press does not undo it
/// (<see cref="PressWait"/>). Music is started on this PC's own Spotify app, which is opened
/// minimized when it is closed. Everything public is used on the interface thread; answers come
/// back to it through <c>post</c>.
/// </summary>
public sealed class MusicSession
{
    /// <summary>How often Spotify is asked while the page shows, and while a press is still to be seen.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3), PollAfterPress = TimeSpan.FromMilliseconds(400);

    /// <summary>How long the app has to show up as a speaker after it was started.</summary>
    public static readonly TimeSpan AppStartLimit = TimeSpan.FromSeconds(20);

    /// <summary>One step of the seek bar.</summary>
    public static readonly TimeSpan SeekStep = TimeSpan.FromSeconds(10);

    // Presses along the seek bar are sent once they rest.
    private static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(350);
    // How long what was set here (place, shuffle, repeat) is kept over an older answer.
    private static readonly TimeSpan KeepOwn = TimeSpan.FromSeconds(2);

    private readonly SpotifyClient _client;
    private readonly ISpotifyApp _app;
    private readonly string _pcName;
    private readonly Action<Action> _post;
    private readonly ILogger _log;
    private readonly string? _shelvesFile;
    private readonly Func<DateTime> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _sending = new(1, 1);

    private PressWait? _wait;
    private DateTime _readAt, _keepUntil;
    private int _seeking, _starting;
    private volatile int _signOuts;
    private string? _upNextFor;
    private CancellationTokenSource? _polling;

    public MusicSession(SpotifyClient client, ISpotifyApp app, string pcName, Action<Action> post, ILogger log, string? shelvesFile = null,
        Func<DateTime>? utcNow = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _client = client;
        _app = app;
        _pcName = pcName;
        _post = post;
        _log = log;
        _shelvesFile = shelvesFile;
        _now = utcNow ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
        Shelves = ReadKept() ?? SpotifyShelves.Empty;
    }

    public SpotifyClient Client => _client;
    public ILogger Log => _log;
    public bool SignedIn => _client.SignedIn;

    /// <summary>What plays or is paused, as the page shows it; null for nothing (or not known yet: <see cref="Known"/>).</summary>
    public SpotifyPlayback? Now { get; private set; }

    /// <summary>Spotify has answered at least once.</summary>
    public bool Known { get; private set; }

    /// <summary>The song after this one ("title · artist"), or null.</summary>
    public string? UpNext { get; private set; }

    public SpotifyShelves Shelves { get; private set; }

    /// <summary>The shelves have been read from Spotify since the start (they may be empty).</summary>
    public bool ShelvesRead { get; private set; }

    /// <summary>A tile was pressed and its music has not started yet (the app may be opening).</summary>
    public bool Starting => _starting > 0;

    /// <summary>Why Spotify could not be read, in words for the screen, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>What plays, the sign-in or the problem changed.</summary>
    public event Action? Changed;
    public event Action? ShelvesChanged;

    /// <summary>Something to tell the person (a press that could not be done).</summary>
    public event Action<string>? Said;

    /// <summary>The person pressed a music button here: the music is theirs from now on (the agent's music pause leaves it).</summary>
    public event Action? Pressed;

    /// <summary>Where the song is now, worked out between two answers.</summary>
    public TimeSpan Position
    {
        get
        {
            if (Now is not { } now) return TimeSpan.Zero;
            var at = now.Playing ? now.Progress + (_now() - _readAt) : now.Progress;
            return at > now.Duration ? now.Duration : at;
        }
    }

    // ---- reading ----

    /// <summary>The page is on screen: the shelves are read, and what plays is asked for until <see cref="Stop"/>.</summary>
    public void Start()
    {
        if (_polling is not null || !SignedIn) return;
        var ct = (_polling = new CancellationTokenSource()).Token;
        _ = PollAsync(ct);
        _ = LoadShelvesAsync();
    }

    /// <summary>Something else is in front (a game, the desk): the page is still there, but Spotify is not asked.</summary>
    public volatile bool Away;

    public void Stop()
    {
        _polling?.Cancel();
        _polling = null;
    }

    private async Task PollAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!Away) await RefreshAsync().ConfigureAwait(false);
            try { await _delay(_wait is null ? PollEvery : PollAfterPress, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task RefreshAsync()
    {
        if (!SignedIn) return;
        SpotifyPlayback? now = null;
        string? problem = null;
        int before = _signOuts;
        try { now = await _client.NowAsync().ConfigureAwait(false); }
        catch (Exception ex) when (Expected(ex)) { problem = Words(ex); }
        _post(() => { if (before == _signOuts) Take(now, problem); }); // not over a sign-out since
    }

    private void Take(SpotifyPlayback? now, string? problem)
    {
        if (problem is not null)
        {
            // Said once when it starts; what was shown stays (a moment without the internet).
            bool said = Problem == problem;
            Problem = problem;
            if (!said || !SignedIn) Changed?.Invoke();
            return;
        }
        var at = _now();
        if (_wait is { } wait)
        {
            switch (wait.Judge(now, at))
            {
                case PressSeen.Wait: return;
                case PressSeen.TimedOut: _log.Line("spotify: the press did not show in time; showing what Spotify says"); break;
            }
            _wait = null;
        }
        // What was just set here stands until Spotify has had time to say the same.
        if (at < _keepUntil && now is not null && Now is { } own && own.Uri == now.Uri)
            now = now with { Progress = Position, Shuffle = own.Shuffle, Repeat = own.Repeat };
        Problem = null;
        Known = true;
        Now = now;
        _readAt = at;
        if (now is null) { UpNext = null; _upNextFor = null; }
        else if (_upNextFor != now.Uri)
        {
            UpNext = null;
            _upNextFor = now.Uri;
            _ = ReadUpNextAsync(now.Uri);
        }
        Changed?.Invoke();
    }

    private async Task ReadUpNextAsync(string after)
    {
        string? next;
        try { next = await _client.UpNextAsync().ConfigureAwait(false); }
        catch (Exception ex) when (Expected(ex)) { return; } // a nicety: the page is whole without it
        _post(() => { if (_upNextFor == after) { UpNext = next; Changed?.Invoke(); } });
    }

    /// <summary>Playlists, recently played and liked songs; a shelf that cannot be read keeps what it had.</summary>
    public async Task LoadShelvesAsync()
    {
        if (!SignedIn) return;
        var old = Shelves;
        int before = _signOuts;
        var lists = _client.PlaylistsAsync();
        var recent = _client.RecentAsync();
        var liked = _client.LikedAsync();
        var read = new SpotifyShelves(await Or(lists, old.Playlists, "playlists").ConfigureAwait(false),
            await Or(recent, old.Recent, "recently played").ConfigureAwait(false), await Or(liked, old.Liked, "liked songs").ConfigureAwait(false));
        _post(() =>
        {
            if (!SignedIn || before != _signOuts) return;
            ShelvesRead = true;
            bool same = Same(read.Playlists, Shelves.Playlists) && Same(read.Recent, Shelves.Recent) && Same(read.Liked, Shelves.Liked);
            Shelves = read;
            if (!same) Keep(read);
            ShelvesChanged?.Invoke();
        });

        static bool Same(IReadOnlyList<SpotifyTile> a, IReadOnlyList<SpotifyTile> b) => a.SequenceEqual(b);
    }

    private async Task<IReadOnlyList<SpotifyTile>> Or(Task<IReadOnlyList<SpotifyTile>> read, IReadOnlyList<SpotifyTile> kept, string what)
    {
        try { return await read.ConfigureAwait(false); }
        catch (Exception ex) when (Expected(ex))
        {
            _log.Line($"spotify: {what} could not be read ({ex.Message}); keeping the last");
            return kept;
        }
    }

    private SpotifyShelves? ReadKept()
    {
        try { return _shelvesFile is not null && SignedIn && File.Exists(_shelvesFile) ? JsonSerializer.Deserialize<SpotifyShelves>(File.ReadAllText(_shelvesFile)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Keep(SpotifyShelves shelves)
    {
        if (_shelvesFile is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_shelvesFile)!);
            File.WriteAllText(_shelvesFile, JsonSerializer.Serialize(shelves));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Line($"spotify: the shelves could not be kept for next time ({ex.Message})"); }
    }

    /// <summary>Forgets the sign-in and what was read with it.</summary>
    public void SignOut()
    {
        Stop();
        _signOuts++;
        _client.SignOut();
        Forget();
        _log.Line("spotify: signed out on this PC");
        Changed?.Invoke();
        ShelvesChanged?.Invoke();
    }

    private void Forget()
    {
        Now = null;
        Known = ShelvesRead = false;
        Problem = UpNext = _upNextFor = null;
        _wait = null;
        Shelves = SpotifyShelves.Empty;
        try { if (_shelvesFile is not null) File.Delete(_shelvesFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"spotify: the kept shelves could not be removed ({ex.Message})"); }
    }

    // ---- the buttons ----

    public void PlayPause()
    {
        if (Now is not { } now) { _ = SendAsync("play", ct => ResumeHereAsync(ct)); return; }
        bool play = !now.Playing;
        Hold(now with { Playing = play, Progress = Position }, new PressWait(play, null, false, TimeSpan.Zero, _now() + PressWait.Limit));
        _ = SendAsync(play ? "play" : "pause", async ct =>
        {
            if (!play) { await _client.PauseAsync(ct).ConfigureAwait(false); return; }
            try { await _client.ResumeAsync(ct).ConfigureAwait(false); }
            catch (SpotifyHttpException ex) when (ex.Status == HttpStatusCode.NotFound) { await ResumeHereAsync(ct).ConfigureAwait(false); }
        });
    }

    public void Next()
    {
        if (Now is not { } now) return;
        _seeking++; // a seek still resting was for the song left now
        Hold(now, new PressWait(null, now.Uri, false, TimeSpan.Zero, _now() + PressWait.Limit));
        _ = SendAsync("next", _client.NextAsync);
    }

    public void Previous()
    {
        if (Now is not { } now) return;
        var at = Position;
        _seeking++;
        // Spotify starts the song again when it is further in than this: shown at once.
        Hold(at >= PressWait.RestartWithin ? now with { Progress = TimeSpan.Zero } : now, new PressWait(null, now.Uri, true, at, _now() + PressWait.Limit));
        _ = SendAsync("previous", _client.PreviousAsync);
    }

    /// <summary>The seek bar: back or on by a step; false at an end. Sent once the presses rest.</summary>
    public bool Seek(int direction)
    {
        if (Now is not { } now || now.Duration <= TimeSpan.Zero) return false;
        var from = Position;
        var to = from + direction * SeekStep;
        // Never past the end: that would be next, which has its own button.
        to = to < TimeSpan.Zero ? TimeSpan.Zero : to > now.Duration - TimeSpan.FromSeconds(1) ? from : to;
        if (to == from) return false;
        Own(now with { Progress = to });
        int turn = ++_seeking;
        var ends = _now() + (now.Duration - from);
        // Only to the song it was pressed on: not once another was started, nor after this one ended by itself.
        _ = SendAsync("seek", ct => _client.SeekAsync(to, ct),
            () => turn == _seeking && !Starting && Now?.Uri == now.Uri && (!now.Playing || _now() < ends));
        return true;
    }

    public void ToggleShuffle()
    {
        if (Now is not { } now) return;
        Own(now with { Shuffle = !now.Shuffle, Progress = Position });
        _ = SendThenUpNextAsync("shuffle", ct => _client.ShuffleAsync(!now.Shuffle, ct));
    }

    /// <summary>Repeat: off, the whole list, this song, off.</summary>
    public void NextRepeat()
    {
        if (Now is not { } now) return;
        var mode = now.Repeat switch { SpotifyRepeat.Off => SpotifyRepeat.Context, SpotifyRepeat.Context => SpotifyRepeat.Track, _ => SpotifyRepeat.Off };
        Own(now with { Repeat = mode, Progress = Position });
        _ = SendThenUpNextAsync("repeat", ct => _client.RepeatAsync(mode, ct));
    }

    // Shuffle and repeat change the song that comes next while this one plays on.
    private async Task SendThenUpNextAsync(string what, Func<CancellationToken, Task> send)
    {
        await SendAsync(what, send).ConfigureAwait(false);
        await _delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
        if (_upNextFor is { } after) await ReadUpNextAsync(after).ConfigureAwait(false);
    }

    /// <summary>Plays a playlist, an album or an artist on this PC, or one song.</summary>
    public Task PlayAsync(SpotifyTile tile, bool shuffle = false) => tile.Kind == SpotifyKind.Track
        ? PlaySongsAsync([tile], tile)
        : StartAsync(tile.Title, async (device, ct) =>
        {
            if (shuffle)
            {
                // Shuffle is the player's own setting, and it has none to set until it plays.
                await _client.PlayAsync(device, tile.Uri, null, null, ct).ConfigureAwait(false);
                await _client.ShuffleAsync(true, ct).ConfigureAwait(false);
            }
            else await _client.PlayAsync(device, tile.Uri, null, null, ct).ConfigureAwait(false);
        });

    /// <summary>A song of a playlist or an album: the list goes on after it.</summary>
    public Task PlayFromAsync(SpotifyTile list, SpotifyTile song) =>
        StartAsync(song.Title, (device, ct) => _client.PlayAsync(device, list.Uri, null, song.Uri, ct));

    /// <summary>Songs one after another, from <paramref name="first"/> (liked songs, search results: no list of Spotify's own to play).</summary>
    public Task PlaySongsAsync(IReadOnlyList<SpotifyTile> songs, SpotifyTile first) =>
        StartAsync(first.Title, (device, ct) => _client.PlayAsync(device, null, [.. songs.SkipWhile(s => s.Uri != first.Uri).Select(s => s.Uri)], null, ct));

    /// <summary>Moves what plays to another speaker.</summary>
    public Task MoveToAsync(SpotifyDevice device) =>
        device.Id is { } id ? SendAsync("move to another speaker", ct => _client.TransferAsync(id, play: Now?.Playing ?? true, ct)) : Task.CompletedTask;

    /// <summary>The speakers Spotify knows now; none when it cannot be asked.</summary>
    public async Task<IReadOnlyList<SpotifyDevice>> DevicesAsync()
    {
        try { return [.. (await _client.DevicesAsync().ConfigureAwait(false)).Where(d => d is { Id: not null, Restricted: false })]; }
        catch (Exception ex) when (Expected(ex)) { _log.Line($"spotify: the speakers could not be read ({ex.Message})"); return []; }
    }

    public bool IsThisPc(SpotifyDevice d) => d.IsComputer && (string.Equals(d.Name, _pcName, StringComparison.OrdinalIgnoreCase)
        // Windows' short name of a PC stops at 15 characters; Spotify may show the whole one.
        || (_pcName.Length == ShortNameMax && d.Name.StartsWith(_pcName, StringComparison.OrdinalIgnoreCase)));

    private const int ShortNameMax = 15;

    private async Task StartAsync(string title, Func<string, CancellationToken, Task> play)
    {
        _seeking++;
        _starting++;
        Changed?.Invoke();
        try
        {
            await SendAsync("start music", async ct =>
            {
                await play(await ThisPcAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                _log.Line("spotify: playing on this PC");
            }).ConfigureAwait(false);
        }
        finally // whatever went wrong, "Starting" never stays
        {
            _post(() =>
            {
                _starting--;
                _keepUntil = default;
                _wait = null;
                Changed?.Invoke();
            });
        }
        // The new song shows about a second after Spotify took the request.
        await _delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    private async Task ResumeHereAsync(CancellationToken ct) =>
        await _client.TransferAsync(await ThisPcAsync(ct).ConfigureAwait(false), play: true, ct).ConfigureAwait(false);

    /// <summary>This PC as a speaker of Spotify's; its app is started when it is closed.</summary>
    private async Task<string> ThisPcAsync(CancellationToken ct)
    {
        var until = _now() + AppStartLimit;
        bool started = false;
        while (true)
        {
            var devices = await _client.DevicesAsync(ct).ConfigureAwait(false);
            // Its whole name first: a longer one that starts the same may be another PC's.
            if ((devices.FirstOrDefault(d => IsThisPc(d) && string.Equals(d.Name, _pcName, StringComparison.OrdinalIgnoreCase)) ?? devices.FirstOrDefault(IsThisPc)) is { Id: { } id }) return id;
            if (!started)
            {
                started = true;
                if (!_app.Installed) throw new MusicException("Spotify's app is not on this PC. Install it from spotify.com and sign in to it once.");
                if (!_app.Running && !_app.Start()) throw new MusicException("Spotify's app could not be opened. Open it once at the desk and try again.");
            }
            if (_now() >= until)
            {
                _log.Warn($"spotify: this PC did not show up as a speaker within {AppStartLimit.TotalSeconds:0} s; {devices.Count} other(s) did");
                throw new MusicException("Spotify's app did not answer. Check at the desk that it is signed in to the same account.");
            }
            await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
    }

    // ---- sending ----

    private void Hold(SpotifyPlayback shown, PressWait wait)
    {
        _wait = wait;
        Own(shown);
    }

    // Shown at once, and kept over answers older than it.
    private void Own(SpotifyPlayback shown)
    {
        Now = shown;
        _readAt = _now();
        _keepUntil = _readAt + KeepOwn;
        Changed?.Invoke();
    }

    /// <summary>One press at a time, in order. <paramref name="stillWanted"/>: waits a moment, and is left out when a newer press took its place.</summary>
    private async Task SendAsync(string what, Func<CancellationToken, Task> send, Func<bool>? stillWanted = null)
    {
        Pressed?.Invoke();
        if (stillWanted is not null)
        {
            await _delay(Rest, CancellationToken.None).ConfigureAwait(false);
            if (!stillWanted()) return;
        }
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            // Again after the wait: what was sent before it may have changed the song.
            if (stillWanted?.Invoke() == false) return;
            await send(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (Expected(ex) || ex is MusicException)
        {
            _log.Warn($"spotify: {what} failed: {ex.Message}");
            string words = Words(ex);
            _post(() =>
            {
                _wait = null;
                _keepUntil = default;
                Said?.Invoke(words);
                Changed?.Invoke();
            });
        }
        finally { _sending.Release(); }
    }

    private sealed class MusicException(string message) : Exception(message);

    internal static bool Expected(Exception ex) =>
        ex is SpotifyHttpException or SpotifySignedOutException or HttpRequestException or OperationCanceledException or JsonException or IOException;

    /// <summary>What went wrong, in words for the screen.</summary>
    public static string Words(Exception ex) => ex switch
    {
        MusicException => ex.Message,
        SpotifySignedOutException => "Spotify signed this PC out. Sign in again to go on.",
        SpotifyHttpException { Reason: "PREMIUM_REQUIRED" } => "Spotify lets apps play music on Premium accounts only.",
        SpotifyHttpException { Status: HttpStatusCode.Forbidden } => "Spotify does not allow that right now.",
        SpotifyHttpException { Status: HttpStatusCode.TooManyRequests } => "Spotify asks for a short pause. Try again in a minute.",
        SpotifyHttpException { Status: HttpStatusCode.NotFound } => "Nothing is playing to control. Pick something below.",
        SpotifyHttpException => "Spotify has a problem right now. Try again in a moment.",
        _ => "Spotify could not be reached. Check the internet connection.",
    };
}
