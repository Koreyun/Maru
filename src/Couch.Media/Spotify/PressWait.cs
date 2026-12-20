namespace Couch.Media.Spotify;

public enum PressSeen
{
    /// <summary>The answer shows the press: show it.</summary>
    Seen,
    /// <summary>Older than the press, and there is still time: keep the page's own answer and ask again.</summary>
    Wait,
    /// <summary>Not seen in time: show what Spotify says.</summary>
    TimedOut,
}

/// <summary>
/// The wait for a press to show: after play or pause, next or previous the page answers at once,
/// and an answer from Spotify older than the press (its Web API lags about a second) must not flip
/// the button or the song back. A press not seen is never sent again: the Web API can lag past the
/// wait, and next sent twice skips two songs.
/// </summary>
/// <param name="Playing">Play or pause: the state pressed for.</param>
/// <param name="AwayFrom">Next or previous: the song it was on.</param>
/// <param name="Previous">The press was previous: the same song again from its start also counts.</param>
/// <param name="ProgressBefore">Where that song was when pressed.</param>
/// <param name="Until">When the wait ends (UTC).</param>
public sealed record PressWait(bool? Playing, string? AwayFrom, bool Previous, TimeSpan ProgressBefore, DateTime Until)
{
    /// <summary>How long a press may take to show.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    /// <summary>Previous this far into a song starts the same song again (Spotify's rule), at about 0.</summary>
    public static readonly TimeSpan RestartWithin = TimeSpan.FromSeconds(3);

    public PressSeen Judge(SpotifyPlayback? now, DateTime utcNow)
    {
        bool moved = AwayFrom is null || (now is not null && now.Uri != AwayFrom);
        // Pressed later than RestartWithin, the same song back near its start is the press working.
        // Pressed earlier, it goes to the song before, and the same song is only an old answer.
        if (!moved && Previous && now is not null && ProgressBefore >= RestartWithin && now.Progress < RestartWithin) moved = true;
        if (moved && (Playing is null || now?.Playing == Playing)) return PressSeen.Seen;
        return utcNow < Until ? PressSeen.Wait : PressSeen.TimedOut;
    }
}
