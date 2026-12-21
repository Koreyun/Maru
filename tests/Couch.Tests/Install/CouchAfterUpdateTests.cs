using Couch.Core.Install;
using Couch.Core.Ipc;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Install;

public class CouchAfterUpdateTests : SessionTestBase
{
    private const string Folder = @"C:\data";
    private static readonly DateTime Now = new(2026, 12, 19, 19, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void A_fresh_mark_sends_the_new_version_back_to_the_TV_once()
    {
        var files = new FakeFileSystem();
        CouchAfterUpdate.Mark(files, Folder, Now);

        Assert.True(CouchAfterUpdate.Take(files, Folder, Now.AddSeconds(40), out string why));
        Assert.Contains("40 s ago", why);
        Assert.False(CouchAfterUpdate.Take(files, Folder, Now.AddSeconds(41), out _));
    }

    [Fact]
    public void A_stale_mark_is_dropped_and_never_obeyed()
    {
        var files = new FakeFileSystem();
        CouchAfterUpdate.Mark(files, Folder, Now);

        Assert.False(CouchAfterUpdate.Take(files, Folder, Now + CouchAfterUpdate.FreshFor + TimeSpan.FromSeconds(1), out string why));
        Assert.Contains("not obeyed", why);
        Assert.False(files.FileExists(CouchAfterUpdate.PathIn(Folder)));
    }

    [Fact]
    public void A_mark_from_the_future_or_garbage_is_not_obeyed()
    {
        var files = new FakeFileSystem();
        CouchAfterUpdate.Mark(files, Folder, Now.AddMinutes(5));
        Assert.False(CouchAfterUpdate.Take(files, Folder, Now, out _));

        files.WriteAllText(CouchAfterUpdate.PathIn(Folder), "soon");
        Assert.False(CouchAfterUpdate.Take(files, Folder, Now, out string why));
        Assert.Contains("not a time", why);
        Assert.False(files.FileExists(CouchAfterUpdate.PathIn(Folder)));
    }

    [Fact]
    public void No_mark_means_an_ordinary_start()
    {
        Assert.False(CouchAfterUpdate.Take(new FakeFileSystem(), Folder, Now, out string why));
        Assert.Equal("no update asked to come back to the TV", why);
    }

    [Fact]
    public void Clearing_leaves_no_mark()
    {
        var files = new FakeFileSystem();
        CouchAfterUpdate.Mark(files, Folder, Now);
        CouchAfterUpdate.Clear(files, Folder);
        CouchAfterUpdate.Clear(files, Folder);
        Assert.False(CouchAfterUpdate.Take(files, Folder, Now, out _));
    }

    [Fact]
    public void Install_and_restart_on_the_TV_goes_to_the_agent_and_touches_nothing_itself()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        int hardware = W.Hardware().Count;
        string? asked = null;

        new ShellRequests(session, W.Log, updateFromCouch: why => asked = why).Handle(new UpdateFromCouch());

        Assert.Equal("shell: Install and restart chosen on the TV", asked);
        Assert.Equal(hardware, W.Hardware().Count);
        Assert.True(State.Couch);
    }

    [Fact]
    public void An_agent_that_cannot_update_says_so_and_does_nothing()
    {
        var session = W.Session();
        new ShellRequests(session, W.Log).Handle(new UpdateFromCouch());
        Assert.Contains(W.LogLines(), l => l.Contains("cannot apply updates; nothing done"));
    }

    [Fact]
    public void The_message_crosses_the_pipe()
    {
        var back = IpcCodec.Decode(IpcCodec.Encode(new UpdateFromCouch()));
        Assert.IsType<UpdateFromCouch>(back);
    }
}
