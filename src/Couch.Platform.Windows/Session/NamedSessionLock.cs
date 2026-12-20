using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;

namespace Couch.Platform.Windows.Session;

/// <summary>
/// The session lock across every maru-agent process (tray, watcher, manual runs), as the
/// prototype's Local\CouchModeLock mutex was. Its own name, so it never waits on the old
/// script. Like the script, it waits up to the timeout and then carries on (logged), and an
/// abandoned lock (a process that died holding it) counts as acquired.
/// Enter and Leave run start to finish on one thread, which a mutex needs.
/// </summary>
public sealed class NamedSessionLock(ILogger log) : ISessionLock
{
    private readonly Mutex _mutex = new(false, Couch.Core.TestInstance.Isolate(Couch.Core.Brand.SessionMutex));

    public IDisposable Acquire(TimeSpan timeout)
    {
        bool owned;
        try { owned = _mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned) log.Warn($"lock: still held after {timeout.TotalSeconds:0} s; carrying on without it");
        return new Releaser(owned ? _mutex : null);
    }

    private sealed class Releaser(Mutex? mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;
        public void Dispose()
        {
            var m = Interlocked.Exchange(ref _mutex, null);
            try { m?.ReleaseMutex(); } catch { }
        }
    }
}
