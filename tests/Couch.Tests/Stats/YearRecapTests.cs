using Couch.Core.Stats;

namespace Couch.Tests.Stats;

/// <summary>"Your year": the cards, what each says, and the ones left out when there is nothing to say.</summary>
public class YearRecapTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test-5", TimeSpan.FromHours(-5), "test", "test");
    private static readonly DateTime Now = Local(2026, 12, 10, 21);

    private static DateTime Local(int y, int mo, int d, int h) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, 0, 0, DateTimeKind.Unspecified), Zone);

    private static PlayRecord Game(string id, string title, DateTime start, double hours) =>
        new(PlayKind.Game, id, title, start, TimeSpan.FromHours(hours)) { Art = $@"C:\art\{id}.jpg" };

    private static List<PlayRecord> AYear() =>
    [
        Game("old", "Returnal", Local(2025, 5, 1, 20), 10),               // played before this year
        Game("old", "Returnal", Local(2026, 1, 3, 20), 2),
        Game("hades", "Hades II", Local(2026, 2, 1, 20), 3),
        Game("hades", "Hades II", Local(2026, 2, 2, 20), 4),
        Game("hades", "Hades II", Local(2026, 9, 2, 20), 5),
        Game("tunic", "Tunic", Local(2026, 4, 1, 20), 2),
        Game("balatro", "Balatro", Local(2026, 7, 1, 20), 1),
        new(PlayKind.Film, "film:dune|2021", "Dune", Local(2026, 3, 1, 20), TimeSpan.FromMinutes(155)) { Finished = true, Art = @"C:\art\dune.jpg" },
        new(PlayKind.Film, "film:heat|1995", "Heat", Local(2026, 11, 1, 20), TimeSpan.FromMinutes(170)) { Finished = true },
        new(PlayKind.Episode, "episode:severance|1|1", "Severance: S1E1", Local(2026, 11, 2, 20), TimeSpan.FromMinutes(55)) { Finished = true },
    ];

    [Fact]
    public void A_year_has_hours_the_top_game_the_new_games_and_the_films_in_that_order()
    {
        var cards = YearRecap.Cards(AYear(), 2026, Zone, Now);
        Assert.Equal([RecapCardKind.Hours, RecapCardKind.TopGame, RecapCardKind.FirstPlays, RecapCardKind.Films], cards.Select(c => c.Kind));

        var hours = cards[0];
        Assert.Equal("Your 2026", hours.Eyebrow);
        Assert.Equal("23", hours.Big);                     // 17 h of games + 6.3 h of films and an episode
        Assert.Equal("hours on the couch", hours.Title);
        Assert.Equal("17 h playing, 6.3 h watching.", hours.Line);

        var top = cards[1];
        Assert.Equal("Most played", top.Eyebrow);
        Assert.Equal("12 h", top.Big);
        Assert.Equal("Hades II", top.Title);
        Assert.Equal("71% of your game time, over 3 sittings.", top.Line);
        Assert.Equal(@"C:\art\hades.jpg", top.Art);

        var firsts = cards[2];
        Assert.Equal("3", firsts.Big);                     // Hades II, Tunic, Balatro; Returnal was played in 2025
        Assert.Equal("games played for the first time", firsts.Title);
        Assert.Equal("Starting with Hades II, Tunic and Balatro.", firsts.Line);

        var films = cards[3];
        Assert.Equal("2", films.Big);
        Assert.Equal("films watched", films.Title);
        Assert.Equal("And 1 episode. The last film: Heat.", films.Line);
    }

    [Fact]
    public void A_card_with_nothing_to_say_is_left_out()
    {
        var gamesOnly = AYear().Where(r => r.Kind == PlayKind.Game).ToList();
        var cards = YearRecap.Cards(gamesOnly, 2026, Zone, Now);
        Assert.DoesNotContain(cards, c => c.Kind == RecapCardKind.Films);
        Assert.Equal("All of it playing games.", cards[0].Line);

        var filmsOnly = AYear().Where(r => r.Kind != PlayKind.Game).ToList();
        cards = YearRecap.Cards(filmsOnly, 2026, Zone, Now);
        Assert.Equal([RecapCardKind.Hours, RecapCardKind.Films], cards.Select(c => c.Kind));
        Assert.Equal("All of it watching films and shows.", cards[0].Line);
    }

    [Fact]
    public void One_game_and_one_new_game_read_naturally()
    {
        var cards = YearRecap.Cards([Game("hades", "Hades II", Local(2026, 3, 4, 20), 40)], 2026, Zone, Now);
        Assert.Equal("The only game you played this year.", cards[1].Line);
        Assert.Equal("1", cards[2].Big);
        Assert.Equal("game played for the first time", cards[2].Title);
        Assert.Equal("Hades II, first played on 4 March.", cards[2].Line);
    }

    [Fact]
    public void An_empty_year_is_one_card_that_says_so()
    {
        var card = Assert.Single(YearRecap.Cards([], 2026, Zone, Now));
        Assert.Equal(RecapCardKind.Nothing, card.Kind);
        Assert.Equal("Nothing played yet", card.Title);
        // Last year's sessions are not this year's.
        Assert.Equal(RecapCardKind.Nothing, Assert.Single(YearRecap.Cards([Game("old", "Returnal", Local(2025, 5, 1, 20), 10)], 2026, Zone, Now)).Kind);
    }

    [Fact]
    public void Under_an_hour_says_minutes()
    {
        var card = YearRecap.Cards([Game("hades", "Hades II", Local(2026, 3, 4, 20), 0.75)], 2026, Zone, Now)[0];
        Assert.Equal("45", card.Big);
        Assert.Equal("minutes on the couch", card.Title);
    }

    [Theory]
    [InlineData(12, 1, true)]
    [InlineData(12, 31, true)]
    [InlineData(11, 30, false)]
    [InlineData(1, 1, false)]
    public void It_is_offered_in_December(int month, int day, bool offered) =>
        Assert.Equal(offered, YearRecap.InSeason(new DateTime(2026, month, day, 20, 0, 0)));

    [Fact]
    public void Names_are_joined_as_people_write_them()
    {
        Assert.Equal("A", YearRecap.Names(["A"]));
        Assert.Equal("A and B", YearRecap.Names(["A", "B"]));
        Assert.Equal("A, B and C", YearRecap.Names(["A", "B", "C"]));
    }
}
