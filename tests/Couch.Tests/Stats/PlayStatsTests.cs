using Couch.Core.Stats;

namespace Couch.Tests.Stats;

/// <summary>
/// The play stats: sessions merged into sittings, time split at
/// midnight and at a period's ends, this week and this year, the most played, the films watched,
/// the longest sitting and the months.
/// </summary>
public class PlayStatsTests
{
    // A fixed UTC-5 zone (eastern winter time), so the tests mean the same on any PC.
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test-5", TimeSpan.FromHours(-5), "test", "test");
    private static readonly DateTime Now = Local(2026, 11, 18, 22, 0); // a Wednesday evening

    private static DateTime Local(int y, int mo, int d, int h, int mi = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified), Zone);

    private static PlayRecord Game(string id, DateTime start, double minutes, string? title = null) =>
        new(PlayKind.Game, id, title ?? id, start, TimeSpan.FromMinutes(minutes));

    private static PlayRecord Film(string id, DateTime start, double minutes, bool finished = false) =>
        new(PlayKind.Film, id, id, start, TimeSpan.FromMinutes(minutes)) { Finished = finished };

    [Fact]
    public void Short_sessions_close_together_are_one_sitting_and_the_gaps_are_not_counted()
    {
        var start = Local(2026, 11, 17, 20, 0);
        var sittings = PlayStats.Merge(
        [
            Game("hades", start, 30),
            Game("hades", start.AddMinutes(35), 20),   // 5 min later: a crash and a restart
            Game("hades", start.AddMinutes(60), 15),   // 5 min later again
            Game("hades", start.AddMinutes(200), 10),  // a new evening's sitting, over two hours on
            Game("tunic", start.AddMinutes(36), 5),    // another game is never merged in
        ]);
        var hades = sittings.Where(s => s.ItemId == "hades").ToList();
        Assert.Equal(2, hades.Count);
        Assert.Equal(3, hades[0].Parts);
        Assert.Equal(TimeSpan.FromMinutes(65), hades[0].Played);       // 30 + 20 + 15, not the 75 min span
        Assert.Equal(start.AddMinutes(75), hades[0].EndUtc);
        Assert.Equal(TimeSpan.FromMinutes(10), hades[1].Played);
        Assert.Single(sittings, s => s.ItemId == "tunic");
    }

    [Fact]
    public void Overlapping_sessions_count_their_shared_time_once()
    {
        var start = Local(2026, 11, 17, 20, 0);
        var sitting = Assert.Single(PlayStats.Merge([Game("hades", start, 60), Game("hades", start.AddMinutes(30), 60), Game("hades", start.AddMinutes(40), 10)]));
        Assert.Equal(TimeSpan.FromMinutes(90), sitting.Played);
    }

    [Fact]
    public void A_sitting_across_midnight_counts_in_each_day_week_and_year_for_its_part()
    {
        // Sunday 23:00 to Monday 01:00: an hour in last week, an hour in this one.
        var sunday = Local(2026, 11, 15, 23, 0);
        var stats = PlayStats.Build([Game("hades", sunday, 120)], Local(2026, 11, 16, 9, 0), Zone);
        Assert.Equal(TimeSpan.FromHours(1), stats.Week.Games);
        Assert.Equal(TimeSpan.FromHours(2), stats.Year.Games);

        // New Year's Eve 23:30 to 00:30: half an hour in each year, and in December and January.
        var eve = Local(2025, 12, 31, 23, 30);
        var newYear = PlayStats.Build([Game("hades", eve, 60)], Local(2026, 1, 2, 12, 0), Zone);
        Assert.Equal(TimeSpan.FromMinutes(30), newYear.Year.Games);
        Assert.Equal(TimeSpan.FromMinutes(30), newYear.Months[0].Played);
        var sitting = PlayStats.Merge([Game("hades", eve, 60)])[0];
        Assert.Equal(TimeSpan.FromMinutes(30), PlayStats.Inside(sitting, Local(2025, 12, 1, 0), Local(2026, 1, 1, 0)));
    }

    [Fact]
    public void A_merged_sitting_across_midnight_splits_its_played_time_not_its_gaps()
    {
        // 22:00-23:00 played, a 10 min break, 23:10-00:50 played: 160 min played over 170 min.
        var a = Local(2026, 11, 17, 22, 0);
        var sitting = Assert.Single(PlayStats.Merge([Game("hades", a, 60), Game("hades", a.AddMinutes(70), 100)]));
        Assert.Equal(TimeSpan.FromMinutes(160), sitting.Played);
        var before = PlayStats.Inside(sitting, Local(2026, 11, 17, 0), Local(2026, 11, 18, 0));
        var after = PlayStats.Inside(sitting, Local(2026, 11, 18, 0), Local(2026, 11, 19, 0));
        Assert.True((sitting.Played - (before + after)).Duration() < TimeSpan.FromMilliseconds(1));
        Assert.True(before > after);
    }

    [Fact]
    public void This_week_and_this_year_with_the_most_played_films_watched_and_the_longest_sitting()
    {
        var records = new List<PlayRecord>
        {
            Game("hades", Local(2026, 11, 16, 20, 0), 120, "Hades II"),     // this week (Monday)
            Game("hades", Local(2026, 11, 17, 21, 0), 60, "Hades II"),      // this week
            Game("tunic", Local(2026, 11, 18, 19, 0), 30, "Tunic"),         // this week
            Game("tunic", Local(2026, 6, 1, 19, 0), 300, "Tunic"),          // June: the longest sitting
            Game("old", Local(2025, 6, 1, 19, 0), 600, "Last year"),        // not this year
            Film("dune", Local(2026, 11, 14, 20, 0), 155, finished: true),  // Saturday: last week
            Film("dune", Local(2026, 11, 17, 18, 0), 40),                   // started again, not finished
            Film("heat", Local(2026, 3, 2, 20, 0), 170, finished: true),
        };
        var stats = PlayStats.Build(records, Now, Zone);

        Assert.Equal(TimeSpan.FromMinutes(210), stats.Week.Games);
        Assert.Equal(TimeSpan.FromMinutes(40), stats.Week.Watching);
        Assert.Equal(0, stats.Week.FilmsWatched);
        Assert.Equal(["Hades II", "Tunic"], stats.Week.TopGames.Select(t => t.Title));
        Assert.Equal(TimeSpan.FromMinutes(180), stats.Week.TopGames[0].Played);

        Assert.Equal(TimeSpan.FromMinutes(510), stats.Year.Games);
        Assert.Equal(TimeSpan.FromMinutes(365), stats.Year.Watching);
        Assert.Equal(2, stats.Year.FilmsWatched);
        Assert.Equal(["Tunic", "Hades II"], stats.Year.TopGames.Select(t => t.Title));
        Assert.Equal("Tunic", stats.Year.Longest!.Title);
        Assert.Equal(TimeSpan.FromMinutes(300), stats.Year.Longest.Played);

        Assert.Equal(12, stats.Months.Count);
        Assert.Equal("Nov", stats.Months[10].Label);
        Assert.True(stats.Months[10].IsCurrent);
        Assert.Single(stats.Months, m => m.IsCurrent);
        Assert.Equal(TimeSpan.FromMinutes(300), stats.Months[5].Played);
        Assert.Equal(TimeSpan.FromMinutes(170), stats.Months[2].Played);
        Assert.Equal(TimeSpan.Zero, stats.Months[11].Played);
        Assert.Equal(stats.Year.Total, stats.Months.Aggregate(TimeSpan.Zero, (a, m) => a + m.Played));
    }

    [Fact]
    public void A_film_watched_twice_in_a_year_counts_once_and_episodes_apart()
    {
        var records = new List<PlayRecord>
        {
            Film("dune", Local(2026, 2, 1, 20, 0), 155, finished: true),
            Film("dune", Local(2026, 9, 1, 20, 0), 155, finished: true),
            new(PlayKind.Episode, "sev|1|1", "Severance: S1E1", Local(2026, 9, 2, 20, 0), TimeSpan.FromMinutes(55)) { Finished = true },
        };
        var year = PlayStats.Build(records, Now, Zone).Year;
        Assert.Equal(1, year.FilmsWatched);
        Assert.Equal(1, year.EpisodesWatched);
        Assert.Empty(year.TopGames);
    }

    [Fact]
    public void The_week_starts_on_the_day_asked_for()
    {
        var sunday = Game("hades", Local(2026, 11, 15, 12, 0), 60);
        Assert.Equal(TimeSpan.Zero, PlayStats.Build([sunday], Now, Zone).Week.Total);
        Assert.Equal(TimeSpan.FromHours(1), PlayStats.Build([sunday], Now, Zone, DayOfWeek.Sunday).Week.Total);
    }

    [Fact]
    public void Nothing_recorded_is_an_empty_year_not_an_error()
    {
        var stats = PlayStats.Build([], Now, Zone);
        Assert.True(stats.Year.IsEmpty);
        Assert.Null(stats.Year.Longest);
        Assert.All(stats.Months, m => Assert.Equal(TimeSpan.Zero, m.Played));
    }

    [Theory]
    [InlineData(0, "0 h")]
    [InlineData(0.2, "12 min")]
    [InlineData(3.55, "3.5 h")]
    [InlineData(12.9, "12 h")]
    [InlineData(1300, "1,300 h")]
    public void Time_reads_in_hours(double hours, string expected) =>
        Assert.Equal(expected, PlayTimeText.Hours(TimeSpan.FromHours(hours)));
}
