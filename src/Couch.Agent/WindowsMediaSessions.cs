using System.Runtime.Versioning;
using Couch.Core.Audio;
using Windows.Media.Control;

namespace Couch.Agent;

/// <summary>
/// Windows' own media sessions (the ones its volume flyout lists: Spotify, a browser, a music
/// player), through GlobalSystemMediaTransportControlsSessionManager. List, pause and play only;
/// nothing else of any app is touched. Each app's plays are counted (Core PlayCounter), so
/// MusicPause can tell someone played it after Maru's pause; the handler follows an app that
/// relaunches (SessionsChanged, and every list). Here rather than in Platform.Windows because only
/// the agent is built against the Windows SDK projection (its target framework names Windows 10 1809).
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
public sealed class WindowsMediaSessions : IMediaSessions
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    // Only a change to Playing counts: a pause arrives late or twice (Spotify), and a browser
    // reports tab focus and new metadata; none of those is someone playing it.
    private readonly PlayCounter<GlobalSystemMediaTransportControlsSession> _plays = new((session, onPlay) =>
    {
        void Handler(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs _)
        {
            if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) onPlay();
        }
        session.PlaybackInfoChanged += Handler;
        return new Unsubscribe(() => session.PlaybackInfoChanged -= Handler);
    });

    private sealed class Unsubscribe(Action undo) : IDisposable { public void Dispose() => undo(); }

    private async Task<GlobalSystemMediaTransportControlsSessionManager> Manager()
    {
        if (_manager is { } m) return m;
        m = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        // An app that relaunched (Spotify mid-game) has a new session: the handler moves to it at once.
        m.SessionsChanged += (manager, _) => { try { Sync(manager); } catch { /* the next list syncs again */ } };
        _manager = m;
        Sync(m);
        return m;
    }

    private void Sync(GlobalSystemMediaTransportControlsSessionManager m) =>
        _plays.Sync(m.GetSessions().Select(s => (s.SourceAppUserModelId, s)));

    public async Task<IReadOnlyList<MediaSessionInfo>> ListAsync()
    {
        var m = await Manager();
        var sessions = m.GetSessions();
        _plays.Sync(sessions.Select(s => (s.SourceAppUserModelId, s)));
        return [.. sessions.Select(s => new MediaSessionInfo(s.SourceAppUserModelId,
            s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            _plays.Plays(s.SourceAppUserModelId)))];
    }

    public async Task<bool> PauseAsync(string id) => Find(await Manager(), id) is { } s && await s.TryPauseAsync();

    public async Task<bool> PlayAsync(string id) => Find(await Manager(), id) is { } s && await s.TryPlayAsync();

    private static GlobalSystemMediaTransportControlsSession? Find(GlobalSystemMediaTransportControlsSessionManager m, string id) =>
        m.GetSessions().FirstOrDefault(s => string.Equals(s.SourceAppUserModelId, id, StringComparison.Ordinal));
}
