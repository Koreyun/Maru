namespace Couch.Core.Audio;

/// <summary>
/// Counts each app's plays (its playback becoming Playing) for MusicPause, by the app's id, across
/// the app's session objects: when an app relaunches (Spotify mid-game) Windows gives it a new
/// session, and the handler must move to it or a play by hand afterwards is missed. Each
/// <see cref="Sync"/> moves the handler to any session object not seen before for its id (the old
/// one is unsubscribed) and keeps the count. Safe when the platform hands out a new wrapper for the
/// same session on every list: the handler moves, nothing is subscribed twice.
/// </summary>
/// <param name="subscribe">Subscribes to a session's plays; the result unsubscribes.</param>
public sealed class PlayCounter<TSession>(Func<TSession, Action, IDisposable> subscribe) where TSession : class
{
    private sealed class Entry
    {
        public long Plays;
        public TSession? Session;
        public IDisposable? Subscription;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);

    /// <summary>The app's plays counted so far (0 for one never seen).</summary>
    public long Plays(string id)
    {
        lock (_gate) return _byId.TryGetValue(id, out var e) ? Interlocked.Read(ref e.Plays) : 0;
    }

    /// <summary>The sessions listed now: each id's handler is on its current session object.</summary>
    public void Sync(IEnumerable<(string Id, TSession Session)> now)
    {
        lock (_gate)
        {
            foreach (var (id, session) in now)
            {
                if (!_byId.TryGetValue(id, out var e)) _byId[id] = e = new Entry();
                if (ReferenceEquals(e.Session, session)) continue;
                e.Subscription?.Dispose();
                e.Session = session;
                var entry = e;
                e.Subscription = subscribe(session, () => Interlocked.Increment(ref entry.Plays));
            }
        }
    }
}
