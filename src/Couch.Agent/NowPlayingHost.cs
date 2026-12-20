using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Couch.Core.Audio;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Windows.Media.Control;

namespace Couch.Agent;

/// <summary>
/// Now playing in the quick menu (agent side): reads Windows' media sessions (GSMTC, here, never
/// on the shell's interface thread) and answers the shell's NowPlayingRequest with what plays, its
/// picture copied to cache\now-playing (once a song, a few kept). The music buttons (MediaControl)
/// press play/pause or next on that session, then say what plays now; a dry run (not live, desk
/// simulation) only logs them. Maru's own sessions are never shown.
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
public sealed class NowPlayingHost(AgentHost host, Func<IpcMessage, Task> send, Action<string>? tookOver = null)
{
    private static readonly string[] Own = [Couch.Core.Brand.ShellProcess, Couch.Core.Brand.AgentProcess];
    private const int ArtKept = 12;
    private const ulong ArtMostBytes = 4 << 20;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private readonly SemaphoreSlim _one = new(1, 1);

    private string ArtDirectory => Path.Combine(host.Files.Directory, "cache", "now-playing");

    public async Task Handle(IpcMessage m)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            switch (m)
            {
                case NowPlayingRequest r:
                    await send(new NowPlayingStatus(await Read(r.Shown).ConfigureAwait(false))).ConfigureAwait(false);
                    break;
                case MediaControl c:
                    if (!await Control(c).ConfigureAwait(false)) { await send(new NowPlayingStatus(await Read(c.SessionId).ConfigureAwait(false))).ConfigureAwait(false); break; }
                    // A session Maru paused for a game is the person's now: it is not played again at the game's end.
                    tookOver?.Invoke(c.SessionId);
                    await Task.Delay(350).ConfigureAwait(false); // the app takes a moment to say its new state
                    var after = await Read(c.SessionId).ConfigureAwait(false);
                    host.Log.Line($"now playing: after {c.Action} in {NowPlayingWords.App(c.SessionId)}: " +
                        (after is null ? "the session has gone" : $"playing after: {after.Playing}"));
                    await send(new NowPlayingStatus(after)).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) { host.Log.Line($"now playing: {m.GetType().Name} failed ({ex.GetType().Name}: {ex.Message})"); }
        finally { _one.Release(); }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager> Manager() =>
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

    private static bool IsOwn(GlobalSystemMediaTransportControlsSession s) =>
        Own.Any(o => s.SourceAppUserModelId.Contains(o, StringComparison.OrdinalIgnoreCase));

    private static bool Plays(GlobalSystemMediaTransportControlsSession s) =>
        s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    /// <summary>
    /// What to show: the one already shown (<paramref name="shown"/>) while it exists, paused or not,
    /// so pausing it in the menu does not take it away; else Windows' current session if it plays,
    /// else another that plays. Null when nothing plays and nothing was shown.
    /// </summary>
    private async Task<NowPlaying?> Read(string? shown)
    {
        var m = await Manager();
        var sessions = m.GetSessions().Where(s => !IsOwn(s)).ToList();
        var current = m.GetCurrentSession();
        var pick = sessions.FirstOrDefault(s => shown is not null && s.SourceAppUserModelId == shown)
            ?? (current is not null && !IsOwn(current) && Plays(current) ? current : null)
            ?? sessions.FirstOrDefault(Plays);
        if (pick is null) return null;
        string id = pick.SourceAppUserModelId, app = NowPlayingWords.App(id);
        string? title = null, artist = null, art = null;
        try
        {
            var props = await pick.TryGetMediaPropertiesAsync();
            title = props?.Title;
            artist = props?.Artist;
            if (props?.Thumbnail is { } thumb) art = await KeepArt(thumb, id + "|" + title + "|" + artist).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { host.Log.Line($"now playing: {app}'s details could not be read ({ex.Message})"); }
        var controls = pick.GetPlaybackInfo()?.Controls;
        return new NowPlaying(id, NowPlayingWords.Title(title, app), NowPlayingWords.Artist(artist), app, Plays(pick), art,
            CanNext: controls?.IsNextEnabled == true, CanPrevious: controls?.IsPreviousEnabled == true);
    }

    /// <summary>The session's picture as a file on this PC (made once per song); past <see cref="ArtKept"/> the oldest go.</summary>
    private async Task<string?> KeepArt(Windows.Storage.Streams.IRandomAccessStreamReference thumb, string key)
    {
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant() + ".img";
        string file = Path.Combine(ArtDirectory, name);
        if (File.Exists(file)) return file;
        Directory.CreateDirectory(ArtDirectory);
        using var stream = await thumb.OpenReadAsync();
        if (stream.Size == 0 || stream.Size > ArtMostBytes) return null;
        string temp = file + ".part";
        using (var input = stream.AsStreamForRead())
        await using (var output = File.Create(temp))
            await input.CopyToAsync(output).ConfigureAwait(false);
        File.Move(temp, file, overwrite: true);
        foreach (var old in new DirectoryInfo(ArtDirectory).GetFiles("*.img").OrderByDescending(f => f.LastWriteTimeUtc).Skip(ArtKept))
            try { old.Delete(); } catch (IOException) { }
        return file;
    }

    /// <summary>Presses the button; true when it was pressed (not a dry run, not refused), so the session is the person's.</summary>
    private async Task<bool> Control(MediaControl c)
    {
        string app = NowPlayingWords.App(c.SessionId);
        if (!MediaActions.Known(c.Action)) { host.Log.Line($"now playing: unknown music button '{c.Action}'; nothing done"); return false; }
        var m = await Manager();
        var s = m.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId == c.SessionId && !IsOwn(x));
        if (s is null) { host.Log.Line($"now playing: {c.Action} in {app}: that session has gone; nothing done"); return false; }
        bool before = Plays(s);
        if (!host.Live || host.DeskSimulation) { host.Log.Line($"dry-run: would press {c.Action} in {app} (playing before: {before})"); return false; }
        bool ok = c.Action switch
        {
            MediaActions.Next => await s.TrySkipNextAsync(),
            MediaActions.Previous => await s.TrySkipPreviousAsync(),
            _ => await s.TryTogglePlayPauseAsync(),
        };
        host.Log.Line($"now playing: {c.Action} in {app}: playing before: {before}; {(ok ? "done" : "it refused")}");
        return ok;
    }
}
