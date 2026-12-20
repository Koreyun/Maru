using System.Diagnostics;
using Couch.Core;
using Couch.Core.Session;
using Couch.Core.Settings;

namespace Couch.Platform.Windows.Frontend;

/// <summary>
/// The Maru shell (Maru.exe) as the frontend: open, watch, close. It is tracked by its process,
/// not its window.
/// </summary>
public sealed class WindowsFrontend(CouchSettings settings) : IFrontend
{
    private const string ShellProcess = Brand.ShellProcess;

    /// <summary>How long the Maru shell gets to close by itself before it is ended.</summary>
    public static readonly TimeSpan ShellCloseTimeout = TimeSpan.FromSeconds(5);

    private Process? _shell;
    private EventWaitHandle? _screensReady;

    public bool CanStartHeld => IsCouch;

    /// <summary>The Maru shell started held: it loads now and opens its window when ScreensReady sets the signal.</summary>
    public string StartHeld()
    {
        if (!IsCouch) return Start();
        string? exe = FindShellExe(settings.ShellExe);
        if (exe is null) return Start(); // says what is missing
        _screensReady?.Dispose();
        _screensReady = new EventWaitHandle(false, EventResetMode.ManualReset, ShellInstance.ScreensReadyName());
        _screensReady.Reset();
        _shell?.Dispose();
        _shell = Process.Start(new ProcessStartInfo(exe, ShellInstance.WaitForScreensArg) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
        return $"started the Maru shell held (pid {_shell?.Id.ToString() ?? "?"}) from {exe}";
    }

    public void ScreensReady()
    {
        try { _screensReady?.Set(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// The Maru shell process last seen running, held open so its exit code can be read once it
    /// has gone (ExitCode; the agent's ShellExitRule restarts a crashed shell, desk safety A-09).
    /// </summary>
    private Process? _seen;

    private bool IsCouch => Is("couch");
    private bool Is(string name) => string.Equals(settings.Frontend, name, StringComparison.OrdinalIgnoreCase);

    public bool IsOpen()
    {
        if (IsCouch) return Seen(ShellProcesses().ToList());
        return false;
    }

    /// <summary>Remembers a running shell (its handle opened now, so the exit code survives the process). True when one runs.</summary>
    private bool Seen(List<Process> running)
    {
        if (running.Count == 0) return false;
        var current = _seen;
        if (current is null || Exited(current) || running.All(p => p.Id != current.Id))
        {
            var next = running[0];
            try { _ = next.SafeHandle; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            _seen = next;
        }
        return true;
    }

    public int? ExitCode()
    {
        var p = _seen;
        if (p is null) return null;
        try { return p.HasExited ? p.ExitCode : null; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    public bool HasWindow()
    {
        if (IsCouch) return ShellProcesses().Any(p => p.MainWindowHandle != IntPtr.Zero);
        return IsOpen();
    }

    public string Start()
    {
        if (IsCouch)
        {
            string? exe = FindShellExe(settings.ShellExe);
            if (exe is null) return $"Maru shell not found ({(settings.ShellExe.Length > 0 ? settings.ShellExe : $"{Brand.ShellExe} next to {Brand.AgentExe}")}) - fix ShellExe in settings.json";
            _shell?.Dispose();
            _shell = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return $"started the Maru shell (pid {_shell?.Id.ToString() ?? "?"}) from {exe}";
        }
        return "frontend is 'none'; nothing to start";
    }

    public string Close()
    {
        if (IsCouch) return CloseShell();
        return "frontend is 'none'; nothing to close";
    }

    /// <summary>The shell we started, plus any other running copy.</summary>
    private IEnumerable<Process> ShellProcesses()
    {
        var found = Processes(ShellProcess).Where(OwnShell).ToList();
        if (_shell is { } own && !Exited(own) && found.All(p => p.Id != own.Id)) found.Add(own);
        return found;
    }

    /// <summary>
    /// A test instance (MARU_INSTANCE) opens, waits for and closes only the shell it was built with:
    /// the installed Maru.exe, or another developer's, is never closed by it. The normal Maru: any
    /// Maru.exe except one running from another known place (a developer's build in a worktree),
    /// which it neither counts as the frontend nor closes (TestInstance.OwnsShell).
    /// </summary>
    private bool OwnShell(Process p)
    {
        string? path = null;
        try { path = p.MainModule?.FileName; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return TestInstance.OwnsShell(path, FindShellExe(settings.ShellExe), TestInstance.Name);
    }

    private static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    /// <summary>Asks every shell window to close, then ends whatever is still running after ShellCloseTimeout.</summary>
    private string CloseShell()
    {
        var shells = ShellProcesses().ToList();
        foreach (var p in shells)
        {
            try { p.CloseMainWindow(); } catch { }
        }
        var deadline = DateTime.UtcNow + ShellCloseTimeout;
        int ended = 0;
        foreach (var p in shells)
        {
            try
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!p.WaitForExit(left)) { p.Kill(); ended++; }
            }
            catch { }
        }
        _shell?.Dispose();
        _shell = null;
        return ended == 0
            ? $"asked the Maru shell to close ({shells.Count} process(es))"
            : $"asked the Maru shell to close; ended {ended} that were still running after {ShellCloseTimeout.TotalSeconds:0} s";
    }

    /// <summary>
    /// The configured ShellExe; else Maru.exe next to the agent (an installed build);
    /// else the shell's build folder beside the agent's in the source tree (a developer build).
    /// </summary>
    public static string? FindShellExe(string configured)
    {
        if (configured.Length > 0)
        {
            string path = Environment.ExpandEnvironmentVariables(configured);
            return File.Exists(path) ? path : null;
        }
        string here = AppContext.BaseDirectory;
        string beside = Path.Combine(here, Brand.ShellExe);
        if (File.Exists(beside)) return beside;
        // From the agent's build folder (src/Couch.Agent/bin/Configuration/tfm) to the shell's
        // (src/Couch.Shell/bin/Configuration/net10.0).
        var dir = new DirectoryInfo(here.TrimEnd(Path.DirectorySeparatorChar));
        string? configuration = dir.Parent?.Name;
        var src = dir.Parent?.Parent?.Parent?.Parent;
        if (configuration is null || src is null) return null;
        string dev = Path.Combine(src.FullName, "Couch.Shell", "bin", configuration, "net10.0", Brand.ShellExe);
        return File.Exists(dev) ? dev : null;
    }

    private static Process[] Processes(string name)
    {
        try { return Process.GetProcessesByName(name); }
        catch { return []; }
    }
}
