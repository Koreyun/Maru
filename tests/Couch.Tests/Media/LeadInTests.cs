using Couch.Media.Playback;

namespace Couch.Tests.Media;

/// <summary>Pick up a few seconds earlier (setting ResumeAFewSecondsEarlier): after time away, 5 s back.</summary>
public class LeadInTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void The_setting_is_off_by_default() => Assert.False(new Couch.Core.Settings.CouchSettings().ResumeAFewSecondsEarlier);

    [Fact]
    public void A_resume_point_starts_five_seconds_earlier() => Assert.Equal(S(1195), LeadIn.Resume(S(1200)));

    [Fact]
    public void From_the_start_stays_the_start() => Assert.Null(LeadIn.Resume(null));

    [Fact]
    public void Never_before_the_start() => Assert.Equal(TimeSpan.Zero, LeadIn.Resume(S(3)));

    [Fact]
    public void A_long_pause_steps_back_five_seconds() => Assert.Equal(S(595), LeadIn.AfterPause(TimeSpan.FromMinutes(5), S(600)));

    [Fact]
    public void A_short_pause_plays_on_from_where_it_was() => Assert.Null(LeadIn.AfterPause(TimeSpan.FromMinutes(4.9), S(600)));

    [Fact]
    public void A_long_pause_at_the_very_start_moves_nothing() => Assert.Null(LeadIn.AfterPause(TimeSpan.FromHours(1), TimeSpan.Zero));
}
