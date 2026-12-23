using System.Reflection;
using System.Runtime.Versioning;
using Couch.Core.Displays;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Displays;
using Couch.Tv.AndroidTv;
using Serilog;
using Velopack;

namespace Couch.Agent;

[SupportedOSPlatform("windows10.0.17763")]
public static class Program
{
    /// <summary>
    /// Is this PC set up (Couch.Core.Setup.FirstRun)? Logged; an install that already worked is
    /// marked as set up here (live runs only). The screens Windows has seen are only read.
    /// </summary>
    private static Couch.Core.Setup.SetupGate SetupGateFor(IAppPaths paths, AgentHost host, string version)
    {
        var firstRun = new Couch.Core.Setup.FirstRun(new Couch.Core.IO.PhysicalFileSystem(), paths,
            () => host.Ports.Displays.Read().Monitors.Select(m => m.ShortId).Where(id => id.Length > 0).ToArray());
        var (check, line) = firstRun.Settle(version, DateTime.UtcNow, write: host.Live);
        Log.Information("{Line:l}", line);
        return new Couch.Core.Setup.SetupGate(firstRun, check);
    }

    /// <summary>Moves the working folder out of an installed copy's current\ (WorkingFolder); the folder it left, or null.</summary>
    private static string? MoveWorkingFolder()
    {
        try
        {
            string was = Environment.CurrentDirectory;
            if (Couch.Core.Install.WorkingFolder.MoveTo(was, AppContext.BaseDirectory, Environment.SystemDirectory, File.Exists) is not { } to) return null;
            Environment.CurrentDirectory = to;
            return was;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    public static int Main(string[] args)
    {
        // Velopack's install/update/uninstall hooks: must stay the first statement.
        // Does nothing unless Velopack started us with a --veloapp-* argument; then it runs the hook and exits.
        VelopackApp.Build().SetAutoApplyOnStartup(false).OnAfterInstallFastCallback(Install.AfterInstall)
            .OnAfterUpdateFastCallback(Install.AfterUpdate).OnBeforeUninstallFastCallback(Install.BeforeUninstall).Run();
        // An installed copy never keeps current\ as its working folder: what it starts (adb's server)
        // would inherit it and hold it, and Velopack could not swap the folder (WorkingFolder).
        string? workingWas = MoveWorkingFolder();
        // Couch's data folder is copied over to Maru's once, before the log opens there (DataFolderMigration).
        // Not for the drawing commands, which read no data: they only ever leave a log behind, and a
        // folder holding only logs still gets the copy on the first real start.
        bool drawingOnly = args.Length > 0 && NoDataCommands.Contains(args[0], StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> migration = [];
        IAppPaths paths = drawingOnly ? WindowsAppPaths.Create() : WindowsAppPaths.CreateAndMigrate(out migration);
        Log.Logger = CouchLog.Create(paths.LogDirectory, "maru-agent");
        try
        {
            foreach (var line in migration) Log.Information("{Line:l}", line);
            string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";
            // The full release, so the log shows which build ran: the three-part number is the same for every rc.
            string release = (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? version).Split('+')[0];
            Log.Information("maru-agent {Version} started: args=[{Args}] user={User} os={Os} logs={LogDirectory}",
                release, string.Join(' ', args), Environment.UserName, Environment.OSVersion.VersionString, paths.LogDirectory);
            if (Couch.Core.TestInstance.Describe() is { Length: > 0 } instanceLine) Log.Information("{Line:l}", instanceLine);
            if (workingWas is not null) Log.Information("{Line:l}", $"working folder: {workingWas} is this install's own folder; moved to {Environment.CurrentDirectory}, so nothing started from here holds it during an update");
            AgentCrash.Install(paths.LogDirectory, version);
            if (Couch.Core.Support.CrashTest.Describe() is { Length: > 0 } crashTest) Log.Warning("{Line:l}", crashTest);

            var settings = LoadSettings(paths);
            // Frontend = couch needs Maru.exe; without it this run opens no library (logged).
            var frontend = Couch.Core.Session.FrontendChoice.Resolve(settings.Settings,
                Couch.Platform.Windows.Frontend.WindowsFrontend.FindShellExe(settings.Settings.ShellExe));
            if (frontend.FellBack) Log.Warning("{Line:l}", frontend.Line); else Log.Information("{Line:l}", frontend.Line);
            var s = frontend.Settings;
            if (!drawingOnly && Couch.Core.Support.CrashReport.Prune(paths.LogDirectory, s.CrashReportsKept) is { Length: > 0 } pruned)
                Log.Information("{Line:l}", pruned);
            // Apps and tools in what Ondol is sent (ShowAppsInLibrary), as the shell lists them.
            Couch.Library.Games.GameKind.ShowApps = s.ShowAppsInLibrary;

            // Every action is a dry run unless --live is given (see AgentHost).
            bool live = args.Contains("--live", StringComparer.OrdinalIgnoreCase);
            bool deskSim = args.Contains(Couch.Core.Session.DeskSimulation.Flag, StringComparer.OrdinalIgnoreCase);
            string? address = null;
            string? from = null;
            var words = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--live", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(args[i], Couch.Core.Session.DeskSimulation.Flag, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(args[i], "--address", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { address = args[++i]; continue; }
                if (string.Equals(args[i], "--from", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { from = args[++i]; continue; }
                words.Add(args[i].ToLowerInvariant());
            }

            if (deskSim)
            {
                // A couch session acted out on the desk: only for an isolated test copy.
                string? refusal = Couch.Core.Session.DeskSimulation.Refusal(Couch.Core.TestInstance.Name, Couch.Core.TestInstance.Problem,
                    Environment.GetEnvironmentVariable(Couch.Core.IO.DataRoot.Variable), live, words.FirstOrDefault());
                if (refusal is not null)
                {
                    Log.Warning("{Line:l}", "desk simulation refused: " + refusal);
                    Console.Error.WriteLine("maru-agent: " + refusal);
                    return 2;
                }
                Log.Information("{Line:l}", "desk simulation: on (" + Couch.Core.Session.DeskSimulation.Flag + "), data in " + paths.DataDirectory);
            }

            var checks = new Checks(s, Log.Logger);
            AgentHost Host()
            {
                var host = new AgentHost(paths, s, live, Log.Logger, deskSim);
                Log.Information("{Line:l}", host.ModeLine);
                Console.WriteLine(host.ModeLine);
                host.Setup = SetupGateFor(paths, host, version);
                AgentCrash.Host = host;
                AgentCrash.StartCrashTest();
                return host;
            }

            switch (words.ToArray())
            {
                case ["check", "settings"]: return CheckSettings(paths, settings);
                case ["check", "setup"]: return CheckSetup(paths);
                case ["check", "displays"]: return CheckDisplays(s);
                case ["check", "hdr"]: return checks.Hdr();
                case ["check", "audio"]: return checks.Audio();
                case ["check", "controller"]: return checks.Controller();
                case ["check", "pads"]: return checks.Pads();
                case ["check", "idle"]: return checks.Idle();
                case ["check", "windows"]: return checks.Windows();
                case ["check", "tv"]:
                {
                    var host = new AgentHost(paths, s, live: false, Log.Logger);
                    return checks.Tv(host.TvAddress, host.Adb, host.TvDriver, host.WebOsPairing);
                }
                case ["display", "tv"]:
                {
                    // Task 2 on its own: only the screens (no TV commands, sound or library).
                    var host = Host();
                    var st = host.State.Load();
                    host.Session.Displays.SetCouchDisplay(st);
                    host.State.Save(st);
                    return 0;
                }
                case ["display", "desk"]:
                {
                    var host = Host();
                    host.Session.Displays.RestoreDeskDisplay(host.State.Load());
                    return 0;
                }
                case ["hdr", "refresh"]:
                {
                    // Task 4 on its own: the RefreshHdrOnReturn workaround, run now.
                    var host = Host();
                    string result = host.Ports.Hdr.Refresh(1200);
                    Log.Information("{Line:l}", "hdr: refreshed -> " + result + "  (0 = ok)");
                    Console.WriteLine("hdr: " + result);
                    return 0;
                }
                case ["audio", "switch", var namePart]:
                {
                    // Task 5 on its own: what Enter does (name match, waits up to 15 s for the device).
                    var host = Host();
                    var sw = new Couch.Core.Session.AudioSwitcher(host.Ports.Audio, host.Ports.Clock, Log.Logger);
                    Console.WriteLine("was: " + sw.CurrentId());
                    sw.SwitchTo(namePart, 15);
                    Console.WriteLine("now: " + sw.CurrentId());
                    return 0;
                }
                case ["audio", "restore", var id]:
                {
                    // What Leave does with the saved device ID.
                    var host = Host();
                    new Couch.Core.Session.AudioSwitcher(host.Ports.Audio, host.Ports.Clock, Log.Logger).Restore(id);
                    return 0;
                }
                case ["windows", "restore", var file]:
                {
                    // Task 9 on its own: put windows back from a saved list (windows.txt format).
                    var host = Host();
                    int n = host.Ports.Desktop.RestoreWindows(File.ReadAllLines(file));
                    Log.Information("{Line:l}", $"windows: put {n} windows back where they were (from {file})");
                    Console.WriteLine($"put {n} windows back");
                    return 0;
                }
                case ["library", "scan"]: return LibraryCommand.Scan(paths, save: false, Log.Logger, s);
                case ["library", "scan", "--save"]: return LibraryCommand.Scan(paths, save: true, Log.Logger, s);
                case ["library", "online"]: return LibraryCommand.Online(paths, save: false, Log.Logger, s);
                case ["library", "online", "--save"]: return LibraryCommand.Online(paths, save: true, Log.Logger, s);
                case ["surround", ..]: return SurroundCommand.Run(args, live, Log.Logger);
                case ["couch"]:
                {
                    var host = Host();
                    host.Recover("start of couch"); // a session an earlier agent left behind comes back first (A-07)
                    using var shell = ShellLink.Start(host);
                    using var watch = SettingsFileWatcher.Start(paths, host, settings.Settings);
                    host.Couch();
                    return 0;
                }
                case ["desk"]: Host().Desk(); return 0;
                // Ondol, the TV's home screen: allow its port once, and pair the TV.
                case ["ondol", "allow"]:
                    return Couch.Platform.Windows.Remote.WindowsRemoteNetwork.AllowLink(settings.Settings.OndolLinkPort, Host().Log) ? 0 : 1;
                case ["ondol", "pair"]:
                    return OndolLinkHost.PairTv(Host(), "asked from the command line") ? 0 : 1;
                case ["fixdesk"]:
                {
                    var host = Host();
                    // A session left behind by an agent that is gone: the whole desk comes back from the
                    // snapshots (RecoveryRule, A-07). Otherwise the manual fix as before: the screens only.
                    if (!host.Recover("fixdesk", restore: true).Check.Needed) host.Session.FixDesk();
                    return 0;
                }
                case ["resume"]: Host().Resume(); return 0;
                case ["watch"]:
                {
                    var host = Host();
                    host.Recover("start of watch");
                    using var stop = new CancellationTokenSource();
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
                    Console.WriteLine("watching the controller; Ctrl+C to stop");
                    using var watch = SettingsFileWatcher.Start(paths, host, settings.Settings);
                    host.Watch(stop.Token);
                    return 0;
                }
                case ["save-couch-layout"]:
                {
                    bool ok = Host().Session.Displays.SaveCouchLayout();
                    Console.WriteLine(ok ? "couch layout saved" : "could not save the couch layout");
                    return ok ? 0 : 1;
                }
                case ["tv", "pair"]:
                {
                    // LG: the TV shows its Accept prompt; the key it gives back goes to lg-tv.json.
                    if (string.IsNullOrWhiteSpace(address)) { Console.Error.WriteLine("usage: maru-agent tv pair --address <the TV's IP> --live"); return 2; }
                    var store = new Couch.Tv.WebOs.WebOsPairingStore(new Couch.Core.IO.PhysicalFileSystem(), Path.Combine(paths.DataDirectory, "lg-tv.json"));
                    if (!live)
                    {
                        Console.WriteLine($"Would connect to the LG TV at {address}, ask it to pair (it shows an Accept prompt) and save the pairing to {store.File}. Add --live to do it, with the TV on.");
                        return 0;
                    }
                    var pairer = new Couch.Tv.WebOs.WebOsPairer(new Couch.Tv.WebOs.WebOsNetwork(), store, Log.Logger);
                    var result = pairer.PairAsync(address, Console.WriteLine).GetAwaiter().GetResult();
                    Console.WriteLine(result.Message);
                    return result.Ok ? 0 : 1;
                }
                case ["tv", "setup"]:
                {
                    var host = new AgentHost(paths, s, live, Log.Logger);
                    if (host.TvDriver.Name == Couch.Tv.TvDrivers.WebOs)
                    {
                        // LG: --from copies a pairing from a folder (no TV contact); --live then wakes and switches it once.
                        var echo = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Logger(Log.Logger).WriteTo.Sink(new ConsoleLines()).CreateLogger();
                        var lg = new Couch.Tv.WebOs.WebOsTv(s, new Couch.Tv.WebOs.WebOsNetwork(), host.WebOsPairing, echo);
                        return Couch.Tv.WebOs.WebOsSetup.RunAsync(new Couch.Core.IO.PhysicalFileSystem(), host.WebOsPairing, from, live, lg, Console.WriteLine)
                            .GetAwaiter().GetResult();
                    }
                    if (!live)
                    {
                        Console.WriteLine("tv setup talks to the TV (connects, wakes it, switches its input). Run it with --live when you are at the TV.");
                        return 2;
                    }
                    if (host.TvDriver.Name != Couch.Tv.TvDrivers.AndroidTv)
                    {
                        Console.WriteLine($"tv setup is for Android TVs; TvBrand is {s.TvBrand}, so there is nothing to set up.");
                        return 2;
                    }
                    foreach (var line in new AndroidTvSetup(s, host.Adb, host.TvAddress, Log.Logger).Run(address, paths.DataDirectory))
                        Console.WriteLine(line);
                    return 0;
                }
                case ["tray"]:
                {
                    // One tray at a time: two would each watch the controller and switch twice.
                    using var single = new Mutex(true, TrayMutexName, out bool first);
                    if (!first)
                    {
                        Log.Information("{Line:l}", "tray: already running; not starting a second one");
                        Console.WriteLine("Maru is already running (see the icon next to the clock).");
                        return 0;
                    }
                    // An older Couch tray (before the rename) watches the same controller: two would both switch.
                    if (Mutex.TryOpenExisting(Couch.Core.Brand.FormerTrayMutex, out var former))
                    {
                        former.Dispose();
                        Log.Information("{Line:l}", $"tray: an older Couch tray is running ({Couch.Core.Brand.FormerTrayMutex}); not starting, quit that one first");
                        Console.WriteLine("An older Couch tray is running. Quit it (its icon next to the clock), then start Maru again.");
                        return 0;
                    }
                    else Log.Information("{Line:l}", "tray: no older Couch tray running");
                    // An exception in a menu or timer handler: a crash report and a notification, and the
                    // tray carries on (never .NET's own dialog). A-06.
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (_, e) =>
                    {
                        AgentCrash.Report(e.Exception, "the tray's interface thread (Application.ThreadException)", fatal: false);
                        Tray.Current?.ShowError();
                    };
                    Application.EnableVisualStyles();
                    var host = Host();
                    using var shell = ShellLink.Start(host);
                    (string, string)? notice = null;
                    if (frontend.FellBack)
                    {
                        var e = Couch.Core.Support.CouchErrors.Describe(Couch.Core.Support.CouchErrorKind.FrontendMissing);
                        notice = (e.Title, "The Maru shell was not found, so couch mode opens no library this run. " + e.WhatToDo[0]);
                    }
                    Application.Run(new Tray(host, paths.LogDirectory, paths, settings.Settings, notice));
                    return 0;
                }
                case ["curtain"]: return RunCurtain(paths, s, deskSim);
                case ["curtain", "--standby", var agentPid] when !deskSim && int.TryParse(agentPid, out int pid): return RunCurtainStandby(paths, s, pid);
                case ["link", var link]:
                {
                    // Windows opened a maru:// link (OpenLinks): the running tray does the switching.
                    if (Couch.Core.Links.MaruLink.Parse(link) is not { } action) { Console.WriteLine("Not a link " + Couch.Core.Brand.AppName + " knows: " + link); return 2; }
                    if (!EventWaitHandle.TryOpenExisting(Couch.Core.Links.MaruLink.Signal(action), out var signal))
                    {
                        Log.Information("{Line:l}", "link: the tray is not running; nothing done");
                        Console.WriteLine(Couch.Core.Brand.AppName + " is not running. Open it from the Start menu first.");
                        return 1;
                    }
                    using (signal) signal.Set();
                    return 0;
                }
                case ["autostart", "status"]:
                {
                    var autostart = Tray.Autostart(Log.Logger);
                    Console.WriteLine(autostart.IsOn ? "on: " + autostart.Command
                        : autostart.Command is { } cmd ? "off: switched off in Windows' Startup settings, or its program is gone: " + cmd : "off");
                    return 0;
                }
                case ["autostart", "on"]:
                    if (Tray.Autostart(Log.Logger).Switch(true) is { } refusedOn) { Console.WriteLine(refusedOn); return 1; }
                    Console.WriteLine("Maru now starts with Windows (tray, live). Undo with: maru-agent autostart off");
                    return 0;
                case ["autostart", "off"]:
                    if (Tray.Autostart(Log.Logger).Switch(false) is { } refusedOff) { Console.WriteLine(refusedOff); return 1; }
                    Console.WriteLine("Maru no longer starts with Windows.");
                    return 0;
                case ["update", ..]: return Install.Update(args, s.UpdateSource, s.GetTestVersions, paths, Log.Logger);
                // After an update (UpdateRules.RestartArgs): the raw arguments, so "-- tray --live" keeps its --live.
                case [Couch.Core.Install.UpdateRules.RelaunchCommand, ..]: return Install.Relaunch(args, s.ShellExe, Log.Logger);
                case [] when Couch.Core.Install.LaunchRules.NoCommand(Install.IsInstalled()) == Couch.Core.Install.NoCommandAction.Tray:
                    return Install.StartTrayHidden(Log.Logger);
                case [] or ["help"] or ["--help"] or ["-h"]: return Usage(0);
                default: return Usage(2);
            }
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "maru-agent stopped by an unexpected error");
            Console.Error.WriteLine("maru-agent: " + ex.Message);
            AgentCrash.Report(ex, "the main thread", fatal: true);
            // Never ends with the desk on the TV: a session this run had on is put back (A-06).
            AgentCrash.Host?.RestoreDeskAfterCrash("the main thread failed: " + ex.Message);
            return 1;
        }
        finally
        {
            // A TV command still on its way (the LG's home screen as couch mode ends, then Quit or
            // `maru-agent desk`) would die with the process: give it a few seconds.
            try { AgentCrash.Host?.TvDriver.WaitIdle(TimeSpan.FromSeconds(3)); }
            catch (Exception ex) { Log.Warning("{Line:l}", "tv: waiting for the TV before exiting failed: " + ex.Message); }
            try { AgentCrash.Host?.WaitForActions(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { /* said so in the log already */ }
            Log.Information("maru-agent finished");
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// The agent's crash handling: a background thread that throws ends the
    /// program, but first a crash report goes to the logs folder and, if a session is on, the desk
    /// is put back (AgentHost.RestoreDeskAfterCrash, setting RestoreDeskOnAgentCrash). A task nobody
    /// waited for is reported and the agent carries on. The tray's interface thread is in the tray case.
    /// </summary>
    internal static class AgentCrash
    {
        private const string ProgramName = "maru-agent";
        private static string _logDirectory = "";
        private static string _version = "?";
        private static int _fatal;

        /// <summary>The run's host, once built: what a crash restores the desk with.</summary>
        public static AgentHost? Host { get; set; }

        public static void Install(string logDirectory, string version)
        {
            _logDirectory = logDirectory;
            _version = version;
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is not Exception ex) return;
                if (Interlocked.Exchange(ref _fatal, 1) == 1) return;
                Report(ex, "a background thread (AppDomain.UnhandledException)", fatal: true);
                Log.Fatal(ex, "{Line:l}", "maru-agent: a background thread failed; the program ends");
                Host?.RestoreDeskAfterCrash("a background thread failed: " + ex.Message);
                Log.Information("maru-agent finished (crash)");
                Log.CloseAndFlush();
                Environment.Exit(Couch.Core.Support.CrashReport.ShellExitCode);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                e.SetObserved();
                Report(e.Exception, "a task nobody waited for (TaskScheduler.UnobservedTaskException)", fatal: false);
            };
        }

        /// <summary>Writes the crash report and logs where it is. Never throws.</summary>
        public static string? Report(Exception ex, string source, bool fatal)
        {
            try
            {
                var now = DateTime.Now;
                string[] context = Host is { } h ? [$"mode: {(h.DeskSimulation ? "desk simulation" : h.Live ? "live" : "dry run")}", $"state: {(h.State.Load().Couch ? "couch" : "desk")}"] : [];
                string text = Couch.Core.Support.CrashReport.Build(now, ProgramName, _version, source, fatal, ex,
                    Couch.Core.Support.CrashReport.LastLogLines(_logDirectory), context);
                string? file = Couch.Core.Support.CrashReport.Write(_logDirectory, now, ProgramName, text);
                Log.Error(ex, "{Line:l}", $"crash: caught in {source}{(fatal ? "" : "; carrying on")}; report: {file ?? "not written"}");
                return file;
            }
            catch (Exception) { return null; }
        }

        /// <summary>MARU_CRASH_TEST=agent (scratch data only): a background thread throws after the delay (5 s by default).</summary>
        public static void StartCrashTest()
        {
            if (Couch.Core.Support.CrashTest.Current is not { Kind: "agent" } test) return;
            var delay = test.Delay > TimeSpan.Zero ? test.Delay : TimeSpan.FromSeconds(5);
            Log.Warning("{Line:l}", $"crash test: a background thread throws in {delay.TotalSeconds:0.#} s");
            new Thread(() =>
            {
                Thread.Sleep(delay);
                throw new Couch.Core.Support.CrashTestException("crash test: agent (" + Couch.Core.Support.CrashTest.Variable + ")");
            }) { IsBackground = true, Name = "crash test" }.Start();
        }
    }

    /// <summary>Commands that draw a picture and read no data, so they never start the data-folder migration.</summary>
    private static readonly string[] NoDataCommands = ["icon-capture", "icon-sheet", "curtain-capture", "help", "--help", "-h"];

    /// <summary>Held by the running tray (per user session).</summary>
    public static readonly string TrayMutexName = Couch.Core.TestInstance.Isolate(Couch.Core.Brand.TrayMutex);

    private static SettingsLoadResult LoadSettings(IAppPaths paths)
    {
        var result = new SettingsLoader(new PhysicalFileSystem(), paths).Load();
        foreach (var note in result.Notes) Log.Information("settings: {Note}", note);
        foreach (var warning in result.Warnings) Log.Warning("settings: {Warning}", warning);
        return result;
    }

    private static int CheckSettings(IAppPaths paths, SettingsLoadResult result)
    {
        Console.WriteLine($"Settings file:   {paths.SettingsFile}");
        foreach (var note in result.Notes) Console.WriteLine("note: " + note);
        foreach (var warning in result.Warnings) Console.WriteLine("warning: " + warning);
        Console.WriteLine();
        foreach (var line in SettingsLoader.Describe(result))
        {
            Console.WriteLine(line);
            Log.Information("check settings: {Line}", line);
        }
        return 0;
    }

    // Read only: prints and logs what Windows reports. Never applies a display configuration.
    /// <summary>Is this PC set up (Couch.Core.Setup.FirstRun), and why? Read only: writes no mark.</summary>
    private static int CheckSetup(IAppPaths paths)
    {
        var run = new Couch.Core.Setup.FirstRun(new Couch.Core.IO.PhysicalFileSystem(), paths,
            () => new WindowsDisplayReader().Read().Monitors.Select(m => m.ShortId).Where(id => id.Length > 0).ToArray());
        var check = run.Check();
        var evidence = run.AllEvidence();
        string headline = check.Done ? "Set up: couch mode may start." : "Not set up yet: couch mode waits for setup (Set up Maru in the tray).";
        Console.WriteLine(headline);
        Console.WriteLine(check.Mark is { } m ? $"  mark: {run.MarkFile} ({Couch.Core.Setup.FirstRun.Describe(m)})" : $"  mark: none yet ({run.MarkFile})");
        foreach (var e in evidence) Console.WriteLine("  counts as set up because " + e);
        Log.Information("{Line:l}", $"check setup: {headline} mark: {(check.Mark is null ? "none" : Couch.Core.Setup.FirstRun.Describe(check.Mark))}; evidence: [{string.Join("; ", evidence)}]");
        return check.Done ? 0 : 1;
    }

    private static int CheckDisplays(CouchSettings settings)
    {
        IDisplayReader reader = new WindowsDisplayReader();
        DisplayReport report = reader.Read();

        Log.Information("check displays: {StateLine}", report.StateLine("check"));
        foreach (var m in report.Monitors)
            Log.Information("check displays: entry {Entry}", m.ToString());

        Console.WriteLine("What Windows reports right now (read only, nothing was changed):");
        Console.WriteLine($"  screens in the desktop (SM_CMONITORS): {report.ScreenCount}");
        Console.WriteLine($"  monitor entries listed: {report.Monitors.Count}, in use: {report.ActiveCount}, trusted: {report.Trusted}");
        Console.WriteLine();
        Console.WriteLine("Every entry (id|in use|main|output|raw flags):");
        foreach (var m in report.Monitors)
            Console.WriteLine($"  {(m.Active ? "*" : " ")} {m}");
        Console.WriteLine("  (* = in use; the rest are outputs remembering monitors they once drove)");
        Console.WriteLine();
        Console.WriteLine("Configured screens:");
        var rows = new List<(string Role, string Id)> { ("TV", settings.TvMonitorId) };
        rows.AddRange(settings.DeskMonitorIds.Select((id, i) => (i == 0 ? "Desk (main)" : "Desk", id)));
        foreach (var (role, id) in rows)
        {
            string line = $"{role,-12} {id,-9} in use: {(report.IsActive(id) ? "yes" : "no "),-4} main: {(report.IsPrimary(id) ? "yes" : "no "),-4} output: {Dash(report.OutputFor(id))}";
            Console.WriteLine("  " + line);
            Log.Information("check displays: {Line}", line);
        }
        Console.WriteLine($"  all desk screens on: {report.DeskActive(settings.DeskMonitorIds, all: true)}");
        Console.WriteLine();
        Console.WriteLine("Arrangement:");
        foreach (var m in WindowsDisplayReader.Modes())
        {
            Console.WriteLine("  " + m);
            Log.Information("{Line:l}", "check displays: mode " + m);
        }
        Console.WriteLine();
        Console.WriteLine(report.StateLine("check"));
        if (!report.Trusted)
            Log.Warning("check displays: the per-monitor report does not agree with the screen count; it would not be trusted");
        return 0;
    }

    private static string Dash(string s) => s.Length == 0 ? "-" : s;

    /// <summary>
    /// The loading-screen process (-Mode Splash), started by CurtainProcess during a live
    /// session. One at a time, like the prototype's named signal.
    /// </summary>
    /// <summary>
    /// A loading screen waiting ready (KeepLoadingScreenReady): everything a loading screen loads
    /// first is loaded now (the program, Windows Forms and drawing, its fonts and painter, a window
    /// handle that is never shown), then it sleeps on its wake signal: no CPU, nothing on screen.
    /// Woken (couch mode starting): it runs as a freshly started one, with the settings as they are
    /// then. It ends unused when its agent ends or after StandbyFor.
    /// </summary>
    private static int RunCurtainStandby(IAppPaths paths, CouchSettings s, int agentPid)
    {
        if (Curtain.CurtainProcess.Running() || Curtain.CurtainProcess.StandingBy()) return 0;
        System.Diagnostics.Process agent;
        try { agent = System.Diagnostics.Process.GetProcessById(agentPid); } catch { return 0; }
        using (agent)
        using (var standby = new EventWaitHandle(false, EventResetMode.ManualReset, Curtain.CurtainProcess.StandbyName))
        using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, Curtain.CurtainProcess.WakeName))
        using (var quit = new EventWaitHandle(false, EventResetMode.ManualReset, Curtain.CurtainProcess.QuitName))
        {
            try
            {
                using var painter = new Curtain.CurtainPainter(Couch.Core.Design.DesignTokens.Themes.Resolve(s.Theme, s.AccentColor), s.ReduceMotion);
                using var unseen = new Form { ShowInTaskbar = false, Opacity = 0 };
                _ = unseen.Handle; // made, never shown
            }
            catch { /* warming up is only a help */ }
            using var agentGone = new ManualResetEvent(false) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(agent.Handle, ownsHandle: false) };
            int which = WaitHandle.WaitAny([wake, agentGone, quit], StandbyFor);
            if (which != 0) return 0; // the agent ended, an update asked it to end, or nobody needed it
        }
        // Couch mode is starting: the settings as they are now, then exactly the usual path.
        var fresh = new Couch.Core.Settings.SettingsLoader(new Couch.Core.IO.PhysicalFileSystem(), paths).Load().Settings;
        return RunCurtain(paths, fresh, deskSim: false);
    }

    /// <summary>How long a loading screen waits ready unused before it ends (KeepLoadingScreenReady).</summary>
    private static readonly TimeSpan StandbyFor = TimeSpan.FromMinutes(30);

    private static int RunCurtain(IAppPaths paths, CouchSettings s, bool deskSim)
    {
        if (Curtain.CurtainProcess.Running()) return 0;
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, Curtain.CurtainProcess.SignalName);
        var files = new Couch.Core.Session.SessionFiles(paths.DataDirectory);
        // The frontend's process (the Maru shell) is what the loading screen hands over to.
        string watch = Couch.Core.Session.FrontendChoice.CurtainWatchProcess(s);
        try
        {
            Curtain.CouchCurtain.Run(new Curtain.CouchCurtain.Options(
                files.Directory, watch, s.SplashLeaveText, s.SplashLoadingText, SoundVolume: 0, // the loading tone is gone (2026-11-25)
                new Couch.Core.Curtain.CurtainOptions(s.SplashLoadingText, s.CoverDesktopInCouchMode,
                    s.LauncherRevealSeconds, s.NeverCoverApps, s.BringToFrontApps, s.EndLingeringGames, s.EndLingeringAfterSeconds),
                Couch.Core.Design.DesignTokens.Themes.Resolve(s.Theme, s.AccentColor),
                // A test instance follows only the shell built beside it (another Maru.exe may be running).
                WatchPath: Couch.Core.TestInstance.Active ? Couch.Platform.Windows.Frontend.WindowsFrontend.FindShellExe(s.ShellExe) : null,
                DeskSimulation: deskSim, ReduceMotion: s.ReduceMotion));
        }
        finally
        {
            try { File.Delete(files.SplashShown); } catch { }
        }
        return 0;
    }

    private static int Usage(int exitCode)
    {
        var w = exitCode == 0 ? Console.Out : Console.Error;
        w.WriteLine("""
            usage: maru-agent <command> [--live]

            An installed Maru started with no command (the Start menu) starts the tray, live.

            Read only (safe any time):
              check settings      the effective settings and where each came from
              check displays      the screens Windows reports
              check hdr           HDR on/off per screen
              check audio         playback devices and the default
              check controller    XInput slots and the couch controller's HID device
              check pads          every pad: family, connection, battery, player (Xbox, PlayStation, Switch)
              check idle          keyboard/mouse idle time and the couch threshold
              check tv            the TV's address, adb, and a ping (nothing is sent to the TV)
              library scan        installed Steam, Epic, GOG and Xbox games (--save keeps them in library.db)
              library online      the scan plus genres and artwork from the Steam store (no key; --save
                                  downloads the artwork and keeps it all in library.db)

            Actions (a dry run that only logs what it would do, unless --live is added):
              display tv          only the screens: TV on as the only display
              display desk        only the screens: the desk arrangement back
              hdr refresh         HDR off and on again on the screens that have it on
              couch               enter couch mode now, then watch the frontend
              desk                back to the desk now
              link maru://start   what Windows runs for a link (setting OpenLinks): the running tray switches; also maru://desk, maru://toggle
              fixdesk             put the desk screens right (monitors on, TV off)
              watch               the background controller watcher (Ctrl+C to stop)
              resume              what the prototype did on wake from sleep
              save-couch-layout   remember this layout as the couch layout (CouchDisplay = layout)
              tray                the tray icon with the watcher, the keyboard shortcut (Hotkey) and live settings behind it
              tv setup --address <ip> --live   connect to the TV once and test it (Android TV)
              tv pair --address <ip> --live    LG: pair with the TV (choose Accept on the TV)
              tv setup [--live]   LG: check the pairing; with --live, wake the TV and switch it to this PC once
              tv setup --from <folder>   LG: copy a pairing from tv.json and client-key.json (nothing sent)

            Surround (experimental; off unless run by hand, changes no default device):
              surround            the multi-device surround proof of concept: devices, selftest, tone, run

            Start with Windows (opt-in, only when you choose):
              autostart status | on | off

            Updates (off unless UpdateSource is set in settings.json):
              update check        ask the update source for a newer version (downloads nothing)
              update download     download it into the install folder (not applied)
              update apply        download if needed, then close Maru, install it and start the tray again;
                                  only at the desk, never during a couch session; installed copies only
              (add --json for one line of JSON, --source <feed> to use another feed for this run,
               --reopen shell|settings-window to open that window again on the new version)
              relaunch            what the updater starts afterwards: the tray again as it was started
            """);
        return exitCode;
    }
}

/// <summary>Echoes log lines to the console as they happen.</summary>
internal sealed class ConsoleLines : Serilog.Core.ILogEventSink
{
    public void Emit(Serilog.Events.LogEvent logEvent) => Console.WriteLine("  " + logEvent.RenderMessage());
}
