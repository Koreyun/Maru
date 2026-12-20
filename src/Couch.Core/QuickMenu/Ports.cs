namespace Couch.Core.QuickMenu;

// What the quick menu needs from the outside world. Core sees only these; Platform.Windows
// and Couch.Library implement them; tests fake them. The shell wraps the ones that change
// something with QuickMenuDryRun unless the agent says it runs live.

/// <summary>The default playback device's master volume (0..1) and mute.</summary>
public readonly record struct VolumeLevel(float Scalar, bool Muted)
{
    public int Percent => (int)MathF.Round(Math.Clamp(Scalar, 0f, 1f) * 100f);

    public override string ToString() => Muted ? $"{Percent} % (muted)" : $"{Percent} %";
}

/// <summary>Volume of the default playback device. Implemented with Core Audio's endpoint volume.</summary>
public interface ISystemVolume
{
    /// <summary>The current level, or null when there is no playback device.</summary>
    VolumeLevel? Read();

    void SetLevel(float scalar);

    void SetMuted(bool muted);
}

/// <summary>The game the shell launched and is tracking, if any; StartedUtc: when its first process started, when known.</summary>
public sealed record RunningGameInfo(string Id, string Name, DateTime? StartedUtc = null);

public sealed record QuitResult(bool Ok, string Detail);

/// <summary>The running game, as the quick menu sees it: what it is, and ending it.</summary>
public interface IRunningGame
{
    RunningGameInfo? Current { get; }

    /// <summary>Ends the game's processes (the tracked ones, never anything else).</summary>
    QuitResult Quit();
}

/// <summary>
/// The window in front. The quick menu takes focus only when it is opened, and hands it back to
/// the window that had it. Handles are
/// opaque numbers.
/// </summary>
public interface IForegroundWindows
{
    nint Foreground();

    bool Exists(nint window);

    /// <summary>Asks Windows to put this window in front. False when Windows refused.</summary>
    bool BringToFront(nint window);

    /// <summary>The window's handle, title and process, for the log.</summary>
    string Describe(nint window);

    /// <summary>
    /// When <paramref name="window"/> is one of Windows' own switchers (SystemSwitcher), the app
    /// window directly under it, else <paramref name="window"/> itself (0 when there is none).
    /// </summary>
    nint UnderSwitcher(nint window) => window;
}

/// <summary>
/// Windows' own app switchers, which a controller can bring up: Alt+Tab ("Task Switching"),
/// Task View, and the recent-windows list that a Windows 11 build opens when View and Menu are
/// held together, the quick menu's own chord. They belong to explorer. The quick
/// menu never hands the focus back to one: it goes to the app under it, the game.
/// </summary>
public static class SystemSwitcher
{
    private static readonly HashSet<string> Classes = new(StringComparer.Ordinal)
    {
        "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd", "TaskSwitcherOverlayWnd", "ForegroundStaging",
    };

    public static bool Is(string processName, string className, string title) =>
        string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase)
        && (Classes.Contains(className) || title is "Task Switching" or "Task View");
}

/// <summary>No game is running.</summary>
public sealed class NoRunningGame : IRunningGame
{
    public static readonly NoRunningGame Instance = new();
    public RunningGameInfo? Current => null;
    public QuitResult Quit() => new(false, "no game is running");
}
