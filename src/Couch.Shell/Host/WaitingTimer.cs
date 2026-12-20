using System;
using Avalonia.Threading;

namespace Couch.Shell.Host;

/// <summary>
/// A timer that waits for Start. DispatcherTimer's constructor with a callback starts at once,
/// which two timers made to run only now and then did not expect: one looked at the front window 20
/// times a second from the start of the shell, one read Steam every 5 s on a PC without Steam.
/// </summary>
public static class WaitingTimer
{
    public static DispatcherTimer Every(TimeSpan interval, DispatcherPriority priority, Action tick)
    {
        var timer = new DispatcherTimer(priority) { Interval = interval };
        timer.Tick += (_, _) => tick();
        return timer;
    }
}
