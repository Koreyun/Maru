using Couch.Core.Settings;

namespace Couch.Core.Idle;

/// <summary>The screensaver's settings, as times (CouchSettings.ArtMode.cs).</summary>
public sealed record ArtModeOptions(TimeSpan StartAfter, TimeSpan DimAfter, double DimBrightness, TimeSpan? TvOffAfter)
{
    /// <summary>Art mode is on at all (ScreensaverMinutes above 0).</summary>
    public bool Enabled => StartAfter > TimeSpan.Zero;

    public static ArtModeOptions Off { get; } = new(TimeSpan.Zero, TimeSpan.FromMinutes(10), 0.4, null);

    /// <summary>From the settings, kept inside their limits; the TV is only turned off with TV control on.</summary>
    public static ArtModeOptions From(CouchSettings s) => new(
        TimeSpan.FromMinutes(Math.Clamp(s.ScreensaverMinutes, 0, 120)),
        TimeSpan.FromMinutes(Math.Clamp(s.ScreensaverDimMinutes, 1, 120)),
        Math.Clamp(s.ScreensaverDimPercent, 10, 100) / 100.0,
        s.ScreensaverTvOffMinutes > 0 && s.TvControl ? TimeSpan.FromMinutes(Math.Clamp(s.ScreensaverTvOffMinutes, 1, 240)) : null);

    /// <summary>For the log: "after 10 min, dims to 40 % after 10 min more, TV left on".</summary>
    public override string ToString() => !Enabled ? "off (ScreensaverMinutes = 0)"
        : $"after {StartAfter.TotalMinutes:0} min, dims to {DimBrightness * 100:0} % after {DimAfter.TotalMinutes:0} min more, "
          + (TvOffAfter is { } tv ? $"the TV off {tv.TotalMinutes:0} min after that" : "TV left on");
}

/// <summary>Where the shell is when art mode could start; any of these false (or true for the last three) holds it off.</summary>
public readonly record struct ArtModeWhere(bool InCouch, bool ShellInFront, bool VideoOnScreen = false, bool GameRunning = false, bool QuickMenuOpen = false)
{
    /// <summary>On a Maru page in couch mode, nothing else going on.</summary>
    public static ArtModeWhere OnAPage { get; } = new(InCouch: true, ShellInFront: true);
}

/// <summary>Why art mode does not start (or ends) now.</summary>
public enum ArtModeBlock
{
    None,
    /// <summary>ScreensaverMinutes is 0.</summary>
    Off,
    /// <summary>At the desk: art mode belongs to the couch.</summary>
    NotInCouch,
    /// <summary>The shell is hidden or behind another window (a game, the desk).</summary>
    NotInFront,
    /// <summary>A film or an episode is on screen (the player page, playing or paused).</summary>
    Video,
    /// <summary>A game Maru started is running.</summary>
    Game,
    /// <summary>The quick menu is open over a game.</summary>
    QuickMenu,
}

/// <summary>Where art mode is.</summary>
public enum ArtPhase
{
    /// <summary>The page is on screen as usual.</summary>
    Awake,
    /// <summary>The artwork is showing.</summary>
    Art,
    /// <summary>The artwork has dimmed to protect the panel.</summary>
    Dimmed,
    /// <summary>The TV was asked to turn off (the artwork stays, dimmed, under it).</summary>
    TvOff,
}

/// <summary>What a tick changed.</summary>
public enum ArtChange { None, Started, Dimmed, TvOff, Stopped }

/// <summary>
/// One look at the clock: what changed, why (for the log) and when to look again (null: not
/// until something happens: a press, the shell coming to the front, couch mode starting).
/// </summary>
public readonly record struct ArtStep(ArtChange Change, TimeSpan? Next, string Why = "");

/// <summary>What happens to a press.</summary>
public enum PressOutcome
{
    /// <summary>The press is the page's, as always.</summary>
    Pass,
    /// <summary>The press woke art mode (or came just after): the page never sees it.</summary>
    Swallow,
}

/// <summary>
/// The screensaver's rules, with no clock or screen of its own:
/// the shell calls <see cref="Press"/> on every press and <see cref="Tick"/> when the time it was
/// given comes, so the shell's timer is armed only for the next change and nothing runs
/// between. Art mode starts after <see cref="ArtModeOptions.StartAfter"/> without a press on a
/// Maru page in couch mode, never over a game, a film or the quick menu; dims after
/// <see cref="ArtModeOptions.DimAfter"/> more; and, if set, asks for the TV off after
/// <see cref="ArtModeOptions.TvOffAfter"/> more. Any press wakes it, and that press (and any that
/// follows within <see cref="WakeGuard"/>, a held button's repeats) is swallowed, so the page is
/// exactly as it was.
/// </summary>
public sealed class ArtModeState(ArtModeOptions options, DateTime nowUtc)
{
    /// <summary>
    /// After waking, presses this soon after are swallowed too: a held direction starts repeating
    /// after 400 ms (GamepadNavigator.InitialRepeatDelay), and a key held on a keyboard repeats.
    /// </summary>
    public static readonly TimeSpan WakeGuard = TimeSpan.FromMilliseconds(400);

    /// <summary>While something holds art mode off, look again this often (it costs one timer tick).</summary>
    public static readonly TimeSpan BlockedRecheck = TimeSpan.FromMinutes(1);

    public ArtModeOptions Options { get; private set; } = options;

    public ArtPhase Phase { get; private set; } = ArtPhase.Awake;

    /// <summary>The last press (or the moment the shell came back to the front).</summary>
    public DateTime LastInputUtc { get; private set; } = nowUtc;

    /// <summary>When the artwork came up (null while awake).</summary>
    public DateTime? ArtSinceUtc { get; private set; }

    /// <summary>When the last press woke art mode.</summary>
    public DateTime? WokeUtc { get; private set; }

    /// <summary>Art mode is on screen (showing, dimmed or with the TV turned off).</summary>
    public bool Showing => Phase != ArtPhase.Awake;

    /// <summary>The settings changed: art mode keeps going if it is up; new times count from now.</summary>
    public void Update(ArtModeOptions options) => Options = options;

    /// <summary>What holds art mode off now, or <see cref="ArtModeBlock.None"/>.</summary>
    public static ArtModeBlock Blocked(ArtModeOptions o, ArtModeWhere w) =>
        !o.Enabled ? ArtModeBlock.Off
        : !w.InCouch ? ArtModeBlock.NotInCouch
        : w.GameRunning ? ArtModeBlock.Game
        : !w.ShellInFront ? ArtModeBlock.NotInFront
        : w.VideoOnScreen ? ArtModeBlock.Video
        : w.QuickMenuOpen ? ArtModeBlock.QuickMenu
        : ArtModeBlock.None;

    /// <summary>
    /// A press (a button, a key). While art mode shows, it wakes it and is swallowed; just after,
    /// so is a held button's repeat. Otherwise it is the page's, and the idle time starts again.
    /// </summary>
    public PressOutcome Press(DateTime nowUtc)
    {
        LastInputUtc = nowUtc;
        if (Showing)
        {
            Wake(nowUtc);
            return PressOutcome.Swallow;
        }
        // A clock put back since then (a time sync) must not swallow every press until it catches up.
        return WokeUtc is { } woke && nowUtc >= woke && nowUtc - woke < WakeGuard ? PressOutcome.Swallow : PressOutcome.Pass;
    }

    /// <summary>Something that counts as use without being a press (the shell came back to the front, a stick nudged): the idle time starts again.</summary>
    public void Activity(DateTime nowUtc)
    {
        if (!Showing) LastInputUtc = nowUtc;
    }

    private void Wake(DateTime nowUtc)
    {
        Phase = ArtPhase.Awake;
        ArtSinceUtc = null;
        WokeUtc = nowUtc;
    }

    /// <summary>
    /// The time has come (or something changed): start, dim, turn the TV off, or stop because a
    /// game, a film, the desk or another window took over (no press to swallow then).
    /// </summary>
    public ArtStep Tick(DateTime nowUtc, ArtModeWhere where)
    {
        var block = Blocked(Options, where);
        if (Showing)
        {
            if (block != ArtModeBlock.None)
            {
                Wake(nowUtc);
                LastInputUtc = nowUtc;
                WokeUtc = null; // nothing was pressed: nothing to swallow
                return new(ArtChange.Stopped, Next(nowUtc, where), Words(block));
            }
            var since = nowUtc - ArtSinceUtc!.Value;
            if (Phase == ArtPhase.Art && since >= Options.DimAfter)
            {
                Phase = ArtPhase.Dimmed;
                return new(ArtChange.Dimmed, NextShowing(since), $"no press for {Options.DimAfter.TotalMinutes:0} min more");
            }
            if (Phase == ArtPhase.Dimmed && Options.TvOffAfter is { } tv && since >= Options.DimAfter + tv)
            {
                Phase = ArtPhase.TvOff;
                return new(ArtChange.TvOff, null, $"dimmed for {tv.TotalMinutes:0} min");
            }
            return new(ArtChange.None, NextShowing(since));
        }
        if (block != ArtModeBlock.None) return new(ArtChange.None, Next(nowUtc, where), Words(block));
        var idle = nowUtc - LastInputUtc;
        if (idle < Options.StartAfter) return new(ArtChange.None, Options.StartAfter - idle);
        Phase = ArtPhase.Art;
        ArtSinceUtc = nowUtc;
        return new(ArtChange.Started, Options.DimAfter, $"no press for {idle.TotalMinutes:0.#} min");
    }

    /// <summary>While awake: when art mode would be due, or a slow recheck while something holds it off.</summary>
    private TimeSpan? Next(DateTime nowUtc, ArtModeWhere where)
    {
        var block = Blocked(Options, where);
        if (block == ArtModeBlock.Off) return null;
        if (block != ArtModeBlock.None) return BlockedRecheck;
        var left = Options.StartAfter - (nowUtc - LastInputUtc);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private TimeSpan? NextShowing(TimeSpan since) => Phase switch
    {
        ArtPhase.Art => Max(Options.DimAfter - since),
        ArtPhase.Dimmed when Options.TvOffAfter is { } tv => Max(Options.DimAfter + tv - since),
        _ => null,
    };

    private static TimeSpan Max(TimeSpan t) => t > TimeSpan.Zero ? t : TimeSpan.Zero;

    /// <summary>For the log.</summary>
    public static string Words(ArtModeBlock block) => block switch
    {
        ArtModeBlock.Off => "the screensaver is off (ScreensaverMinutes = 0)",
        ArtModeBlock.NotInCouch => "not in couch mode",
        ArtModeBlock.NotInFront => "the shell is not in front",
        ArtModeBlock.Video => "a film is on screen",
        ArtModeBlock.Game => "a game is running",
        ArtModeBlock.QuickMenu => "the quick menu is open",
        _ => "",
    };
}
