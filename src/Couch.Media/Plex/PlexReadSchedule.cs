namespace Couch.Media.Plex;

/// <summary>What is going on when the shell asks whether it may read a Plex server's whole list again.</summary>
public sealed record PlexReadConditions
{
    /// <summary>There are films or shows to show already (from an earlier read, or kept from last time).</summary>
    public bool HasList { get; init; }

    /// <summary>When the list was last read to its end, or null.</summary>
    public DateTime? LoadedUtc { get; init; }

    /// <summary>When a read was last begun, or null (also after one was stopped for a video).</summary>
    public DateTime? AskedUtc { get; init; }

    /// <summary>The player is open, paused or not.</summary>
    public bool VideoOnScreen { get; init; }

    /// <summary>A game or a web app (Netflix, YouTube) started from Maru is running.</summary>
    public bool GameRunning { get; init; }

    /// <summary>How long since the last press anywhere in the shell.</summary>
    public TimeSpan SinceLastInput { get; init; } = TimeSpan.MaxValue;
}

/// <summary>Whether to read now, and why (the reason goes to the log).</summary>
public sealed record PlexReadVerdict(bool Read, bool Due, string Why);

/// <summary>The named values of the schedule.</summary>
public sealed record PlexReadRules
{
    /// <summary>A list this fresh is not read again.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromHours(1);

    /// <summary>A server that did not answer is asked again after this long.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Nobody has pressed anything for this long.</summary>
    public TimeSpan IdleAfter { get; init; } = TimeSpan.FromSeconds(30);

    public static readonly PlexReadRules Default = new();
}

/// <summary>
/// When a Plex server's whole list (thousands of episodes) is read again: once an hour at most,
/// and only while nothing is disturbed by it. Never while the player is open or a game or web app
/// runs, and otherwise only when nobody has pressed anything for a moment. With nothing to show
/// yet (the first sign-in) the person is waiting for it, so only a video or a game holds it.
/// Pure, so the rules are tested on their own (PlexReadScheduleTests).
/// </summary>
public static class PlexReadSchedule
{
    public static PlexReadVerdict Decide(PlexReadConditions now, DateTime utcNow, PlexReadRules? rules = null)
    {
        var r = rules ?? PlexReadRules.Default;
        bool failed = now.AskedUtc is { } asked && (now.LoadedUtc is not { } done || done < asked);
        if (failed && utcNow - now.AskedUtc!.Value < r.RetryAfter) return new(false, false, "the server did not answer a moment ago");
        if (!failed && now.LoadedUtc is { } read && utcNow - read < r.Every) return new(false, false, "read lately");
        if (Disturbs(now) is { } why) return new(false, true, why);
        if (now.HasList && now.SinceLastInput < r.IdleAfter) return new(false, true, "in use");
        return new(true, true, now.HasList ? "a quiet moment" : "nothing to show yet");
    }

    /// <summary>Why a read, also one already running, must give way now; null when it need not.</summary>
    public static string? Disturbs(PlexReadConditions now) =>
        now.VideoOnScreen ? "a video is open" : now.GameRunning ? "a game or app is running" : null;
}
