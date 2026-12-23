using Couch.Core.Desktop;

namespace Couch.Tests.Desktop;

public class TimeLimitTests
{
    [Fact]
    public void What_finishes_in_time_is_done()
    {
        bool ran = false;
        Assert.True(TimeLimit.Run(() => ran = true, TimeSpan.FromSeconds(30)));
        Assert.True(ran);
    }

    [Fact]
    public void What_never_answers_is_left_behind()
    {
        using var never = new ManualResetEventSlim();
        Assert.False(TimeLimit.Run(never.Wait, TimeSpan.FromMilliseconds(50)));
        never.Set();
    }

    [Fact]
    public void What_it_throws_is_thrown_here() =>
        Assert.Throws<InvalidOperationException>(() => TimeLimit.Run(() => throw new InvalidOperationException("no"), TimeSpan.FromSeconds(30)));
}
