using Couch.Core.Idle;

namespace Couch.Tests.Idle;

/// <summary>Your own captures in the screensaver (FEATURE-RESEARCH item 6).</summary>
public class ArtCapturesTests
{
    private static readonly DateTime Now = new(2026, 11, 19, 21, 0, 0);
    private static DateTime Local(DateTime t) => t; // the tests' times are already local

    private static ArtCapture C(string game, int y, int m, int d, int n = 0) => new(game, $@"D:\caps\{game}-{y}{m:00}{d:00}-{n}.png", new DateTime(y, m, d, 20, n, 0));

    [Fact]
    public void A_capture_from_this_day_in_an_earlier_year_comes_first_with_its_year()
    {
        var picks = ArtCaptures.Pick([C("Hades", 2026, 11, 18), C("Hades", 2024, 11, 19), C("Celeste", 2025, 11, 19), C("Celeste", 2026, 11, 19)], Now, Local);
        Assert.True(picks[0].OnThisDay);
        Assert.Equal("On this day in 2025 · Celeste", picks[0].Caption); // the most recent earlier year; today's own is not "on this day"
        Assert.Equal(1, picks.Count(p => p.OnThisDay));
        Assert.All(picks.Skip(1), p => Assert.StartsWith("Your capture · ", p.Caption));
    }

    [Fact]
    public void Each_game_gives_its_newest_two_and_all_together_stay_few()
    {
        var many = Enumerable.Range(0, 30).Select(i => C("Hades", 2026, 10, 1 + i % 28, i)).ToList();
        many.Add(C("Celeste", 2026, 9, 1));
        var picks = ArtCaptures.Pick(many, Now, Local);
        Assert.Equal(2, picks.Count(p => p.Capture.Game == "Hades"));
        Assert.Single(picks, p => p.Capture.Game == "Celeste");
        var lots = Enumerable.Range(0, 20).Select(i => C("Game " + i, 2026, 10, 1 + i)).ToList();
        Assert.Equal(ArtCaptures.Most, ArtCaptures.Pick(lots, Now, Local).Count);
        Assert.Empty(ArtCaptures.Pick([], Now, Local));
    }
}
