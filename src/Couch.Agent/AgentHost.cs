using System.Runtime.Versioning;
using Couch.Agent.Curtain;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Platform.Windows.Audio;
using Couch.Platform.Windows.Desktop;
using Couch.Platform.Windows.Displays;
using Couch.Platform.Windows.Frontend;
using Couch.Platform.Windows.Input;
using Couch.Platform.Windows.Session;
using Couch.Tv;
using Couch.Tv.Adb;
using Couch.Tv.AndroidTv;
using Serilog;

namespace Couch.Agent;

/// <summary>
/// Puts the session together. Without --live every port that changes something is wrapped by
/// DryRun, and the session's files live in %LOCALAPPDATA%\Maru\dry-run, so a dry run can
/// never touch the screens, sound, TV, windows or a real run's state.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class AgentHost
{
    public AgentHost(IAppPaths paths, CouchSettings settings, bool live, ILogger log, bool deskSimulation = false)
    {
        Settings = settings;
        Live = live;
        DeskSimulation = deskSimulation;
        Log = log;
        _otherPads = new(() => new RawInputPads(() => settings.PadNavigationBeyondXbox, line => log.Line(line)));
        var fs = new PhysicalFileSystem();
        // A desk simulation runs only with its own data folder (MARU_DATA_ROOT), and its loading
        // screen reads its marker files there, so it uses the data folder itself.
        Files = new SessionFiles(live || deskSimulation ? paths.DataDirectory : Path.Combine(paths.DataDirectory, "dry-run"));
        TvAddress = new TvAddressStore(fs, Path.Combine(paths.DataDirectory, "tv-address.txt"));
        Adb = AdbTransports.Create(settings, new AdbProcess(() => settings.AdbPath), () => new AdbNative(
            AdbKeyStore.Choose(fs, settings.TvAdbUseSdkKey,
                Path.Combine(paths.DataDirectory, "adbkey"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "adbkey"),
                "maru@" + Environment.MachineName, log),
            new TcpAdbConnector(), log), log);
        WebOsPairing = new global::Couch.Tv.WebOs.WebOsPairingStore(fs, Path.Combine(paths.DataDirectory, "lg-tv.json"));
        TvDriver = new ChosenTv(() => settings.TvBrand, _ => TvDrivers.Create(settings, () => new AndroidTv(settings, Adb, TvAddress, log), log,
            () => new global::Couch.Tv.WebOs.WebOsTv(settings, new global::Couch.Tv.WebOs.WebOsNetwork(), WebOsPairing, log)), log);

        var real = new SessionPorts(
            new WindowsDisplays(),
            new WindowsDisplaySteps(log),
            new WindowsHdr(),
            new WindowsAudio(),
            TvDriver,
            new WindowsController(() => settings.PadNavigationBeyondXbox),
            new WindowsIdle(),
            new WindowsDesktop(),
            new WindowsFrontend(settings),
            new CurtainProcess(Files, log, deskSimulation),
            new SystemClock(),
            new NamedSessionLock(log),
            fs)
        {
            // P8: the agent only puts the TV's rate back (leaving, rollback, recovery); the shell's player switches it.
            DisplayModes = new WindowsDisplayModes(),
            // Likewise the agent only puts a title's own picture back; the shell applies it.
            TvPicture = new global::Couch.Platform.Windows.Displays.WindowsTvPicture(),
            // A quiet couch and the power menu. Every one is
            // wrapped by DryRun unless --live, so a dry run or the desk simulation only logs "would ...".
            DoNotDisturb = new global::Couch.Platform.Windows.Quiet.WindowsDoNotDisturb(settings.DoNotDisturbApplyLive, log.Line),
            UpdateRestarts = new global::Couch.Platform.Windows.Quiet.WindowsUpdateRestarts(),
            Flashes = new global::Couch.Platform.Windows.Quiet.WindowsTaskbarFlashes(),
            AutoHdr = new global::Couch.Platform.Windows.Quiet.WindowsAutoHdr(),
            Power = new global::Couch.Platform.Windows.Quiet.WindowsPower(),
            ScreenAwake = new global::Couch.Platform.Windows.Quiet.WindowsScreenAwake(),
            // The TV's volume keys: DryRun.TvVolume unless --live, so a dry run never presses them.
            DesktopIcons = new WindowsDesktopIcons(),
            PictureAnswer = new WindowsPictureAnswer(() => Controllers()),
            TvVolume = TvDriver as global::Couch.Core.Audio.ITvVolume ?? global::Couch.Core.Audio.NoTvVolume.Instance,
        };
        Ports = deskSimulation ? global::Couch.Core.Session.DeskSimulation.Wrap(real, log) : live ? real : DryRun.Wrap(real, log);
        State = new JsonStateStore(fs, Files.State, log);
        Session = new CouchSession(settings, Ports, Files, State, log);
        Power = new global::Couch.Core.Power.PowerControl(settings, Session, Ports, log);
        // Volume presses from the shell, throttled and coalesced, to the TV (or the dry run's log).
        TvVolume = new global::Couch.Core.Audio.TvVolumeControl(Ports.TvVolume, log, () => DateTime.UtcNow,
            (wait, act) => _ = Task.Delay(wait).ContinueWith(_ => act(), TaskScheduler.Default));
        // MARU_CRASH_TEST=enter:STEP (scratch data only): Enter fails as STEP starts, to prove the rollback.
        if (global::Couch.Core.Support.CrashTest.Current is { Kind: "enter" } enterTest)
        {
            Session.CrashTestStep = enterTest.Argument;
            log.Warn($"crash test: Enter fails as the '{enterTest.Argument}' step starts");
        }
        Actions = new(() => (settings.SessionStartAction, settings.SessionEndAction), new global::Couch.Platform.Windows.Links.WindowsSessionActionRunner(), live, log);
        Session.Started += () => _action = Actions.Started();
        Session.Left += () => _action = Actions.Ended();
        // Couch mode started (by any caller: a command, the tray, the shortcut or the
        // controller watcher): bring a connected shell forward while the loading screen
        // still covers the TV. A shell that is only starting shows itself when it opens.
        Session.Started += () =>
        {
            if (Shell is { } link)
            {
                Log.Line($"ipc: couch mode started; asking the shell to come forward (connected: {(link.IsShellConnected ? "yes" : "no")})");
                link.Show();
            }
        };
    }

    public CouchSettings Settings { get; }
    public bool Live { get; }

    /// <summary>`couch --desk-sim`: a dry run with the real loading screen and shell, on the main desk screen (Core DeskSimulation).</summary>
    public bool DeskSimulation { get; }
    public ILogger Log { get; }
    public SessionFiles Files { get; }
    public SessionPorts Ports { get; }
    public IStateStore State { get; }
    public CouchSession Session { get; }

    /// <summary>Something of the person's own as a session starts and ends (SessionStartAction, SessionEndAction).</summary>
    public global::Couch.Core.Links.SessionActions Actions { get; }
    private volatile Task _action = Task.CompletedTask;

    /// <summary>An action just asked for would end with this program: it gets a moment.</summary>
    public void WaitForActions(TimeSpan limit) => _action.Wait(limit);

    /// <summary>The tray's own way back to the desk (one switch at a time), told why; without a tray the desk comes back directly.</summary>
    public Action<string>? DeskAsked { get; set; }

    public void AskForDesk(string why)
    {
        if (DeskAsked is { } tray) { tray(why); return; }
        Log.Line(why + " -> desk");
        new Thread(() =>
        {
            try { Desk(); }
            catch (Exception ex) { Log.Warn(why + ": failed: " + ex.Message); }
        }) { IsBackground = true, Name = "buttons to the desk" }.Start();
    }

    /// <summary>The power menu and the sleep timer: the desk first, then the TV and the PC (PowerRequest from the shell).</summary>
    public global::Couch.Core.Power.PowerControl Power { get; }

    /// <summary>The TV's volume from the controller (TvVolumeRequest from the shell; ControlTvVolume).</summary>
    public global::Couch.Core.Audio.TvVolumeControl TvVolume { get; }
    public TvAddressStore TvAddress { get; }
    public IAdbTransport Adb { get; }
    public ITvDriver TvDriver { get; }

    /// <summary>The LG TV's address, MAC and pairing key (lg-tv.json), for TvBrand = lg.</summary>
    public global::Couch.Tv.WebOs.WebOsPairingStore WebOsPairing { get; }

    /// <summary>Until setup is done, nothing here starts couch mode (Couch.Core.Setup.FirstRun). Program sets it after FirstRun.Settle.</summary>
    public global::Couch.Core.Setup.SetupGate Setup { get; set; } = global::Couch.Core.Setup.SetupGate.Open;

    /// <summary>The pipe to the Couch shell, when this run hosts it (tray and couch).</summary>
    public ShellLink? Shell { get; set; }

    public string ModeLine => DeskSimulation ? global::Couch.Core.Session.DeskSimulation.ModeLine + ". Files: " + Files.Directory : Live
        ? "mode: LIVE - this run changes screens, sound, TV and windows"
        : $"mode: dry run - nothing is changed; actions are only logged (add --live to act). Files: {Files.Directory}";


    // ---- desk safety ----

    /// <summary>
    /// On start (tray, watch, couch) and for fixdesk: does state.json show a session that did not
    /// finish leaving, whose agent is gone (RecoveryRule)? Logged, with the plan from what was
    /// saved. With <paramref name="restore"/> (or the setting RecoverDeskOnStart) the desk is put
    /// back now; otherwise only offered. Never throws.
    /// </summary>
    public (RecoveryAction Action, RecoveryCheck Check) Recover(string where, bool? restore = null)
    {
        try
        {
            var s = State.Load();
            bool alive = RecoveryRule.OwnerMayBeAlive(s, Environment.ProcessId, Ports.Clock.BootTimeUtc, AgentRunning);
            var check = RecoveryRule.Check(s, alive);
            Log.Line($"{check.Line} ({where})");
            if (!check.Needed) return (RecoveryAction.Nothing, check);
            foreach (var line in RecoveryRule.Plan(check, s, Settings, Files, Ports.Files)) Log.Line(line);
            var action = restore is { } r ? (r ? RecoveryAction.Restore : RecoveryAction.Offer) : RecoveryRule.Decide(check, Settings.RecoverDeskOnStart);
            if (action == RecoveryAction.Offer)
            {
                Log.Line("recovery: RecoverDeskOnStart is off; the desk is only offered back (nothing changed)");
                return (action, check);
            }
            Log.Line(restore is null ? "recovery: putting the desk back now (setting RecoverDeskOnStart)" : "recovery: putting the desk back now");
            Session.StartRun();
            bool done = Session.RecoverDesk(check);
            var after = State.Load();
            Log.Line($"recovery: {(done ? "done" : "nothing was left to do")}; the state now says {(after.Couch ? "couch" : after.Entering ? "entering" : "desk")}");
            return (action, check);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "{Line:l}", "recovery: failed: " + ex.Message);
            return (RecoveryAction.Nothing, new RecoveryCheck(RecoveryKind.None, "recovery: failed"));
        }
    }

    /// <summary>Is a maru-agent with this process ID running (the agent that entered a session)?</summary>
    private static bool AgentRunning(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && string.Equals(p.ProcessName, global::Couch.Core.Brand.AgentProcess, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static int _crashRestore;

    /// <summary>
    /// This agent is ending because of a crash (Program's handlers): if a session is on (or halfway),
    /// put the desk back first, under a time limit, logged. Once per process. At the desk nothing
    /// is touched (the last desk snapshot is never applied again at the desk).
    /// </summary>
    public void RestoreDeskAfterCrash(string why)
    {
        if (Interlocked.Exchange(ref _crashRestore, 1) == 1) return;
        var worker = new Thread(() =>
        {
            try
            {
                var s = State.Load();
                if (!QuitRule.RestoreBeforeSessionEnds(s)) { Log.Line($"crash: {why}; at the desk, so nothing to put back"); return; }
                if (!Settings.RestoreDeskOnAgentCrash)
                {
                    Log.Warn($"crash: {why}; couch mode is on, but RestoreDeskOnAgentCrash is off: the desk is left (the next start offers it back)");
                    return;
                }
                Log.Warn($"crash: {why}; couch mode is on, so the desk is put back before this agent ends (setting RestoreDeskOnAgentCrash)");
                // This process ran the session and is ending: its session counts as gone.
                var check = RecoveryRule.Check(s, ownerAlive: false);
                foreach (var line in RecoveryRule.Plan(check, s, Settings, Files, Ports.Files)) Log.Line(line);
                Session.RecoverDesk(check);
                var after = State.Load();
                Log.Line($"crash: the desk is back; the state says {(after.Couch ? "couch" : after.Entering ? "entering" : "desk")}");
            }
            catch (Exception ex) { Log.Error(ex, "{Line:l}", "crash: putting the desk back failed: " + ex.Message); }
        }) { IsBackground = true, Name = "crash restore" };
        worker.Start();
        if (!worker.Join(CrashRestoreLimit)) Log.Warn($"crash: putting the desk back took longer than {CrashRestoreLimit.TotalSeconds:0} s; ending anyway (the next start tries again)");
    }

    /// <summary>How long a crashing agent waits for the desk to come back (the session lock alone may wait 60 s).</summary>
    public static readonly TimeSpan CrashRestoreLimit = TimeSpan.FromSeconds(75);

    // ---- the prototype's modes ----

    /// <summary>-Mode Couch: enter, then watch the frontend until it closes.</summary>
    public void Couch(CancellationToken stop = default)
    {
        if (!Setup.Allows("manual: couch", Log)) return;
        string run = Session.StartRun();
        Log.Line("manual: couch");
        // Session.Started shows the shell. Not on the TV after all: nothing to watch.
        if (!Session.Enter() && !State.Load().Couch) return;
        new FrontendWatcher(Settings, Ports, Session, Log).Run(run, stop);
    }

    /// <summary>-Mode Desk.</summary>
    public void Desk()
    {
        Session.StopEntering(); // couch mode still waiting for a slow TV or an answer gives way
        Session.StartRun();
        Log.Line("manual: desk");
        Session.Leave(closeFrontend: true);
    }

    /// <summary>-Mode Watch: the background loop.</summary>
    public void Watch(CancellationToken stop) =>
        new ControllerWatcher(Settings, Ports, Session, Log, Setup, Controllers(ControllerWatcher.ChordPoll * 10)).Run(stop);

    private readonly Lazy<RawInputPads> _otherPads;

    /// <summary>Every controller's buttons, also while another program is in front: Xbox ones through XInput, PlayStation and Switch ones through Raw Input.</summary>
    public global::Couch.Core.Input.IGamepad Controllers(TimeSpan? emptySlotRecheck = null) =>
        new global::Couch.Core.Input.CombinedGamepad(new XInputGamepad(emptySlotRecheck, ReadsGuide), _otherPads.Value);

    /// <summary>The Xbox button is read only while one of the chosen combinations has it (setting ReadXboxButton).</summary>
    private bool ReadsGuide() => Settings.ReadXboxButton
        && ((global::Couch.Core.Input.PadCombo.ForCouch(Settings) | global::Couch.Core.Input.PadCombo.ForQuickMenu(Settings) | global::Couch.Core.Input.PadCombo.ForDesk(Settings))
            & global::Couch.Core.Input.GamepadButtons.Guide) != 0;

    /// <summary>-Mode Auto: on resume from sleep.</summary>
    public void Resume()
    {
        var rule = new ResumeRule(Settings, Ports, Session, Log, Setup);
        if (rule.IsDuplicate()) return;
        string run = Session.StartRun();
        Log.Line("resume");
        if (rule.Run()) new FrontendWatcher(Settings, Ports, Session, Log).Run(run);
    }
}
