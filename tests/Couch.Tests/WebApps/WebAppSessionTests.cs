using Couch.Core.WebApps;

namespace Couch.Tests.WebApps;

/// <summary>The launch and return rules of a web app (Core WebAppSession), without Windows.</summary>
public sealed class WebAppSessionTests
{
    [Fact]
    public void A_fresh_app_is_started_and_runs_once_its_window_is_up()
    {
        var s = new WebAppSession();
        Assert.Equal(WebAppCommand.Start, s.Launch(alreadyRunning: false, now: 0));
        Assert.Equal(WebAppPhase.Starting, s.Phase);
        Assert.Equal(WebAppCommand.None, s.Seen(running: true, hasWindow: false, now: 0.5));
        Assert.Equal(WebAppPhase.Starting, s.Phase);
        Assert.Equal(WebAppCommand.None, s.Seen(running: true, hasWindow: true, now: 1));
        Assert.Equal(WebAppPhase.Running, s.Phase);
        Assert.True(s.Started);
        Assert.Equal(WebAppCommand.None, s.Launch(false, 2)); // a second press while it runs does nothing
    }

    [Fact]
    public void An_app_minimised_earlier_is_restored_never_started_twice()
    {
        var s = new WebAppSession();
        Assert.Equal(WebAppCommand.Restore, s.Launch(alreadyRunning: true, now: 0));
        s.Seen(true, true, 0.25);
        Assert.Equal(WebAppPhase.Running, s.Phase);
    }

    [Fact]
    public void Guide_closes_the_app_and_the_run_ends_at_once()
    {
        var s = Running();
        Assert.Equal(WebAppCommand.Close, s.ReturnRequested(WebAppReturnMode.Close, now: 10));
        Assert.Equal(WebAppPhase.Returning, s.Phase);
        Assert.Equal(WebAppCommand.None, s.ReturnRequested(WebAppReturnMode.Close, now: 10.1)); // a second Guide does nothing more
        Assert.Equal(WebAppCommand.Finish, s.Done());
        Assert.Equal(WebAppPhase.Ended, s.Phase);
        Assert.Equal("closed by Guide", s.Why);
    }

    [Fact]
    public void Guide_minimises_the_app_when_the_setting_says_so()
    {
        var s = Running();
        Assert.Equal(WebAppCommand.Minimise, s.ReturnRequested(WebAppReturnMode.Minimise, now: 10));
        Assert.Equal(WebAppCommand.Finish, s.Done());
        Assert.Equal(WebAppReturnMode.Minimise, s.ReturnedBy);
        Assert.False(s.MustForceClose(stillRunning: true, now: 100)); // a minimised app is meant to keep running
    }

    [Fact]
    public void A_closed_app_that_stays_is_ended_after_the_grace_once()
    {
        var s = Running(new WebAppSessionOptions { CloseGraceSeconds = 5 });
        s.ReturnRequested(WebAppReturnMode.Close, now: 10);
        s.Done();
        Assert.False(s.MustForceClose(stillRunning: true, now: 14.9));
        Assert.True(s.MustForceClose(stillRunning: true, now: 15));
        Assert.False(s.MustForceClose(stillRunning: true, now: 20));
    }

    [Fact]
    public void A_closed_app_that_went_is_left_alone()
    {
        var s = Running();
        s.ReturnRequested(WebAppReturnMode.Close, now: 10);
        s.Done();
        Assert.False(s.MustForceClose(stillRunning: false, now: 60));
    }

    [Fact]
    public void Guide_while_it_starts_still_brings_maru_back()
    {
        var s = new WebAppSession();
        s.Launch(false, 0);
        Assert.Equal(WebAppCommand.Close, s.ReturnRequested(WebAppReturnMode.Close, now: 0.5));
    }

    [Fact]
    public void Guide_before_launch_or_after_the_end_does_nothing()
    {
        var idle = new WebAppSession();
        Assert.Equal(WebAppCommand.None, idle.ReturnRequested(WebAppReturnMode.Close, 0));
        Assert.Equal(WebAppCommand.None, idle.Done());
        var ended = Running();
        ended.ReturnRequested(WebAppReturnMode.Close, 1);
        ended.Done();
        Assert.Equal(WebAppCommand.None, ended.ReturnRequested(WebAppReturnMode.Close, 2));
    }

    [Fact]
    public void Closing_the_app_from_inside_ends_the_run_once_it_stays_gone()
    {
        var s = Running(new WebAppSessionOptions { GoneSeconds = 1 });
        Assert.Equal(WebAppCommand.None, s.Seen(running: true, hasWindow: false, now: 20));
        Assert.Equal(WebAppCommand.None, s.Seen(running: true, hasWindow: true, now: 20.5)); // back: one look fell between windows
        Assert.Equal(WebAppCommand.None, s.Seen(running: false, hasWindow: false, now: 30));
        Assert.Equal(WebAppCommand.Finish, s.Seen(running: false, hasWindow: false, now: 31));
        Assert.Equal("it closed by itself", s.Why);
        Assert.Null(s.ReturnedBy);
    }

    [Fact]
    public void An_app_whose_window_never_appears_gives_up_after_the_start_timeout()
    {
        var s = new WebAppSession(new WebAppSessionOptions { StartTimeoutSeconds = 60 });
        s.Launch(false, 0);
        Assert.Equal(WebAppCommand.None, s.Seen(false, false, 59));
        Assert.Equal(WebAppCommand.Finish, s.Seen(false, false, 60));
        Assert.False(s.Started);
    }

    private static WebAppSession Running(WebAppSessionOptions? o = null)
    {
        var s = new WebAppSession(o);
        s.Launch(false, 0);
        s.Seen(true, true, 1);
        return s;
    }
}
