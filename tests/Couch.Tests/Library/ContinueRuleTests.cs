using Couch.Core.Browse;
using Couch.Library.Data;
using Microsoft.Data.Sqlite;

namespace Couch.Tests.Library;

/// <summary>
/// Home's one Continue row (FEATURE-RESEARCH item 2): games, films and episodes merged, most
/// recent activity first, and "Remove from Continue" kept until the item is played again.
/// </summary>
public sealed class ContinueRuleTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 17, 20, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static ContinueCandidate C(string key, ContinueKind kind, double hoursAgo) => new(key, kind, Now.AddHours(-hoursAgo));

    [Fact]
    public void Removed_while_the_clock_was_a_day_ahead_it_still_comes_back_when_played()
    {
        var removals = Couch.Shell.Pages.Home.ContinueRemovals.InMemory();
        var film = C("film:4", ContinueKind.Film, 2);
        removals.Remove(film, Now.AddDays(1));
        Assert.True(ContinueRule.IsDismissed(film, removals.All));
        Assert.False(ContinueRule.IsDismissed(film with { ActivityUtc = Now.AddHours(5) }, removals.All)); // played again later that night

        // A store's own "last played" a little after Maru's, read at the next import, does not bring it back.
        var game = C("game:steam:9", ContinueKind.Game, 30);
        removals.Remove(game, Now);
        Assert.True(ContinueRule.IsDismissed(game with { ActivityUtc = game.ActivityUtc.AddSeconds(30) }, removals.All));
    }

    [Fact]
    public void Games_films_and_episodes_share_one_row_most_recent_first()
    {
        var items = new[]
        {
            C("game:steam:1", ContinueKind.Game, 30),
            C("film:4", ContinueKind.Film, 2),
            C("show:7", ContinueKind.Episode, 5),
            C("game:steam:2", ContinueKind.Game, 1),
        };
        Assert.Equal(["game:steam:2", "film:4", "show:7", "game:steam:1"], ContinueRule.Order(items, c => c).Select(c => c.Key));
    }

    [Fact]
    public void The_row_stops_at_its_limit_and_shows_each_item_once()
    {
        var items = Enumerable.Range(1, 15).Select(i => C("film:" + i, ContinueKind.Film, i)).Append(C("film:1", ContinueKind.Film, 40)).ToList();
        var row = ContinueRule.Order(items, c => c);
        Assert.Equal(ContinueRule.Limit, row.Count);
        Assert.Single(row, c => c.Key == "film:1");
        Assert.Equal(Now.AddHours(-1), row[0].ActivityUtc); // the latest of the duplicates
    }

    [Fact]
    public void A_removed_item_stays_away_until_it_is_played_again()
    {
        var film = C("film:4", ContinueKind.Film, 3);
        var dismissed = new Dictionary<string, DateTime> { ["film:4"] = Now.AddHours(-1) };
        Assert.Empty(ContinueRule.Order([film], c => c, dismissed));
        // Played after the removal: back.
        var playedAgain = film with { ActivityUtc = Now };
        Assert.Single(ContinueRule.Order([playedAgain], c => c, dismissed));
        // And the removal is spent, so it can be forgotten.
        Assert.Equal(["film:4"], ContinueRule.Spent(dismissed, _ => Now));
        Assert.Empty(ContinueRule.Spent(dismissed, _ => Now.AddHours(-3)));
        Assert.Empty(ContinueRule.Spent(dismissed, _ => null)); // gone from the library: kept, harmless
    }

    [Fact]
    public void Removing_a_shows_episode_removes_the_show_not_just_that_episode()
    {
        Assert.Equal("show:3", ContinueCandidate.ShowKey(3));
        var next = new ContinueCandidate(ContinueCandidate.ShowKey(3), ContinueKind.Episode, Now.AddHours(-2));
        var dismissed = new Dictionary<string, DateTime> { [ContinueCandidate.ShowKey(3)] = Now.AddHours(-1) };
        Assert.True(ContinueRule.IsDismissed(next, dismissed));
    }

    [Fact]
    public void Removals_are_kept_in_librarys_side_table_and_survive_reopening()
    {
        string db = Path.Combine(_dir, "library.db");
        _ = new SqliteGameLibrary(db, Serilog.Core.Logger.None);
        var store = new SqliteContinueDismissals(db, Serilog.Core.Logger.None);
        store.Dismiss("game:steam:440", Now);
        store.Dismiss("FILM:4", Now.AddMinutes(1));
        var again = new SqliteContinueDismissals(db, Serilog.Core.Logger.None).All();
        Assert.Equal(Now, again["game:steam:440"]);
        Assert.Equal(Now.AddMinutes(1), again["film:4"]); // keys ignore case
        store.Forget(["game:steam:440"]);
        Assert.Equal(["FILM:4"], store.All().Keys);
        // The schema version is untouched: an older Maru still opens the file.
        Assert.Equal(SqliteGameLibrary.CurrentVersion, new SqliteGameLibrary(db, Serilog.Core.Logger.None).SchemaVersion);
    }

    [Fact]
    public void The_memory_store_behaves_as_the_table_does()
    {
        var store = new InMemoryContinueDismissals();
        store.Dismiss("show:1", Now);
        Assert.True(store.All().ContainsKey("SHOW:1"));
        store.Forget(["show:1"]);
        Assert.Empty(store.All());
    }
}
