using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Stats;

namespace Couch.Shell.Pages.Stats;

/// <summary>
/// A made-up year of play for screenshots, the gallery and tests: evenings of games (the first
/// game the most, each new game starting later in the year, so the recap has first-time plays),
/// a film every week or so and a few episodes, busier in winter. The same every time (a fixed
/// seed); nothing is read from this PC unless the caller passes the library's own games.
/// </summary>
public static class StatsSamples
{
    /// <summary>A December evening: the recap is in season.</summary>
    public static DateTime Now(TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, 10, 21, 30, 0, DateTimeKind.Unspecified), zone);

    public static readonly IReadOnlyList<(string Id, string Title, string? Art)> Games =
    [
        ("steam:1145350", "Hades II", null), ("steam:553420", "Tunic", null), ("steam:2379780", "Balatro", null),
        ("steam:1057090", "Ori and the Will of the Wisps", null), ("steam:1782120", "Returnal", null), ("steam:367520", "Hollow Knight", null),
    ];

    public static readonly IReadOnlyList<(string Title, string? Art)> Films =
    [
        ("Northern Line", null), ("Harbour Lights", null), ("Paper Moons", null), ("The Long Field", null), ("Tidewater", null),
    ];

    public static IReadOnlyList<PlayRecord> Records(TimeZoneInfo zone, IReadOnlyList<(string Id, string Title, string? Art)>? games = null,
        IReadOnlyList<(string Title, string? Art)>? films = null)
    {
        games = games is { Count: > 0 } ? games : Games;
        films = films is { Count: > 0 } ? films : Films;
        var random = new Random(2026);
        var now = Now(zone);
        var records = new List<PlayRecord>();
        int[] weight = [8, 4, 3, 2, 2, 1];
        for (var day = new DateTime(2026, 1, 1); ; day = day.AddDays(1))
        {
            var evening = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.AddHours(19 + random.Next(0, 3)), DateTimeKind.Unspecified), zone);
            if (evening > now) break;
            double season = day.Month is 1 or 2 or 11 or 12 ? 0.75 : day.Month is 6 or 7 or 8 ? 0.3 : 0.5;
            if (random.NextDouble() < season)
            {
                // Games come into the year one by one; the first is played the most.
                var open = Enumerable.Range(0, games.Count).Where(i => day.Month > i * 2 || i == 0).ToList();
                int pick = Pick(random, open.Select(i => weight[Math.Min(i, weight.Length - 1)]).ToList());
                var g = games[open[pick]];
                double minutes = 30 + random.Next(0, 150);
                records.Add(new PlayRecord(PlayKind.Game, g.Id, g.Title, evening, TimeSpan.FromMinutes(minutes)) { Art = g.Art });
                // Now and then the game is started again a few minutes later (merged into one sitting).
                if (random.NextDouble() < 0.15)
                    records.Add(new PlayRecord(PlayKind.Game, g.Id, g.Title, evening.AddMinutes(minutes + 4), TimeSpan.FromMinutes(20 + random.Next(0, 40))) { Art = g.Art });
            }
            else if (random.NextDouble() < 0.25)
            {
                var f = films[random.Next(films.Count)];
                records.Add(new PlayRecord(PlayKind.Film, "film:" + f.Title.ToLowerInvariant(), f.Title, evening, TimeSpan.FromMinutes(95 + random.Next(0, 60))) { Finished = true, Art = f.Art });
            }
            else if (random.NextDouble() < 0.2)
            {
                int n = 1 + random.Next(0, 8);
                records.Add(new PlayRecord(PlayKind.Episode, $"episode:severance|1|{n}", $"Severance: S1E{n}", evening, TimeSpan.FromMinutes(50)) { Finished = true });
            }
        }
        return records;
    }

    private static int Pick(Random random, IReadOnlyList<int> weights)
    {
        int roll = random.Next(weights.Sum());
        for (int i = 0; i < weights.Count; i++)
        {
            if (roll < weights[i]) return i;
            roll -= weights[i];
        }
        return weights.Count - 1;
    }

    /// <summary>A Stats page's context over the sample year (screenshots, tests).</summary>
    public static StatsContext Context(TimeZoneInfo? zone = null, IReadOnlyList<PlayRecord>? records = null)
    {
        zone ??= TimeZoneInfo.CreateCustomTimeZone("sample-5", TimeSpan.FromHours(-5), "sample", "sample");
        var list = records ?? Records(zone);
        return new StatsContext { Records = () => list, UtcNow = () => Now(zone), Zone = zone, FirstDay = DayOfWeek.Monday, Capture = true };
    }
}
