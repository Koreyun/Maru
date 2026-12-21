using Couch.Core.Power;
using Couch.Tests.Fakes;

namespace Couch.Tests.Session;

/// <summary>The sleep timer's rules and the Power menu's model, with a fake host.</summary>
public class SleepTimerTests
{
    private static readonly DateTime T0 = new(2026, 11, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly List<string> _log = [];
    private readonly SleepTimer _timer;

    public SleepTimerTests() => _timer = new SleepTimer(ListSink.Logger(_log));

    private static PlayingNow Film(TimeSpan left, string path = @"D:\Films\Dune (2021).mkv") => new(path, "Dune", left);

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(120)]
    public void Minutes_fire_once_when_time_is_up(int minutes)
    {
        _timer.StartMinutes(minutes, T0);
        Assert.True(_timer.Running);
        Assert.Equal(minutes, _timer.Minutes);
        Assert.False(_timer.Tick(T0.AddMinutes(minutes).AddSeconds(-1), null).Fire);
        Assert.True(_timer.Tick(T0.AddMinutes(minutes), null).Fire);
        Assert.False(_timer.Running);
        Assert.False(_timer.Tick(T0.AddMinutes(minutes + 1), null).Fire); // once
    }

    [Fact]
    public void The_countdown_note_shows_only_in_the_last_minute()
    {
        _timer.StartMinutes(30, T0);
        Assert.Null(_timer.Tick(T0.AddMinutes(28), null).Note);
        Assert.Null(_timer.Tick(T0.AddMinutes(29).AddSeconds(-1), null).Note);
        Assert.Equal("Sleep timer: everything turns off in 60 s. Cancel it in Power.", _timer.Tick(T0.AddMinutes(29), null).Note);
        Assert.Equal("Sleep timer: everything turns off in 42 s. Cancel it in Power.", _timer.Tick(T0.AddMinutes(29).AddSeconds(18), null).Note);
        Assert.Equal("Sleep timer: everything turns off in 1 s. Cancel it in Power.", _timer.Tick(T0.AddMinutes(30).AddMilliseconds(-200), null).Note);
    }

    [Fact]
    public void Cancel_stops_it_for_good()
    {
        _timer.StartMinutes(30, T0);
        _timer.Cancel("test");
        Assert.False(_timer.Running);
        Assert.False(_timer.Tick(T0.AddHours(1), null).Fire);
        Assert.Contains("sleep timer: cancelled (test)", _log);
        Assert.Equal("Off", _timer.Describe(T0));
    }

    [Fact]
    public void Cancel_in_the_last_minute_ends_the_note()
    {
        _timer.StartMinutes(30, T0);
        Assert.NotNull(_timer.Tick(T0.AddMinutes(29).AddSeconds(30), null).Note);
        _timer.Cancel("Cancel chosen");
        var tick = _timer.Tick(T0.AddMinutes(29).AddSeconds(31), null);
        Assert.Null(tick.Note);
        Assert.False(tick.Fire);
    }

    [Fact]
    public void A_new_choice_replaces_the_old_one()
    {
        _timer.StartMinutes(30, T0);
        _timer.StartMinutes(90, T0.AddMinutes(10));
        Assert.False(_timer.Tick(T0.AddMinutes(30), null).Fire);
        Assert.True(_timer.Tick(T0.AddMinutes(100), null).Fire);
    }

    [Fact]
    public void A_minutes_timer_keeps_running_when_a_film_ends_first()
    {
        _timer.StartMinutes(120, T0);
        Assert.False(_timer.Tick(T0.AddMinutes(10), Film(TimeSpan.FromSeconds(5))).Fire);
        Assert.False(_timer.Tick(T0.AddMinutes(11), null).Fire); // the film ended; the timer did not
        Assert.True(_timer.Running);
        Assert.True(_timer.Tick(T0.AddMinutes(120), null).Fire);
    }

    [Fact]
    public void End_of_the_film_fires_when_it_plays_to_its_end()
    {
        _timer.StartAtEnd(Film(TimeSpan.FromMinutes(40)));
        Assert.Equal("At the end of the film", _timer.Describe(T0));
        Assert.False(_timer.Tick(T0, Film(TimeSpan.FromMinutes(39))).Fire);
        Assert.Null(_timer.Tick(T0, Film(TimeSpan.FromSeconds(61))).Note);
        Assert.Equal("Sleep timer: everything turns off in 30 s. Cancel it in Power.", _timer.Tick(T0, Film(TimeSpan.FromSeconds(30))).Note);
        Assert.False(_timer.Tick(T0, Film(TimeSpan.FromSeconds(1))).Fire);
        Assert.True(_timer.Tick(T0, null).Fire); // the player closed at the end
        Assert.False(_timer.Running);
    }

    [Fact]
    public void End_of_the_episode_fires_when_the_player_moves_on_to_the_next()
    {
        _timer.StartAtEnd(Film(TimeSpan.FromMinutes(5), @"D:\Shows\S01E01.mkv"));
        _timer.Tick(T0, Film(TimeSpan.FromSeconds(2), @"D:\Shows\S01E01.mkv"));
        Assert.True(_timer.Tick(T0, Film(TimeSpan.FromMinutes(44), @"D:\Shows\S01E02.mkv")).Fire);
    }

    [Fact]
    public void Closed_in_the_credits_counts_as_the_end()
    {
        _timer.StartAtEnd(Film(TimeSpan.FromMinutes(20)));
        _timer.Tick(T0, Film(TimeSpan.FromMinutes(2)));
        Assert.True(_timer.Tick(T0, null).Fire);
    }

    [Fact]
    public void A_film_stopped_well_before_its_end_cancels_the_timer_and_says_why()
    {
        _timer.StartAtEnd(Film(TimeSpan.FromMinutes(40)));
        _timer.Tick(T0, Film(TimeSpan.FromMinutes(35)));
        var tick = _timer.Tick(T0, null);
        Assert.False(tick.Fire);
        Assert.Equal("Dune was stopped before its end", tick.Cancelled);
        Assert.False(_timer.Running);
        Assert.Contains("sleep timer: cancelled (Dune was stopped before its end)", _log);
    }

    [Fact]
    public void A_film_that_closes_before_its_length_is_known_does_not_turn_everything_off()
    {
        // Bug hunt round 2: a film that failed to open, or B while it loaded, fired at once.
        _timer.StartAtEnd(null);
        Assert.False(_timer.Tick(T0, new PlayingNow(@"D:\Films\Missing.mkv", "Missing", null)).Fire);
        var closed = _timer.Tick(T0.AddSeconds(1), null);
        Assert.False(closed.Fire);
        Assert.Null(closed.Cancelled);
        Assert.True(_timer.Running);
        Assert.Equal("After the next film", _timer.Describe(T0));
        // The next film is followed, and its end turns everything off.
        Assert.False(_timer.Tick(T0.AddMinutes(1), Film(TimeSpan.FromMinutes(90))).Fire);
        Assert.False(_timer.Tick(T0.AddMinutes(2), Film(TimeSpan.FromSeconds(3))).Fire);
        Assert.True(_timer.Tick(T0.AddMinutes(3), null).Fire);
    }

    [Fact]
    public void A_film_still_loading_when_another_one_starts_follows_the_new_one()
    {
        _timer.StartAtEnd(new PlayingNow(@"D:\Films\Missing.mkv", "Missing", null));
        Assert.False(_timer.Tick(T0, Film(TimeSpan.FromMinutes(90))).Fire);
        Assert.Equal("Dune", _timer.PlayingTitle);
    }

    [Fact]
    public void Chosen_before_a_film_it_waits_for_the_next_one_and_follows_it()
    {
        _timer.StartAtEnd(null);
        Assert.Equal("After the next film", _timer.Describe(T0));
        Assert.False(_timer.Tick(T0.AddHours(1), null).Fire); // nothing playing yet: waits
        Assert.False(_timer.Tick(T0.AddHours(1), Film(TimeSpan.FromMinutes(90))).Fire);
        Assert.Equal("Dune", _timer.PlayingTitle);
        Assert.False(_timer.Tick(T0.AddHours(2.5), Film(TimeSpan.FromSeconds(70))).Fire); // ticked every second, to its end
        Assert.True(_timer.Tick(T0.AddHours(3), Film(TimeSpan.FromMinutes(70), @"D:\Films\Next.mkv")).Fire);
    }

    [Fact]
    public void Describe_counts_down_in_minutes()
    {
        _timer.StartMinutes(60, T0);
        Assert.Equal("60 min left", _timer.Describe(T0));
        Assert.Equal("42 min left", _timer.Describe(T0.AddMinutes(18).AddSeconds(5)));
        Assert.Equal("Under a minute", _timer.Describe(T0.AddMinutes(59).AddSeconds(30)));
    }

    // ---- the Power menu's model ----

    private sealed class Host(SleepTimer timer) : IPowerHost
    {
        public bool TvControl { get; set; } = true;
        public bool AgentRunning { get; set; } = true;
        public List<(PowerAction, string)> Sent { get; } = [];
        public SleepTimer Timer { get; } = timer;
        public PlayingNow? Playing { get; set; }
        public DateTime UtcNow { get; set; } = T0;

        public Task<bool> Request(PowerAction action, string why)
        {
            if (AgentRunning) Sent.Add((action, why));
            return Task.FromResult(AgentRunning);
        }
    }

    [Fact]
    public void The_menu_lists_the_timer_the_TV_and_the_PC_in_one_order()
    {
        var host = new Host(_timer);
        var menu = new PowerMenuModel(host, ListSink.Logger(_log));
        Assert.Equal(["Sleep timer", "Turn off the TV", "Sleep", "Restart", "Shut down"], menu.Choices.Select(PowerMenuModel.Words));
        host.TvControl = false;
        Assert.Equal(["Sleep timer", "Sleep", "Restart", "Shut down"], menu.Choices.Select(PowerMenuModel.Words));
        Assert.Equal("Off", menu.Value(PowerChoice.SleepTimer));
        Assert.Null(menu.Value(PowerChoice.Sleep));
    }

    [Theory]
    [InlineData(PowerChoice.TvOff, "Turn off the TV?", "Turn off")]
    [InlineData(PowerChoice.Sleep, "Put the PC to sleep?", "Sleep")]
    [InlineData(PowerChoice.Restart, "Restart the PC?", "Restart")]
    [InlineData(PowerChoice.ShutDown, "Shut down the PC?", "Shut down")]
    public void Every_action_asks_first(PowerChoice choice, string title, string confirm)
    {
        var q = PowerMenuModel.Question(choice);
        Assert.Equal(title, q.Title);
        Assert.Equal(confirm, q.Confirm);
        Assert.EndsWith(".", q.Body);
        Assert.Equal("Cancel", PowerQuestion.Cancel);
        if (choice != PowerChoice.TvOff) Assert.Contains("desk comes back first", q.Body);
    }

    [Fact]
    public async Task Confirming_asks_the_agent_and_says_what_happens()
    {
        var host = new Host(_timer);
        var menu = new PowerMenuModel(host, ListSink.Logger(_log));
        Assert.Equal("Going to sleep. Your desk comes back first.", await menu.Confirm(PowerChoice.Sleep, "the main menu"));
        Assert.Equal((PowerAction.Sleep, "Sleep chosen in the main menu"), host.Sent.Single());
        host.AgentRunning = false;
        Assert.Equal(PowerMenuModel.AgentMissing, await menu.Confirm(PowerChoice.ShutDown, "the quick menu"));
    }

    [Fact]
    public void The_timer_list_offers_minutes_the_film_and_off_when_running()
    {
        var host = new Host(_timer);
        var menu = new PowerMenuModel(host, ListSink.Logger(_log));
        Assert.Equal(["In 30 minutes", "In 1 hour", "In 90 minutes", "In 2 hours", "After the next film or episode"], menu.TimerChoices().Select(c => c.Title));
        Assert.DoesNotContain(menu.TimerChoices(), c => c.Current);

        host.Playing = Film(TimeSpan.FromMinutes(50));
        Assert.Equal("Everything turns off in 90 minutes", menu.ChooseTimer(menu.TimerChoices()[2]));
        var list = menu.TimerChoices();
        Assert.Equal("At the end of this film or episode", list[4].Title);
        Assert.Equal("Turn off the timer", list[^1].Title);
        Assert.True(list[2].Current);
        Assert.Equal("90 min left", menu.Value(PowerChoice.SleepTimer));

        Assert.Equal("Everything turns off when Dune ends", menu.ChooseTimer(list[4]));
        Assert.True(menu.TimerChoices()[4].Current);
        Assert.Equal("Sleep timer off", menu.ChooseTimer(menu.TimerChoices()[^1]));
        Assert.False(_timer.Running);
    }
}
