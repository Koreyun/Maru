namespace Couch.Core.Audio.Surround;

/// <summary>What sound does on the TV. Desktop is the desk as it always was: the router is off.</summary>
public enum SurroundProfile
{
    /// <summary>Desk sound as before; the router stopped.</summary>
    Desktop,
    /// <summary>The TV's (soundbar's) sound only, no added delay: the simplest and quickest.</summary>
    TvStereo,
    /// <summary>All three outputs, discrete surrounds, every output delayed to the slowest.</summary>
    TvCinema,
    /// <summary>Quick response first: see <see cref="GamingSurround"/>.</summary>
    TvGaming,
}

/// <summary>What TV Gaming does with the surrounds. The person chooses; nothing adds latency silently.</summary>
public enum GamingSurround
{
    /// <summary>Front stereo only, nothing added (the default).</summary>
    LowLatencyStereo,
    /// <summary>Surrounds on and aligned: the whole sound waits for the slowest speaker.</summary>
    SynchronizedSurround,
    /// <summary>Experimental: surrounds on, nothing delayed; the slow speaker lags the picture and the front.</summary>
    UncompensatedSurround,
}

/// <summary>One output's measured or entered timing.</summary>
/// <param name="NativeLatencyMs">How late this output is by itself (measured with clicks or a microphone; else a guess).</param>
/// <param name="AddedDelayMs">What the router adds on top, 0 to 1000.</param>
public sealed record OutputTiming(int NativeLatencyMs = 0, int AddedDelayMs = 0)
{
    public const int MaxDelayMs = 1000;
    public int TotalMs => NativeLatencyMs + AddedDelayMs;
}

/// <summary>
/// The router's plan for one profile: which outputs play and how much each is delayed. Pure,
/// so the settings page, the agent and the tests all agree on it.
/// </summary>
public static class SurroundPlan
{
    /// <summary>Above this, TV Gaming warns before it turns synchronized surround on.</summary>
    public const int GamingWarnMs = 60;

    /// <summary>
    /// The added delays that line every playing output up with the slowest one:
    /// added = slowest native - own native (the spec's 80/15/200 example gives 120/185/0).
    /// </summary>
    public static (int Front, int Left, int Right) AlignedDelays(int frontNative, int leftNative, int rightNative, bool left = true, bool right = true)
    {
        int slowest = Math.Max(frontNative, Math.Max(left ? leftNative : 0, right ? rightNative : 0));
        return (Clamp(slowest - frontNative), left ? Clamp(slowest - leftNative) : 0, right ? Clamp(slowest - rightNative) : 0);
    }

    private static int Clamp(int ms) => Math.Clamp(ms, 0, OutputTiming.MaxDelayMs);

    /// <summary>Does this profile play the surround outputs at all?</summary>
    public static bool UsesSurrounds(SurroundProfile p, GamingSurround g) =>
        p == SurroundProfile.TvCinema || (p == SurroundProfile.TvGaming && g != GamingSurround.LowLatencyStereo);

    /// <summary>Does this profile need the router (the virtual device as the default)?</summary>
    public static bool UsesRouter(SurroundProfile p, GamingSurround g) => UsesSurrounds(p, g);

    /// <summary>Does this profile add delays to line the outputs up?</summary>
    public static bool Aligns(SurroundProfile p, GamingSurround g) =>
        p == SurroundProfile.TvCinema || (p == SurroundProfile.TvGaming && g == GamingSurround.SynchronizedSurround);

    /// <summary>
    /// The estimated time from a game writing sound to it leaving the slowest playing speaker:
    /// the router's own path plus each output's native latency plus its added delay. An estimate
    /// from what was entered or reported, never a measurement; the settings page says which.
    /// </summary>
    public static int EstimatedTotalMs(int routerMs, OutputTiming front, OutputTiming left, OutputTiming right, bool surrounds) =>
        routerMs + Math.Max(front.TotalMs, surrounds ? Math.Max(left.TotalMs, right.TotalMs) : 0);

    /// <summary>The warning TV Gaming shows before synchronized surround, or null when the delay is small.</summary>
    public static string? GamingWarning(int addedFrontDelayMs) =>
        addedFrontDelayMs > GamingWarnMs
            ? $"Surround adds {addedFrontDelayMs} ms to all game sound so the speakers stay together. Low-latency stereo adds none."
            : null;
}
