using System.Runtime.InteropServices;

namespace Couch.Tests.Performance;

/// <summary>
/// The CPU time the calling thread has used (Windows' GetThreadTimes: user plus kernel). A
/// budget on the interface thread's own work: unlike a stopwatch, it does not grow when other
/// programs (a build, the other test classes) take the processor away, so the budgets that use it
/// hold under a full parallel run. Windows counts it in scheduler ticks (about 15.6 ms), so a
/// budget measures enough work to be well over one tick, or is set with a tick to spare.
/// </summary>
internal static class ThreadCpu
{
    /// <summary>One scheduler tick: the counter's step.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(15.625);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, out long creation, out long exit, out long kernel, out long user);

    public static TimeSpan Now()
    {
        if (!GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user))
            throw new InvalidOperationException("GetThreadTimes failed: " + Marshal.GetLastWin32Error());
        return TimeSpan.FromTicks(kernel + user); // both in 100 ns units, as TimeSpan's ticks
    }

    /// <summary>Starts a measurement of this thread's CPU time; read <see cref="Meter.Elapsed"/> on the same thread.</summary>
    public static Meter Start() => new(Now());

    public sealed class Meter(TimeSpan from)
    {
        private TimeSpan _from = from;

        public TimeSpan Elapsed => Now() - _from;

        public void Restart() => _from = Now();
    }
}
