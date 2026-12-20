namespace Couch.Media.Trickplay;

/// <summary>What is going on when the strip maker asks whether it may make the next thumbnail.</summary>
public sealed record TrickplayConditions
{
    /// <summary>The Trickplay setting.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>A game started from Maru is running (its loading screen included).</summary>
    public bool GameRunning { get; init; }

    /// <summary>The file the player has open, or null when no film is playing.</summary>
    public long? PlayingFileId { get; init; }

    /// <summary>The player is doing something that must stay smooth: opening a file, a scrub or seek, the panel, a press just now.</summary>
    public bool PlayerBusy { get; init; }

    /// <summary>How long since the last press anywhere in the shell.</summary>
    public TimeSpan SinceLastInput { get; init; } = TimeSpan.MaxValue;
}

public enum TrickplayGo
{
    /// <summary>Make the next thumbnail.</summary>
    Run,
    /// <summary>Not now; ask again later (the job keeps its place and what it has made).</summary>
    Wait,
    /// <summary>The setting is off: stop.</summary>
    Off,
}

public sealed record TrickplayVerdict(TrickplayGo Go, string Why)
{
    /// <summary>The pause before the next thumbnail when <see cref="Go"/> is Run (the throttle).</summary>
    public TimeSpan Pace { get; init; }
}

/// <summary>The scheduling's named values (each logged with the first verdict of a job).</summary>
public sealed record TrickplayRules
{
    /// <summary>The library's strips are made only after the shell has had no press for this long.</summary>
    public TimeSpan IdleAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The film playing: one thumbnail at most this often, so its decoding never competes with the film's.</summary>
    public TimeSpan PaceWhilePlaying { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The library while idle: a short pause between thumbnails all the same.</summary>
    public TimeSpan PaceWhileIdle { get; init; } = TimeSpan.FromMilliseconds(40);

    /// <summary>The player counts as busy this long after a press in it (a scrub, a panel, a skip).</summary>
    public TimeSpan PlayerCalmAfter { get; init; } = TimeSpan.FromSeconds(3);

    public static readonly TrickplayRules Default = new();
}

/// <summary>
/// When thumbnails are made:
/// - never during a game;
/// - the film being played first ("on demand"): while it plays, slowly, and never while the
///   player is busy (opening, scrubbing, seeking, the panel, a press just now);
/// - the rest of the library only while idle: no film playing and no press for
///   <see cref="TrickplayRules.IdleAfter"/>.
/// Pure, so the rules are tested on their own (TrickplayScheduleTests).
/// </summary>
public static class TrickplaySchedule
{
    public static TrickplayVerdict Decide(TrickplayConditions now, long jobFileId, TrickplayRules? rules = null)
    {
        var r = rules ?? TrickplayRules.Default;
        if (!now.Enabled) return new(TrickplayGo.Off, "the Trickplay setting is off");
        if (now.GameRunning) return new(TrickplayGo.Wait, "a game is running");
        if (now.PlayingFileId is { } playing)
        {
            if (playing != jobFileId) return new(TrickplayGo.Wait, "a film is playing (only its own strip is made meanwhile)");
            if (now.PlayerBusy) return new(TrickplayGo.Wait, "the player is busy");
            return new(TrickplayGo.Run, "the film playing, on demand") { Pace = r.PaceWhilePlaying };
        }
        if (now.SinceLastInput < r.IdleAfter) return new(TrickplayGo.Wait, $"in use (idle after {r.IdleAfter.TotalSeconds:0} s without a press)");
        return new(TrickplayGo.Run, "idle") { Pace = r.PaceWhileIdle };
    }
}
