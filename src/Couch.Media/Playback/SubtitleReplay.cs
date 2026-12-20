namespace Couch.Media.Playback;

/// <summary>"What did they say?": its named values.</summary>
public sealed record SubtitleReplayOptions
{
    /// <summary>How far back one press goes.</summary>
    public TimeSpan Rewind { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The subtitles stay on for this much of the film from where it went back to.</summary>
    public TimeSpan ShowFor { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>True: the subtitles go off again exactly where the button was pressed, instead of after <see cref="ShowFor"/>.</summary>
    public bool EndAtPressPoint { get; init; }

    /// <summary>The playhead this far before where it went back to counts as moved elsewhere (a jump back): the subtitles go back as they were.</summary>
    public TimeSpan JumpTolerance { get; init; } = TimeSpan.FromSeconds(2);

    public static readonly SubtitleReplayOptions Default = new();
}

/// <summary>What the player does for one step of the replay.</summary>
/// <param name="SeekTo">Go back to here (null: stay).</param>
/// <param name="ChangeSubtitles">Switch the subtitles (true) to <paramref name="TrackId"/> (null = off).</param>
public sealed record SubtitleReplayStep(TimeSpan? SeekTo, bool ChangeSubtitles, int? TrackId, string Why);

/// <summary>
/// "What did they say?": one press goes back <see cref="SubtitleReplayOptions.Rewind"/> and turns
/// subtitles on in the preferred language (a full track, not a forced one) until the film is
/// <see cref="SubtitleReplayOptions.ShowFor"/> past where it went back to (or at the press point,
/// <see cref="SubtitleReplayOptions.EndAtPressPoint"/>); then the subtitles are put back exactly
/// as they were (off, or the forced track). With subtitles already on it only goes back. Pressed
/// again while it runs, it goes back again and keeps the first "as they were". A jump elsewhere
/// (a scrub, a chapter) ends it early, putting them back; choosing subtitles in the panel ends it
/// without putting anything back (the person's own choice wins). The temporary track is never
/// kept as the file's choice. Pure, so tested as a state machine (SubtitleReplayTests).
/// </summary>
public sealed class SubtitleReplay(SubtitleReplayOptions? options = null)
{
    private readonly SubtitleReplayOptions _o = options ?? SubtitleReplayOptions.Default;
    private bool _landed;

    public bool Active { get; private set; }

    /// <summary>The subtitles to put back (null = off), and whether there is anything to put back.</summary>
    public int? Previous { get; private set; }
    public bool Restores { get; private set; }

    /// <summary>The track turned on for the replay (null when subtitles were already on).</summary>
    public int? Shown { get; private set; }

    /// <summary>Where it was first pressed, where it went back to, and where the subtitles go back as they were.</summary>
    public TimeSpan PressedAt { get; private set; }
    public TimeSpan From { get; private set; }
    public TimeSpan Until { get; private set; }

    /// <summary>The track for the replay: a full (not forced) one in the preferred language, the sound's, English, else any.</summary>
    public static int? Pick(IReadOnlyList<MediaTrack> subtitles, string? preferred, string? audioLanguage)
    {
        var full = subtitles.Where(t => !t.IsForced).ToList();
        var languages = new List<string>();
        if (preferred is { Length: > 0 } p && p != TrackChoice.Automatic && p != TrackChoice.Off) languages.Add(p);
        if (audioLanguage is { Length: > 0 } a) languages.Add(a);
        languages.Add("eng");
        foreach (var lang in languages)
            if (full.Where(t => TrackChoice.SameLanguage(t.Language, lang)).OrderByDescending(t => t.IsDefault).ThenBy(t => t.Id).FirstOrDefault() is { } t)
                return t.Id;
        return full.OrderByDescending(t => t.IsDefault).ThenBy(t => t.Id).FirstOrDefault()?.Id
            ?? subtitles.OrderBy(t => t.Id).FirstOrDefault()?.Id;
    }

    /// <summary>The button: where to go back to, and the subtitles to show (none when they are on already, or the file has none).</summary>
    public SubtitleReplayStep Press(TimeSpan position, IReadOnlyList<MediaTrack> subtitles, string? preferred, string? audioLanguage)
    {
        var to = position - _o.Rewind < TimeSpan.Zero ? TimeSpan.Zero : position - _o.Rewind;
        _landed = false;
        if (Active)
        {
            From = to;
            Until = _o.EndAtPressPoint ? PressedAt : Max(Until, to + _o.ShowFor);
            return new(to, false, Shown, "pressed again: further back, the subtitles stay");
        }
        var current = subtitles.FirstOrDefault(t => t.IsSelected);
        Active = true;
        PressedAt = position;
        From = to;
        Until = _o.EndAtPressPoint ? position : to + _o.ShowFor;
        Previous = current?.Id;
        if (current is { IsForced: false })
        {
            Restores = false;
            Shown = null;
            return new(to, false, current.Id, "subtitles already on: back only");
        }
        Shown = Pick(subtitles, preferred, audioLanguage);
        if (Shown is null)
        {
            Restores = false;
            return new(to, false, null, "this file has no subtitles: back only");
        }
        Restores = true;
        return new(to, true, Shown, current is null ? "subtitles were off" : "only the forced subtitles were on");
    }

    /// <summary>The playhead moved: the step that puts the subtitles back once the replay is over (or jumped away from), else null.</summary>
    public SubtitleReplayStep? At(TimeSpan position)
    {
        if (!Active) return null;
        bool inside = position >= From - _o.JumpTolerance && position < Until;
        // Until the seek back has landed, the player still reports where it was pressed.
        if (!_landed) { _landed = inside; return null; }
        string? why = position >= Until ? "past the replay" : position < From - _o.JumpTolerance ? "the film jumped back before the replay" : null;
        return why is null ? null : End(why);
    }

    /// <summary>Ends it now (the player closing, a new file): puts the subtitles back when there is something to put back.</summary>
    public SubtitleReplayStep? End(string why)
    {
        if (!Active) return null;
        Active = false;
        bool restore = Restores;
        Restores = false;
        Shown = null;
        return restore ? new(null, true, Previous, why) : new(null, false, Previous, why);
    }

    /// <summary>Subtitles chosen by hand while it runs: it ends and nothing is put back.</summary>
    public void Cancel()
    {
        Active = false;
        Restores = false;
        Shown = null;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
