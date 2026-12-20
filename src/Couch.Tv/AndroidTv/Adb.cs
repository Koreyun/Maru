using System.Diagnostics;

namespace Couch.Tv.AndroidTv;

/// <summary>Google's adb program, the default way to reach the TV. Couch.Tv.Adb.AdbNative is the built-in alternative (TvAdbClient = builtin).</summary>
public interface IAdb
{
    /// <summary>Path to adb.exe, or null if it cannot be found.</summary>
    string? Path { get; }

    /// <summary>Runs adb with these arguments and returns what it printed (exit code, output).</summary>
    (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, TimeSpan timeout);

    /// <summary>Runs these adb commands one after another in the background; never blocks the caller. The task ends with the last.</summary>
    Task RunInBackground(params IReadOnlyList<string>[] commands);
}

/// <summary>
/// Finds adb like Get-Adb did: the AdbPath setting first (with %LOCALAPPDATA% expanded), then
/// adb.exe on the PATH. Looked for when it is used: setup downloads it while the agent runs.
/// </summary>
public sealed class AdbProcess(Func<string> configuredPath) : IAdb
{
    private static readonly TimeSpan BackgroundTimeout = TimeSpan.FromSeconds(30);

    public AdbProcess(string configuredPath) : this(() => configuredPath) { }

    public string? Path
    {
        get
        {
            string expanded = Environment.ExpandEnvironmentVariables(configuredPath());
            return File.Exists(expanded) ? expanded : FindOnPath("adb.exe");
        }
    }

    public (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        if (Path is not { } exe) return (-1, "adb.exe not found");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // adb leaves its server running for good, in the folder it was started in: never Maru's
            // own.
            WorkingDirectory = System.IO.Path.GetDirectoryName(exe) ?? "",
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-2, "adb timed out");
        }
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    public Task RunInBackground(params IReadOnlyList<string>[] commands)
    {
        return Task.Run(() =>
        {
            foreach (var c in commands)
            {
                try { Run(c, BackgroundTimeout); } catch { }
            }
        });
    }

    private static string? FindOnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = System.IO.Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
