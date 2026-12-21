namespace Couch.Tests.Session;

/// <summary>
/// TV checks 2026-11-19, 14:49: "Return home", then at once a film from Ondol. The agent waited
/// for the desk and started couch mode again, but the frontend watcher had decided "frontend
/// closed -> desk" about the old session while the lock was held; once it got the lock it ended
/// the new session three seconds into the film. A desk request about an older session now does nothing.
/// </summary>
public class StaleLeaveTests : SessionTestBase
{
    [Fact]
    public void A_desk_request_about_an_older_session_leaves_the_new_one_alone()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        long first = session.State.Load().CouchSinceTicks;
        session.Leave(true);
        W.Clock.Advance(TimeSpan.FromSeconds(10));
        session.Enter();
        Assert.NotEqual(first, session.State.Load().CouchSinceTicks);

        Assert.False(session.Leave(false, onlyIfCouchSince: first));
        Assert.True(session.State.Load().Couch);
        Assert.Contains(W.LogLines(), l => l.Contains("a newer couch session started"));
    }

    [Fact]
    public void A_desk_request_about_the_session_on_now_leaves_as_before()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        long now = session.State.Load().CouchSinceTicks;
        Assert.True(session.Leave(false, onlyIfCouchSince: now));
        Assert.False(session.State.Load().Couch);
    }
}
