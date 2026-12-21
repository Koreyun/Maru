using Couch.Library.Launching;

namespace Couch.Tests.Library;

/// <summary>Processes the test starts and stops; windows the test opens and closes.</summary>
public sealed class FakeProcesses : IProcessWatcher
{
    private readonly Dictionary<int, (RunningProcess P, bool Window)> _running = [];
    private int _nextPid = 1000;

    public List<int> Killed { get; } = [];
    public bool RefuseKill { get; set; }

    public int Start(string name, string? path, bool window = false)
    {
        int pid = _nextPid++;
        _running[pid] = (new RunningProcess(pid, name, path), window);
        return pid;
    }

    public void Stop(int pid) => _running.Remove(pid);
    public void Window(int pid, bool open) => _running[pid] = (_running[pid].P, open);

    /// <summary>How many times the list was read.</summary>
    public int Lists { get; private set; }

    public IReadOnlyList<RunningProcess> List() { Lists++; return [.. _running.Values.Select(v => v.P)]; }
    public bool HasVisibleWindow(int pid) => _running.TryGetValue(pid, out var v) && v.Window;

    /// <summary>When each process started, for those given one (the rest: not known).</summary>
    public Dictionary<int, DateTime> Started { get; } = [];
    public DateTime? StartedUtc(int pid) => Started.TryGetValue(pid, out var t) ? t : null;

    public void Kill(int pid)
    {
        if (RefuseKill) throw new InvalidOperationException("access denied");
        Killed.Add(pid);
        _running.Remove(pid);
    }
}

public sealed class FakeLauncher : IGameLauncher
{
    public List<Couch.Library.Games.LaunchTarget> Started { get; } = [];
    public Action? OnStart { get; set; }

    public void Start(Couch.Library.Games.LaunchTarget target)
    {
        Started.Add(target);
        OnStart?.Invoke();
    }
}
