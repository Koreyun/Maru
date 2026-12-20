using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;

namespace Couch.Platform.Windows.Input;

/// <summary>
/// Waits a few milliseconds and means it: Windows' high-resolution timer (Windows 10 1803 and
/// later). An ordinary sleep comes round with the system clock, every 15.6 ms. It changes no
/// system-wide timer setting. For one thread; used by the controller reader.
/// </summary>
public sealed class PreciseWait : IDisposable
{
    private const uint TimerAllAccess = 0x1F0003;
    private readonly SafeFileHandle _timer;

    public PreciseWait()
    {
        _timer = PInvoke.CreateWaitableTimerEx(null, null, PInvoke.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            TimerAllAccess);
        if (_timer.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public unsafe void Wait(TimeSpan time)
    {
        long due = -time.Ticks; // negative: from now, in 100 ns steps, as TimeSpan counts
        if (!PInvoke.SetWaitableTimer(_timer, in due, 0, null, null, false)) throw new Win32Exception(Marshal.GetLastWin32Error());
        PInvoke.WaitForSingleObject(_timer, 1000);
    }

    public void Dispose() => _timer.Dispose();
}
