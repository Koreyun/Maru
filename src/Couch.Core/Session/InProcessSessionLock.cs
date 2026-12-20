using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Session;

/// <summary>
/// A session lock for one process (tests, and anything that does not need the system-wide
/// one). Same behaviour as the prototype's mutex: wait up to the timeout, then carry on.
/// </summary>
public sealed class InProcessSessionLock(ILogger log) : ISessionLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IDisposable Acquire(TimeSpan timeout)
    {
        if (_gate.Wait(timeout)) return new Releaser(_gate);
        log.Warn($"lock: still held after {timeout.TotalSeconds:0} s; carrying on without it");
        return new Releaser(null);
    }

    private sealed class Releaser(SemaphoreSlim? gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
