using Windows.Win32;

namespace Couch.Platform.Windows.Desktop;

/// <summary>
/// One desk settings window at a time, brought to the front from the tray (Brand.SettingsWindowSignal).
/// The window owns two named events; the tray (or a second Maru.exe --settings-window) sets one
/// and the window comes forward, on Updates for the second. Windows lets only the program the
/// person just used move the focus, so the signalling side first allows any process to take it
/// (AllowSetForegroundWindow; the tray was just clicked, so it may).
/// </summary>
public sealed class SettingsWindowSignal : IDisposable
{
    private readonly EventWaitHandle _show, _updates;
    private readonly CancellationTokenSource _stop = new();

    private SettingsWindowSignal(EventWaitHandle show, EventWaitHandle updates)
    {
        _show = show;
        _updates = updates;
    }

    /// <summary>
    /// Asks an open settings window to come forward (on Updates when <paramref name="updates"/>).
    /// False when no window is open (the caller starts one).
    /// </summary>
    public static bool TrySignal(bool updates)
    {
        string name = updates ? Couch.Core.TestInstance.Isolate(Couch.Core.Brand.SettingsWindowUpdatesSignal) : Couch.Core.TestInstance.Isolate(Couch.Core.Brand.SettingsWindowSignal);
        if (!EventWaitHandle.TryOpenExisting(name, out var e)) return false;
        using (e)
        {
            AllowAnyToComeForward();
            e.Set();
        }
        return true;
    }

    /// <summary>Lets the window the signal wakes take the focus from this program.</summary>
    public static void AllowAnyToComeForward()
    {
        // ASFW_ANY: (DWORD)-1. Harmless when this program may not give the focus away.
        try { PInvoke.AllowSetForegroundWindow(uint.MaxValue); } catch (EntryPointNotFoundException) { }
    }

    /// <summary>
    /// Claims the signals for this window, or returns null when another settings window has them
    /// (signal it with TrySignal and close).
    /// </summary>
    public static SettingsWindowSignal? Claim()
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, Couch.Core.TestInstance.Isolate(Couch.Core.Brand.SettingsWindowSignal), out bool first);
        if (!first) { show.Dispose(); return null; }
        var updates = new EventWaitHandle(false, EventResetMode.AutoReset, Couch.Core.TestInstance.Isolate(Couch.Core.Brand.SettingsWindowUpdatesSignal));
        return new SettingsWindowSignal(show, updates);
    }

    /// <summary>Calls <paramref name="signalled"/> (true: on Updates) on a background thread each time the tray asks.</summary>
    public void Listen(Action<bool> signalled)
    {
        new Thread(() =>
        {
            var handles = new WaitHandle[] { _show, _updates, _stop.Token.WaitHandle };
            while (true)
            {
                int which = WaitHandle.WaitAny(handles);
                if (which == 2) return;
                signalled(which == 1);
            }
        }) { IsBackground = true, Name = "settings window signal" }.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _show.Dispose();
        _updates.Dispose();
    }
}
