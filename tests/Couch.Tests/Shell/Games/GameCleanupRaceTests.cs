using System.Collections.Concurrent;
using Couch.Core.Ipc;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Shell.Pages.Games;
using static Couch.Tests.Shell.Games.GamesTestData;

namespace Couch.Tests.Shell.Games;

/// <summary>
/// The outside review of rc.44 (GPT, 2026-12-13): a second Play while the first game's TV
/// picture and sound were still being put back (AfterRun) showed its loading screen, and the
/// first game's Return then took that screen away.
/// </summary>
public class GameCleanupRaceTests
{
    /// <summary>Like the shell's: one "Starting" page at a time, which Return takes away whichever game it is for.</summary>
    private sealed class Presence : IShellPresence
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public string? Starting { get; private set; }
        public void ShowStarting(Game game) { Starting = game.Name; Calls.Enqueue("starting " + game.Name); }
        public void StepAside(Game game) => Calls.Enqueue("aside " + game.Name);
        public void Return(Game game, GameRunResult result, bool toFront) { Starting = null; Calls.Enqueue("return " + game.Name); }
    }

    /// <summary>Every game runs and ends at once.</summary>
    private sealed class EndsAtOnce : IGameRun
    {
        public GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel) =>
            new(GameEndReason.Exited, TimeSpan.FromMinutes(1), DateTime.UtcNow, Launched: true);
    }

    [Fact]
    public async Task A_second_Play_while_the_first_game_is_put_back_is_ignored_and_never_loses_its_loading_screen()
    {
        var presence = new Presence();
        var play = new GamePlayController(new EndsAtOnce(), presence, _ => Task.FromResult(true), a => a(), new ShellGameOptions(), Serilog.Core.Logger.None,
            (_, ct) => Task.Delay(Timeout.Infinite, ct));
        var putBack = new TaskCompletionSource();
        var cleaning = new TaskCompletionSource();
        play.AfterRun = (_, _) => { cleaning.TrySetResult(); return putBack.Task; };
        var a = Steam("10", "A");
        var b = Steam("11", "B");

        var first = play.PlayAsync(a);
        await cleaning.Task; // A has ended; its picture and sound are being put back
        Assert.True(play.IsPlaying);

        Assert.Null(await play.PlayAsync(b)); // ignored, as while A ran
        Assert.Equal("A", presence.Starting);

        putBack.SetResult();
        await first;
        Assert.False(play.IsPlaying);
        Assert.Equal(["starting A", "return A"], presence.Calls);

        // Once A is back, B plays as usual and keeps its loading screen until it ends.
        play.AfterRun = null;
        await play.PlayAsync(b);
        Assert.Equal(["starting A", "return A", "starting B", "return B"], presence.Calls);
    }
}
