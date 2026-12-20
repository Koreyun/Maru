namespace Couch.Media.Playback;

/// <summary>What <see cref="AutoSkip.Decide"/> says about the playhead now.</summary>
public enum AutoSkipStep
{
    /// <summary>Nothing to do (not in an intro or recap, or this one was dealt with).</summary>
    None,
    /// <summary>Playing reached an intro or recap: jump to its end.</summary>
    Skip,
    /// <summary>The person moved into it by hand (a skip back, a scrub): it plays, and stays offered
    /// as a button.</summary>
    LeaveIt,
}

/// <summary>
/// Skip intros by themselves, as Plex's "Skip intro automatically" does: an intro
/// or recap the file marks (or Find intros found) is skipped as playing reaches it, once per
/// opening of the file. Only what playing reaches: moved into by hand (Left, a scrub, LT, "What
/// did they say?"), the person wants to see it, so it is left to play. Credits are never skipped
/// by themselves (that would start the next episode early); they stay on their button.
/// </summary>
public static class AutoSkip
{
    /// <summary>A step forward longer than this between two positions is a jump, not playing
    /// (positions come several times a second).</summary>
    public static readonly TimeSpan PlayedStep = TimeSpan.FromSeconds(3);

    /// <summary>With less than this of the chapter left, it is not worth a jump.</summary>
    public static readonly TimeSpan MinimumLeft = TimeSpan.FromSeconds(2);

    /// <summary>After a skip, a position this close below the jump's end counts as arrived (a seek
    /// may land a frame short); one further below was read before the jump.</summary>
    public static readonly TimeSpan ArrivedWithin = TimeSpan.FromSeconds(1);

    /// <param name="spans">The file's skippable chapters (PlayerViewModel.SkipSpans).</param>
    /// <param name="previous">The position before this one, or null for the first since the file
    /// opened.</param>
    /// <param name="position">Where the playhead is now.</param>
    /// <param name="handled">The spans already skipped or left to play since the file opened.</param>
    /// <param name="moving">The person is scrubbing now.</param>
    public static (AutoSkipStep Step, SkipSpan? Span) Decide(
        IReadOnlyList<SkipSpan> spans, TimeSpan? previous, TimeSpan position, IReadOnlySet<SkipSpan> handled, bool moving)
    {
        if (IntroChapters.At(spans, position) is not { } span) return (AutoSkipStep.None, null);
        if (span.Kind is not (SkipKind.Intro or SkipKind.Recap) || handled.Contains(span)) return (AutoSkipStep.None, null);
        if (moving) return (AutoSkipStep.LeaveIt, span);
        if (previous is { } p)
        {
            var step = position - p;
            if (step < TimeSpan.Zero || step > PlayedStep) return (AutoSkipStep.LeaveIt, span);
        }
        if (span.End - position < MinimumLeft) return (AutoSkipStep.None, null);
        return (AutoSkipStep.Skip, span);
    }

    /// <summary>The note over the film after a skip: "Skipped intro", "Skipped recap".</summary>
    public static string Note(SkipKind kind) => kind == SkipKind.Recap ? "Skipped recap" : "Skipped intro";
}
