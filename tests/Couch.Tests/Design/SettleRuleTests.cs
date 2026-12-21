using Couch.Core.Browse;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Tests.Design;

/// <summary>The shelf's debounce (Motion.ShelfSettle): single presses swap at once, a held stick swaps once it rests.</summary>
public sealed class SettleRuleTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void The_settle_is_longer_than_a_held_sticks_repeat_and_short_enough_to_feel_instant()
    {
        Assert.Equal(150, T.Motion.ShelfSettle.TotalMilliseconds);
        Assert.True(T.Motion.ShelfSettle.TotalMilliseconds > 110); // GamepadNavigator's RepeatInterval
        Assert.True(T.Motion.ShelfSettle.TotalMilliseconds < T.Motion.ArtworkChange.Milliseconds);
    }

    [Fact]
    public void Presses_apart_each_swap_at_once()
    {
        var rule = new SettleRule(T.Motion.ShelfSettle);
        Assert.True(rule.Moved(Ms(0)));
        Assert.True(rule.Moved(Ms(400)));
        Assert.True(rule.Moved(Ms(560)));
        Assert.False(rule.Pending);
        Assert.False(rule.Tick(Ms(1000)));
    }

    [Fact]
    public void A_held_stick_swaps_once_when_it_rests_on_the_last_tile()
    {
        var rule = new SettleRule(T.Motion.ShelfSettle);
        int shown = 0;
        if (rule.Moved(Ms(0))) shown++;                       // the first move: at once
        for (int i = 1; i <= 10; i++)
            if (rule.Moved(Ms(i * 110))) shown++;             // repeats every 110 ms: all wait
        Assert.Equal(1, shown);
        Assert.True(rule.Pending);
        Assert.Equal(Ms(1100) + T.Motion.ShelfSettle, rule.DueAt);
        Assert.False(rule.Tick(Ms(1200)));                    // not rested long enough yet
        Assert.True(rule.Tick(Ms(1250)));                     // the last one, once
        Assert.False(rule.Tick(Ms(1300)));
        Assert.Null(rule.DueAt);
    }
}
