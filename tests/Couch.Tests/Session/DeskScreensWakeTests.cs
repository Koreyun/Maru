namespace Couch.Tests.Session;

/// <summary>
/// the owner, 2026-11-20: his AOC sometimes stayed dark after Return to desk, though Windows had it
/// in use again. Leaving couch mode nudges the mouse once the desk's screens are back, as
/// entering does, so a screen Windows turned off while the TV was the only one wakes.
/// </summary>
public class DeskScreensWakeTests : SessionTestBase
{
    [Fact]
    public void Leaving_wakes_the_desk_screens_after_they_are_restored()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        int before = W.Journal.Count;
        Assert.True(session.Leave(true));
        var leave = W.Journal.Skip(before).ToList();
        int restored = leave.FindIndex(l => l.StartsWith("hw: restore "));
        int woke = leave.FindIndex(restored + 1, l => l == "hw: wake display");
        Assert.True(restored >= 0, "the desk's screens are restored");
        Assert.True(woke > restored, "the screens are woken after they are back");
        Assert.Contains(W.LogLines(), l => l.Contains("leave: screens: nudged the mouse"));
    }
}
