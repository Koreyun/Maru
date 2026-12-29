using System.Runtime.InteropServices;
using Couch.Platform.Windows.Quiet;

namespace Couch.Tests.Platform;

/// <summary>The real power request. It only leaves the screens on for the moment the test runs.</summary>
public class WindowsScreenAwakeTests
{
    [Fact]
    public void While_held_Windows_counts_the_display_as_required()
    {
        var awake = new WindowsScreenAwake();
        awake.Hold(false); // nothing asked yet: nothing to take back
        awake.Hold(true);
        try { Assert.True((ExecutionState() & 0x2) != 0); } // ES_DISPLAY_REQUIRED
        finally { awake.Hold(false); }
    }

    private static uint ExecutionState()
    {
        Assert.Equal(0u, CallNtPowerInformation(16, 0, 0, out uint state, 4)); // SystemExecutionState
        return state;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, nint input, uint inputSize, out uint output, uint outputSize);
}
