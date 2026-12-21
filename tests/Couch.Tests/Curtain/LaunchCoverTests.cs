using Couch.Core.Curtain;

namespace Couch.Tests.Curtain;

/// <summary>
/// The ordering rules for handing the TV from the shell's loading screen to a game (Core
/// LaunchCover), with times passed in. Tonight's log (2026-11-15) is the case that broke: the
/// shell stepped aside the second REANIMAL's process appeared, 4 s (and once 21 s) before its
/// window took the front, and the desk showed in between.
/// </summary>
public class LaunchCoverTests
{
    private static readonly LaunchCoverOptions Defaults = new();

    [Theory]
    [InlineData(true, true, false)]   // in front: nothing to do
    [InlineData(false, true, true)]   // another window in front at Play: take it first
    [InlineData(false, false, false)] // TakeFrontAtPlay off: launch from where it is
    public void The_shell_takes_the_front_before_launching_only_when_it_does_not_have_it(bool inFront, bool setting, bool take) =>
        Assert.Equal(take, LaunchCover.MustTakeFrontAtPlay(new LaunchCoverOptions { TakeFrontAtPlay = setting }, inFront));

    [Fact]
    public void The_games_process_alone_never_uncovers_the_TV()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        c.GameProcessSeen();
        for (double t = 0; t < 7.9; t += 0.1) Assert.Equal(LaunchStep.Wait, c.Next(t));
    }

    [Fact]
    public void The_shell_steps_aside_once_the_game_has_held_the_front_for_the_settle_time()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        c.GameProcessSeen();
        c.ShellFront(false, 4.2); // REANIMAL's window took the front
        Assert.Equal(LaunchStep.Wait, c.Next(4.2));
        Assert.Equal(LaunchStep.Wait, c.Next(5.1));
        Assert.Equal(5.2, c.NextDeadline()!.Value, 6);
        Assert.Equal(LaunchStep.StepAside, c.Next(5.2));
        Assert.Contains("in front", c.Why);
        Assert.Equal(LaunchStep.Wait, c.Next(6)); // once
        Assert.Null(c.NextDeadline());
    }

    [Fact]
    public void Getting_the_front_back_starts_the_settle_time_again()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        c.ShellFront(false, 1);
        c.ShellFront(true, 1.5);   // a launcher flashed up and went
        Assert.Equal(LaunchStep.Wait, c.Next(2.5));
        c.ShellFront(false, 3);
        Assert.Equal(LaunchStep.Wait, c.Next(3.9));
        Assert.Equal(LaunchStep.StepAside, c.Next(4.0));
    }

    [Fact]
    public void A_shell_already_out_of_the_front_at_Play_waits_for_the_cover_time()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: false);
        Assert.False(c.ShellWasInFrontAtPlay);
        Assert.Equal(LaunchStep.Wait, c.Next(5));
        Assert.Equal(LaunchStep.AskCurtain, c.Next(8));
    }

    [Fact]
    public void After_the_cover_time_the_agents_loading_screen_is_asked_up_before_the_shell_steps_aside()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        Assert.Equal(8, c.NextDeadline()!.Value, 6);
        Assert.Equal(LaunchStep.AskCurtain, c.Next(8));
        Assert.True(c.AskedCurtain);
        Assert.Equal(LaunchStep.Wait, c.Next(8.5)); // never aside before it answers ...
        c.CurtainAnswered(up: true);
        Assert.Equal(LaunchStep.StepAside, c.Next(8.6)); // ... and at once when it is up
        Assert.Contains("loading screen is up", c.Why);
    }

    [Fact]
    public void An_agent_that_never_answers_lets_the_shell_go_after_the_wait()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        Assert.Equal(LaunchStep.AskCurtain, c.Next(8));
        Assert.Equal(11, c.NextDeadline()!.Value, 6);
        Assert.Equal(LaunchStep.Wait, c.Next(10.9));
        Assert.Equal(LaunchStep.StepAside, c.Next(11));
        Assert.Contains("did not answer", c.Why);
    }

    [Fact]
    public void No_loading_screen_outside_couch_mode_lets_the_shell_go_at_once()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        Assert.Equal(LaunchStep.AskCurtain, c.Next(8));
        c.CurtainAnswered(up: false);
        Assert.Equal(LaunchStep.StepAside, c.Next(8.1));
    }

    [Fact]
    public void The_game_taking_the_front_while_the_loading_screen_comes_up_still_steps_aside_once()
    {
        var c = new LaunchCover(Defaults, 0, shellInFront: true);
        Assert.Equal(LaunchStep.AskCurtain, c.Next(8));
        c.ShellFront(false, 8.2);
        Assert.Equal(LaunchStep.StepAside, c.Next(9.3));
        c.CurtainAnswered(up: true);
        Assert.Equal(LaunchStep.Wait, c.Next(9.4));
    }

    [Fact]
    public void Each_rule_can_be_switched_off()
    {
        // The old way: aside when the process is seen.
        var old = new LaunchCover(Defaults with { WaitForGameInFront = false }, 0, true);
        Assert.Equal(LaunchStep.Wait, old.Next(0.1));
        old.GameProcessSeen();
        Assert.Equal(LaunchStep.StepAside, old.Next(0.2));

        // No settle time: aside the moment the front goes.
        var now = new LaunchCover(Defaults with { GameInFrontSettleSeconds = 0 }, 0, true);
        now.ShellFront(false, 3);
        Assert.Equal(LaunchStep.StepAside, now.Next(3));

        // No hand-over: aside when the cover time is over.
        var straight = new LaunchCover(Defaults with { CurtainFirst = false }, 0, true);
        Assert.Equal(LaunchStep.StepAside, straight.Next(8));
        Assert.False(straight.AskedCurtain);

        // No cover limit: the loading screen waits for the game for as long as it takes.
        var forever = new LaunchCover(Defaults with { CoverSeconds = 0 }, 0, true);
        Assert.Equal(LaunchStep.Wait, forever.Next(600));
        Assert.Null(forever.NextDeadline());
    }

    [Fact]
    public void The_options_say_what_they_are_for_the_log()
    {
        Assert.Equal("WaitForGameInFront=True, GameInFrontSettleSeconds=1, CoverSeconds=8, CurtainFirst=True, CurtainWaitSeconds=3, TakeFrontAtPlay=True", Defaults.ToString());
    }
}
