using Couch.Media.Playback;

namespace Couch.Tests.Media;

public class StillWatchingTests
{
    private static readonly StillWatchingRule Rule = StillWatchingRule.Default;

    [Theory]
    [InlineData(1, 25, false)] // the first episode ends: the next one just starts
    [InlineData(2, 50, false)]
    [InlineData(3, 75, true)]  // three in a row with no press: ask before the fourth
    [InlineData(2, 95, true)]  // two long episodes, 95 quiet minutes: ask
    [InlineData(0, 300, false)] // nothing ended quietly (a press came during this one)
    public void It_asks_after_three_quiet_episodes_or_ninety_quiet_minutes(int ended, int minutes, bool ask) =>
        Assert.Equal(ask, Rule.Ask(ended, TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Zero_in_the_setting_never_asks()
    {
        Assert.False(StillWatchingRule.ForSetting(0).Ask(10, TimeSpan.FromHours(8)));
        Assert.True(StillWatchingRule.ForSetting(2).Ask(2, TimeSpan.Zero));
        Assert.False(StillWatchingRule.ForSetting(2).Ask(1, TimeSpan.FromMinutes(30)));
    }
}
