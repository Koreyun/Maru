namespace Couch.Core.Browse;

/// <summary>
/// When the top shelf may swap to the item just focused (DesignTokens.Motion.ShelfSettle). A move
/// after a quiet spell shows at once, so a single press never waits; a move that follows the last
/// one by less than the settle time (the stick held down) waits, and only the last of the run is
/// shown, once focus has rested that long. Pure: the caller passes the time and owns the timer.
/// </summary>
public sealed class SettleRule(TimeSpan settle)
{
    private TimeSpan? _last;

    public TimeSpan Settle { get; } = settle;

    /// <summary>A move is waiting to be shown.</summary>
    public bool Pending { get; private set; }

    /// <summary>When the waiting move is due, or null when none waits.</summary>
    public TimeSpan? DueAt => Pending && _last is { } last ? last + Settle : null;

    /// <summary>Focus moved at <paramref name="now"/>. True: show it now. False: wait for <see cref="Tick"/>.</summary>
    public bool Moved(TimeSpan now)
    {
        bool quiet = _last is not { } last || now - last >= Settle;
        _last = now;
        Pending = !quiet;
        return quiet;
    }

    /// <summary>The timer fired at <paramref name="now"/>: true when the waiting move is due and should be shown now.</summary>
    public bool Tick(TimeSpan now)
    {
        if (!Pending || _last is not { } last || now - last < Settle) return false;
        Pending = false;
        return true;
    }
}
