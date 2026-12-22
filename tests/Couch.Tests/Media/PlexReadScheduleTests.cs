using Couch.Media.Plex;

namespace Couch.Tests.Media;

/// <summary>A Plex server's whole list is read again rarely, and never where it could disturb anything.</summary>
public class PlexReadScheduleTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 20, 0, 0, DateTimeKind.Utc);

    private static PlexReadConditions Due => new()
    {
        HasList = true,
        LoadedUtc = Now.AddHours(-2),
        AskedUtc = Now.AddHours(-2).AddSeconds(-8),
        SinceLastInput = TimeSpan.FromMinutes(5),
    };

    [Fact]
    public void A_due_list_is_read_at_a_quiet_moment() => Assert.True(PlexReadSchedule.Decide(Due, Now).Read);

    [Fact]
    public void Never_while_a_video_is_open_however_old_the_list_and_however_long_without_a_press()
    {
        var watching = Due with { VideoOnScreen = true, LoadedUtc = null, AskedUtc = null, SinceLastInput = TimeSpan.FromHours(2) };
        Assert.False(PlexReadSchedule.Decide(watching, Now).Read);
        Assert.False(PlexReadSchedule.Decide(watching with { HasList = false }, Now).Read);
    }

    [Fact]
    public void Never_while_a_game_or_app_runs() => Assert.False(PlexReadSchedule.Decide(Due with { GameRunning = true }, Now).Read);

    [Fact]
    public void Not_while_someone_is_pressing_buttons()
    {
        var verdict = PlexReadSchedule.Decide(Due with { SinceLastInput = TimeSpan.FromSeconds(29) }, Now);
        Assert.False(verdict.Read);
        Assert.True(verdict.Due);
    }

    [Fact]
    public void A_list_read_within_the_hour_is_left()
    {
        var fresh = Due with { LoadedUtc = Now.AddMinutes(-59), AskedUtc = Now.AddMinutes(-60) };
        Assert.False(PlexReadSchedule.Decide(fresh, Now).Due);
        Assert.True(PlexReadSchedule.Decide(fresh, Now.AddMinutes(1)).Read);
    }

    [Fact]
    public void With_nothing_to_show_yet_the_first_read_does_not_wait_for_a_pause_in_the_presses() =>
        Assert.True(PlexReadSchedule.Decide(new PlexReadConditions { SinceLastInput = TimeSpan.Zero }, Now).Read);

    [Fact]
    public void A_server_that_did_not_answer_is_left_ten_minutes()
    {
        var failed = Due with { AskedUtc = Now.AddMinutes(-9) };
        Assert.False(PlexReadSchedule.Decide(failed, Now).Due);
        Assert.True(PlexReadSchedule.Decide(failed, Now.AddMinutes(1)).Read);
    }
}
