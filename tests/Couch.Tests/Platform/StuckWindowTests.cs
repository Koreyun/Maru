using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Platform.Windows.Desktop;

namespace Couch.Tests.Platform;

/// <summary>A program that does not answer must not hold up putting the other windows back.</summary>
[SupportedOSPlatform("windows10.0.17763")]
public class StuckWindowTests
{
    [Fact]
    public void A_window_that_does_not_answer_is_passed_over()
    {
        nint window = 0;
        using var made = new ManualResetEventSlim();
        using var end = new ManualResetEventSlim();
        // Its thread never reads its messages. Off every screen, not in the taskbar, never in front.
        var owner = new Thread(() =>
        {
            window = CreateWindowExW(0x08000080, "Static", "Maru stuck window test", 0x80000000, -32000, -32000, 40, 40, 0, 0, 0, 0);
            made.Set();
            end.Wait();
            DestroyWindow(window);
        }) { IsBackground = true };
        owner.Start();
        try
        {
            made.Wait();
            Assert.NotEqual(0, window);
            var desktop = new WindowsDesktop();
            int put = -1;
            var back = new Thread(() => put = desktop.RestoreWindows([$"{window}|1|-32000|-32000|-31950|-31950"])) { IsBackground = true };
            back.Start();
            Assert.True(back.Join(TimeSpan.FromSeconds(20)), "still waiting on the stuck window");
            Assert.Equal(0, put);
            Assert.Contains(Environment.ProcessId.ToString(), Assert.Single(desktop.NotAnswering));
        }
        finally { end.Set(); owner.Join(TimeSpan.FromSeconds(5)); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);
}
