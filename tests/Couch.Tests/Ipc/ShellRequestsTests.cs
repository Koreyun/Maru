using Couch.Core.Ipc;
using Couch.Core.Session;
using Couch.Tests.Fakes;
using Couch.Tests.Session;

namespace Couch.Tests.Ipc;

public class ShellRequestsTests : SessionTestBase
{
    [Theory]
    [InlineData(typeof(UserChoseDesk), "shell: the user chose Exit to desk")]
    [InlineData(typeof(UserChoseExit), "shell: the user chose Exit")]
    public void Choosing_desk_or_exit_in_the_shell_leaves_couch_mode(Type message, string line)
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        Assert.Equal("tv", W.Displays.Arrangement);

        new ShellRequests(session, W.Log).Handle((IpcMessage)Activator.CreateInstance(message)!);

        Assert.Contains(line, W.LogLines());
        Assert.False(State.Couch);
        Assert.Equal("desk", W.Displays.Arrangement);
        Assert.Equal(FakeAudio.DeskSpeakers, W.Audio.Default);
        Assert.Equal(1, W.Frontend.Closes);
    }

    [Fact]
    public void A_second_press_does_nothing()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        var requests = new ShellRequests(session, W.Log);
        requests.Handle(new UserChoseDesk());
        int hardware = W.Hardware().Count;

        requests.Handle(new UserChoseDesk());

        Assert.Contains("shell: not in couch mode; nothing to leave", W.LogLines());
        // Leave always makes sure the loading screen is gone; nothing else is touched.
        Assert.Equal(["curtain end"], W.Hardware().Skip(hardware));
    }

    [Fact]
    public void In_a_dry_run_choosing_desk_changes_nothing_on_the_PC()
    {
        // Couch mode as a dry run sees it: state says couch, the real PC is untouched.
        var s = W.State.Load();
        s.Couch = true;
        W.State.Save(s);
        W.Displays.Arrangement = "tv";
        var audioBefore = W.Audio.Default;
        var dry = W.Session(DryRun.Wrap(W.Ports, W.Log));

        new ShellRequests(dry, W.Log).Handle(new UserChoseDesk());

        Assert.Equal("tv", W.Displays.Arrangement);
        Assert.Equal(audioBefore, W.Audio.Default);
        Assert.Equal(0, W.Frontend.Closes);
        string[] writes = ["frontend", "tv ", "audio", "restore", "steps", "topology", "hdr refresh", "min animate", "curtain show"];
        Assert.DoesNotContain(W.Hardware(), h => writes.Any(h.StartsWith));
    }

    [Fact]
    public void Game_messages_are_logged_only()
    {
        var session = W.Session();
        var requests = new ShellRequests(session, W.Log);
        requests.Handle(new GameStarted("steam:1"));
        requests.Handle(new GameEnded("steam:1"));
        Assert.Contains("shell: game started steam:1", W.LogLines());
        Assert.Contains("shell: game ended steam:1", W.LogLines());
        Assert.Empty(W.Hardware());
    }

    // ---- the loading screen before the shell steps aside for a game (Core LaunchCover) ----

    [Fact]
    public async Task Asked_for_the_loading_screen_for_a_game_it_shows_it_first_answers_then_hands_it_back()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        int hw = W.Hardware().Count;
        var replies = new List<IpcMessage>();
        var later = new TaskCompletionSource();
        var requests = new ShellRequests(session, W.Log, m => { replies.Add(m); return Task.CompletedTask; }, _ => later.Task);

        requests.Handle(new CoverForGame("steam:10", "Starting A", @"C:\cachelur.png", null));
        Assert.Equal(["curtain show Starting A"], W.Hardware().Skip(hw));
        Assert.Equal([new GameCovered("steam:10", true)], replies); // answered only once it is up
        Assert.Contains(W.LogLines(), l => l.StartsWith("loading screen: before:") && l.Contains("Starting A"));
        Assert.Contains(W.LogLines(), l => l.StartsWith("loading screen: after:"));

        requests.Handle(new ReleaseGameCover("steam:10"));
        Assert.Equal(["curtain show Starting A", "curtain hide"], W.Hardware().Skip(hw));
        later.SetResult(); // the fallback finds it handed back already
        await Task.Delay(50);
        Assert.Equal(2, W.Hardware().Skip(hw).Count());
    }

    [Fact]
    public void Outside_couch_mode_there_is_no_loading_screen_to_show_and_the_shell_hears_so()
    {
        var replies = new List<IpcMessage>();
        var requests = new ShellRequests(W.Session(), W.Log, m => { replies.Add(m); return Task.CompletedTask; });
        requests.Handle(new CoverForGame("steam:10", "Starting A", null, null));
        Assert.Equal([new GameCovered("steam:10", false)], replies);
        Assert.Empty(W.Hardware());
    }

    [Fact]
    public async Task A_shell_that_never_says_it_stepped_aside_gets_the_loading_screen_handed_back_anyway()
    {
        HaveTvSnapshotFromThisBoot();
        var session = W.Session();
        session.Enter();
        int hw = W.Hardware().Count;
        var later = new TaskCompletionSource();
        var requests = new ShellRequests(session, W.Log, _ => Task.CompletedTask, _ => later.Task);
        requests.Handle(new CoverForGame("steam:10", "Starting A", null, null));
        later.SetResult();
        for (int i = 0; i < 100 && W.Hardware().Count - hw < 2; i++) await Task.Delay(10);
        Assert.Equal(["curtain show Starting A", "curtain hide"], W.Hardware().Skip(hw));
    }

    [Fact]
    public void The_game_running_is_followed_web_apps_do_not_count_and_a_shell_that_goes_forgets_it()
    {
        var requests = new ShellRequests(W.Session(), W.Log);
        requests.Handle(new GameStarted("webapp:youtube"));
        Assert.Null(requests.RunningGame);
        requests.Handle(new GameStarted("steam:1"));
        Assert.Equal("steam:1", requests.RunningGame);
        requests.Handle(new GameEnded("steam:2"));
        Assert.Equal("steam:1", requests.RunningGame);
        requests.Handle(new GameEnded("steam:1"));
        Assert.Null(requests.RunningGame);
        requests.Handle(new GameStarted("steam:1"));
        requests.ShellGone();
        Assert.Null(requests.RunningGame);
    }

    [Fact]
    public void A_running_web_app_is_followed_apart_from_games_for_the_controller_as_keys()
    {
        var requests = new ShellRequests(W.Session(), W.Log);
        requests.Handle(new GameStarted("webapp:youtube"));
        Assert.Equal("youtube", requests.RunningWebApp);
        Assert.Null(requests.RunningGame);
        requests.Handle(new GameEnded("steam:1"));
        Assert.Equal("youtube", requests.RunningWebApp);
        requests.Handle(new GameEnded(new string("webapp:youtube".AsSpan())));
        Assert.Null(requests.RunningWebApp);
        requests.Handle(new GameStarted("webapp:youtube"));
        requests.ShellGone();
        Assert.Null(requests.RunningWebApp);
        Assert.Contains(W.LogLines(), l => l.Contains("gone while the web app youtube ran"));
    }

    [Fact]
    public void GameEnded_from_the_pipe_clears_the_running_game_like_2026_11_19_00_35_18()
    {
        // Each message off the pipe carries its own string: comparing references never matched,
        // so the game stayed "running" and ShellGone said "gone while ... ran" after GameEnded.
        var requests = new ShellRequests(W.Session(), W.Log);
        requests.Handle(new GameStarted(new string("folder:overcooked".AsSpan())));
        requests.Handle(new GameEnded(new string("folder:overcooked".AsSpan())));
        Assert.Null(requests.RunningGame);
        requests.ShellGone();
        Assert.DoesNotContain(W.LogLines(), l => l.Contains("gone while"));
    }

    [Fact]
    public void The_player_opening_and_closing_is_followed_and_a_shell_that_goes_closes_it()
    {
        var session = W.Session();
        var requests = new ShellRequests(session, W.Log);
        requests.Handle(new PlayerChanged(true));
        Assert.True(session.Player.IsOpen);
        requests.Handle(new PlayerChanged(false));
        Assert.False(session.Player.IsOpen);
        requests.Handle(new PlayerChanged(true));
        requests.ShellGone();
        Assert.False(session.Player.IsOpen);
    }
}
