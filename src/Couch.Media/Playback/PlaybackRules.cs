using Couch.Media.Data;

namespace Couch.Media.Playback;

/// <summary>
/// When a stopped video gets a resume point and when it counts as watched. Kodi's equivalents
/// are ignoresecondsatstart, ignorepercentatend and playcountminimumpercent
/// (xbmc/settings/AdvancedSettings.cpp); the defaults here are Couch's own.
/// </summary>
public sealed record PlaybackRules
{
    /// <summary>Stopping earlier than this leaves no resume point (you were only checking it).</summary>
    public TimeSpan MinimumResume { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Stopping at or past this fraction leaves no resume point (only the credits were left).</summary>
    public double ResumeBefore { get; init; } = 0.95;

    /// <summary>Stopping at or past this fraction counts as watched.</summary>
    public double WatchedAfter { get; init; } = 0.90;

    /// <summary>
    /// Stopping inside the file's end credits (a chapter named as credits, <see cref="IntroChapters"/>)
    /// counts as watched, even before <see cref="WatchedAfter"/>: the story is over. Only a credits
    /// chapter that starts past <see cref="CreditsFrom"/> of the file counts, so a misnamed chapter
    /// early on marks nothing. Fool Night S1 E6 and E7 stopped in their credits
    /// at 88 to 90 % and stayed "not watched", and resuming them only skipped the credits again.
    /// </summary>
    public bool WatchedInCredits { get; init; } = true;

    /// <summary>A credits chapter counts for <see cref="WatchedInCredits"/> only when it starts past this fraction of the file.</summary>
    public double CreditsFrom { get; init; } = 0.5;

    public static readonly PlaybackRules Default = new();

    /// <summary>
    /// The play state after playback stops at <paramref name="position"/>.
    /// Between <see cref="WatchedAfter"/> and <see cref="ResumeBefore"/> a video is both
    /// watched and resumable, so someone who stopped in the closing scene can still finish it,
    /// while the next episode is already offered.
    /// </summary>
    /// <param name="reachedEnd">Playback ran to the end of the file (mpv's end-file reason "eof").</param>
    /// <param name="creditsStart">Where the file's end credits start, when its chapters say (<see cref="WatchedInCredits"/>).</param>
    public PlayState OnStopped(PlayState before, TimeSpan position, TimeSpan? duration, bool reachedEnd, DateTime nowUtc, TimeSpan? creditsStart = null)
    {
        double? fraction = duration is { TotalSeconds: > 0 } d ? position.TotalSeconds / d.TotalSeconds : null;
        bool inCredits = WatchedInCredits && creditsStart is { } c && position >= c &&
                         duration is { TotalSeconds: > 0 } total && c.TotalSeconds / total.TotalSeconds >= CreditsFrom;
        bool watched = reachedEnd || fraction >= WatchedAfter || inCredits;
        bool resume = !reachedEnd && position >= MinimumResume && (fraction is null || fraction < ResumeBefore);

        return new PlayState(
            ResumeSeconds: resume ? Math.Round(position.TotalSeconds, 1) : null,
            DurationSeconds: duration is { TotalSeconds: > 0 } dd ? dd.TotalSeconds : before.DurationSeconds,
            PlayCount: before.PlayCount + (watched ? 1 : 0),
            LastPlayedUtc: nowUtc);
    }

    /// <summary>Where to start: the resume point, or null for the beginning.</summary>
    public TimeSpan? ResumeAt(PlayState state) =>
        state.ResumeSeconds is { } s && TimeSpan.FromSeconds(s) >= MinimumResume ? TimeSpan.FromSeconds(s) : null;

    public static PlayState MarkWatched(PlayState s, DateTime nowUtc) =>
        s with { PlayCount = Math.Max(1, s.PlayCount), ResumeSeconds = null, LastPlayedUtc = s.LastPlayedUtc ?? nowUtc };

    public static PlayState MarkUnwatched(PlayState s) => s with { PlayCount = 0, ResumeSeconds = null };
}
