using Couch.Core.Session;

namespace Couch.Platform.Windows.Session;

/// <summary>
/// One full-screen Maru.exe at a time (Core ShellInstance): the first
/// shell holds a named mutex and listens on a named event; a second start sets the event (the
/// first comes to the front) and ends. The mutex is let go before a crashed shell starts itself
/// again, so the new one can take it.
/// </summary>
public sealed class ShellInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly CancellationTokenSource _stop = new();
    private bool _released;

    private ShellInstanceGuard(Mutex mutex, EventWaitHandle show)
    {
        _mutex = mutex;
        _show = show;
    }

    /// <summary>The guard for this shell, or null when another full-screen shell already runs (it was asked to come forward).</summary>
    public static ShellInstanceGuard? Claim(string? instance, TimeSpan wait)
    {
        var mutex = new Mutex(false, ShellInstance.MutexName(instance));
        bool owned;
        try { owned = mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { owned = true; } // a shell that crashed holding it
        if (!owned)
        {
            mutex.Dispose();
            Signal(instance);
            return null;
        }
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShellInstance.SignalName(instance));
        return new ShellInstanceGuard(mutex, show);
    }

    /// <summary>Asks the running shell to come forward (it may take the focus from this program).</summary>
    public static bool Signal(string? instance)
    {
        if (!EventWaitHandle.TryOpenExisting(ShellInstance.SignalName(instance), out var e)) return false;
        using (e)
        {
            Desktop.SettingsWindowSignal.AllowAnyToComeForward();
            e.Set();
        }
        return true;
    }

    /// <summary>Calls <paramref name="signalled"/> on a background thread each time a second start asks.</summary>
    public void Listen(Action signalled)
    {
        new Thread(() =>
        {
            var handles = new WaitHandle[] { _show, _stop.Token.WaitHandle };
            while (WaitHandle.WaitAny(handles) == 0) signalled();
        }) { IsBackground = true, Name = "shell instance signal" }.Start();
    }

    /// <summary>Lets go of the mutex (on the thread that claimed it) so a restarted shell can take it.</summary>
    public void Release()
    {
        if (_released) return;
        _released = true;
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } // not owned by this thread
    }

    public void Dispose()
    {
        _stop.Cancel();
        Release();
        _mutex.Dispose();
        _show.Dispose();
    }
}
