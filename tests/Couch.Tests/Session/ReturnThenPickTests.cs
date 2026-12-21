using Couch.Core.Session;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>
/// Return home, then at once another pick in Ondol (transit cut C): the new couch session no
/// longer waits for the leave's windows recheck and its last settles, and it keeps the window list
/// the leave just put back, so a window that shrinks late cannot become "the desk".
/// </summary>
public class ReturnThenPickTests : SessionTestBase
{
    public ReturnThenPickTests() => HaveTvSnapshotFromThisBoot();

    [Fact]
    public async Task A_pick_during_the_leave_cuts_its_waits_and_keeps_the_desks_window_list()
    {
        var session = W.Session();
        session.Enter();
        Task<bool>? again = null;
        DateTime? recheckFrom = null;
        W.Clock.OnSleep = now =>
        {
            // The windows are back and the recheck has begun: the TV asks for something else.
            if (again is null && W.LogLines().Any(l => l.StartsWith("windows: put ")))
            {
                recheckFrom = now;
                again = Task.Run(session.Enter);
                // Until it is waiting for the leave's lock (200 ms was not always enough on a busy PC).
                var waiting = typeof(CouchSession).GetField("_entersWaiting", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                Assert.True(SpinWait.SpinUntil(() => (int)waiting.GetValue(session)! > 0, TimeSpan.FromSeconds(30)));
            }
        };
        var start = W.Clock.UtcNow;
        Assert.True(session.Leave(closeFrontend: true));
        var leftAt = W.Clock.UtcNow;
        W.Clock.OnSleep = null;
        Assert.True(await again!.WaitAsync(TimeSpan.FromSeconds(10)));

        var log = W.LogLines();
        Assert.Contains(log, l => l.StartsWith("windows: couch mode is asked for again; the recheck is skipped"));
        Assert.Contains("leave: couch mode is asked for again; the last settle is cut short", log);
        Assert.Contains("windows: couch mode again right after leaving; keeping the list the leave just put back", log);
        Assert.DoesNotContain(log, l => l.StartsWith("windows: still where they were"));
        // The 3 s recheck and the 1.2 s settle are gone from the leave's own time.
        Assert.True(leftAt - recheckFrom!.Value < TimeSpan.FromSeconds(1), $"the leave went on {(leftAt - recheckFrom.Value).TotalSeconds:0.0} s after the pick");
        Assert.True(State.Couch);
    }

    [Fact]
    public void A_leave_with_no_pick_waiting_still_rechecks_and_settles()
    {
        var session = W.Session();
        session.Enter();
        session.Leave(closeFrontend: true);
        Assert.Contains(W.LogLines(), l => l.StartsWith("windows: still where they were"));
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("asked for again"));
    }
}
