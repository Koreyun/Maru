namespace Couch.Core.Previews;

/// <summary>Where the shelf is, for the preview's rules (the shell reads it on every tick).</summary>
/// <param name="Enabled">Setting Previews.</param>
/// <param name="ReducedMotion">Setting Reduce motion: no previews at all (nothing moves on its own).</param>
/// <param name="Screensaver">Art mode is up (or coming up): the screensaver owns the screen.</param>
/// <param name="InFront">The shell is in front and nothing is open over the page (a menu, a dialog, a game).</param>
/// <param name="ShelfFull">The shelf shows its full art (not compact, with focus down in the rows).</param>
public readonly record struct PreviewWhere(bool Enabled, bool ReducedMotion, bool Screensaver, bool InFront, bool ShelfFull)
{
    public bool Allows => Enabled && !ReducedMotion && !Screensaver && InFront && ShelfFull;

    /// <summary>Why previews are held now, for the log ("" when they are allowed).</summary>
    public string Why => !Enabled ? "Previews is off" : ReducedMotion ? "Reduce motion is on" : Screensaver ? "the screensaver is up"
        : !InFront ? "something is over the page" : !ShelfFull ? "the shelf is compact" : "";
}

/// <summary>What the preview should do now.</summary>
public enum PreviewStep
{
    Nothing,

    /// <summary>Start the focused item's preview.</summary>
    Start,

    /// <summary>Stop the one playing (or being fetched), at once.</summary>
    Stop,
}

/// <summary>
/// When the shelf's ambient preview plays. It must never
/// cost navigation anything, so it is the last thing to happen and the first to go:
///   - it starts only once focus has rested on one item for <see cref="Settle"/> (3 s), with
///     nothing pressed in between;
///   - any press (a move, a select, a menu) stops it at once and starts the wait again;
///   - never with Previews off or Reduce motion on, never under the screensaver, never while
///     something covers the page or the shelf is compact; if one of these comes up while it
///     plays, it stops;
///   - an item with no trailer is remembered and not asked again this session.
/// Pure: the shell gives it the time (a monotonic clock) and where it is.
/// </summary>
public sealed class PreviewRule(TimeSpan? settle = null)
{
    /// <summary>Items remembered as having no preview, at most this many (the oldest are forgotten).</summary>
    public const int MaxRemembered = 512;

    public TimeSpan Settle { get; } = settle ?? Couch.Core.Design.DesignTokens.Preview.Settle;

    private readonly HashSet<string> _none = new(StringComparer.Ordinal);
    private readonly Queue<string> _noneOrder = new();
    private TimeSpan _since;

    /// <summary>The item focus rests on.</summary>
    public string? Focused { get; private set; }

    /// <summary>The preview is playing or being fetched (Start was answered and not stopped since).</summary>
    public bool Active { get; private set; }

    /// <summary>Focus came to an item. True when a preview must stop now.</summary>
    public bool Focus(string? key, TimeSpan now)
    {
        bool stop = Active;
        Active = false;
        Focused = key;
        _since = now;
        return stop;
    }

    /// <summary>Any press at all: the preview stops and the wait starts again. True when one must stop now.</summary>
    public bool Pressed(TimeSpan now)
    {
        bool stop = Active;
        Active = false;
        _since = now;
        return stop;
    }

    /// <summary>When the next look is due (the shell sets its one timer for it); null when nothing waits.</summary>
    public TimeSpan? DueAt => Focused is { } key && !Active && !_none.Contains(key) ? _since + Settle : null;

    /// <summary>The timer's turn: Start once focus has rested and it is allowed; Stop when something now forbids the one playing.</summary>
    public PreviewStep Tick(TimeSpan now, PreviewWhere where)
    {
        if (Active)
        {
            if (where.Allows) return PreviewStep.Nothing;
            Active = false;
            _since = now; // once the cover goes, wait out the settle again
            return PreviewStep.Stop;
        }
        if (Focused is not { } key || _none.Contains(key) || now - _since < Settle) return PreviewStep.Nothing;
        if (!where.Allows)
        {
            _since = now; // held: look again a settle later, so it never starts the instant a cover goes
            return PreviewStep.Nothing;
        }
        Active = true;
        return PreviewStep.Start;
    }

    /// <summary>The focused item turned out to have no preview (no trailer, no network): it is not asked again.</summary>
    public void NoPreview(string key)
    {
        if (Focused == key) Active = false;
        if (!_none.Add(key)) return;
        _noneOrder.Enqueue(key);
        while (_noneOrder.Count > MaxRemembered) _none.Remove(_noneOrder.Dequeue());
    }

    /// <summary>Whether an item is remembered as having no preview.</summary>
    public bool KnownWithout(string key) => _none.Contains(key);
}
