using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Couch.Library.Games;
using Couch.Library.Launching;

namespace Couch.Library.Windows;

/// <summary>
/// The real process list. Paths come from QueryFullProcessImageName with the least access
/// right Windows offers, which works for most elevated games too; a process that still
/// refuses is listed without a path and matched by name.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProcessWatcher : IProcessWatcher
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    // Path per process id and name: an id reused by a new process gets looked up again.
    // Locked: one watcher can be asked from two threads (the quick menu's TrackedGame reads
    // Current and Quit; the game runner's exit tracking), and a Dictionary is not safe for that.
    private readonly Dictionary<(int, string), string?> _paths = [];

    public IReadOnlyList<RunningProcess> List()
    {
        lock (_paths) return ListLocked();
    }

    private IReadOnlyList<RunningProcess> ListLocked()
    {
        var list = new List<RunningProcess>();
        var live = new HashSet<(int, string)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id is 0 or 4) continue; // Idle and System
                var key = (p.Id, p.ProcessName);
                live.Add(key);
                if (!_paths.TryGetValue(key, out var path)) _paths[key] = path = ImagePath(p.Id);
                list.Add(new RunningProcess(p.Id, p.ProcessName, path));
            }
        }
        foreach (var gone in _paths.Keys.Where(k => !live.Contains(k)).ToList()) _paths.Remove(gone);
        return list;
    }

    public bool HasVisibleWindow(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            // .NET picks a visible, unowned top-level window of the process (minimized counts).
            return p.MainWindowHandle != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    public DateTime? StartedUtc(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    public void Kill(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill();
    }

    private static string? ImagePath(int pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>Starts a game through the Windows shell, as double-clicking its shortcut would.</summary>
[SupportedOSPlatform("windows")]
public sealed class ShellGameLauncher : IGameLauncher
{
    public void Start(LaunchTarget target)
    {
        var info = target.Uri is { Length: > 0 } uri
            ? new ProcessStartInfo(uri) { UseShellExecute = true }
            : new ProcessStartInfo(target.Executable!, target.Arguments)
            {
                UseShellExecute = true,
                WorkingDirectory = target.WorkingDirectory ?? Path.GetDirectoryName(target.Executable) ?? "",
            };
        using var _ = Process.Start(info);
    }
}
