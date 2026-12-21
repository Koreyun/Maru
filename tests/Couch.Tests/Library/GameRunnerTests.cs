using Couch.Library.Data;
using Couch.Library.Games;
using Couch.Library.Import;
using Couch.Library.Launching;
using Couch.Tests.Fakes;

namespace Couch.Tests.Library;

public sealed class GameRunnerTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));
    private readonly LogLines _log = new();

    private string DbPath => Path.Combine(_dir, "library.db");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Game Steam(string id, string name, string dir = @"D:\Games\X") => new()
    {
        Id = Game.MakeId(GameStore.Steam, id), Store = GameStore.Steam, StoreId = id, Name = name,
        InstallDirectory = dir, Launch = new LaunchTarget(Uri: "steam://rungameid/" + id),
    };

    private static ImportResult Scan(GameStore store, params Game[] games) => new(store, true, games, [], []);

    [Fact]
    public void The_runner_launches_follows_the_game_and_records_the_play_time()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var game = Steam("10", "A", @"D:\Games\A");
        lib.Merge([Scan(GameStore.Steam, game)], Now);
        var clock = new FakeClock();
        var ps = new FakeProcesses();
        var launcher = new FakeLauncher();
        int pid = 0;
        DateTime started = clock.UtcNow;
        clock.OnSleep = now =>
        {
            double t = (now - started).TotalSeconds;
            if (t >= 10 && pid == 0) pid = ps.Start("A", @"D:\Games\A\A.exe", window: true);
            if (t >= 70 && pid > 0) { ps.Stop(pid); pid = -1; }
        };
        var states = new List<GameRunState>();
        var runner = new GameRunner(launcher, ps, lib, clock, new GameExitOptions(), _log.Logger);
        runner.StateChanged += (_, s) => states.Add(s);

        var result = runner.Run(game);

        Assert.Equal("steam://rungameid/10", Assert.Single(launcher.Started).Uri);
        Assert.Equal(GameEndReason.Exited, result.Reason);
        Assert.Equal([GameRunState.Starting, GameRunState.Running, GameRunState.Ended], states);
        Assert.Equal(TimeSpan.FromSeconds(58), result.PlayTime); // seen from 10 s to 68 s
        var saved = lib.Find("steam:10")!;
        Assert.Equal(TimeSpan.FromSeconds(58), saved.PlayTime);
        Assert.Equal(started.AddSeconds(10), saved.LastPlayedUtc);
    }

    [Fact]
    public void The_runner_records_nothing_when_the_game_never_started()
    {
        var lib = new SqliteGameLibrary(DbPath, _log.Logger);
        var game = Steam("10", "A");
        lib.Merge([Scan(GameStore.Steam, game)], Now);
        var runner = new GameRunner(new FakeLauncher(), new FakeProcesses(), lib, new FakeClock(), new GameExitOptions { StartTimeoutSeconds = 20 }, _log.Logger);
        var result = runner.Run(game);
        Assert.Equal(GameEndReason.NeverStarted, result.Reason);
        Assert.Empty(lib.Sessions("steam:10"));
    }

    [Fact]
    public void A_cancelled_administrator_prompt_is_told_apart_from_other_launch_failures()
    {
        var launcher = new FakeLauncher { OnStart = () => throw new System.ComponentModel.Win32Exception(1223) };
        var runner = new GameRunner(launcher, new FakeProcesses(), null, new FakeClock(), new GameExitOptions(), _log.Logger);
        var result = runner.Run(Steam("10", "A"));
        Assert.False(result.Launched);
        Assert.True(result.AdminDeclined);

        launcher.OnStart = () => throw new System.ComponentModel.Win32Exception(2); // file not found
        Assert.False(runner.Run(Steam("10", "A")).AdminDeclined);
    }

    [Fact]
    public void The_runner_stops_following_when_cancelled()
    {
        var clock = new FakeClock();
        using var cancel = new CancellationTokenSource();
        clock.OnSleep = _ => cancel.Cancel();
        var runner = new GameRunner(new FakeLauncher(), new FakeProcesses(), null, clock, new GameExitOptions(), _log.Logger);
        Assert.Equal(GameEndReason.Cancelled, runner.Run(Steam("10", "A"), cancel.Token).Reason);
    }

    [Fact]
    public void Nothing_to_launch_is_reported_not_thrown()
    {
        var launcher = new FakeLauncher();
        var runner = new GameRunner(launcher, new FakeProcesses(), null, new FakeClock(), new GameExitOptions(), _log.Logger);
        var result = runner.Run(Steam("10", "A") with { Launch = new LaunchTarget() });
        Assert.False(result.Launched);
        Assert.Empty(launcher.Started);
    }
}
