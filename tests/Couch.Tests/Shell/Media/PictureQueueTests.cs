using Couch.Shell.Pages.Media;

namespace Couch.Tests.Shell.Media;

public sealed class PictureQueueTests
{
    private static PictureTicket Ticket(PictureNeed need)
    {
        var t = new PictureTicket();
        PictureQueue.Ask(t, need);
        return t;
    }

    [Fact]
    public async Task What_is_on_screen_goes_first_and_the_last_asked_for_before_the_rest()
    {
        var queue = new PictureQueue(1);
        Assert.True(await queue.Enter(Ticket(PictureNeed.Now)));
        var order = new List<string>();
        Task Wait(string name, PictureTicket t) => queue.Enter(t).ContinueWith(r => { if (r.Result) { lock (order) order.Add(name); queue.Leave(); } });
        var moved = Ticket(PictureNeed.Near);
        Task[] all = [Wait("keep", Ticket(PictureNeed.Later)), Wait("came on screen", moved), Wait("near", Ticket(PictureNeed.Near)),
            Wait("passed", Ticket(PictureNeed.Now)), Wait("here", Ticket(PictureNeed.Now))];
        PictureQueue.Ask(moved, PictureNeed.Now);
        Assert.Equal(5, queue.Waiting);
        queue.Leave();
        await Task.WhenAll(all);
        Assert.Equal(["came on screen", "here", "passed", "near", "keep"], order);
    }

    [Fact]
    public async Task One_nobody_wants_any_more_leaves_without_a_place()
    {
        var queue = new PictureQueue(1);
        await queue.Enter(Ticket(PictureNeed.Now));
        var gone = Ticket(PictureNeed.Now);
        var stays = Ticket(PictureNeed.Later);
        var (a, b) = (queue.Enter(gone), queue.Enter(stays));
        gone.Dropped = true;
        queue.Leave();
        Assert.False(await a);
        Assert.True(await b);
        queue.Leave();
        Assert.True(await queue.Enter(Ticket(PictureNeed.Later))); // the place came back
    }

    /// <summary>A cover scrolled past before its poster was fetched: the server is never asked for it.</summary>
    [Fact]
    public async Task Posters_scrolled_past_are_not_fetched() => await Task.Run(() => Couch.Tests.Shell.Ui.Headless.Run(() =>
    {
        var asked = new List<string>();
        var hold = new TaskCompletionSource<byte[]?>();
        var loader = new ArtworkLoader(Serilog.Core.Logger.None)
        {
            Fetch = ("plex:", (source, _) => { lock (asked) asked.Add(source); return hold.Task; }),
        };
        var passed = Enumerable.Range(0, 60).Select(i => loader.Ask($"plex:{i}", 100, PictureNeed.Now, _ => { })).ToList();
        SpinWait.SpinUntil(() => { lock (asked) return asked.Count == 8; }, 5000);
        foreach (var p in passed) p.Dispose();
        var here = loader.Ask("plex:here", 100, PictureNeed.Now, _ => { });
        hold.SetResult(null);
        Assert.True(SpinWait.SpinUntil(() => loader.Pending == 0, 5000));
        lock (asked)
        {
            Assert.Equal(9, asked.Count);
            Assert.Equal("plex:here", asked[^1]);
        }
        here.Dispose();
    }));
}
