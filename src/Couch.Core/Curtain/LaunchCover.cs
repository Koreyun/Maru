namespace Couch.Core.Curtain;

/// <summary>
/// How the shell hands the TV over to a game it launched. Each step can be switched off, and
/// the shell logs them all when it starts.
/// </summary>
public sealed record LaunchCoverOptions
{
    /// <summary>
    /// The shell keeps its loading screen up until the game's window has taken the front (the
    /// shell's own window loses it). Off: it steps aside as soon as the game's process is seen,
    /// the old way, which on 2026-11-15 left the TV to the desk for up to 21 s.
    /// </summary>
    public bool WaitForGameInFront { get; init; } = true;

    /// <summary>
    /// Once the game has the front, the loading screen stays this long more so the game has drawn
    /// its first frames (a window that has just opened is not drawn yet). 0 = at once.
    /// </summary>
    public double GameInFrontSettleSeconds { get; init; } = 1.0;

    /// <summary>
    /// How long the shell's loading screen covers at most before it lets the game through
    /// (LESSONS.md: "cover everything for about 8 seconds at launch, then let the game
    /// through"), for a game whose window never takes the front by itself. 0 = no limit.
    /// </summary>
    public double CoverSeconds { get; init; } = 8;

    /// <summary>
    /// At the end of the cover time, the agent's loading screen comes up over the shell first,
    /// and the shell steps aside only once it is on screen, so nothing ever uncovers the desk.
    /// Off: the shell steps aside straight away.
    /// </summary>
    public bool CurtainFirst { get; init; } = true;

    /// <summary>How long the shell waits for the agent's loading screen to say it is up before it
    /// steps aside anyway.</summary>
    public double CurtainWaitSeconds { get; init; } = 3;

    /// <summary>
    /// Workaround: Play was pressed while Windows had another window in front. A game started from a
    /// program that is not in front may not take
    /// the front itself, so it opened behind the loading screen and the cover ran out. The shell
    /// takes the front first (an Alt tap, as the loading screen's assist does), then launches.
    /// Off: launch from wherever it is, the old way.
    /// </summary>
    public bool TakeFrontAtPlay { get; init; } = true;

    public override string ToString() =>
        $"WaitForGameInFront={WaitForGameInFront}, GameInFrontSettleSeconds={GameInFrontSettleSeconds}, CoverSeconds={CoverSeconds}, " +
        $"CurtainFirst={CurtainFirst}, CurtainWaitSeconds={CurtainWaitSeconds}, TakeFrontAtPlay={TakeFrontAtPlay}";
}

/// <summary>What the shell should do now about a game that is starting.</summary>
public enum LaunchStep
{
    /// <summary>Keep the loading screen up.</summary>
    Wait,

    /// <summary>Ask the agent to bring its loading screen up over the shell (once).</summary>
    AskCurtain,

    /// <summary>Hide the shell's window: the game, or the agent's loading screen, is in front of the
    /// TV (once).</summary>
    StepAside,
}

/// <summary>
/// The ordering rules for handing the TV from the shell's loading screen to a game, without the
/// desktop ever showing in between. Pure, with times passed
/// in (seconds on any clock), so tested in Core with no windows.
///
/// The rules: the shell never steps aside before Play; it steps aside once its window has been
/// out of the front for <see cref="LaunchCoverOptions.GameInFrontSettleSeconds"/> (the game, or
/// a launcher the agent's loading screen covers, has taken it); if that has not happened after
/// <see cref="LaunchCoverOptions.CoverSeconds"/>, the agent's loading screen is asked up first
/// and the shell steps aside only when it is up, or when the agent did not answer in
/// <see cref="LaunchCoverOptions.CurtainWaitSeconds"/>. Every step happens once.
/// </summary>
public sealed class LaunchCover
{
    private readonly LaunchCoverOptions _o;
    private readonly double _startedAt;
    private double? _outOfFrontSince;
    private double? _askedAt;
    private bool _processSeen, _answered, _curtainUp;

    public LaunchCover(LaunchCoverOptions options, double now, bool shellInFront)
    {
        _o = options;
        _startedAt = now;
        // Out of the front already at Play (rare: something else had the focus): that is not the
        // game taking it, so only a change counts, and the cover time is the fallback.
        ShellWasInFrontAtPlay = shellInFront;
    }

    public bool ShellWasInFrontAtPlay { get; }

    /// <summary>Before launching: the shell must take the front first (TakeFrontAtPlay), because it
    /// does not have it.</summary>
    public static bool MustTakeFrontAtPlay(LaunchCoverOptions options, bool shellInFront) => options.TakeFrontAtPlay && !shellInFront;

    /// <summary>Why the last step was taken, for the log.</summary>
    public string Why { get; private set; } = "";

    public bool AskedCurtain { get; private set; }
    public bool SteppedAside { get; private set; }

    /// <summary>The game's process has been seen.</summary>
    public void GameProcessSeen() => _processSeen = true;

    /// <summary>The shell's window gained (true) or lost (false) the front.</summary>
    public void ShellFront(bool inFront, double now)
    {
        if (inFront) _outOfFrontSince = null;
        else _outOfFrontSince ??= now;
    }

    /// <summary>The agent answered the request for its loading screen: up, or not (not in couch mode,
    /// not connected).</summary>
    public void CurtainAnswered(bool up)
    {
        _answered = true;
        _curtainUp = up;
    }

    /// <summary>What to do at this moment. A step other than Wait is returned once.</summary>
    public LaunchStep Next(double now)
    {
        if (SteppedAside) return LaunchStep.Wait;

        if (!_o.WaitForGameInFront)
        {
            if (_processSeen) return Aside("the game is running (WaitForGameInFront off)");
        }
        else if (_outOfFrontSince is { } since && now - since >= _o.GameInFrontSettleSeconds)
        {
            return Aside(AskedCurtain ? "the game took the front while the loading screen came up" : $"the game has been in front for {_o.GameInFrontSettleSeconds:0.##} s");
        }

        if (_o.CoverSeconds <= 0 || now - _startedAt < _o.CoverSeconds) return LaunchStep.Wait;

        if (!_o.CurtainFirst) return Aside($"{_o.CoverSeconds:0.##} s of cover are over (CurtainFirst off)");
        if (!AskedCurtain)
        {
            AskedCurtain = true;
            _askedAt = now;
            Why = $"{_o.CoverSeconds:0.##} s of cover are over and the game is not in front; asking for the agent's loading screen first";
            return LaunchStep.AskCurtain;
        }
        if (_answered) return Aside(_curtainUp ? "the agent's loading screen is up" : "the agent has no loading screen up (not in couch mode or not running)");
        if (now - _askedAt!.Value >= _o.CurtainWaitSeconds) return Aside($"the agent's loading screen did not answer in {_o.CurtainWaitSeconds:0.##} s");
        return LaunchStep.Wait;
    }

    /// <summary>When <see cref="Next"/> can next return a step without anything else happening
    /// (seconds on the same clock), or null.</summary>
    public double? NextDeadline()
    {
        if (SteppedAside) return null;
        var times = new List<double>();
        if (_o.WaitForGameInFront && _outOfFrontSince is { } since) times.Add(since + _o.GameInFrontSettleSeconds);
        if (_o.CoverSeconds > 0 && !AskedCurtain) times.Add(_startedAt + _o.CoverSeconds);
        if (AskedCurtain && !_answered && _askedAt is { } asked) times.Add(asked + _o.CurtainWaitSeconds);
        return times.Count == 0 ? null : times.Min();
    }

    private LaunchStep Aside(string why)
    {
        SteppedAside = true;
        Why = why;
        return LaunchStep.StepAside;
    }
}
