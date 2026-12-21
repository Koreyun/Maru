using Couch.Media.Playback;

namespace Couch.Tests.Media;

/// <summary>Skip intros by themselves (setting SkipIntroAutomatically): what playing reaches is skipped once; what a hand moved into plays.</summary>
public class AutoSkipTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static readonly SkipSpan Recap = new(SkipKind.Recap, S(0), S(40), "Previously on");
    private static readonly SkipSpan Intro = new(SkipKind.Intro, S(40), S(130), "Opening");
    private static readonly SkipSpan Credits = new(SkipKind.Credits, S(2900), S(3000), "End Credits");
    private static readonly IReadOnlyList<SkipSpan> Spans = [Recap, Intro, Credits];
    private static readonly HashSet<SkipSpan> None = [];

    [Fact]
    public void The_setting_is_off_by_default() => Assert.False(new Couch.Core.Settings.CouchSettings().SkipIntroAutomatically);

    [Fact]
    public void Playing_into_an_intro_skips_it()
    {
        Assert.Equal((AutoSkipStep.Skip, Intro), AutoSkip.Decide(Spans, S(39.8), S(40.1), None, moving: false));
        // The first position after the file opens (a resume inside the recap, or its very start) counts as playing.
        Assert.Equal((AutoSkipStep.Skip, Recap), AutoSkip.Decide(Spans, null, S(0), None, moving: false));
    }

    [Fact]
    public void Once_skipped_or_left_it_is_not_touched_again()
    {
        Assert.Equal((AutoSkipStep.None, null), AutoSkip.Decide(Spans, S(50), S(50.25), new HashSet<SkipSpan> { Intro }, moving: false));
    }

    [Fact]
    public void Moved_into_by_hand_it_plays()
    {
        // Left (10 s back) from just after the intro, a jump forward (RT), and a scrub under way.
        Assert.Equal((AutoSkipStep.LeaveIt, Intro), AutoSkip.Decide(Spans, S(135), S(125), None, moving: false));
        Assert.Equal((AutoSkipStep.LeaveIt, Intro), AutoSkip.Decide(Spans, S(10), S(60), None, moving: false));
        Assert.Equal((AutoSkipStep.LeaveIt, Intro), AutoSkip.Decide(Spans, S(60), S(60.2), None, moving: true));
    }

    [Fact]
    public void Credits_and_the_last_moments_of_a_chapter_are_left_alone()
    {
        Assert.Equal((AutoSkipStep.None, null), AutoSkip.Decide(Spans, S(2899.8), S(2900.1), None, moving: false));
        Assert.Equal((AutoSkipStep.None, null), AutoSkip.Decide(Spans, S(128.5), S(128.75), None, moving: false));
        Assert.Equal((AutoSkipStep.None, null), AutoSkip.Decide(Spans, S(200), S(200.25), None, moving: false));
    }

    [Fact]
    public void The_note_says_what_was_skipped()
    {
        Assert.Equal("Skipped intro", AutoSkip.Note(SkipKind.Intro));
        Assert.Equal("Skipped recap", AutoSkip.Note(SkipKind.Recap));
    }
}
