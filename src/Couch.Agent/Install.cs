using System.Runtime.Versioning;
using Couch.Core.Install;
using Couch.Core.IO;
using Couch.Core.Session;
using Couch.Core.Logging;
using Couch.Platform.Windows;
using Serilog;
using Velopack;

namespace Couch.Agent;

/// <summary>
/// The Velopack side of maru-agent: the install/uninstall hooks (wired up first thing in Main) and
/// opt-in updates (check, download, apply). See docs/PACKAGING.md.
///
/// When maru-agent is not installed (run from the source tree, or by the tests) the hooks do
/// nothing: Velopack only acts on its own --veloapp-* arguments, and an update check says so.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public static class Install
{
    // The hooks Main hands to VelopackApp (its first statement). Velopack starts maru-agent
    // with a --veloapp-* argument during install, update and uninstall, runs the matching hook,
    // then exits; it gives each hook 15-30 seconds. Main also turns off applying updates at
    // startup: an update is only applied when someone asks, never in the middle of a session.

    public static void AfterInstall(SemanticVersion v) => Hook($"install: Maru {v} installed in {InstallRoot()}; " +
        "start with Windows stays off (opt-in: setup, Settings or maru-agent autostart on)");

    public static void AfterUpdate(SemanticVersion v) => Hook($"install: updated to Maru {v}");

    /// <summary>
    /// Removes start-with-Windows if it points at this copy, then keeps %LOCALAPPDATA%\Maru unless
    /// the person switched on RemoveDataOnUninstall (UninstallRules.PlanDataRemoval decides; it
    /// only ever deletes that exact folder). When the folder is to go, the hook logs to
    /// %TEMP%\maru-uninstall instead, from the first line, because the data folder's logs go with it.
    /// </summary>
    public static void BeforeUninstall(SemanticVersion v)
    {
        var paths = WindowsAppPaths.Create();
        DataRemovalPlan plan;
        try
        {
            var settings = new Couch.Core.Settings.SettingsLoader(new PhysicalFileSystem(), paths).Load().Settings;
            plan = UninstallRules.PlanDataRemoval(settings.RemoveDataOnUninstall, paths.DataDirectory, WindowsAppPaths.LocalRoot(), InstallRoot());
        }
        catch (Exception ex)
        {
            plan = new DataRemovalPlan(false, paths.DataDirectory, $"the settings could not be read ({ex.Message}); settings, logs and library in {paths.DataDirectory} are kept");
        }
        Hook($"uninstall: Maru {v} in {InstallRoot()}", log =>
        {
            BeforeUninstall(log);
            foreach (var line in UninstallRules.RemoveData(new PhysicalFolderFileSystem(), plan)) log.Information("{Line:l}", line);
        }, plan.Remove ? UninstallLogDirectory : null);
    }

    /// <summary>Where the uninstall hook logs when it deletes the data folder (and its logs with it).</summary>
    public static string UninstallLogDirectory => Path.Combine(Path.GetTempPath(), "maru-uninstall");

    /// <summary>Removes start-with-Windows if it points at this copy (the exe is about to be deleted).</summary>
    private static void BeforeUninstall(ILogger log)
    {
        // The links would open a program that is gone.
        try { Couch.Core.Links.LinkRegistrationRule.Apply(on: false, Environment.ProcessPath!, new Couch.Platform.Windows.Links.WindowsLinkRegistration(), line => log.Information("{Line:l}", line)); }
        catch (Exception ex) { log.Warning("{Line:l}", "uninstall: the links could not be removed: " + ex.Message); }
        string root = InstallRoot();
        var autostart = Tray.Autostart(log);
        string? before = autostart.Command;
        if (before is null)
        {
            log.Information("{Line:l}", "uninstall: start with Windows was off; nothing to remove");
        }
        else if (UninstallRules.AutostartBelongsToInstall(before, root))
        {
            autostart.Switch(false);
            log.Information("{Line:l}", $"uninstall: start with Windows was set ({before}); now: {autostart.Command ?? "off"}");
        }
        else
        {
            log.Information("{Line:l}", $"uninstall: start with Windows points at another copy ({before}); left as it is");
        }
    }

    /// <summary>The Velopack install folder: the parent of current\ that holds maru-agent.exe.</summary>
    private static string InstallRoot()
    {
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath!)!;
        return Path.GetDirectoryName(exeDir) ?? exeDir;
    }

    private static void Hook(string line, Action<ILogger>? action = null, string? logDirectory = null)
    {
        // Main's logger is not set up yet; hooks get their own and flush it before Velopack exits.
        using var log = CouchLog.Create(logDirectory ?? WindowsAppPaths.Create().LogDirectory, "maru-agent");
        try
        {
            log.Information("{Line:l}", line);
            action?.Invoke(log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "{Line:l}", "install hook failed");
        }
    }

    /// <summary>True when this maru-agent is an installed copy (Velopack knows its version); false in a build folder.</summary>
    public static bool IsInstalled()
    {
        try { return Velopack.Locators.VelopackLocator.IsCurrentSet && Velopack.Locators.VelopackLocator.Current.CurrentlyInstalledVersion is not null; }
        catch { return false; }
    }

    /// <summary>
    /// The Start menu shortcut (no arguments, see LaunchRules): starts the tray the way start
    /// with Windows does, in a console that is never shown, and returns at once so the
    /// shortcut's own console window closes.
    /// </summary>
    public static int StartTrayHidden(ILogger log) =>
        StartHidden(LaunchRules.TrayArguments, "start menu: an installed copy started with no command; starting the tray", log);

    /// <summary>Starts maru-agent with these arguments in a console that is never shown (conhost --headless), and returns.</summary>
    private static int StartHidden(IReadOnlyList<string> arguments, string why, ILogger log)
    {
        string exe = Environment.ProcessPath!;
        string args = string.Join(' ', arguments.Select(Quote));
        log.Information("{Line:l}", $"{why}: conhost.exe --headless \"{exe}\" {args}");
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("conhost.exe", $"--headless \"{exe}\" {args}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                // Never current\: conhost and the tray would hold it, and Velopack could not move it aside.
                WorkingDirectory = Environment.SystemDirectory,
            });
            return 0;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "{Line:l}", "start menu: could not start the tray");
            Console.Error.WriteLine("maru-agent: could not start the tray: " + ex.Message);
            return 1;
        }
    }

    /// <summary>"1.0.0-rc.5 with 1.0.0-rc.6 downloaded" when a newer package waits beside the running version; null otherwise.</summary>
    private static string? NewerDownloadNotApplied()
    {
        try
        {
            var locator = Velopack.Locators.VelopackLocator.Current;
            var installed = locator.CurrentlyInstalledVersion;
            var latest = locator.GetLatestLocalFullPackage()?.Version;
            return installed is not null && latest is not null && latest > installed ? $"{installed} with {latest} downloaded" : null;
        }
        catch (Exception) { return null; }
    }

    private static string Quote(string a) => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c == '"') ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// `maru-agent relaunch [--shell | --settings-window] [-- tray args]`: what Velopack starts
    /// after an update (UpdateRules.RestartArgs). Starts the tray again exactly as it was started
    /// (hidden console, the same arguments), then the window the update was started from.
    /// </summary>
    public static int Relaunch(string[] args, string shellExeSetting, ILogger log)
    {
        var plan = UpdateRules.ParseRelaunch(args);
        if (plan is null) { Console.Error.WriteLine("usage: maru-agent relaunch [--shell | --settings-window] [-- tray args]"); return 2; }
        log.Information("{Line:l}", $"relaunch: after the update: tray [{string.Join(' ', plan.TrayArgs ?? [])}], window {plan.Reopen}");
        // Velopack starts this even when applying failed (2026-11-17: "being used by another process"
        // ten times, then the old version again); the update said "comes back on the new version".
        if (NewerDownloadNotApplied() is { } stuck)
            log.Warning("{Line:l}", $"relaunch: the update did not apply: still {stuck}; see %LOCALAPPDATA%\velopack\velopack_{Couch.Core.Brand.PackId}.log (a program holding the install folder?)");
        int result = 0;
        if (plan.TrayArgs is { } tray) result = StartHidden(tray, "relaunch: starting the tray again as it was", log);
        if (plan.Reopen == ReopenAfterUpdate.None) return result;
        string? shell = Couch.Platform.Windows.Frontend.WindowsFrontend.FindShellExe(shellExeSetting);
        if (shell is null) { log.Warning("{Line:l}", "relaunch: Maru.exe was not found; the window is not opened again"); return result; }
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(shell) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(shell)! };
            if (plan.Reopen == ReopenAfterUpdate.SettingsWindow) start.ArgumentList.Add(SettingsWindowSwitch);
            using var p = System.Diagnostics.Process.Start(start);
            log.Information("{Line:l}", $"relaunch: opened {(plan.Reopen == ReopenAfterUpdate.SettingsWindow ? "the settings window" : "the shell")} again (pid {p?.Id.ToString() ?? "?"})");
        }
        catch (Exception ex) { log.Warning("{Line:l}", "relaunch: could not open the window again: " + ex.Message); }
        return result;
    }

    /// <summary>Maru.exe's switch for the desk settings window (Couch.Shell Desk/DeskSettingsLauncher).</summary>
    public const string SettingsWindowSwitch = "--settings-window";

    /// <summary>With SettingsWindowSwitch: open on Updates and check at once (the tray's Check for updates).</summary>
    public const string UpdatesSwitch = "--updates";

    /// <summary>
    /// `maru-agent update check | download | apply [--json] [--source &lt;feed&gt;] [--reopen shell|settings-window]`.
    /// check asks the feed and downloads nothing; download fetches the package into the install
    /// folder; apply downloads if needed and then, only at the desk (never during a couch session),
    /// starts Velopack's updater, which waits for maru-agent to exit, swaps the version in and
    /// starts the tray again if it was running. --source overrides UpdateSource for this run (for
    /// testing a folder feed without editing settings.json). --json prints one UpdateReport line
    /// for the settings screen. A copy run from a build folder is never updated (exit code 4 for
    /// download and apply; 3 means it waits for the desk; 1 failed; 2 bad arguments or source).
    /// </summary>
    public static int Update(string[] args, string updateSource, bool testVersions, IAppPaths paths, ILogger log)
    {
        var rest = args.SkipWhile(a => !a.Equals("update", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
        bool json = rest.RemoveAll(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)) > 0;
        int at = rest.FindIndex(a => a.Equals("--source", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < rest.Count) { updateSource = rest[at + 1]; rest.RemoveRange(at, 2); }
        var reopen = ReopenAfterUpdate.None;
        at = rest.FindIndex(a => a.Equals("--reopen", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < rest.Count) { reopen = UpdateRules.ParseReopen(rest[at + 1]); rest.RemoveRange(at, 2); }
        UpdateStep? step = rest switch
        {
            ["check"] => UpdateStep.Check,
            ["download"] => UpdateStep.Download,
            ["apply"] => UpdateStep.Apply,
            _ => null,
        };
        if (step is null)
        {
            Console.Error.WriteLine("usage: maru-agent update check | download | apply [--json] [--source <feed>] [--reopen shell|settings-window]");
            return 2;
        }

        var feed = UpdateFeed.From(updateSource);
        var state = new JsonStateStore(new PhysicalFileSystem(), new SessionFiles(paths.DataDirectory).State, log);
        IUpdater updater = feed.CanCheck ? new VelopackUpdater(feed, testVersions) : new NoUpdater();
        // Halfway into couch mode counts as a session too: an update then would end the agent
        // with the screens half switched (QuitRule treats it the same way).
        var report = new UpdateFlow(updater, feed, () => QuitRule.RestoreBeforeSessionEnds(state.Load()), paths.DataDirectory, log,
                stopTray: () => StopTray(updater.InstallRoot),
                startTray: tray => StartHidden(tray, "update: the updater did not start; the tray again", log))
            .Run(step.Value, () => AskRunningAgent(updater.InstallRoot, log), reopen);
        if (feed.Kind == UpdateFeedKind.GitHub) log.Information("{Line:l}", $"update: test versions {(testVersions ? "on" : "off")}");
        log.Information("{Line:l}", $"update: {report.State}: {report.Message}");
        Console.WriteLine(json ? report.ToJson() : report.Message);
        return report.State switch
        {
            UpdateState.Failed => 1,
            UpdateState.Off when feed.Kind == UpdateFeedKind.Invalid => 2,
            UpdateState.WaitingForDesk => 3,
            // A build folder is never updated; asking it to download or apply is refused.
            UpdateState.NotInstalled when step != UpdateStep.Check => 4,
            _ => 0,
        };
    }

    /// <summary>
    /// The agent running now, asked over the pipe (IpcQuery: is a couch session on, and how was
    /// it started?). If none answers but a maru-agent from this install is running (a watcher,
    /// or a tray whose pipe is busy), it is taken to be the tray as usually started. Null: none.
    /// </summary>
    private static RunningAgent? AskRunningAgent(string installRoot, ILogger log)
    {
        var connector = new Couch.Platform.Windows.Ipc.NamedPipeConnector(Couch.Platform.Windows.Ipc.CouchPipe.NameForCurrentUser());
        var status = Couch.Core.Ipc.IpcQuery.StatusAsync(connector, "maru-agent update", log).GetAwaiter().GetResult();
        if (status is not null) return new RunningAgent(status.InCouch, status.Args);
        return OtherAgentRunning(installRoot) ? new RunningAgent(false, null) : null;
    }

    /// <summary>How long `update apply` waits for the tray to quit before it leaves the rest to Velopack.</summary>
    private static readonly TimeSpan TrayQuitWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Asks the tray to quit (TrayQuitForUpdateSignal) and waits until no other maru-agent from
    /// this install runs, at most TrayQuitWait. A tray from before this signal does not answer;
    /// Velopack then stops it as before. Says what happened, for the log.
    /// </summary>
    private static string StopTray(string installRoot)
    {
        // A loading screen waiting ready is maru-agent.exe from this install too: it goes first.
        string standby = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? Curtain.CurtainProcess.StopStandby() : "";
        return (standby.Length > 0 ? standby + "; " : "") + StopTrayOnly(installRoot);
    }

    private static string StopTrayOnly(string installRoot)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string name = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.TrayQuitForUpdateSignal);
        if (!EventWaitHandle.TryOpenExisting(name, out var signal))
            return OtherAgentRunning(installRoot)
                ? "no tray is listening for the update signal (an older version, or a watcher); Velopack stops it"
                : "none running now";
        using (signal) signal.Set();
        while (OtherAgentRunning(installRoot))
        {
            if (clock.Elapsed > TrayQuitWait) return $"asked the tray to quit; still running after {TrayQuitWait.TotalSeconds:0} s, so Velopack stops it";
            Thread.Sleep(100);
        }
        return $"asked the tray to quit; it quit in {clock.Elapsed.TotalSeconds:0.0} s";
    }

    /// <summary>
    /// Another maru-agent running from this install (the tray or a watcher): applying the update
    /// stops it, so it is started again afterwards. Reads process paths only.
    /// </summary>
    private static bool OtherAgentRunning(string installRoot)
    {
        if (installRoot.Length == 0) return false;
        int self = Environment.ProcessId;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("maru-agent"))
        {
            using (p)
            {
                try
                {
                    if (p.Id != self && p.MainModule?.FileName is { } exe && UpdateRules.Overlaps(exe, installRoot))
                        return true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return false;
    }

    /// <summary>UpdateSource is off or unusable: nothing to ask.</summary>
    private sealed class NoUpdater : IUpdater
    {
        public bool IsInstalled => false;
        public string CurrentVersion => "";
        public string InstallRoot => "";
        public string? PendingVersion => null;
        public string? Check() => null;
        public void Download(Action<int> progress) { }
        public void ApplyAfterExit(string[]? restartArgs) { }
    }

    /// <summary>IUpdater over Velopack's UpdateManager (GitHub releases, an https folder, or a folder).</summary>
    /// <param name="testVersions">GetTestVersions: GitHub's pre-releases count too. A folder or web feed marks none, so it offers all it holds.</param>
    private sealed class VelopackUpdater(UpdateFeed feed, bool testVersions) : IUpdater
    {
        private readonly UpdateManager _manager = feed.Kind == UpdateFeedKind.GitHub
            ? new UpdateManager(new Velopack.Sources.GithubSource(feed.Location, accessToken: null, prerelease: testVersions))
            : new UpdateManager(feed.Location);
        private UpdateInfo? _found;

        public bool IsInstalled => _manager.IsInstalled;
        public string CurrentVersion => _manager.CurrentVersion?.ToString() ?? "";
        public string InstallRoot => _manager.IsInstalled ? Install.InstallRoot() : "";
        public string? PendingVersion => Pending?.Version.ToString();

        /// <summary>The downloaded version, unless it is a test version and those are switched off since.</summary>
        private VelopackAsset? Pending => _manager.UpdatePendingRestart is { } p
            && (feed.Kind != UpdateFeedKind.GitHub || UpdateRules.Offers(p.Version.ToString(), testVersions)) ? p : null;

        public string? Check()
        {
            _found = _manager.CheckForUpdates();
            return _found?.TargetFullRelease.Version.ToString();
        }

        public void Download(Action<int> progress)
        {
            if (_found is null) throw new InvalidOperationException("nothing to download (check first)");
            _manager.DownloadUpdates(_found, progress);
        }

        public long? DownloadBytes => _found?.TargetFullRelease.Size is > 0 and var size ? size : null;

        public long? FreeBytes
        {
            get
            {
                try { return InstallRoot.Length > 0 && Path.GetPathRoot(InstallRoot) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            }
        }

        public void ApplyAfterExit(string[]? restartArgs)
        {
            // Last before the swap: a loading screen waiting ready (maru-agent.exe from this install) is gone.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
                Serilog.Log.Logger.Line("update apply: " + Curtain.CurtainProcess.StopStandby());
            _manager.WaitExitThenApplyUpdates(Pending ?? _found?.TargetFullRelease, silent: true,
                restart: restartArgs is not null, restartArgs: restartArgs);
        }
    }
}
