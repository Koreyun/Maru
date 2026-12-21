using Couch.Core.Idle;
using Couch.Core.Settings;

namespace Couch.Tests.Idle;

/// <summary>
/// The screensaver's rules: when art mode starts and never,
/// the swallowed press that wakes it, the dim and the TV off, and the settings.
/// </summary>
public class ArtModeStateTests
{
    private static readonly DateTime T0 = new(2026, 11, 17, 21, 0, 0, DateTimeKind.Utc);
    private static readonly ArtModeOptions Ten = new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10), 0.4, null);
    private static readonly ArtModeWhere Page = ArtModeWhere.OnAPage;

    private static DateTime At(double minutes) => T0.AddMinutes(minutes);

    [Fact]
    public void It_starts_after_the_set_time_without_a_press_and_the_timer_waits_for_exactly_that()
    {
        var s = new ArtModeState(Ten, T0);
        var first = s.Tick(At(0), Page);
        Assert.Equal(ArtChange.None, first.Change);
        Assert.Equal(TimeSpan.FromMinutes(10), first.Next);

        var early = s.Tick(At(9.5), Page);
        Assert.Equal(ArtChange.None, early.Change);
        Assert.Equal(TimeSpan.FromMinutes(0.5), early.Next);

        var start = s.Tick(At(10), Page);
        Assert.Equal(ArtChange.Started, start.Change);
        Assert.Equal(ArtPhase.Art, s.Phase);
        Assert.Equal(At(10), s.ArtSinceUtc);
        Assert.Equal(TimeSpan.FromMinutes(10), start.Next); // next: the dim
    }

    [Fact]
    public void A_press_starts_the_idle_time_again()
    {
        var s = new ArtModeState(Ten, T0);
        Assert.Equal(PressOutcome.Pass, s.Press(At(8)));
        var step = s.Tick(At(10), Page);
        Assert.Equal(ArtChange.None, step.Change);
        Assert.Equal(TimeSpan.FromMinutes(8), step.Next);
        Assert.Equal(ArtChange.Started, s.Tick(At(18), Page).Change);
    }

    [Theory]
    [InlineData(false, true, false, false, false, ArtModeBlock.NotInCouch)]
    [InlineData(true, false, false, false, false, ArtModeBlock.NotInFront)]
    [InlineData(true, true, true, false, false, ArtModeBlock.Video)]
    [InlineData(true, true, false, true, false, ArtModeBlock.Game)]
    [InlineData(true, false, false, true, false, ArtModeBlock.Game)]
    [InlineData(true, true, false, false, true, ArtModeBlock.QuickMenu)]
    public void Never_at_the_desk_over_a_game_a_film_or_the_quick_menu(bool couch, bool front, bool video, bool game, bool quick, ArtModeBlock expected)
    {
        var where = new ArtModeWhere(couch, front, video, game, quick);
        Assert.Equal(expected, ArtModeState.Blocked(Ten, where));
        var s = new ArtModeState(Ten, T0);
        for (int m = 0; m <= 120; m += 5)
        {
            var step = s.Tick(At(m), where);
            Assert.Equal(ArtChange.None, step.Change);
            // Held off: looked at again once a minute at most, never in a busy loop.
            Assert.Equal(ArtModeState.BlockedRecheck, step.Next);
        }
        Assert.Equal(ArtPhase.Awake, s.Phase);
    }

    [Fact]
    public void Off_means_never_and_no_timer_at_all()
    {
        var off = Ten with { StartAfter = TimeSpan.Zero };
        var s = new ArtModeState(off, T0);
        var step = s.Tick(At(600), Page);
        Assert.Equal(ArtChange.None, step.Change);
        Assert.Null(step.Next);
        Assert.Equal(ArtModeBlock.Off, ArtModeState.Blocked(off, Page));
    }

    [Fact]
    public void A_film_ending_does_not_start_it_at_once_the_idle_time_counts_from_the_last_press()
    {
        var s = new ArtModeState(Ten, T0);
        var film = Page with { VideoOnScreen = true };
        Assert.Equal(ArtChange.None, s.Tick(At(30), film).Change);
        // B left the player: that press counts, so art mode waits its full time from there.
        s.Press(At(110));
        Assert.Equal(ArtChange.None, s.Tick(At(111), Page).Change);
        Assert.Equal(ArtChange.Started, s.Tick(At(120), Page).Change);
    }

    [Fact]
    public void The_shell_coming_back_from_a_game_counts_as_use()
    {
        var s = new ArtModeState(Ten, T0);
        Assert.Equal(ArtChange.None, s.Tick(At(50), Page with { GameRunning = true, ShellInFront = false }).Change);
        s.Activity(At(90)); // the game ended, the shell came to the front
        Assert.Equal(ArtChange.None, s.Tick(At(95), Page).Change);
        Assert.Equal(ArtChange.Started, s.Tick(At(100), Page).Change);
    }

    [Fact]
    public void Any_press_wakes_it_and_is_swallowed_then_presses_are_the_pages_again()
    {
        var s = new ArtModeState(Ten, T0);
        s.Tick(At(10), Page);
        Assert.True(s.Showing);

        var wake = At(12);
        Assert.Equal(PressOutcome.Swallow, s.Press(wake));
        Assert.Equal(ArtPhase.Awake, s.Phase);
        Assert.Null(s.ArtSinceUtc);
        // A held button's repeat right after the wake is swallowed too...
        Assert.Equal(PressOutcome.Swallow, s.Press(wake + TimeSpan.FromMilliseconds(300)));
        // ...a new press after the guard is the page's.
        Assert.Equal(PressOutcome.Pass, s.Press(wake + ArtModeState.WakeGuard + TimeSpan.FromMilliseconds(1)));
        // And the idle time starts again from that press.
        Assert.Equal(ArtChange.None, s.Tick(At(21), Page).Change);
    }

    [Fact]
    public void Dimmed_and_with_the_TV_off_a_press_still_wakes_it_and_is_swallowed()
    {
        var s = new ArtModeState(Ten with { TvOffAfter = TimeSpan.FromMinutes(30) }, T0);
        s.Tick(At(10), Page);
        s.Tick(At(20), Page);
        s.Tick(At(50), Page);
        Assert.Equal(ArtPhase.TvOff, s.Phase);
        Assert.Equal(PressOutcome.Swallow, s.Press(At(55)));
        Assert.False(s.Showing);
    }

    [Fact]
    public void Something_taking_over_ends_it_without_swallowing_the_next_press()
    {
        var s = new ArtModeState(Ten, T0);
        s.Tick(At(10), Page);
        var step = s.Tick(At(11), Page with { ShellInFront = false });
        Assert.Equal(ArtChange.Stopped, step.Change);
        Assert.Contains("not in front", step.Why);
        Assert.False(s.Showing);
        Assert.Equal(PressOutcome.Pass, s.Press(At(11) + TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void It_dims_after_the_further_time_then_the_TV_goes_off_once_only_when_asked()
    {
        var s = new ArtModeState(Ten with { TvOffAfter = TimeSpan.FromMinutes(30) }, T0);
        Assert.Equal(ArtChange.Started, s.Tick(At(10), Page).Change);
        var notYet = s.Tick(At(19), Page);
        Assert.Equal(ArtChange.None, notYet.Change);
        Assert.Equal(TimeSpan.FromMinutes(1), notYet.Next);

        var dim = s.Tick(At(20), Page);
        Assert.Equal(ArtChange.Dimmed, dim.Change);
        Assert.Equal(ArtPhase.Dimmed, s.Phase);
        Assert.Equal(TimeSpan.FromMinutes(30), dim.Next);

        Assert.Equal(ArtChange.None, s.Tick(At(49), Page).Change);
        var off = s.Tick(At(50), Page);
        Assert.Equal(ArtChange.TvOff, off.Change);
        Assert.Null(off.Next); // nothing more to do: no timer while the TV is off
        Assert.Equal(ArtChange.None, s.Tick(At(200), Page).Change);
    }

    [Fact]
    public void Without_the_TV_setting_it_stays_dimmed_with_no_timer()
    {
        var s = new ArtModeState(Ten, T0);
        s.Tick(At(10), Page);
        var dim = s.Tick(At(20), Page);
        Assert.Equal(ArtChange.Dimmed, dim.Change);
        Assert.Null(dim.Next);
        Assert.Equal(ArtChange.None, s.Tick(At(600), Page).Change);
        Assert.Equal(ArtPhase.Dimmed, s.Phase);
    }

    [Fact]
    public void The_settings_turn_into_the_options_and_the_TV_needs_TV_control()
    {
        var defaults = ArtModeOptions.From(TestPc.Settings);
        Assert.Equal(TimeSpan.FromMinutes(10), defaults.StartAfter);
        Assert.Equal(TimeSpan.FromMinutes(10), defaults.DimAfter);
        Assert.Equal(0.4, defaults.DimBrightness, 3);
        Assert.Null(defaults.TvOffAfter); // off by default
        Assert.True(defaults.Enabled);

        var tv = ArtModeOptions.From(TestPc.After(new CouchSettings { ScreensaverTvOffMinutes = 20, TvControl = true }));
        Assert.Equal(TimeSpan.FromMinutes(20), tv.TvOffAfter);
        Assert.Null(ArtModeOptions.From(TestPc.After(new CouchSettings { ScreensaverTvOffMinutes = 20, TvControl = false })).TvOffAfter);
        Assert.False(ArtModeOptions.From(TestPc.After(new CouchSettings { ScreensaverMinutes = 0 })).Enabled);
        Assert.Equal(0.1, ArtModeOptions.From(TestPc.After(new CouchSettings { ScreensaverDimPercent = -5 })).DimBrightness, 3);
        Assert.Contains("TV left on", defaults.ToString());
    }
}
