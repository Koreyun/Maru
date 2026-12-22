using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Support;
using Serilog;

namespace Couch.Shell.Pages.Settings;

/// <summary>Reads files for the log bundle, including logs another program is still writing.</summary>
public sealed class DiskLogSource : ILogBundleSource
{
    public IReadOnlyList<LogCandidate> ListFiles(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        return new DirectoryInfo(directory).GetFiles()
            .Select(f => new LogCandidate(f.FullName, f.LastWriteTimeUtc, f.Length))
            .ToArray();
    }

    public bool FileExists(string path) => File.Exists(path);

    public string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// "Send logs": runs the agent's read-only checks, gathers the bundle (Core's LogBundle),
/// writes it as a zip on the Desktop and, at the desk only, shows it in Explorer. Never uploads anything.
/// </summary>
public sealed class SendLogsService(IAppPaths paths, ILogger log, Func<string> tvAddress, Action<string> showInFolder, Func<(string Address, string Mac)?>? pairedTv = null, Func<bool>? onTv = null)
{
    /// <summary>How long one check may take (check tv pings the TV for up to 1.5 s).</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);

    public async Task<(bool Ok, string Message)> Run()
    {
        try
        {
            string tv = tvAddress();
            // Reading and redacting every log of the last days, and the key store, off the
            // interface thread: on it the TV froze on "Gathering the logs..." for seconds.
            var bundle = await Task.Run(() =>
            {
                var checks = RunChecks();
                var keys = ApiKeyAccess.Store();
                var redact = new Redactor(tv, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Couch.Core.Secrets.ApiKeyNames.All.Select(keys.Get), pairedTv?.Invoke() is { } lg ? [lg] : null);
                return new LogBundle(new DiskLogSource(), paths).Collect(DateTime.UtcNow, LogBundle.DefaultDays, checks, redact);
            });
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string zip = Unique(Path.Combine(desktop, LogBundle.ZipName(DateTime.Now)));
            await Task.Run(() =>
            {
                using var file = File.Create(zip);
                LogBundle.WriteZip(file, bundle.Entries);
            });
            log.Line($"send logs: wrote {zip} ({bundle.Entries.Count} files, {bundle.Skipped.Count} left out); nothing was uploaded");
            ShowZip(zip, onTv?.Invoke() == true, showInFolder, log);
            return (true, $"Saved \"{Path.GetFileName(zip)}\" on the Desktop. Nothing was uploaded.");
        }
        catch (Exception ex)
        {
            // Any failure is an answer on screen: thrown on, it reached an async void click
            // handler (the crash screen) and the button stayed off.
            log.Warn($"send logs: failed: {ex.GetType().Name}: {ex.Message}");
            return (false, "The logs could not be saved. " + Couch.Core.Support.PlainWords.Why(ex));
        }
    }

    /// <summary>
    /// The zip in its folder, at the desk. On the TV nothing opens: an Explorer window over Maru
    /// cannot be left with a controller, and the message on screen already says where the zip is.
    /// </summary>
    internal static void ShowZip(string zip, bool onTv, Action<string> showInFolder, ILogger log)
    {
        if (onTv)
        {
            log.Line("send logs: on the TV, so its folder is not opened");
            return;
        }
        try { showInFolder(zip); } catch (Exception ex) { log.Warn("send logs: could not open the folder: " + ex.Message); }
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path);
        for (int i = 2; ; i++)
        {
            string p = Path.Combine(dir, $"{name} ({i}).zip");
            if (!File.Exists(p)) return p;
        }
    }

    /// <summary>The output of each read-only check (LogBundle.ReadOnlyChecks), or why it is missing.</summary>
    private IReadOnlyList<(string Name, string Output)> RunChecks()
    {
        string? agent = AgentLocator.Find();
        if (agent is null) return [("not-run", "maru-agent.exe was not found next to the shell or in the source tree, so the checks were not run.")];
        var results = new List<(string, string)>();
        foreach (var check in LogBundle.ReadOnlyChecks)
        {
            try
            {
                var start = new ProcessStartInfo(agent)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                // Only "check <name>": never --live, never an action.
                start.ArgumentList.Add("check");
                start.ArgumentList.Add(check);
                using var p = Process.Start(start)!;
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(CheckTimeout)) { try { p.Kill(); } catch { } results.Add((check, "(did not finish in time)")); continue; }
                results.Add((check, output.Result + (errors.Result.Length > 0 ? "\n" + errors.Result : "")));
            }
            catch (Exception ex) { results.Add((check, "(could not run: " + ex.Message + ")")); }
        }
        return results;
    }
}

/// <summary>Finds maru-agent.exe: next to the shell (installed), else in the source tree's build folder.</summary>
public static class AgentLocator
{
    public static string? Find()
    {
        string here = AppContext.BaseDirectory;
        string beside = Path.Combine(here, "maru-agent.exe");
        if (File.Exists(beside)) return beside;
        // src/Couch.Shell/bin/<Config>/net10.0/ -> src/Couch.Agent/bin/<Config>/net10.0-windows.../
        var dir = new DirectoryInfo(here);
        string? config = dir.Parent?.Name;
        var src = dir.Parent?.Parent?.Parent?.Parent;
        if (config is null || src is null) return null;
        var bin = new DirectoryInfo(Path.Combine(src.FullName, "Couch.Agent", "bin", config));
        if (!bin.Exists) return null;
        return bin.GetDirectories().Select(d => Path.Combine(d.FullName, "maru-agent.exe")).FirstOrDefault(File.Exists);
    }
}
