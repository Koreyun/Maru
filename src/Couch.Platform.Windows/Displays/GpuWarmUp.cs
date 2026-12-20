using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// Wakes the graphics card's driver early (setting ShellWarmGpuAtStart): on a worker, makes one
/// Direct3D 11 device on the default hardware adapter and lets it go at once. The driver loads and
/// sets itself up for the process (about 300 ms on the desk PC), so the renderer's own first device,
/// made later on the interface thread, comes ready far sooner. Nothing is drawn, shown or changed
/// on any screen; the device is never used.
/// </summary>
public static class GpuWarmUp
{
    private const int HardwareDriver = 1;          // D3D_DRIVER_TYPE_HARDWARE
    private const uint BgraSupport = 0x20;         // D3D11_CREATE_DEVICE_BGRA_SUPPORT, as the renderer asks
    private const uint SdkVersion = 7;             // D3D11_SDK_VERSION

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint featureLevels, uint levelCount,
        uint sdkVersion, out nint device, out int featureLevel, out nint context);

    /// <summary>
    /// Starts the warm-up on its own background thread and returns at once. <paramref name="done"/>
    /// is called on that thread with the time it took and whether a device was made (false: the
    /// renderer will find its own way, as without the warm-up).
    /// </summary>
    public static void Start(Action<TimeSpan, bool> done) => Start(MakeAndLetGo, done);

    /// <summary>
    /// As <see cref="Start(Action{TimeSpan, bool})"/> with the device's making given (tests).
    /// Nothing that goes wrong on the worker may end the program: it starts before the crash
    /// handlers are in place (Program.Main), so an exception there closed the shell before its
    /// first frame with no report. Any exception counts as "no device made", and one from
    /// <paramref name="done"/> is let go too (it only sets a mark for the log).
    /// </summary>
    public static void Start(Func<bool> makeDevice, Action<TimeSpan, bool> done)
    {
        var thread = new Thread(() =>
        {
            var clock = Stopwatch.StartNew();
            bool made = false;
            try { made = makeDevice(); }
            catch (Exception) { } // no graphics card, a driver mid-reset, a remote session: the renderer finds its own way
            try { done(clock.Elapsed, made); }
            catch (Exception) { }
        })
        { IsBackground = true, Name = "gpu warm-up", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    private static bool MakeAndLetGo()
    {
        int hr = D3D11CreateDevice(0, HardwareDriver, 0, BgraSupport, 0, 0, SdkVersion, out nint device, out _, out nint context);
        if (context != 0) Marshal.Release(context);
        if (device != 0) Marshal.Release(device);
        return hr >= 0;
    }
}
