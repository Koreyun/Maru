using Couch.Core.Previews;

namespace Couch.Tests.Previews;

/// <summary>
/// The shelf's ambient preview never costs navigation: it
/// starts only after focus has rested 3 s, stops at once on any press, and never plays with
/// Previews off, Reduce motion on, under the screensaver, under a menu or on a compact shelf.
/// </summary>
public class PreviewRuleTests
{
    private static readonly PreviewWhere Free = new(Enabled: true, ReducedMotion: false, Screensaver: false, InFront: true, ShelfFull: true);
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void It_waits_for_focus_to_settle()
    {
        var rule = new PreviewRule();
        Assert.Equal(S(3), rule.Settle);
        rule.Focus("steam:1", S(10));
        Assert.Equal(S(13), rule.DueAt);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(12.9), Free));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(13), Free));
        Assert.True(rule.Active);
        Assert.Null(rule.DueAt);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(20), Free));
    }

    [Fact]
    public void Moving_on_restarts_the_wait_and_stops_one_playing_at_once()
    {
        var rule = new PreviewRule();
        rule.Focus("steam:1", S(0));
        rule.Focus("steam:2", S(2.5)); // a glide past: nothing ever started for 1
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(3), Free));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(5.5), Free));
        Assert.Equal("steam:2", rule.Focused);
        Assert.True(rule.Focus("steam:3", S(6)), "a move stops the preview playing");
        Assert.False(rule.Active);
        Assert.False(rule.Focus("steam:4", S(6.1)), "nothing was playing");
    }

    [Fact]
    public void Any_press_stops_it_and_it_comes_back_after_a_new_settle()
    {
        var rule = new PreviewRule();
        rule.Focus("steam:1", S(0));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(3), Free));
        Assert.True(rule.Pressed(S(4)));
        Assert.False(rule.Active);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(6.9), Free));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(7), Free));
    }

    [Theory]
    [InlineData(false, false, false, true, true, "Previews is off")]
    [InlineData(true, true, false, true, true, "Reduce motion is on")]
    [InlineData(true, false, true, true, true, "the screensaver is up")]
    [InlineData(true, false, false, false, true, "something is over the page")]
    [InlineData(true, false, false, true, false, "the shelf is compact")]
    public void It_never_starts_when_held(bool enabled, bool reduced, bool screensaver, bool inFront, bool full, string why)
    {
        var where = new PreviewWhere(enabled, reduced, screensaver, inFront, full);
        Assert.False(where.Allows);
        Assert.Equal(why, where.Why);
        var rule = new PreviewRule();
        rule.Focus("steam:1", S(0));
        for (double t = 3; t < 60; t += 0.5) Assert.Equal(PreviewStep.Nothing, rule.Tick(S(t), where));
        // Once the cover goes, it waits a whole settle before starting: never the instant a menu closes.
        rule.Tick(S(60), where);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(61), Free));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(63), Free));
    }

    [Fact]
    public void Something_coming_over_it_stops_it()
    {
        var rule = new PreviewRule();
        rule.Focus("steam:1", S(0));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(3), Free));
        Assert.Equal(PreviewStep.Stop, rule.Tick(S(5), Free with { Screensaver = true }));
        Assert.False(rule.Active);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(6), Free));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(8), Free));
        Assert.Equal(PreviewStep.Stop, rule.Tick(S(9), Free with { ReducedMotion = true }));
    }

    [Fact]
    public void An_item_without_a_trailer_is_not_asked_again()
    {
        var rule = new PreviewRule();
        rule.Focus("steam:1", S(0));
        Assert.Equal(PreviewStep.Start, rule.Tick(S(3), Free));
        rule.NoPreview("steam:1");
        Assert.False(rule.Active);
        Assert.Null(rule.DueAt);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(30), Free));
        rule.Focus("steam:2", S(31));
        rule.Focus("steam:1", S(32));
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(40), Free));
        Assert.True(rule.KnownWithout("steam:1"));
    }

    [Fact]
    public void Nothing_previewable_focused_means_nothing_waits()
    {
        var rule = new PreviewRule();
        rule.Focus(null, S(0));
        Assert.Null(rule.DueAt);
        Assert.Equal(PreviewStep.Nothing, rule.Tick(S(10), Free));
    }

    [Fact]
    public void The_remembered_list_is_bounded()
    {
        var rule = new PreviewRule();
        for (int i = 0; i < PreviewRule.MaxRemembered + 10; i++) rule.NoPreview("steam:" + i);
        Assert.False(rule.KnownWithout("steam:0"));
        Assert.True(rule.KnownWithout("steam:" + (PreviewRule.MaxRemembered + 9)));
    }
}
