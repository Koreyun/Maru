using System.Globalization;
using Couch.Core.Support;

namespace Couch.Tests.Support;

public class ClockWordsTests
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly DateTime Evening = new(2026, 12, 8, 21, 30, 0, DateTimeKind.Local);

    [Fact]
    public void A_film_with_an_hour_and_twelve_left_ends_at_twenty_to_eleven()
    {
        Assert.Equal("Ends at 10:42 PM", ClockWords.EndsAtLine(Evening, TimeSpan.FromMinutes(72), 1, Us));
    }

    [Fact]
    public void The_end_follows_the_playing_speed()
    {
        // 30 minutes at 1.5x is 20 minutes.
        Assert.Equal(Evening.AddMinutes(20), ClockWords.EndsAt(Evening, TimeSpan.FromMinutes(30), 1.5));
        // Half speed doubles it; a speed of 0 or less (not known) counts as normal.
        Assert.Equal(Evening.AddMinutes(60), ClockWords.EndsAt(Evening, TimeSpan.FromMinutes(30), 0.5));
        Assert.Equal(Evening.AddMinutes(30), ClockWords.EndsAt(Evening, TimeSpan.FromMinutes(30), 0));
        Assert.Equal(Evening.AddMinutes(30), ClockWords.EndsAt(Evening, TimeSpan.FromMinutes(30), double.NaN));
    }

    [Fact]
    public void A_clock_redraws_just_after_the_next_minute_begins()
    {
        // 21:30:00 exactly: the next minute is a whole minute away.
        Assert.Equal(TimeSpan.FromMinutes(1) + ClockWords.MinuteSlack, ClockWords.UntilNextMinute(Evening));
        // 21:30:45.5: 14.5 s to 21:31, then the slack.
        Assert.Equal(TimeSpan.FromSeconds(14.5) + ClockWords.MinuteSlack, ClockWords.UntilNextMinute(Evening.AddSeconds(45.5)));
        // A tick that fired a little early (21:30:59.9) still waits past the turn.
        Assert.Equal(TimeSpan.FromMilliseconds(100) + ClockWords.MinuteSlack, ClockWords.UntilNextMinute(Evening.AddMilliseconds(59_900)));
    }

    [Fact]
    public void The_minute_is_rounded_up_so_it_never_ends_early()
    {
        Assert.Equal("Ends at 9:31 PM", ClockWords.EndsAtLine(Evening, TimeSpan.FromSeconds(5), 1, Us));
        Assert.Equal("Ends at 9:31 PM", ClockWords.EndsAtLine(Evening, TimeSpan.FromSeconds(60), 1, Us));
    }

    [Fact]
    public void Nothing_left_or_no_length_says_nothing()
    {
        Assert.Null(ClockWords.EndsAtLine(Evening, null, 1, Us));
        Assert.Null(ClockWords.EndsAtLine(Evening, TimeSpan.Zero, 1, Us));
        Assert.Null(ClockWords.EndsAtLine(Evening, TimeSpan.FromMinutes(-3), 1, Us));
    }

    [Fact]
    public void The_clock_follows_the_culture_and_never_shows_seconds()
    {
        Assert.Equal("9:30 PM", ClockWords.Time(Evening, Us));
        Assert.Equal("21:30", ClockWords.Time(Evening, French));
        var withSeconds = (CultureInfo)Us.Clone();
        withSeconds.DateTimeFormat.ShortTimePattern = "HH:mm:ss";
        Assert.Equal("21:30", ClockWords.Time(Evening.AddSeconds(42), withSeconds));
        Assert.Equal("Ends at 23:00", ClockWords.EndsAtLine(Evening, TimeSpan.FromMinutes(90), 1, French));
    }

    [Fact]
    public void Past_midnight_is_just_the_time()
    {
        Assert.Equal("Ends at 12:15 AM", ClockWords.EndsAtLine(Evening, TimeSpan.FromMinutes(165), 1, Us));
    }

    [Fact]
    public void The_end_holds_through_jitter_and_moves_for_a_skip()
    {
        var shown = new DateTime(2026, 12, 8, 22, 44, 59, DateTimeKind.Local);
        // Position reports a second late or early would flip 22:45 and 22:46; they are held.
        Assert.Equal(shown, ClockWords.Steady(shown, shown.AddSeconds(2)));
        Assert.Equal(shown, ClockWords.Steady(shown, shown.AddSeconds(-3)));
        // A 10 s skip moves it.
        Assert.Equal(shown.AddSeconds(10), ClockWords.Steady(shown, shown.AddSeconds(10)));
        Assert.Equal(shown, ClockWords.Steady(null, shown));
    }

    [Theory]
    [InlineData(0.2, "1 min")]
    [InlineData(48.9, "48 min")]
    [InlineData(60, "1 h")]
    [InlineData(72, "1 h 12 min")]
    [InlineData(185, "3 h 5 min")]
    public void Lengths_are_hours_and_minutes(double minutes, string words) =>
        Assert.Equal(words, ClockWords.Length(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void The_quick_menu_says_the_time_and_how_long_the_game_has_run()
    {
        var utcNow = new DateTime(2026, 12, 9, 2, 30, 0, DateTimeKind.Utc);
        Assert.Equal("9:30 PM · Playing for 1 h 12 min", ClockWords.QuickMenuLine(Evening, utcNow, utcNow.AddMinutes(-72), Us));
        Assert.Equal("9:30 PM", ClockWords.QuickMenuLine(Evening, utcNow, null, Us));
        // A start in the future (a clock change) says only the time.
        Assert.Equal("9:30 PM", ClockWords.QuickMenuLine(Evening, utcNow, utcNow.AddMinutes(5), Us));
    }
}
