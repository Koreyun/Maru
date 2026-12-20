namespace Couch.Media.Playback;

/// <summary>
/// "Still watching?": before the player starts another
/// episode by itself, it asks once nobody has pressed anything for <see cref="EpisodesInARow"/>
/// episodes in a row, or for <see cref="QuietFor"/> (long episodes). Unanswered, playback stops
/// after the episode playing, so a show does not play all night to a sleeping room with the TV and
/// receiver on, and the resume point stays near where they dozed off. Netflix, Plex and Apple TV ask
/// the same way. Any press answers it (the person is awake) and starts the count again.
/// </summary>
/// <param name="EpisodesInARow">Episodes ended with no press before it asks; 0 never asks.</param>
/// <param name="QuietFor">Or this long with no press, once at least one episode ended that way.</param>
public sealed record StillWatchingRule(int EpisodesInARow, TimeSpan QuietFor)
{
    public static readonly StillWatchingRule Default = new(3, TimeSpan.FromMinutes(90));

    public static readonly StillWatchingRule Never = new(0, TimeSpan.Zero);

    /// <summary>The rule for the setting's value (episodes; 0 is off).</summary>
    public static StillWatchingRule ForSetting(int episodes) => episodes <= 0 ? Never : Default with { EpisodesInARow = episodes };

    public bool Enabled => EpisodesInARow > 0;

    /// <summary>
    /// Whether to ask before the next episode starts by itself.
    /// </summary>
    /// <param name="endedQuietly">Episodes that will have ended with no press since the last one, the one playing included.</param>
    /// <param name="quiet">Time since the last press (or since the player opened).</param>
    public bool Ask(int endedQuietly, TimeSpan quiet) =>
        Enabled && endedQuietly >= 1 && (endedQuietly >= EpisodesInARow || quiet >= QuietFor);
}
