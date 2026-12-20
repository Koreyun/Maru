using Couch.Library.Games;

namespace Couch.Library.Launching;

/// <summary>A process as the exit tracker sees it. Path is null when Windows would not say.</summary>
public sealed record RunningProcess(int Pid, string Name, string? Path);

/// <summary>
/// What the exit tracker needs from Windows: the process list, whether a process has a
/// window on screen, and (only for games listed in EndLingeringGames) ending one.
/// </summary>
public interface IProcessWatcher
{
    IReadOnlyList<RunningProcess> List();

    /// <summary>The process has a visible top-level window (minimized counts).</summary>
    bool HasVisibleWindow(int pid);

    void Kill(int pid);

    /// <summary>When the process started (UTC), or null when Windows would not say (the quick menu's "Playing for").</summary>
    DateTime? StartedUtc(int pid) => null;
}

/// <summary>Starts a game. The real one hands the URI or executable to the Windows shell.</summary>
public interface IGameLauncher
{
    void Start(LaunchTarget target);
}
