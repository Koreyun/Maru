using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Core.Input;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Core.Support;
using Couch.Platform.Windows.Frontend;
using Microsoft.Win32;

namespace Couch.Agent;

/// <summary>
/// The tray icon (task 10): Maru's mark, a tooltip that says where things stand (desk, TV,
/// dry run, the shortcut), and a short menu (TrayText): Open Maru, Settings… (the desk's
/// settings window), Check for updates (the same window, on Updates); TV mode and Desk mode (the
/// current one ticked: the way back by mouse if the controller or the shortcut fails); the video
/// player folder (the TV's "Install video player" guide points here), pause or resume the old
/// scripts, Help > Open logs; Quit.
/// The controller watcher runs behind it, the keyboard shortcut (Hotkey
/// setting) switches between the TV and the desk, and settings.json is watched so saved
/// settings apply without a restart where that is safe. Replaces the prototype's scheduled
/// task and desktop shortcuts once the owner switches over; until then it is only started by hand
/// (or from the Start menu once installed).
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class Tray : ApplicationContext
{
    /// <summary>How often the tooltip and ticks are brought up to date.</summary>
    public static readonly TimeSpan StateInterval = TimeSpan.FromSeconds(2);

    private readonly AgentHost _host;
    private readonly NotifyIcon _icon;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _watcher;
    private readonly System.Windows.Forms.Timer _state = new();
    private readonly HotkeyWindow _hotkeyWindow;
    private readonly GlobalHotkey _hotkey;
    private readonly SynchronizationContext _ui;
    private readonly SettingsFileWatcher? _settings;
    private int _switching;
    private bool? _lastCouch;
    private readonly ToolStripMenuItem _tv, _desk, _setUp;

    /// <summary>The balloon on screen offers setup: a click on it opens setup.</summary>
    private bool _balloonOpensSetup;

    /// <summary>The balloon on screen offers to put the desk back (RecoverDeskOnStart off): a click on it does.</summary>
    private bool _balloonRecovers;

    /// <summary>The controller watcher failed too often and was not started again (WatcherSupervisor).</summary>
    private volatile bool _watcherStopped;

    private readonly WatcherSupervisor _supervisor;

    /// <summary>The running tray, for Program's Application.ThreadException handler.</summary>
    public static Tray? Current { get; private set; }

    /// <param name="startedWith">The settings as loaded from settings.json, before the run's own changes (live settings compare with them).</param>
    /// <param name="notice">Shown once as a notification when the tray starts (for example: the shell was not found).</param>
    public Tray(AgentHost host, string logDirectory, IAppPaths paths, CouchSettings startedWith, (string Title, string Text)? notice = null)
    {
        _host = host;
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem(TrayText.Open, null, (_, _) => OpenShell()) { Font = new Font(menu.Font, FontStyle.Bold) };
        // The desk's own settings window (Maru.exe --settings-window), for the mouse and keyboard.
        var settings = new ToolStripMenuItem(TrayText.Settings, null, (_, _) => OpenSettingsWindow(updates: false));
        var updates = new ToolStripMenuItem(TrayText.CheckForUpdates, null, (_, _) => OpenSettingsWindow(updates: true));
        // Where the video player goes (the shell's "Install video player" guide points here):
        // made if it is not there yet, then opened, so nobody has to make a folder by hand.
        var player = new ToolStripMenuItem(Couch.Core.Support.VideoPlayerGuide.TrayItem, null, (_, _) => OpenVideoPlayerFolder());
        // The escape hatch by mouse: the desk is always recoverable even if the controller or the
        // keyboard shortcut fails. Desk mode is the same leave path as the shortcut (AgentHost.Desk).
        _tv = new ToolStripMenuItem(TrayText.TvMode, null, (_, _) => Switch("tray: TV mode", toCouch: true));
        _desk = new ToolStripMenuItem(TrayText.DeskMode, null, (_, _) => Switch("tray: Desk mode", toCouch: false));
        // Until this PC is set up (Couch.Core.Setup.FirstRun), couch mode does not start; this opens setup on the desk instead.
        _setUp = new ToolStripMenuItem(Couch.Core.Setup.SetupGate.TrayItem, null, (_, _) => OpenSetup("tray: set up")) { Visible = !host.Setup.IsSetUp };
        var help = new ToolStripMenuItem(TrayText.Help);
        help.DropDownItems.Add(new ToolStripMenuItem(TrayText.Report, null, (_, _) => ReportProblem()));
        help.DropDownItems.Add(new ToolStripMenuItem(TrayText.OpenLogs, null, (_, _) => OpenLogs(logDirectory)));
        menu.Items.AddRange([_setUp, open, settings, updates, new ToolStripSeparator(), _tv, _desk, new ToolStripSeparator(),
            player, help, new ToolStripSeparator(),
            new ToolStripMenuItem(TrayText.Quit, null, (_, _) => Quit())]);
        menu.Opening += (_, _) => { _couchFlag?.Invalidate(); Refresh(); };

        _icon = new NotifyIcon
        {
            Icon = MaruIcon.ForTray(),
            Text = "Maru",
            ContextMenuStrip = menu,
            Visible = true,
        };
        // Before setup there is one thing to do, so a plain click does it; the double click that
        // follows a quick second one is that same click.
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && !_host.Setup.IsSetUp) OpenSetup("tray: set up (icon clicked)"); };
        _icon.DoubleClick += (_, _) => { if (_host.Setup.IsSetUp) OpenShell(); };
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_balloonOpensSetup) OpenSetup("tray: set up (from the notification)");
            else if (_balloonRecovers) PutDeskBack();
        };
        _icon.BalloonTipClosed += (_, _) => { _balloonOpensSetup = false; _balloonRecovers = false; };
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _hotkeyWindow = new HotkeyWindow(id => _hotkey!.Pressed(id));
        _hotkey = new GlobalHotkey(_hotkeyWindow, host.Log);
        _hotkey.Toggle += () => Switch("hotkey: switch", toCouch: !InCouch() && !host.Session.EnterWaits);
        host.DeskAsked = why => Switch(why, toCouch: false);
        host.Session.NobodyAnswered += () => _ui.Post(_ => _icon.ShowBalloonTip(10000, TrayText.NobodyAnsweredTitle, TrayText.NobodyAnsweredText, ToolTipIcon.Warning), null);
        _hotkey.Apply(host.Settings.Hotkey);

        _settings = SettingsFileWatcher.Start(paths, host, startedWith);
        if (_settings is not null)
            _settings.Live.Applied += changed =>
            {
                // RegisterHotKey belongs to the thread that owns the window: the tray's.
                if (changed.Any(d => d.Name == nameof(CouchSettings.Hotkey)))
                    _ui.Post(_ => { _hotkey.Apply(_host.Settings.Hotkey); Refresh(); }, null);
                // The phone remote starts, stops or moves port (FEATURE-RESEARCH item 21).
                if (changed.Any(d => d.Name is nameof(CouchSettings.PhoneRemote) or nameof(CouchSettings.PhoneRemotePort)))
                    _host.Shell?.Remote?.Apply();
                if (changed.Any(d => d.Name == nameof(CouchSettings.OpenLinks))) RegisterLinks();
                // And the TV home screen's link: off in Settings kept listening until the agent restarted.
                if (changed.Any(d => d.Name is nameof(CouchSettings.OndolLink) or nameof(CouchSettings.OndolLinkPort)))
                    _host.Shell?.Ondol?.Apply();
            };

        _state.Interval = (int)StateInterval.TotalMilliseconds;
        _state.Tick += (_, _) => Refresh();
        _state.Start();
        Refresh();

        // The controller watcher, kept running by the supervisor (A-06): a failure is logged and it
        // starts again after 5 s, 30 s, 5 min; after three in 10 minutes the tray says so. First, a
        // session an earlier agent left on the TV is put back (A-07, RecoverDeskOnStart).
        _supervisor = new WatcherSupervisor(_host.Ports.Clock, _host.Log);
        _supervisor.GaveUp += _ => _ui.Post(_ => WatcherStopped(), null);
        _watcher = new Thread(() =>
        {
            RecoverAtStart();
            int starts = 0;
            _supervisor.Run(token =>
            {
                starts++;
                if (CrashTest.Is("watcher-always") || (CrashTest.Is("watcher") && starts <= 2))
                    throw new CrashTestException($"crash test: the controller watcher fails on start {starts} ({CrashTest.Variable})");
                _host.Watch(token);
            }, _stop.Token);
        }) { IsBackground = true, Name = "controller watcher" };
        _watcher.Start();
        // Windows signing out or shutting down cannot be asked: the desk is put back first (A-08).
        SystemEvents.SessionEnding += OnSessionEnding;
        // An update about to be applied (maru-agent update apply): quit cleanly before Velopack swaps the folder.
        _quitForUpdate = new EventWaitHandle(false, EventResetMode.AutoReset, Couch.Core.TestInstance.Isolate(Couch.Core.Brand.TrayQuitForUpdateSignal));
        _quitForUpdateWait = ThreadPool.RegisterWaitForSingleObject(_quitForUpdate, (_, _) => _ui.Post(_ => QuitForUpdate(), null), null, Timeout.Infinite, executeOnlyOnce: false);
        _links = [.. Enum.GetValues<Couch.Core.Links.LinkAction>().Select(action =>
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Couch.Core.Links.MaruLink.Signal(action));
            return (signal, ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => _ui.Post(_ => FollowLink(action), null), null, Timeout.Infinite, executeOnlyOnce: false));
        })];
        RegisterLinks();
        Current = this;
        _host.Log.Line($"tray: started ({(host.Live ? "live" : "dry run")}) at {SinceProcessStart().TotalMilliseconds:0} ms after the process started");
        // Ready: the icon is next to the clock and the message loop runs.
        Application.Idle += ReadyOnce;

        if (notice is { } n) _icon.ShowBalloonTip(10000, n.Title, n.Text, ToolTipIcon.Warning);
        else if (!host.Setup.IsSetUp)
        {
            if (Couch.Core.Setup.SetupGate.OpensSetupAtStart(setUp: false, host.Live, notice is not null))
            {
                _host.Log.Line("tray: not set up yet; opening setup");
                OpenSetup("tray: set up (first start)");
            }
            else
            {
                _host.Log.Line("tray: not set up yet; offering setup (notification and the Set up item)");
                OfferSetup();
            }
        }
    }

    private void ReadyOnce(object? sender, EventArgs e)
    {
        Application.Idle -= ReadyOnce;
        _host.Log.Line($"startup: {Couch.Core.Design.StartupTimeline.TrayReady} at {SinceProcessStart().TotalMilliseconds:0} ms");
    }

    private static TimeSpan SinceProcessStart()
    {
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            return DateTime.Now - me.StartTime;
        }
        catch (Exception) { return TimeSpan.Zero; }
    }

    /// <summary>
    /// state.json is read again only when its write time or size changed (CouchFlag), so the 2 s
    /// tooltip timer costs one file stamp, not a read and parse.
    /// </summary>
    private Couch.Core.QuickMenu.CouchFlag? _couchFlag;

    private bool InCouch()
    {
        try
        {
            _couchFlag ??= new Couch.Core.QuickMenu.CouchFlag(() =>
            {
                var info = new FileInfo(_host.Files.State);
                return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
            }, () => _host.State.Load().Couch);
            return _couchFlag.InCouch();
        }
        catch { return false; }
    }

    private void Refresh()
    {
        bool couch = InCouch();
        _icon.Text = _watcherStopped ? TrayText.WatcherStoppedTooltip : TrayText.Tooltip(couch, _host.Live, _hotkey.Current?.ToString() ?? "");
        _tv.Checked = couch;
        _desk.Checked = !couch;
        _setUp.Visible = !_host.Setup.IsSetUp;
        if (_lastCouch != couch)
        {
            if (_lastCouch is not null) _host.Log.Line($"tray: state {(_lastCouch.Value ? "couch" : "desk")} -> {(couch ? "couch" : "desk")}");
            _lastCouch = couch;
        }
    }

    /// <summary>Back to the TV after an update chosen there (CouchUpdate, CouchAfterUpdate): TV mode, as from the menu.</summary>
    public void BackToTv(string why) => Switch(why, toCouch: true);

    /// <summary>TV mode, Desk mode or the shortcut: one switch at a time, off the tray's thread.</summary>
    private void Switch(string what, bool toCouch)
    {
        // Before setup the defaults are another PC's screens: never switch, offer setup instead.
        if (toCouch && !_host.Setup.Allows(what, _host.Log)) { OfferSetup(); return; }
        // Couch mode is still waiting for the TV: its wait ends, and it goes back by itself.
        if (!toCouch && _host.Session.EnterWaits && _host.Session.StopEntering())
        {
            _host.Log.Line(what + " -> desk; couch mode stops waiting for the TV");
            return;
        }
        if (Interlocked.Exchange(ref _switching, 1) == 1)
        {
            _host.Log.Line($"{what}: ignored, a switch is still running");
            return;
        }
        _host.Log.Line(what + (toCouch ? " -> couch" : " -> desk"));
        new Thread(() =>
        {
            try
            {
                if (toCouch)
                {
                    // Couch() goes on watching the frontend until it closes. The switch is over
                    // once couch mode is on, so the shortcut can take you back to the desk.
                    var session = new Thread(() =>
                    {
                        try { _host.Couch(_stop.Token); }
                        catch (Exception ex) { _host.Log.Warn($"{what}: failed: {ex.Message}"); }
                    }) { IsBackground = true, Name = "couch session" };
                    session.Start();
                    var deadline = DateTime.UtcNow.AddSeconds(90);
                    while (session.IsAlive && !InCouch() && DateTime.UtcNow < deadline) Thread.Sleep(250);
                }
                else _host.Desk();
            }
            catch (Exception ex) { _host.Log.Warn($"{what}: failed: {ex.Message}"); }
            finally
            {
                Interlocked.Exchange(ref _switching, 0);
                _ui.Post(_ => Refresh(), null);
            }
        }) { IsBackground = true, Name = "tray switch" }.Start();
    }

    /// <summary>
    /// Open Maru: a connected shell is asked to come forward; otherwise the shell is started (it
    /// shows itself). The user is at the PC and chose it, so taking the focus is right here.
    /// </summary>
    private void OpenShell()
    {
        var link = _host.Shell;
        if (link is not null && link.IsShellConnected)
        {
            _host.Log.Line("tray: open Maru (shell connected)");
            link.Show();
            return;
        }
        StartShell("open Maru", []);
    }

    /// <summary>
    /// Settings… and Check for updates: the desk's settings window (Maru.exe --settings-window,
    /// Couch.Shell Desk/), not the TV's. One window at a time: an open one is brought to the
    /// front (on Updates for Check for updates); otherwise one is started.
    /// </summary>
    private void OpenSettingsWindow(bool updates)
    {
        string what = updates ? "check for updates" : "settings";
        if (Couch.Platform.Windows.Desktop.SettingsWindowSignal.TrySignal(updates))
        {
            _host.Log.Line($"tray: {what}: the settings window is open; brought to the front{(updates ? " on Updates" : "")}");
            return;
        }
        Couch.Platform.Windows.Desktop.SettingsWindowSignal.AllowAnyToComeForward();
        StartShell(what, updates ? [Install.SettingsWindowSwitch, Install.UpdatesSwitch] : [Install.SettingsWindowSwitch]);
    }

    /// <summary>"Set up Maru to use it on your TV": a click on it opens setup.</summary>
    private void OfferSetup()
    {
        _balloonOpensSetup = true;
        _icon.ShowBalloonTip(10000, Couch.Core.Setup.SetupGate.BalloonTitle, Couch.Core.Setup.SetupGate.BalloonText, ToolTipIcon.Info);
    }

    /// <summary>Setup in a window on the desk: Maru.exe --setup (the shell's own steps; nothing switches while it runs). One at a time: an open one comes forward.</summary>
    private void OpenSetup(string what)
    {
        _balloonOpensSetup = false;
        if (_setup is { HasExited: false } open)
        {
            open.Refresh();
            bool front = new Couch.Platform.Windows.Desktop.WindowsForeground(tapAltForFocus: false).BringToFront(open.MainWindowHandle);
            _host.Log.Line($"{what}: setup is already open (pid {open.Id}){(front ? "; brought to the front" : "")}");
            return;
        }
        _setup?.Dispose();
        _setup = StartShell(what, [Couch.Core.Setup.SetupGate.ShellSwitch]);
    }

    /// <summary>The setup window this tray opened last.</summary>
    private Process? _setup;

    private Process? StartShell(string what, IReadOnlyList<string> args)
    {
        string? exe = WindowsFrontend.FindShellExe(_host.Settings.ShellExe);
        if (exe is null)
        {
            var e = CouchErrors.Describe(CouchErrorKind.FrontendMissing);
            _host.Log.Warn($"tray: {what}: Maru.exe was not found (ShellExe = '{_host.Settings.ShellExe}')");
            _icon.ShowBalloonTip(8000, e.Title, e.WhatToDo[0], ToolTipIcon.Warning);
            return null;
        }
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            foreach (var a in args) start.ArgumentList.Add(a);
            var p = Process.Start(start);
            _host.Log.Line($"tray: {what}: started {exe} {string.Join(' ', args)} (pid {p?.Id.ToString() ?? "?"})");
            return p;
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"tray: {what}: could not start {exe}: " + ex.Message);
            return null;
        }
    }

    /// <summary>Report a problem: a new report on the project page in the browser; the person writes and sends it.</summary>
    private void ReportProblem()
    {
        string version = (System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?").Split('+')[0];
        try
        {
            Process.Start(new ProcessStartInfo(ProblemReport.Url(version, Environment.OSVersion.Version)) { UseShellExecute = true })?.Dispose();
            _host.Log.Line("tray: opened the report page");
        }
        catch (Exception ex) { _host.Log.Warn("tray: could not open the report page: " + ex.Message); }
    }

    private void OpenLogs(string logDirectory)
    {
        try
        {
            Process.Start(new ProcessStartInfo(logDirectory) { UseShellExecute = true })?.Dispose();
            _host.Log.Line("tray: opened the logs folder " + logDirectory);
        }
        catch (Exception ex) { _host.Log.Warn($"tray: could not open the logs folder {logDirectory}: {ex.Message}"); }
    }

    private void OpenVideoPlayerFolder()
    {
        string folder = Couch.Core.Support.VideoPlayerGuide.Folder(Couch.Platform.Windows.WindowsAppPaths.LocalRoot());
        try
        {
            bool made = !Directory.Exists(folder);
            Directory.CreateDirectory(folder);
            _host.Log.Line($"tray: video player folder {(made ? "made and " : "")}opened: {folder}");
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { _host.Log.Warn($"tray: could not open the video player folder {folder}: {ex.Message}"); }
    }

    // ---- desk safety ----

    /// <summary>On the watcher's thread, before it starts: a session left behind is put back, or offered (RecoverDeskOnStart off).</summary>
    private void RecoverAtStart()
    {
        var (action, _) = _host.Recover("tray start");
        // Install and restart chosen on the TV: this is the new version; back to the TV, once.
        bool back = Couch.Core.Install.CouchAfterUpdate.Take(new Couch.Core.IO.PhysicalFileSystem(), _host.Files.Directory, DateTime.UtcNow, out string why);
        // A session just put back, or still to be put back, keeps the desk: the leave before the update did not finish.
        bool go = back && action == RecoveryAction.Nothing && !_host.State.Load().Couch;
        if (back || why != "no update asked to come back to the TV")
            _host.Log.Line($"tray start: {why}{(go ? "; back to the TV" : back ? "; staying at the desk, the last session had to be recovered" : "")}");
        if (go) BackToTv("update: back to the TV after the update");
        if (action == RecoveryAction.Restore)
            _ui.Post(_ => { Refresh(); _icon.ShowBalloonTip(10000, TrayText.RecoveredTitle, TrayText.RecoveredText, ToolTipIcon.Info); }, null);
        else if (action == RecoveryAction.Offer)
            _ui.Post(_ =>
            {
                _balloonOpensSetup = false;
                _balloonRecovers = true;
                _icon.ShowBalloonTip(15000, TrayText.RecoverOfferTitle, TrayText.RecoverOfferText, ToolTipIcon.Warning);
            }, null);
    }

    /// <summary>The offer's balloon was clicked: put the desk back now (logged), off the tray's thread.</summary>
    private void PutDeskBack()
    {
        _balloonRecovers = false;
        _host.Log.Line("tray: put the desk back (from the notification)");
        new Thread(() =>
        {
            _host.Recover("the tray's notification", restore: true);
            _ui.Post(_ => Refresh(), null);
        }) { IsBackground = true, Name = "tray recovery" }.Start();
    }

    /// <summary>The supervisor gave up: the tooltip and a notification say so; TV mode and Desk mode still work.</summary>
    private void WatcherStopped()
    {
        _watcherStopped = true;
        _host.Log.Line($"tray: tooltip now \"{TrayText.WatcherStoppedTooltip}\"; notification shown");
        Refresh();
        _icon.ShowBalloonTip(15000, TrayText.WatcherStoppedTitle, TrayText.WatcherStoppedText, ToolTipIcon.Warning);
    }

    /// <summary>Program's Application.ThreadException handler: the crash report is written; say so and carry on.</summary>
    public void ShowError()
    {
        try { _icon.ShowBalloonTip(8000, TrayText.TrayErrorTitle, TrayText.TrayErrorText, ToolTipIcon.Warning); }
        catch (Exception) { /* the notification is a courtesy */ }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        var s = _host.State.Load();
        if (!QuitRule.RestoreBeforeSessionEnds(s))
        {
            _host.Log.Line($"tray: Windows is ending the session ({e.Reason}); at the desk, nothing to put back");
            return;
        }
        _host.Log.Warn($"tray: Windows is ending the session ({e.Reason}) during couch mode; putting the desk back first");
        try { _host.Desk(); }
        catch (Exception ex) { _host.Log.Warn("tray: putting the desk back before the session ends failed: " + ex.Message); }
        var after = _host.State.Load();
        _host.Log.Line($"tray: the state now says {(after.Couch ? "couch" : after.Entering ? "entering" : "desk")}");
    }

    /// <summary>
    /// Quit (A-08): at the desk, now. On the TV (or halfway there) it asks "Leave couch mode and
    /// quit?" first; Yes runs Desk mode and quits once the state says desk; No changes nothing.
    /// </summary>
    private void Quit()
    {
        _host.Log.Line("tray: quit");
        if (QuitRule.OnQuit(_host.State.Load()) == QuitStep.AskFirst)
        {
            _host.Log.Line($"tray: quit during couch mode; asking \"{TrayText.QuitQuestionTitle}\"");
            var answer = MessageBox.Show(TrayText.QuitQuestionText, TrayText.QuitQuestionTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (answer != DialogResult.Yes)
            {
                _host.Log.Line("tray: quit: No; Maru keeps running");
                return;
            }
            _host.Log.Line("tray: quit: Yes; the desk comes back first, then Maru quits");
            // Only the thread that took the flag clears it: clearing another switch's flag let a
            // hotkey press start a third switch while that one still ran.
            bool took = Interlocked.Exchange(ref _switching, 1) == 0;
            if (!took) _host.Log.Line("tray: quit: a switch is still running; Desk mode waits for the session lock");
            new Thread(() =>
            {
                try { _host.Desk(); }
                catch (Exception ex) { _host.Log.Warn("tray: quit: putting the desk back failed: " + ex.Message); }
                finally { if (took) Interlocked.Exchange(ref _switching, 0); }
                _ui.Post(_ =>
                {
                    var after = _host.State.Load();
                    if (QuitRule.MayQuitAfterLeaving(after))
                    {
                        _host.Log.Line("tray: quit: the desk is back; quitting");
                        QuitNow();
                    }
                    else
                    {
                        _host.Log.Warn("tray: quit: the state still says couch mode; not quitting, so the TV is never left as the only screen");
                        Refresh();
                        _icon.ShowBalloonTip(10000, TrayText.QuitNotDoneTitle, TrayText.QuitNotDoneText, ToolTipIcon.Warning);
                    }
                }, null);
            }) { IsBackground = true, Name = "tray quit" }.Start();
            return;
        }
        QuitNow();
    }

    private readonly (EventWaitHandle Signal, RegisteredWaitHandle Wait)[] _links;

    /// <summary>Windows' entry for maru:// follows the setting; a dry run leaves it alone.</summary>
    private void RegisterLinks()
    {
        if (!_host.Live) return;
        try { Couch.Core.Links.LinkRegistrationRule.Apply(_host.Settings.OpenLinks, Environment.ProcessPath!, new Couch.Platform.Windows.Links.WindowsLinkRegistration(), line => _host.Log.Line(line)); }
        catch (Exception ex) { _host.Log.Warn("links: could not change Windows' entry: " + ex.Message); }
    }

    /// <summary>`maru-agent link` passed on a link that was opened.</summary>
    private void FollowLink(Couch.Core.Links.LinkAction action)
    {
        string what = "link: " + Couch.Core.Links.MaruLink.For(action);
        if (!_host.Settings.OpenLinks) { _host.Log.Line(what + ": ignored, OpenLinks is off"); return; }
        bool couch = InCouch() || _host.Session.EnterWaits;
        bool toCouch = action switch { Couch.Core.Links.LinkAction.Start => true, Couch.Core.Links.LinkAction.Desk => false, _ => !couch };
        if (toCouch == couch) { _host.Log.Line($"{what}: already {(couch ? "on the TV" : "at the desk")}"); return; }
        Switch(what, toCouch);
    }

    private readonly EventWaitHandle _quitForUpdate;
    private readonly RegisteredWaitHandle _quitForUpdateWait;

    /// <summary>
    /// `update apply` asked (TrayQuitForUpdateSignal). At the desk the tray quits now; the old
    /// scripts stay as they are, because Velopack starts the tray again straight after (also when
    /// applying fails). During couch mode, or halfway there, it stays: apply refuses then anyway.
    /// </summary>
    private void QuitForUpdate()
    {
        var s = _host.State.Load();
        if (QuitRule.OnQuit(s) == QuitStep.AskFirst)
        {
            _host.Log.Warn("tray: an update asked the tray to quit during couch mode; staying (the update waits for the desk)");
            return;
        }
        _host.Log.Line("tray: quitting for an update (maru-agent update apply); Velopack starts the tray again on the new version");
        // A loading screen waiting ready runs from the same files: it ends first.
        _host.Log.Line("tray: " + Curtain.CurtainProcess.StopStandby());
        QuitNow(forUpdate: true);
    }

    private void QuitNow(bool forUpdate = false)
    {
        SystemEvents.SessionEnding -= OnSessionEnding;
        Current = null;
        _quitForUpdateWait.Unregister(null);
        _quitForUpdate.Dispose();
        foreach (var (signal, wait) in _links) { wait.Unregister(null); signal.Dispose(); }
        _stop.Cancel();
        _state.Stop();
        _settings?.Dispose();
        _hotkey.Release();
        _hotkeyWindow.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        ExitThread();
    }

    /// <summary>Start with Windows for this program (setup and Settings switch it for the installed one).</summary>
    public static Couch.Core.Install.Autostart Autostart(Serilog.ILogger log) =>
        new(new Couch.Platform.Windows.Install.WindowsStartupEntries(), Environment.ProcessPath!, File.Exists, log);
}
