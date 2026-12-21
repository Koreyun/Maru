using Couch.Library.Games;
using Couch.Library.Launching;

namespace Couch.Tests.Library;

public class TrackedGameTests
{
    private const string Folder = @"D:\Games\Ember";
    private readonly FakeProcesses _ps = new();
    private readonly LogLines _log = new();

    private static Game Ember() => new()
    {
        Id = "steam:1", Store = GameStore.Steam, StoreId = "1", Name = "Ember",
        InstallDirectory = Folder, Launch = new LaunchTarget(Uri: "steam://rungameid/1"),
    };

    [Fact]
    public void The_game_started_when_its_oldest_process_did_and_not_its_launcher()
    {
        var t0 = new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc);
        int steam = _ps.Start("steam", @"C:\Program Files (x86)\Steam\steam.exe", window: true);
        _ps.Started[steam] = t0.AddHours(-5);
        long ms = 0;
        var t = new TrackedGame(_ps, _log.Logger) { LooksUpStart = true, Milliseconds = () => ms };
        t.Track(Ember());
        Assert.Null(t.Current!.StartedUtc); // the launcher alone: not known yet
        int game = _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        int helper = _ps.Start("EmberHelper", Folder + @"\bin\EmberHelper.exe");
        _ps.Started[game] = t0;
        _ps.Started[helper] = t0.AddSeconds(20);
        ms += 1000;
        Assert.Equal(t0, t.Current!.StartedUtc);
        t.Clear();
        t.Track(Ember());
        _ps.Stop(game);
        Assert.Equal(t0.AddSeconds(20), t.Current!.StartedUtc); // read again for a new session
    }

    [Fact]
    public void The_same_game_played_again_counts_from_its_new_start()
    {
        // Quit from inside the game and played again, with no quick menu between: nothing calls
        // Track again (same game), and "Playing for" counted from the first launch.
        var t0 = new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc);
        int first = _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        _ps.Started[first] = t0;
        var t = new TrackedGame(_ps, _log.Logger) { LooksUpStart = true };
        t.Track(Ember());
        Assert.Equal(t0, t.Current!.StartedUtc);

        _ps.Stop(first);
        _ps.Started.Remove(first);
        int again = _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        _ps.Started[again] = t0.AddHours(1);
        Assert.Equal(t0.AddHours(1), t.Current!.StartedUtc);

        int lists = _ps.Lists;
        Assert.Equal(t0.AddHours(1), t.Current!.StartedUtc);
        Assert.Equal(lists, _ps.Lists); // still running: no new look through the processes
    }

    [Fact]
    public void While_no_start_is_known_the_processes_are_listed_at_most_once_a_second()
    {
        // Overnight 2026-12-08 review: every read of Current listed the processes again while
        // the game's start could not be read.
        long ms = 0;
        _ps.Start("steam", @"C:\Program Files (x86)\Steam\steam.exe", window: true);
        var t = new TrackedGame(_ps, _log.Logger) { LooksUpStart = true, Milliseconds = () => ms };
        t.Track(Ember());
        int lists = _ps.Lists;
        for (int i = 0; i < 5; i++) Assert.Null(t.Current!.StartedUtc);
        Assert.Equal(lists + 1, _ps.Lists);
        ms += 999;
        Assert.Null(t.Current!.StartedUtc);
        Assert.Equal(lists + 1, _ps.Lists);
        ms += 1;
        Assert.Null(t.Current!.StartedUtc);
        Assert.Equal(lists + 2, _ps.Lists);
        t.Track(Ember()); // a new game, or the same one tracked again: looked up at once
        Assert.Null(t.Current!.StartedUtc);
        Assert.Equal(lists + 3, _ps.Lists);
    }

    [Fact]
    public void With_the_time_off_the_start_is_never_looked_up()
    {
        int game = _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        _ps.Started[game] = new DateTime(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc);
        var t = new TrackedGame(_ps, _log.Logger);
        t.Track(Ember());
        int lists = _ps.Lists;
        Assert.Null(t.Current!.StartedUtc);
        Assert.Equal(lists, _ps.Lists); // Current listed no process
    }

    [Fact]
    public void Nothing_tracked_means_nothing_to_quit()
    {
        var t = new TrackedGame(_ps, _log.Logger);
        Assert.Null(t.Current);
        Assert.False(t.Quit().Ok);
        Assert.Empty(_ps.Killed);
    }

    [Fact]
    public void Quit_ends_only_the_games_own_processes()
    {
        int steam = _ps.Start("steam", @"C:\Program Files (x86)\Steam\steam.exe", window: true);
        int game = _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        int helper = _ps.Start("EmberHelper", Folder + @"\bin\EmberHelper.exe");
        int crash = _ps.Start("UnityCrashHandler64", Folder + @"\UnityCrashHandler64.exe");
        int other = _ps.Start("notepad", @"C:\Windows\notepad.exe", window: true);
        var t = new TrackedGame(_ps, _log.Logger);
        t.Track(Ember());
        Assert.Equal("Ember", t.Current!.Name);

        var result = t.Quit();
        Assert.True(result.Ok);
        Assert.Equal([game, helper], _ps.Killed.Order());
        Assert.Contains(_log.Lines, l => l.StartsWith("game: quit Ember: before: Ember"));
        Assert.Contains("game: quit Ember: after: no process running", _log.Lines);
        Assert.DoesNotContain(steam, _ps.Killed);
        Assert.DoesNotContain(crash, _ps.Killed);
        Assert.DoesNotContain(other, _ps.Killed);
    }

    [Fact]
    public void A_refused_kill_is_reported_and_clear_forgets_the_game()
    {
        _ps.Start("Ember", Folder + @"\Ember.exe", window: true);
        _ps.RefuseKill = true;
        var t = new TrackedGame(_ps, _log.Logger);
        t.Track(Ember());
        var result = t.Quit();
        Assert.False(result.Ok);
        Assert.Contains("Ember", result.Detail);
        t.Clear();
        Assert.Null(t.Current);
    }

    [Fact]
    public void A_tracked_game_with_no_process_left_is_not_an_error_to_kill()
    {
        var t = new TrackedGame(_ps, _log.Logger);
        t.Track(Ember());
        var result = t.Quit();
        Assert.False(result.Ok);
        Assert.Equal("no process of the game is running", result.Detail);
    }
}
