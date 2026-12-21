using Couch.Media.Previews;

namespace Couch.Tests.Media;

/// <summary>Who disposes a shelf preview's mpv when Stop stops waiting for its render thread (round two review, 2026-12-09).</summary>
public sealed class PreviewCleanupTests
{
    [Fact]
    public void A_thread_that_ends_after_the_wait_ran_out_cleans_up_itself()
    {
        var c = new LastOneOut();
        Assert.True(c.GiveUp());       // still rendering: Stop leaves it to the thread
        Assert.True(c.ThreadEnded());  // so the thread disposes mpv
    }

    [Fact]
    public void A_thread_that_ended_just_as_the_wait_ran_out_is_cleaned_up_by_Stop()
    {
        // The leak: the thread ended (seeing no one had given up) before Stop marked it abandoned,
        // so neither side disposed its mpv.
        var c = new LastOneOut();
        Assert.False(c.ThreadEnded()); // Stop has not given up: the thread leaves it to Stop
        Assert.False(c.GiveUp());      // and Stop learns the thread is gone, so it disposes
    }

    [Fact]
    public void A_second_Stop_after_giving_up_leaves_it_to_the_thread_still()
    {
        // Review (2026-12-09): Dispose twice runs Stop twice. The second Stop's wait runs out too,
        // and GiveUp said false (not Running), so Stop disposed mpv under the render still running.
        var c = new LastOneOut();
        Assert.True(c.GiveUp());
        Assert.True(c.GiveUp());       // the second Stop leaves it to the thread too
        Assert.True(c.ThreadEnded());  // which disposes mpv once
    }

    [Fact]
    public void Exactly_one_side_cleans_up_whichever_comes_first_across_threads()
    {
        for (int i = 0; i < 2000; i++)
        {
            var c = new LastOneOut();
            int byThread = 0, byStop = 0;
            var t = new Thread(() => { if (c.ThreadEnded()) byThread++; });
            t.Start();
            if (!c.GiveUp()) byStop++;
            t.Join();
            Assert.Equal(1, byThread + byStop);
        }
    }
}
