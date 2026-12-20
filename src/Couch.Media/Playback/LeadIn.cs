namespace Couch.Media.Playback;

/// <summary>
/// Pick up a few seconds earlier, as Netflix and Prime Video do: after time
/// away, the last line is heard again rather than missed. A film or episode resumed from where
/// it was stopped starts <see cref="Back"/> before that point; play after a pause of
/// <see cref="LongPause"/> or more steps back <see cref="Back"/> first. Never before the start.
/// </summary>
public static class LeadIn
{
    /// <summary>How far back playing picks up.</summary>
    public static readonly TimeSpan Back = TimeSpan.FromSeconds(5);

    /// <summary>A pause at least this long counts as time away (a shorter one is a sip of tea:
    /// nothing moves).</summary>
    public static readonly TimeSpan LongPause = TimeSpan.FromMinutes(5);

    /// <summary>Where a file opened at <paramref name="startAt"/> starts: a little earlier; null (the
    /// start) stays null.</summary>
    public static TimeSpan? Resume(TimeSpan? startAt) => startAt is { } at ? Earlier(at) : null;

    /// <summary>Where play goes on after a pause of <paramref name="pausedFor"/> at
    /// <paramref name="position"/>, or null to play on from there.</summary>
    public static TimeSpan? AfterPause(TimeSpan pausedFor, TimeSpan position) =>
        pausedFor >= LongPause && position > TimeSpan.Zero ? Earlier(position) : null;

    private static TimeSpan Earlier(TimeSpan at) => at > Back ? at - Back : TimeSpan.Zero;
}
