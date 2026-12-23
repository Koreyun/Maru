using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Couch.Core.Input;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Session;
using Couch.Core.Settings;
using Couch.Platform.Windows;
using Couch.Platform.Windows.Input;
using Couch.Platform.Windows.Ipc;
using Couch.Shell.Host.Pages;
using Couch.Shell.Input;
using Serilog;

namespace Couch.Shell.Host;

/// <summary>
/// Puts the shell together: the window and its page frame, controller and keyboard input
/// through one InputRouter, and the pipe to the agent. App.axaml.cs calls Start once.
/// </summary>
public sealed class ShellHost : IShellNavigator
{
    /// <summary>How often the controller is read while the shell is in front (about 60 times a second).</summary>
    public static readonly TimeSpan GamepadPollInterval = TimeSpan.FromMilliseconds(16);

    private readonly ILogger _log;
    private readonly IpcClient? _ipc;
    private readonly IGamepad? _gamepad;
    private readonly GamepadNavigator _pad = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly InputRouter _router;
    private readonly ConditionalWeakTable<Avalonia.Controls.Control, string> _routeOf = new();
    private DispatcherTimer? _poll;
    private PadReader? _reader;
    private int _pollAsked;
    private readonly Capture.ScriptedGamepad? _profilePad;
    private bool? _padConnected;
    private readonly GamingInputPads? _gaming;
    private readonly PadMonitor? _padMonitor;
    private System.Threading.Timer? _padTimer;
    private int _padRefreshing;
    private bool _inCouch;

    /// <summary>How often the pads' status (connection, battery) is read again, off the interface thread.</summary>
    public static readonly TimeSpan PadStatusInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The pads' status while neither the shell nor the quick menu is in front (a game has the TV,
    /// the desk, the shell hidden): nothing shows it then, so Windows.Gaming.Input's list and XInput's
    /// four slots are read every 10 s instead of every second; coming to the front reads at once.
    /// </summary>
    public static readonly TimeSpan PadStatusAwayInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// "--desk-test": a developer's run at the desk beside a live install. The window is an
    /// ordinary window on the main display instead of full screen, and the shell does not
    /// connect to the agent (so it can never tell the live agent to hide, leave couch mode or
    /// touch the TV). Logged at start. Use with MARU_DATA_ROOT pointing at a copy of the data.
    /// </summary>
    public const string DeskTestArg = "--desk-test";

    /// <summary>
    /// "--desk-test-fullscreen" (with --desk-test): the desk test's shell full screen on the main
    /// desk display, borderless and covering it exactly as on the TV (still no agent link). The
    /// player behaves differently over full-screen video, so this is how it is
    /// checked at the desk; DeskTestFullScreen scripts it.
    /// </summary>
    public const string DeskTestFullScreenArg = "--desk-test-fullscreen";

    private ShellHost(ILogger log, Capture.ScriptedGamepad? profilePad = null, bool deskTest = false, bool windowed = false)
    {
        _log = log;
        _profilePad = profilePad;
        // The films read ahead on a worker, read only, while the rest starts (HomeFilmsPreload):
        // Home's first build then has its film rows, and the library opening after the first
        // frame no longer builds Home again (that was a ~100 ms stall just after the first frame).
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            try { global::Couch.Shell.Pages.Home.HomeFilmsPreload.Start(global::Couch.Media.Data.MediaDatabase.DefaultPath(Couch.Platform.Windows.WindowsAppPaths.Create()), log); }
            catch (Exception ex) { log.Line($"home: films not read ahead ({ex.GetType().Name}); Home takes them when the library opens"); }
        }
        Frame = new NavigationFrame();
        Window = new ShellWindow(Frame, windowed: windowed);
        Window.AppCommandKept += c => _log.Line($"shell: {AppCommands.Name(c)} kept from Windows (it would open Windows Search or the browser over Maru)");
        _router = new InputRouter(Frame);
        Controller = new ShellController(this);
        // The Power menu and the sleep timer (the quick menu); TV control is read when it opens.
        Power = new ShellPower(Frame, SendToAgent, () => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(this).Store.Load().TvControl, log);
        // The sleep timer never sleeps or shuts down under a game (a web app does not count).
        Power.GameRunning = () => global::Couch.Shell.Pages.Home.HomeRoutes.For(this).Play is { Current: { } running } && !global::Couch.Core.WebApps.WebAppIds.IsWebApp(running.Id);
        // The TV's own volume from the quick menu and LB/RB in the player; the agent presses the keys.
        TvVolume = new ShellTvVolume(() => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(this).Store.Load(),
            () => AgentConnected && Watchdog.InCouch, () => ShellSound.Output(log), SendToAgent, text => Frame.ShowToast(text), log);
        // A Kids profile has no Shut down.
        Power.HideShutDown = () => global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this).Scope.ShutDownHidden;
        _router.GuideRequested += () => _log.Line("shell: Guide pressed (nothing yet)");
        _router.SearchRequested += Controller.OpenSearch;
        _router.Options = Controller.OpenOptions;
        _router.Tab = Controller.SwitchTab;
        _router.BackOnFirstPage = Controller.AskBackToDesk;
        _router.BackToStart = () => !Frame.HasOverlay && Frame.CurrentPage is { } first && FocusController.BackToStart(first);
        Frame.EdgeBumped += _ => Design.ControllerFeel.Edge();
        Frame.Changed += RefreshHints;
        Frame.Changed += () => ReportPlayer();
        Frame.AddHandler(InputElement.GotFocusEvent, (_, _) => Dispatcher.UIThread.Post(RefreshHints, DispatcherPriority.Background), RoutingStrategies.Bubble, true);

        if (profilePad is not null)
        {
            // The navigation profile: a scripted controller, no agent link (nothing is sent, and
            // an installed agent running live never sees this shell).
            _gamepad = profilePad;
        }
        else if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            // XInput stays the input for Xbox pads; Windows.Gaming.Input adds PlayStation and
            // Switch pads (moving around: setting PadNavigationBeyondXbox) and every pad's status.
            // The Xbox button only while a page records buttons: at other times it is the agent's.
            var pads = new XInputGamepad(readGuide: () => PadCapture.Active);
            _gaming = new GamingInputPads();
            var combined = new CombinedGamepad(pads, _gaming);
            _gamepad = combined;
            Design.ControllerFeel.Pads = pads;
            _padMonitor = new PadMonitor(new XInputPads(), _gaming, combined, log);
            _padMonitor.Changed += pads => Dispatcher.UIThread.Post(() => ShellPads.Set(pads));
            _padMonitor.LowBattery += _ => Dispatcher.UIThread.Post(() => Frame.ShowToast(LowBatteryWarner.Message));
        }
        // No link for the navigation profile either (Capture/NavProfile says so): a profile or soak run as test
        // instance "perf" joined the measured test tray's pipe and took the link from its shell every 2 s.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && !deskTest && profilePad is null)
        {
            _ipc = new IpcClient(new NamedPipeConnector(CouchPipe.NameForCurrentUser()), "maru-shell", log);
            _ipc.MessageReceived += m => Dispatcher.UIThread.Post(() => OnAgentMessage(m));
            _ipc.ConnectionChanged += up =>
            {
                Watchdog.LinkChanged(up, DateTime.UtcNow);
                Dispatcher.UIThread.Post(() =>
                {
                    // Mouse mode lives in the agent and ends with the link (the agent turns it off when
                    // the shell goes, and dies with it): a "mouse mode on" left from before held the
                    // screensaver off for good and showed the quick menu row as On.
                    if (up) _linkNew = true;
                    if (!up && MouseModeOn is not null) { MouseModeOn = null; _log.Line("shell: the link to the agent went; mouse mode is no longer known"); }
                    if (!up) FpsCounterOn = null;
                    AgentConnectionChanged?.Invoke(up);
                });
            };
        }

        ShellStartup.Mark("pads and link ready");
        Window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.KeyUpEvent, (_, e) => KeyHold.Shared.Up(e.Key), RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        QuickMenu = new global::Couch.Shell.QuickMenu.QuickMenuHost(this);
        QuickMenu.Activated += () => { _pad.Reset(); PadStatusPace(); };
        QuickMenu.Closed += PadStatusPace;
        // One menu, on both of the small buttons.
        _router.ViewRequested += () => QuickMenu.Toggle("View tapped");
        _router.MenuRequested += () => QuickMenu.Toggle("Menu tapped");
        // The screensaver: over everything in the frame, asked first on every press.
        _artOnDesk = deskTest && Environment.GetCommandLineArgs().Contains(ScreensaverDeskTestArg);
        var artView = new Design.Controls.ArtModeView();
        Frame.AddTopLayer(artView);
        ArtMode = new ArtModeHost(artView, ArtWhere,
            () => ArtSlides.From(global::Couch.Shell.Pages.Home.HomeRoutes.For(this), global::Couch.Shell.Pages.Media.MediaShell.Current, DateOnly.FromDateTime(DateTime.Now)),
            ArtModeHost.TvOffThrough(Power),
            () => Couch.Core.Idle.ArtModeOptions.From(global::Couch.Shell.Pages.Settings.SettingsRoutes.For(this).Store.Load()), log);
        if (_artOnDesk) log.Line("art mode: desk test (--screensaver-desk-test): this desk window counts as couch mode for the screensaver");
        Window.Activated += (_, _) => { _pad.Reset(); Frame.EnsureFocus(); ShowWhatWaited(); ArtMode.Activity(); PadStatusPace(); };
        // Another window took the front (a game, the desk): art mode ends without a press.
        Window.Deactivated += (_, _) => { if (ArtMode.State.Showing) ArtMode.Check(); PadStatusPace(); };
        // The pads' status after Home's first frame: its first read starts Windows.Gaming.Input (a
        // WinRT activation and the pad list) on a worker, under the lock the 16 ms poll also takes
        // for PlayStation and Switch pads; none of it is needed for the first frame.
        Window.Opened += (_, _) =>
        {
            StartPolling();
            ShellStartup.AfterFirstFrame(StartPadStatus);
            // Your captures for the screensaver, read on a worker after the first frame (ArtSlides).
            ShellStartup.AfterFirstFrame(() => ArtSlides.WarmCaptures(global::Couch.Shell.Pages.Home.HomeRoutes.For(this)));
            // The quick menu's window and rows made once while nothing happens, so its first open
            // is as quick as the next ones.
            ShellStartup.AfterFirstFrame(QuickMenu.WarmUpWhenIdle);
        };
        Window.Closed += (_, _) => Stop();

        // One-time hints on a tab's first visit. Not for scripted runs: they time and film the plain screens.
        if (profilePad is null)
            FirstVisitTips.Attach(this, ShellViews.Shared, () => !QuickMenu.IsActive && !ArtMode.State.Showing && MouseModeOn != true);

        ShellStartup.Mark("quick menu and art mode ready");
        PageRegistrations.AddAll(Routes);
        Navigate(ShellRoutes.Home);
        ShellStartup.Mark("home built");
        global::Couch.Shell.Pages.Settings.SettingsRoutes.OfferFirstRun(this); // a new install opens setup over home
    }

    /// <summary>Every page by name (see PageRegistrations).</summary>
    public ShellRoutes Routes { get; } = new();

    /// <summary>Opens a page by route on top of the current one; a route with no page yet shows a placeholder.</summary>
    public void Navigate(string route, object? argument = null)
    {
        if (Blocked(route)) return;
        Frame.Push(Build(route, argument));
    }

    // ---- profiles ----

    /// <summary>A Kids profile is in use: Settings is out of reach from every way in (menu, tabs, a notice's button).</summary>
    public bool SettingsHidden => global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this).Scope.SettingsHidden;

    /// <summary>No way leads to this page: not in the profile in use (Kids: no Settings, no Music), or the Music tab is off.</summary>
    public bool IsHidden(string route) => route switch
    {
        ShellRoutes.Settings => SettingsHidden,
        ShellRoutes.Music or ShellRoutes.MusicSearch => !ShellRoutes.MusicTab || global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this).Scope.MusicHidden,
        _ => false,
    };

    /// <summary>Power's "Switch profile": the profile in use and "Who's watching?"; null with only Everyone.</summary>
    public (string Current, Action Open)? Profiles
    {
        get
        {
            var p = global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this);
            return p.AskWho ? (p.Current.Name, () => OpenWhoIsWatching("Switch profile")) : null;
        }
    }

    /// <summary>"Who's watching?" over the page in front (nothing with only Everyone).</summary>
    public bool OpenWhoIsWatching(string why) =>
        global::Couch.Shell.Pages.Profiles.ProfileFlow.Open(Frame, global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this), why, _log);

    private bool Blocked(string route)
    {
        if (!IsHidden(route)) return false;
        if (route != ShellRoutes.Settings && !ShellRoutes.MusicTab)
        {
            _log.Line($"shell: {ShellRoutes.DisplayName(route)} asked for with the Music tab off; not opened");
            Frame.ShowToast("The Music tab is off. Turn it on in " + SettingsCatalog.WayTo(nameof(CouchSettings.MusicTab)));
            return true;
        }
        _log.Line($"shell: {ShellRoutes.DisplayName(route)} asked for while a Kids profile is in use; not opened");
        Frame.ShowToast(route == ShellRoutes.Settings ? "Settings are not part of a Kids profile" : "Music is not part of a Kids profile");
        return true;
    }

    /// <summary>The other tabs' pages, made while nothing happens so LB and RB only uncover them; null while the setting is off.</summary>
    public ReadyTabs? ReadyTabs { get; private set; }

    private void GetTabsReady()
    {
        ReadyTabs = new ReadyTabs(Frame, [.. ShellRoutes.Tabs.Where(t => t != ShellRoutes.Home)],
            // Never opens the media library itself: Watch waits until Home has.
            route => IsHidden(route) || (route == ShellRoutes.Media && global::Couch.Shell.Pages.Media.MediaShell.Current is null) ? null : Create(route, null),
            StampOf, Still, PicturesLoading, Away, _log);
        // The mouse and typing go to the page without a press of ours.
        Window.AddHandler(InputElement.PointerPressedEvent, (_, _) => ReadyTabs.Pressed(Frame.CurrentPage, null), RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => ReadyTabs.Pressed(Frame.CurrentPage, null), RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.TextInputEvent, (_, _) => ReadyTabs.Pressed(Frame.CurrentPage, null), RoutingStrategies.Tunnel);
        if (Frame.CurrentPage is { } now && RouteOf(now) is { } here) ReadyTabs.Showing(here, now);
        ReadyTabs.Start();
    }

    /// <summary>The page of the cover the cursor rests on, made before A is pressed; null while the setting is off.</summary>
    public ReadyPage? ReadyPage { get; private set; }

    private void GetPageReady()
    {
        ReadyPage = new ReadyPage(Frame,
            opens => opens switch
            {
                OpenGame g => Create(ShellRoutes.GameDetails, g.GameId),
                global::Couch.Shell.Pages.Media.MediaTarget t when global::Couch.Shell.Pages.Media.MediaShell.Current is { } media => global::Couch.Shell.Pages.Media.MediaNavigation.PageFor(media, t),
                _ => null,
            },
            opens => StampOf(opens is OpenGame ? ShellRoutes.Games : ShellRoutes.Media), Still, PicturesLoading, Away, _log);
        Window.AddHandler(InputElement.PointerPressedEvent, (_, _) => ReadyPage.Pressed(), RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => ReadyPage.Pressed(), RoutingStrategies.Tunnel);
        Window.AddHandler(InputElement.TextInputEvent, (_, _) => ReadyPage.Pressed(), RoutingStrategies.Tunnel);
        ReadyPage.Start();
    }

    // ---- when pages may be made ahead (ReadyTabs, ReadyPage) ----

    private bool Still() => Window.IsActive && !Frame.HasOverlay && !QuickMenu.IsActive && !ArtMode.State.Showing
        && Frame.CurrentPage is not global::Couch.Shell.Pages.Media.PlayerPage;

    private bool PicturesLoading() => PictureSteps.Waiting > 0 || global::Couch.Shell.Pages.Home.HomeRoutes.For(this).Images.Loading > 0
        || global::Couch.Shell.Pages.Media.MediaShell.Current?.Artwork.Pending > 0;

    private bool Away() => !Window.IsVisible || global::Couch.Shell.Pages.Home.HomeRoutes.For(this).Play?.IsPlaying == true;

    private readonly Couch.Core.IO.IAppPaths? _stampPaths = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? WindowsAppPaths.Create() : null;

    /// <summary>What a page of this space is made from: the profile, settings.json, the day, and what it lists.</summary>
    private object? StampOf(string route)
    {
        var games = global::Couch.Shell.Pages.Home.HomeRoutes.For(this);
        var media = global::Couch.Shell.Pages.Media.MediaShell.Current;
        object? lists = route switch
        {
            ShellRoutes.Games => (games.Library.Version, games.Steam?.Version),
            ShellRoutes.Media => (media, media?.Changes.Version, media?.Scan.Status),
            ShellRoutes.Search => (games.Library.Version, media, media?.Changes.Version, string.Join('\n', games.Views.RecentSearches())),
            _ => null,
        };
        return (global::Couch.Shell.Pages.Profiles.ProfilesShell.For(this).Scope, Design.ShellAccessibility.Current,
            _stampPaths is null ? default : System.IO.File.GetLastWriteTimeUtc(_stampPaths.SettingsFile), DateTime.Today, lists);
    }

    /// <summary>Puts a page in place of the one on top (switching top tabs with LB and RB).</summary>
    public void Replace(string route, object? argument = null)
    {
        if (Blocked(route)) return;
        Frame.Replace(Build(route, argument));
    }

    private Avalonia.Controls.Control Build(string route, object? argument)
    {
        var page = (argument is null ? ReadyTabs?.Take(route) : route == ShellRoutes.GameDetails && argument is string game ? ReadyPage?.Take(new OpenGame(game)) : null)
            ?? Create(route, argument);
        ReadyTabs?.Showing(route, page);
        return page;
    }

    private Avalonia.Controls.Control Create(string route, object? argument)
    {
        Avalonia.Controls.Control page;
        if (Routes.TryGet(route, out var factory)) page = factory(this, argument);
        else
        {
            _log.Line($"shell: no page registered for '{route}'; showing a placeholder");
            page = new PlaceholderPage(route, () => Frame.GoBack());
        }
        _routeOf.AddOrUpdate(page, route);
        return page;
    }

    /// <summary>The route a page was opened by (null for pages pushed directly, like a film's details).</summary>
    public string? RouteOf(Avalonia.Controls.Control? page) => page is not null && _routeOf.TryGetValue(page, out var r) ? r : null;

    /// <summary>The controller's shell-wide actions: options, tabs, search, Back to the desk.</summary>
    public ShellController Controller { get; }

    /// <summary>The Power menu and the sleep timer.</summary>
    public ShellPower Power { get; }

    /// <summary>The TV's own volume.</summary>
    public ShellTvVolume TvVolume { get; }

    /// <summary>The screensaver.</summary>
    public ArtModeHost ArtMode { get; }

    /// <summary>
    /// "--screensaver-desk-test" (with --desk-test): the desk window counts as couch mode for the
    /// screensaver only, so it can be seen at the desk (set ScreensaverMinutes to 1 in the copy's settings).
    /// </summary>
    public const string ScreensaverDeskTestArg = "--screensaver-desk-test";

    private readonly bool _artOnDesk;
    private TimeSpan _swallowTextUntil;

    /// <summary>Where the shell is, for the screensaver's rules and Plex's reads: couch mode, in front, a film on screen, a game running, the quick menu.</summary>
    internal Couch.Core.Idle.ArtModeWhere ArtWhere() => new(
        InCouch: _inCouch || _artOnDesk,
        ShellInFront: Window.IsVisible && Window.IsActive,
        VideoOnScreen: Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage,
        GameRunning: global::Couch.Shell.Pages.Home.HomeRoutes.For(this).Play?.IsPlaying == true,
        // Mouse mode on: the pad is a mouse for something that needs one; held off like the quick menu.
        QuickMenuOpen: QuickMenu.IsActive || MouseModeOn == true);

    private static Couch.Core.Audio.Surround.SurroundTvFollow? _surroundFollow;

    private static void StartSurroundFollow(ShellHost host, ILogger log)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var store = global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store;
        var pairing = new global::Couch.Tv.WebOs.WebOsPairingStore(new Couch.Core.IO.PhysicalFileSystem(),
            System.IO.Path.Combine(WindowsAppPaths.Create().DataDirectory, "lg-tv.json"));
        _surroundFollow = new Couch.Core.Audio.Surround.SurroundTvFollow(
            // Only the LG in use: a leftover lg-tv.json with another TV, or TV control off, follows nothing.
            () => store.Load() is { TvControl: true } s && string.Equals(s.TvBrand, global::Couch.Tv.TvDrivers.WebOs, StringComparison.OrdinalIgnoreCase)
                ? global::Couch.Tv.WebOs.WebOsVolumeWatch.Open(pairing, new global::Couch.Tv.WebOs.WebOsNetwork(), log) : null,
            store.Load,
            at => new global::Couch.Shell.Pages.Settings.SettingsViewModel(store).SetNumber(nameof(Couch.Core.Settings.CouchSettings.SurroundTvVolumeAt), at),
            log).Attach();
    }

    public static ShellHost? Current { get; private set; }

    public ShellWindow Window { get; }
    public NavigationFrame Frame { get; }
    public ILogger Log => _log;

    public bool AgentConnected => _ipc?.IsConnected ?? false;

    /// <summary>The agent is connected and runs with --live (otherwise the quick menu's volume and quit are dry runs).</summary>
    public bool AgentLive => AgentConnected && _ipc?.LastStatus?.Live == true;

    /// <summary>The quick menu over games and the shell (QuickMenu/QuickMenuHost); the agent opens it.</summary>
    public global::Couch.Shell.QuickMenu.QuickMenuHost QuickMenu { get; }

    /// <summary>Mouse mode, as the agent last said (MouseModeChanged); null before it has said anything (it starts off).</summary>
    public bool? MouseModeOn { get; private set; }

    /// <summary>The FPS counter, as the agent last said (FpsCounterChanged); null before it has said anything.</summary>
    public bool? FpsCounterOn { get; private set; }

    /// <summary>Raised on the UI thread when the link to the agent comes up (true) or goes down.</summary>
    public event Action<bool>? AgentConnectionChanged;

    public static ShellHost Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Couch's data folder is copied over to Maru's once, before the log opens there (DataFolderMigration).
        System.Collections.Generic.IReadOnlyList<string> migration = [];
        ILogger log = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            ? CouchLog.Create(WindowsAppPaths.CreateAndMigrate(out migration).LogDirectory, "maru-shell")
            : Serilog.Core.Logger.None;
        log.Line($"maru-shell started: args=[{string.Join(' ', desktop.Args ?? [])}]");
        ShellStartup.LogTo(log);
        ShellStartup.Mark("log open");
        foreach (var line in migration) log.Line(line);
        if (Couch.Core.TestInstance.Describe() is { Length: > 0 } instanceLine) log.Line(instanceLine);
        // A named setting (ShellGpuPictureMemoryMb; 0 = Avalonia's default): logged so a report says which.
        log.Line($"render: picture memory on the graphics card {(Program.Skia.MaxGpuResourceSizeBytes ?? 0) / 1048576} MB (setting ShellGpuPictureMemoryMb = {Program.PictureMemorySetting()}; Avalonia's default {Couch.Core.Design.RenderBudget.AvaloniaDefaultBytes / 1048576} MB)");
        // A named setting too (ShellWarmGpuAtStart): the driver's first device, made on a worker at the start.
        log.Line(!Program.GpuWarmUpOn
            ? "render: graphics card woken by the renderer (setting ShellWarmGpuAtStart = False)"
            : Program.GpuWarmUpResult is { } warm
                ? $"render: graphics card woken early on a worker in {warm.Took.TotalMilliseconds:0} ms, {(warm.Made ? "a device made and let go" : "no device made (the renderer finds its own)")} (setting ShellWarmGpuAtStart = True)"
                : "render: graphics card waking early on a worker (setting ShellWarmGpuAtStart = True)");
        var args = desktop.Args ?? [];
        string? profile = Capture.NavProfile.FileFrom(args);
        // Real sound unless --silent (screenshots and the capture modes never get here); the profile is silent.
        if (profile is null && !args.Contains("--silent")) Design.ShellSound.Install(log);
        var pad = profile is null ? null : new Capture.ScriptedGamepad();
        bool deskTest = args.Contains(DeskTestArg);
        bool deskFullScreen = deskTest && args.Contains(DeskTestFullScreenArg);
        if (deskTest) log.Line(deskFullScreen
            ? "maru-shell: desk test: full screen on the main display (--desk-test-fullscreen), not connected to the agent"
            : "maru-shell: desk test: a window on the main display, not connected to the agent");
        // Setup on the desk (the tray's Set up Maru…): the same window, no agent link (SettingsRoutes.IsSetupWindow).
        if (global::Couch.Shell.Pages.Settings.SettingsRoutes.IsSetupWindow(args)) deskTest = true;
        var host = new ShellHost(log, pad, deskTest, windowed: deskTest && !deskFullScreen);
        ShellStartup.Watch(host, args);
        if (profile is not null) host.StartProfile(profile, pad!, args);

        Current = host;
        host._desktop = desktop;
        ShellCrashHandler.Log = log;
        if (Couch.Core.Support.CrashTest.Describe() is { Length: > 0 } crashTest) log.Line(crashTest);
        var startSettings = global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load();
        // Surround follows the TV remote's volume while it plays (SurroundFollowTv, off by default): an LG over the network.
        if (profile is null && !args.Contains("--silent"))
        {
            StartSurroundFollow(host, log);
            MusicSpreadHost.Start(host, () =>
            {
                var at = host.ArtWhere();
                return new(host._inCouch, at.ShellInFront || host.QuickMenu.IsActive, at.VideoOnScreen || at.GameRunning);
            }, () =>
            {
                // The YouTube tile is the one app opened as a TV, and has the front (its quick menu counts).
                var at = host.ArtWhere();
                bool tv = OperatingSystem.IsWindows() && global::Couch.Library.Windows.WindowsWebAppHost.Showing is not null;
                return new(host._inCouch, tv && (!at.ShellInFront || host.QuickMenu.IsActive), at.VideoOnScreen);
            });
        }
        // Apps and tools in the library (ShowAppsInLibrary): read once, as the setting says.
        Couch.Library.Games.GameKind.ShowApps = startSettings.ShowAppsInLibrary;
        // Row pages lay out what fits on screen first (ShellStageRowTiles): a named setting, logged.
        StagedTiles.Enabled = startSettings.ShellStageRowTiles;
        PictureSteps.UseFrames(host.Window);
        log.Line($"shell: rows open in steps (the tiles past the screen's edge a frame later, new pictures a few a frame): {(StagedTiles.Enabled ? "on" : "off")} (setting ShellStageRowTiles)");
        if (host._gaming is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) host._gaming.BluetoothBattery = startSettings.PadBluetoothBattery;
        log.Line($"pads: a Bluetooth Xbox pad's battery is {(startSettings.PadBluetoothBattery ? "Windows' Bluetooth figure" : "Windows.Gaming.Input's")} (setting PadBluetoothBattery)");
        // The watchdog (A-09): a named setting, logged.
        log.Line($"shell: the other tabs' pages are made ready while nothing happens: {(startSettings.ShellWarmTabs ? "on" : "off")} (setting ShellWarmTabs)");
        if (startSettings.ShellWarmTabs) ShellStartup.AfterFirstFrame(host.GetTabsReady);
        log.Line($"shell: the page of the cover the cursor rests on is made ready: {(startSettings.ShellWarmPage ? "on" : "off")} (setting ShellWarmPage)");
        if (startSettings.ShellWarmPage) ShellStartup.AfterFirstFrame(host.GetPageReady);
        host.Watchdog = new AgentWatchdog(TimeSpan.FromSeconds(startSettings.AgentLostNoticeSeconds));
        log.Line(startSettings.AgentLostNoticeSeconds > 0
            ? $"watchdog: if the agent stops answering during couch mode, Back to the desk is offered after {startSettings.AgentLostNoticeSeconds} s (setting AgentLostNoticeSeconds)"
            : "watchdog: off (setting AgentLostNoticeSeconds = 0)");
        // Theme, accent, sound levels and tilt from settings.json; the settings screen re-applies them live.
        Design.ShellAppearance.Apply(startSettings, log);
        // settings.json changed elsewhere (by hand, or the agent's live settings): pick up the look again when the shell comes to the front.
        host.Window.Activated += (_, _) => Design.ShellAppearance.Apply(global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load(), log);
        if (args.Contains(Couch.Core.Session.ShellInstance.WaitForScreensArg)) WaitForScreens(log);
        desktop.MainWindow = host.Window;
        EndsWithTheMainWindow(desktop);
        desktop.Exit += (_, e) =>
        {
            host.Stop();
            MusicSpreadHost.Stop();
            Design.ShellSound.Shutdown();
            log.Line($"maru-shell finished (exit code {e.ApplicationExitCode})");
            ShellCrashHandler.Log = Serilog.Core.Logger.None;
            (log as IDisposable)?.Dispose();
        };
        // Ambient previews behind the shelf; the navigation profile's are made-up frames (nothing decoded or downloaded).
        ShelfPreviews.Install(host, () => global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load(), log, synthetic: profile is not null);
        // The frosted backdrops kept on disk stay within BlurCacheMb: trimmed once a start, after the first frame, on a worker.
        ShellStartup.AfterFirstFrame(() => System.Threading.Tasks.Task.Run(() =>
            Design.Glass.BlurCache.Shared.TrimDisk((long)Math.Max(20, global::Couch.Shell.Pages.Settings.SettingsRoutes.For(host).Store.Load().BlurCacheMb) * 1024 * 1024, log)));
        host._ipc?.Start();
        if (host._ipc is not null)
        {
            host._watchdogTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => host.WatchdogTick());
            host._watchdogTimer.Start();
        }
        // One full-screen shell at a time (A-10): a second start brings this one forward.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) Program.Instance?.Listen(() => Dispatcher.UIThread.Post(() =>
        {
            log.Line("shell: a second start asked this shell to come forward");
            host.Window.ShowFromAgent();
        }));
        ShellCrashHandler.StartCrashTest(host);
        // December: "Your year" is offered once, after Home is drawn.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            string data = WindowsAppPaths.Create().DataDirectory;
            ShellStartup.AfterFirstFrame(() => global::Couch.Shell.Pages.Stats.StatsRoutes.OfferRecap(host, data));
        }
        return host;
    }

    /// <summary>Raised after every press is handled, with the Stopwatch timestamp it started at (the navigation profile times moves).</summary>
    public event Action<NavAction, long>? ActionDispatched;

    /// <summary>
    /// Started held by couch mode (ShellStartsDuringSwitch): everything is ready, but the window
    /// opens only once the agent has switched the screens to the TV, so it opens there at its
    /// size. Never longer than ShellInstance.HeldWindowLimit; logged either way.
    /// </summary>
    private static void WaitForScreens(ILogger log)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!OperatingSystem.IsWindows() || !System.Threading.EventWaitHandle.TryOpenExisting(Couch.Core.Session.ShellInstance.ScreensReadyName(), out var ready))
            {
                log.Line("startup: started held, but the agent's signal is not there; opening now");
                return;
            }
            using (ready)
            {
                bool set = ready.WaitOne(Couch.Core.Session.ShellInstance.HeldWindowLimit);
                log.Line(set
                    ? $"startup: the screens are switched; the window opens (held {watch.ElapsedMilliseconds} ms, ShellStartsDuringSwitch)"
                    : $"startup: the screens did not say they were switched within {Couch.Core.Session.ShellInstance.HeldWindowLimit.TotalSeconds:0} s; opening anyway");
            }
        }
        catch (Exception ex) { log.Line($"startup: waiting for the screens failed ({ex.GetType().Name}); opening now"); }
    }

    private void StartProfile(string file, Capture.ScriptedGamepad pad, string[] args)
    {
        bool fourK = args.Contains(Capture.NavProfile.FourK);
        int only = Array.IndexOf(args, Capture.NavProfile.Only);
        var names = only >= 0 && only + 1 < args.Length ? args[only + 1].Split(',', StringSplitOptions.RemoveEmptyEntries) : null;
        bool background = args.Contains(Capture.NavProfile.Background);
        double soak = Capture.NavProfile.SoakMinutes(args);
        bool offScreen = args.Contains(Capture.NavProfile.OffScreen);
        var profiler = new Capture.NavProfiler(this, pad, file, fourK, names, background, soak);
        _log.Line($"profile: navigation profile to {file}{(fourK ? " at 3840 x 2160" : "")}{(background ? ", with background work" : "")}{(soak > 0 ? $", a soak of {soak:0} min" : "")}{(offScreen ? ", off-screen" : "")}");
        if (offScreen)
        {
            // Never shown on a screen: not full screen, far outside every display, never activated.
            Window.WindowState = Avalonia.Controls.WindowState.Normal;
            Capture.OffScreen.Place(Window);
        }
        Window.Opened += async (_, _) =>
        {
            if (offScreen) await Capture.NavProfiler.MakeOffScreen(Window, _log);
            else if (fourK) await Capture.NavProfiler.MakeFourK(Window, _log);
            await profiler.Run();
        };
        // Never left running: a profile that has not finished in ten minutes (a soak: ten more than its own) ends the program.
        DispatcherTimer.RunOnce(() => { _log.Warn("profile: timed out"); Window.Close(); }, TimeSpan.FromMinutes(10 + soak));
    }

    private bool? _playerSent;
    private bool _linkNew;
    private readonly GameAnnouncement _gameTold = new();

    /// <summary>
    /// A new link while a game started from Maru runs: the agent is told again (GameStarted is idempotent there).
    /// Only a game or web app already told and not yet ended (GameAnnouncement says why).
    /// </summary>
    private void ReportGameAfterNewLink()
    {
        if (global::Couch.Shell.Pages.Home.HomeRoutes.For(this).Play?.Current is not { } game) return;
        if (_gameTold.ToRetell(game.Id) is null)
        {
            _log.Line($"shell: a new link to the agent while {game.Name} is up, but it was not told as running (not yet started, or ended); not told again");
            return;
        }
        _log.Line($"shell: a new link to the agent while {game.Name} runs; telling it the game again");
        _ = SendToAgent(new GameStarted(game.Id, Again: true));
    }

    /// <summary>
    /// Tells the agent when the video player opens or closes (PlayerChanged): its desk-return rule
    /// (keyboard or mouse with the controller off) must not end couch mode in the middle of a film.
    /// </summary>
    private void ReportPlayer(bool force = false)
    {
        bool open = Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage;
        if (_ipc?.IsConnected != true) { _playerSent = null; return; }
        if (_playerSent == open && !(force && open)) return;
        _playerSent = open;
        _ = SendToAgent(new PlayerChanged(open));
    }

    /// <summary>Sends to the agent; false (and logged) when it is not connected.</summary>
    public async Task<bool> SendToAgent(IpcMessage message)
    {
        // Before the send: a GameStarted that found no link is still the game a new link is told about.
        _gameTold.Sent(message);
        MusicSpreadHost.Told(message);
        bool sent = _ipc is not null && await _ipc.SendAsync(message);
        if (!sent) _log.Line($"ipc: not connected to the agent; {message.GetType().Name} not sent");
        return sent;
    }

    /// <summary>Every message from the agent, on the UI thread, after the host has handled its own (the Play controller waits for GameCovered).</summary>
    public event Action<IpcMessage>? AgentMessage;

    private void OnAgentMessage(IpcMessage m)
    {
        HandleAgentMessage(m);
        AgentMessage?.Invoke(m);
    }

    private void HandleAgentMessage(IpcMessage m)
    {
        switch (m)
        {
            case ShowYourself:
                Window.ShowFromAgent();
                // Couch mode may just have started: ask where things stand, for the watchdog.
                _ = SendToAgent(new StatusRequest());
                break;
            case Status st:
                Watchdog.CouchKnown(st.InCouch);
                // A new couch session: each pad may be warned about its battery once again.
                if (st.InCouch && !_inCouch) _padMonitor?.Warner.Reset();
                bool couchChanged = st.InCouch != _inCouch;
                _inCouch = st.InCouch;
                // Couch mode started (the screensaver's idle time counts from now) or ended (it goes).
                if (couchChanged) { ArtMode.Activity(); ArtMode.Check(); }
                // Couch mode started: "Who's watching?" first, when there is more than one profile.
                if (couchChanged && st.InCouch && global::Couch.Shell.Pages.Settings.SettingsRoutes.For(this).Store.Load().AskWhoIsWatching)
                    OpenWhoIsWatching("couch mode started");
                // The phone remote's volume buttons follow the TV volume rule, which depends on couch mode.
                // Said again on a new link too: a restarted agent's phone remote starts without volume buttons.
                if (_ipc?.IsConnected == true) ReportRemoteVolume(force: couchChanged || _linkNew);
                // A link made again mid-film: the agent forgot the player when the old link went.
                ReportPlayer(force: true);
                // ...and mid-game the game: the agent clears it when a link goes (ShellRequests.ShellGone),
                // and a restarted agent never knew it. Not knowing, it took View and a stick click for
                // mouse mode inside the game and opened Ondol's choice over it. The first Status of each link.
                if (_linkNew) { _linkNew = false; ReportGameAfterNewLink(); }
                break;
            case Hide:
                Window.Hide();
                break;
            case ShowPage p:
                // The tray's Settings item (the user is at the PC and asked for it).
                Window.ShowFromAgent();
                if (RouteOf(Frame.CurrentPage) == p.Route) Frame.CloseAllOverlays(); // already there: never the same page on itself
                else if (Routes.TryGet(p.Route, out _)) Navigate(p.Route);
                else _log.Line($"shell: the agent asked for page '{p.Route}', which this shell does not have");
                break;
            case OpenItem oi:
                // Ondol, the TV's home screen, opened a game or film from its Continue watching (Core Link/OndolLink).
                Window.ShowFromAgent();
                // In a shell started for this request it arrives as soon as the link is made:
                // opened the moment the window has (at once in a running shell), not after Home's
                // first frame: the person already chose, so the game's cover or the film's player is
                // the first thing drawn, with Home under it for Back. A film comes from the films
                // read ahead during the held start; OpenFromLink still waits when they are not there.
                ShellStartup.AfterWindowOpened(() => global::Couch.Shell.Pages.Home.HomeRoutes.OpenFromLink(this, oi.Kind, oi.Id));
                break;
            case FpsCounterChanged fc:
                FpsCounterOn = fc.On;
                _log.Line($"shell: the agent says the FPS counter is {(fc.On ? "on" : "off")}");
                break;
            case MouseModeChanged mm:
                MouseModeOn = mm.On;
                _log.Line($"shell: the agent says mouse mode is {(mm.On ? "on" : "off")}");
                break;
            case ShowQuickMenu when PadCapture.Active:
                _log.Line("shell: the quick menu's buttons were pressed while buttons are being recorded; not opened");
                break;
            case ShowQuickMenu:
                // The same everywhere: over a game, a web app (its first card is Back to Maru) and Maru's pages.
                QuickMenu.Toggle("the agent saw the quick menu chord");
                break;
            // The phone remote: the controller's own presses, nothing more.
            // The TV left the PC (its Home button): nobody watches a film that plays on.
            case TvLeftPc left:
                if (Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage player) player.PauseFor(left.Why);
                else _log.Line($"shell: {left.Why}; no film on screen, nothing to pause");
                break;
            case RemotePress rp:
                PressFromRemote(rp.Button);
                break;
            case RemoteText rt:
                TypeFromRemote(rt.Text);
                break;
        }
    }

    /// <summary>
    /// A phone-remote press (PhoneRemoteInput): the same NavAction the pad's button makes, down the
    /// pad's own path (the quick menu when it is open, else the router), and only while the shell
    /// is in front, as the pad. With a game or a web app in front, View, Menu and Back to the desk open the quick menu,
    /// as holding View and Start does. True when it went somewhere.
    /// </summary>
    public bool PressFromRemote(string button)
    {
        var step = PhoneRemoteInput.Map(button, Frame.CurrentPage is global::Couch.Shell.Pages.Media.PlayerPage);
        if (step.Kind == RemoteStepKind.Nothing) return false;
        // The TV turned off from here comes back on, as for the pad and the keys; nobody could see what this press would do.
        bool tvWoken = step.Kind != RemoteStepKind.TvVolume && Power.WakeTvOnPress("the phone remote");
        // The screensaver first, as for the pad: a remote press is activity, and the press that wakes it is not acted on.
        if ((Window.IsActive && !QuickMenu.IsActive && ArtMode.Press("the phone remote")) || tvWoken) return true;
        if (step.Kind == RemoteStepKind.TvVolume)
        {
            // The quick menu's path (ControlTvVolume): a TvVolumeRequest to the agent, only when it applies; works over a game too.
            bool toTv = TvVolume.ToTv;
            if (toTv) _ = TvVolume.Press(step.Volume, "the phone remote");
            ReportRemoteVolume();
            return toTv;
        }
        if (QuickMenu.IsActive)
        {
            if (step.Kind == RemoteStepKind.Press) QuickMenu.Handle(step.Action);
            return step.Kind == RemoteStepKind.Press;
        }
        if (!Window.IsActive)
        {
            if (step.Kind == RemoteStepKind.AskDesk || step.Action is NavAction.View or NavAction.Menu)
            {
                QuickMenu.Toggle("the phone remote, with the shell not in front");
                return true;
            }
            return false;
        }
        switch (step.Kind)
        {
            case RemoteStepKind.Press:
                Dispatch(step.Action);
                return true;
            case RemoteStepKind.Erase:
                return Frame.TextTarget is { } text && text.HandleKey(Key.Back);
            case RemoteStepKind.AskDesk:
                _log.Line("shell: the phone remote asked for Back to the desk; asking first");
                return Controller.AskBackToDeskFromAnywhere();
        }
        return false;
    }

    private bool? _remoteVolumeSaid;

    /// <summary>Tells the agent whether the TV's volume applies (the phone remote shows its volume buttons only then), when it changed.</summary>
    private void ReportRemoteVolume(bool force = false)
    {
        bool onTv;
        try { onTv = TvVolume.ToTv; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn("shell: the TV volume rule could not be read for the phone remote: " + ex.Message); return; }
        if (!force && _remoteVolumeSaid == onTv) return;
        _remoteVolumeSaid = onTv;
        _ = SendToAgent(new RemoteVolumeAvailable(onTv));
    }

    /// <summary>Text from the phone remote: typed into the search or keyboard field on screen; with none, Search opens first (Y).</summary>
    public bool TypeFromRemote(string text)
    {
        text = Couch.Core.Remote.RemoteButtons.CleanText(text);
        if (text.Length == 0) return false;
        bool tvWoken = Power.WakeTvOnPress("the phone remote");
        if (!Window.IsActive || QuickMenu.IsActive) return tvWoken;
        if (ArtMode.Press("the phone remote") || tvWoken) return true;
        if (Frame.CurrentPage is not ITextInputTarget && !Frame.HasOverlay && Controller.CanSearchFromHere) Controller.OpenSearch();
        if (Frame.TextTarget is not { } target) return false;
        target.TypeText(text);
        RefreshHints();
        return true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool repeat = KeyHold.Shared.IsRepeat(e.Key);
        // Any key wakes the screensaver (and the TV, if it was turned off), and that key is not acted on (nor the text it would type).
        bool tvWoken = Power.WakeTvOnPress("a key");
        if (ArtMode.Press("a key") || tvWoken)
        {
            e.Handled = true;
            _swallowTextUntil = _clock.Elapsed + Couch.Core.Idle.ArtModeState.WakeGuard;
            return;
        }
        // A page that takes typing (search) gets Backspace and Space first.
        if (e.KeyModifiers == KeyModifiers.None && Frame.TextTarget is { } text && text.HandleKey(e.Key)) { e.Handled = true; return; }
        if (KeyMap.Map(e.Key, e.KeyModifiers) is not { } action) return;
        // Windows repeats a key held down: moves repeat, a press (Enter, Escape, the quick menu) is one press.
        if (!repeat || KeyHold.MayRepeat(action, Frame.CurrentPage is IRepeatsShoulders)) Dispatch(action);
        // Mapped keys are always ours, so Avalonia's own arrow-key navigation never competes
        // with the shell's movement rule.
        e.Handled = true;
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (_clock.Elapsed < _swallowTextUntil) { e.Handled = true; return; }
        if (Frame.TextTarget is { } text && !string.IsNullOrEmpty(e.Text))
        {
            text.TypeText(e.Text);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Every press goes through the router, which gives the page on top the first say
    /// (NavigationFrame.OfferToPage) and then moves focus, presses or goes back.
    /// </summary>
    internal void Dispatch(NavAction action)
    {
        // The TV turned off from Power or the screensaver, then the screensaver: a press that wakes
        // either is swallowed, and what is held stays unread.
        bool tvWoken = Power.WakeTvOnPress($"the controller's {action}");
        if (ArtMode.Press(action.ToString()) || tvWoken)
        {
            _pad.Reset();
            return;
        }
        long started = Stopwatch.GetTimestamp();
        ReadyTabs?.Pressed(Frame.CurrentPage, action);
        ReadyPage?.Pressed();
        Frame.Hints.Wake();
        bool handled = _router.Handle(action);
        if (handled && action == NavAction.Activate) Design.ControllerFeel.Select();
        // Whatever happened, something is focused afterwards.
        Frame.EnsureFocus();
        RefreshHints();
        ActionDispatched?.Invoke(action, started);
    }

    /// <summary>The hint bar shows what the buttons do now.</summary>
    public void RefreshHints() =>
        Frame.ShowHints(Frame.CurrentHints(canSearch: Controller.CanSearchFromHere, onFirstPage: Frame.Pages.Count <= 1));

    private void StartPolling()
    {
        if (_gamepad is null || _poll is not null) return;
        _poll = new DispatcherTimer(GamepadPollInterval, DispatcherPriority.Input, (_, _) => Poll());
        _poll.Start();
        StartReader();
    }

    /// <summary>
    /// The controller read on its own thread (setting FastControllerReading): a press is acted on at
    /// once rather than at the timer's next round. The timer keeps going, for what the reader has
    /// no say in: whether Maru is in front. Off, or if the reader fails, the timer reads the pad.
    /// </summary>
    private void StartReader()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        if (!global::Couch.Shell.Pages.Settings.SettingsRoutes.For(this).Store.Load().FastControllerReading)
        {
            _log.Line("shell: the controller is read by the interface's timer (setting FastControllerReading = False)");
            return;
        }
        PreciseWait wait;
        try { wait = new PreciseWait(); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _log.Warn("shell: no precise timer, the controller is read by the interface's timer: " + ex.Message);
            return;
        }
        _reader = new PadReader(_gamepad!, AskPoll, ex => Dispatcher.UIThread.Post(() =>
        {
            _log.Warn("shell: reading the controller on its own failed, the interface's timer reads it now: " + ex);
            _reader = null;
        }));
        _reader.Start(wait.Wait);
        _log.Line($"shell: the controller is read every {PadReader.Every.TotalMilliseconds:0} ms while Maru is in front (setting FastControllerReading = True)");
    }

    /// <summary>From the reader's thread: look at the pad now. Asked again while one is waiting, it stays one.</summary>
    private void AskPoll()
    {
        if (System.Threading.Interlocked.Exchange(ref _pollAsked, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            System.Threading.Interlocked.Exchange(ref _pollAsked, 0);
            if (_poll is not null) Poll();
        }, DispatcherPriority.Input);
    }

    /// <summary>The controller this moment, whatever is in front (the quick menu waits for its buttons to be let go).</summary>
    public GamepadState PadNow() => TestPad?.Invoke() ?? _gamepad?.Read() ?? GamepadState.None;

    /// <summary>A pretend controller for the game test run (TestPlay, --test-play-menu); null: the real one.</summary>
    internal Func<GamepadState>? TestPad { get; set; }

    private void Poll()
    {
        // Only the window in front reacts: while a game runs the same pad belongs to the game,
        // unless the quick menu has been opened over it.
        bool quick = QuickMenu.IsActive;
        bool inFront = Window.IsActive || quick || _profilePad is not null;
        if (_reader is { } told) told.InFront = inFront;
        if (!inFront) { _pad.Reset(); return; }
        if (_gaming is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) _gaming.Navigation = Design.ControllerFeel.OtherPadsMove;
        if (_reader is not { } reader) { Act(_gamepad!.Read()); return; }
        foreach (var state in reader.Take())
        {
            // A press may have put something else in front (an app, the desk): the rest is not Maru's.
            if (!reader.InFront || !(Window.IsActive || QuickMenu.IsActive || _profilePad is not null)) { _pad.Reset(); return; }
            Act(state);
        }
    }

    /// <summary>One reading of the controller, acted on by whatever is in front.</summary>
    private void Act(GamepadState state)
    {
        bool quick = QuickMenu.IsActive;
        PadConnection(state.Connected);
        _padMonitor?.NoteActivity();
        if (PadCapture.For(Frame.CurrentPage) is { } recording)
        {
            _pad.Reset(); // what is held as it ends does nothing until it is let go
            ArtMode.Activity();
            recording(state);
            return;
        }
        if (!quick) Design.FocusTilt.Update(Window, state, _clock.Elapsed);
        // Held LB/RB repeat only where they are the TV's volume (the player), never on the tabs.
        _pad.ShouldersRepeat = !quick && Frame.CurrentPage is IRepeatsShoulders;
        // A button held or the stick moved counts as use for the screensaver, even with no press yet.
        if (state.Buttons != GamepadButtons.None || Math.Abs((int)state.LeftX) > GamepadNavigator.StickReleaseThreshold || Math.Abs((int)state.LeftY) > GamepadNavigator.StickReleaseThreshold) ArtMode.Activity();
        // A press that resets the pad (it woke the screensaver or the TV) ends this reading's presses too.
        _pad.Run(state, _clock.Elapsed, action =>
        {
            if (quick) QuickMenu.Handle(action);
            else Dispatch(action);
        });
    }

    /// <summary>A controller came or went: a toast (the glyphs follow the pad in use through PadMonitor).</summary>
    private void PadConnection(bool connected)
    {
        if (_padConnected == connected) return;
        bool first = _padConnected is null;
        _padConnected = connected;
        _log.Line($"shell: controller {(connected ? "connected" : "disconnected")}");
        if (!first) Frame.ShowToast(connected ? "Controller connected" : "Controller disconnected",
            connected ? Design.Controls.ToastKind.Success : Design.Controls.ToastKind.Info);
        // A pad that just came is in the status at once, not at the next refresh.
        if (connected) RefreshPads();
    }

    /// <summary>
    /// The pads' status, read off the interface thread (Windows.Gaming.Input and XInput, read only):
    /// about once a second while the shell or the quick menu is in front, every
    /// <see cref="PadStatusAwayInterval"/> otherwise (<see cref="PadStatusPace"/>).
    /// </summary>
    private void StartPadStatus()
    {
        if (_padMonitor is null || _padTimer is not null) return;
        _padsInFront = Window.IsActive || QuickMenu.IsActive;
        _padTimer = new System.Threading.Timer(_ => RefreshPads(), null, TimeSpan.Zero, _padsInFront ? PadStatusInterval : PadStatusAwayInterval);
        _log.Line($"pads: status read every {PadStatusInterval.TotalSeconds:0} s while Maru is in front, every {PadStatusAwayInterval.TotalSeconds:0} s otherwise");
    }

    private bool _padsInFront;

    /// <summary>The shell or the quick menu came to the front or left it: the status's pace follows (at once when it came).</summary>
    private void PadStatusPace()
    {
        if (_padTimer is null) return;
        bool inFront = Window.IsActive || QuickMenu.IsActive;
        if (inFront == _padsInFront) return;
        _padsInFront = inFront;
        if (inFront) _padTimer.Change(TimeSpan.Zero, PadStatusInterval);
        else _padTimer.Change(PadStatusAwayInterval, PadStatusAwayInterval);
    }

    private void RefreshPads()
    {
        if (_padMonitor is null || System.Threading.Interlocked.Exchange(ref _padRefreshing, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try { _padMonitor.Refresh(); }
            catch (Exception ex) { _log.Warning(ex, "pads: the status could not be read"); }
            finally { System.Threading.Interlocked.Exchange(ref _padRefreshing, 0); }
        });
    }

    // ---- desk safety: the watchdog and the crash screen ----

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private DispatcherTimer? _watchdogTimer;
    private IDisposable? _crashTimer;
    private int _crashChoice;
    private bool _crashPending, _noticePending;
    private Avalonia.Controls.Control? _notice;

    /// <summary>Whether the agent went away during couch mode (Core AgentWatchdog); fed by the link, Status and ShowYourself.</summary>
    internal AgentWatchdog Watchdog { get; private set; } = new(TimeSpan.FromSeconds(5));

    /// <summary>True once the crash screen is up (a second crash then ends the shell).</summary>
    internal bool CrashScreenShown { get; private set; }

    /// <summary>What the crash report says about where the shell was.</summary>
    internal IReadOnlyList<string> CrashContext() =>
    [
        $"couch mode: {(Watchdog.InCouch ? "on" : "off")} (as the agent last said)",
        $"agent: {(AgentConnected ? "connected" : "not connected")}",
        $"page: {RouteOf(Frame.CurrentPage) ?? Frame.CurrentPage?.GetType().Name ?? "none"} ({Frame.Pages.Count} deep)",
        $"window: {(Window.IsVisible ? "shown" : "hidden (stepped aside for a game)")}",
    ];

    private void WatchdogTick()
    {
        switch (Watchdog.Tick(DateTime.UtcNow))
        {
            case WatchdogSignal.ShowNotice:
                _log.Warn($"watchdog: the agent has not answered for {Watchdog.NoticeAfter.TotalSeconds:0} s during couch mode; offering Back to the desk");
                _noticePending = true;
                ShowWhatWaited();
                break;
            case WatchdogSignal.CloseNotice:
                _noticePending = false;
                if (_notice is not null && ReferenceEquals(Frame.TopOverlay, _notice)) Frame.CloseOverlay(sound: false);
                _notice = null;
                _log.Line("watchdog: the agent is back; the notice is closed");
                Frame.ShowToast($"{Couch.Core.Brand.AppName} is back", Design.Controls.ToastKind.Success);
                break;
        }
    }

    /// <summary>The crash screen or the watchdog's notice, once the shell is in front (never over a game).</summary>
    private void ShowWhatWaited()
    {
        if (!Window.IsVisible) return;
        if (_crashPending) { ShowCrashScreen(); return; }
        if (!_noticePending || CrashScreenShown) return;
        _noticePending = false;
        _notice = Controller.ShowAgentLost(
            () => _ = BackToDeskWithoutAgent("the watchdog's Exit to desktop"),
            () => _log.Line("watchdog: Keep waiting chosen"));
    }

    /// <summary>The interface thread threw (ShellCrashHandler): tell the agent, then the crash screen.</summary>
    internal void OnCrash(string summary, string? reportFile)
    {
        _ = SendToAgent(new ShellCrashed(summary, reportFile, Fatal: false));
        _crashPending = true;
        if (!Window.IsVisible) _log.Line("shell: crashed while stepped aside for a game; the crash screen waits until the shell is back in front");
        ShowWhatWaited();
    }

    /// <summary>A fatal crash: tell the agent (at most a second), the process is ending.</summary>
    internal void TellAgentFatal(string summary, string? reportFile)
    {
        if (_ipc is not { } ipc) return;
        try { Task.Run(() => ipc.SendAsync(new ShellCrashed(summary, reportFile, Fatal: true))).Wait(TimeSpan.FromSeconds(1)); }
        catch (Exception) { /* the process ends either way */ }
    }

    private void ShowCrashScreen()
    {
        _crashPending = false;
        CrashScreenShown = true;
        bool couch = Watchdog.InCouch;
        var auto = Couch.Core.Support.CrashReport.AutoDeskAfter;
        _log.Line($"shell: crash screen shown ({(couch ? "Exit to desktop or Restart" : "Close or Restart")}); with no choice it goes back to the desk after {auto.TotalSeconds:0} s");
        try { Frame.CloseAllOverlays(); }
        catch (Exception ex) { _log.Warn("shell: the open overlays could not be closed for the crash screen: " + ex.Message); }
        Controller.ShowCrash(couch, () => _ = CrashBackToDesk("Exit to desktop chosen"), CrashRestart);
        _crashTimer = DispatcherTimer.RunOnce(() => _ = CrashBackToDesk($"no choice in {auto.TotalSeconds:0} s"), auto);
    }

    /// <summary>
    /// Back to the desk (or Close) on the crash screen: the agent leaves couch mode and closes the
    /// shell; without the agent, the shell starts maru-agent's desk itself. Exit code 0 either way:
    /// a choice, not a crash (ShellExitRule never starts it again).
    /// </summary>
    private async Task CrashBackToDesk(string why)
    {
        if (System.Threading.Interlocked.Exchange(ref _crashChoice, 1) == 1) return;
        _crashTimer?.Dispose();
        _log.Line("shell: crash screen: " + why);
        if (Watchdog.InCouch)
        {
            if (await SendToAgent(new UserChoseDesk()))
            {
                _log.Line("shell: crash screen: the agent puts the desk back and closes the shell");
                await Task.Delay(TimeSpan.FromSeconds(15));
            }
            else await BackToDeskWithoutAgent("the crash screen, with the agent gone", exit: false);
        }
        Exit(0, "the crash screen's choice");
    }

    /// <summary>Restart on the crash screen: a new Maru.exe with the same arguments (no crash test), then this one ends.</summary>
    private void CrashRestart()
    {
        if (System.Threading.Interlocked.Exchange(ref _crashChoice, 1) == 1) return;
        _crashTimer?.Dispose();
        string? exe = Environment.ProcessPath;
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) Program.Instance?.Release();
            var start = new ProcessStartInfo(exe!) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            foreach (var a in _desktop?.Args ?? []) start.ArgumentList.Add(a);
            start.Environment.Remove(Couch.Core.Support.CrashTest.Variable);
            using var p = Process.Start(start);
            _log.Line($"shell: crash screen: Restart chosen; started {exe} (pid {p?.Id.ToString() ?? "?"}); this one closes");
            Exit(0, "restarted after a crash");
        }
        catch (Exception ex)
        {
            _log.Warn($"shell: crash screen: could not start {exe} again ({ex.Message}); going back to the desk instead");
            System.Threading.Interlocked.Exchange(ref _crashChoice, 0);
            _ = CrashBackToDesk("Restart failed");
        }
    }

    /// <summary>
    /// The agent is gone: run maru-agent's desk (AgentWatchdog.DeskArgs: live only for a live
    /// agent, a dry run in a test instance), wait for it, then close the shell. Logged at each step.
    /// </summary>
    private async Task BackToDeskWithoutAgent(string why, bool exit = true)
    {
        var args = AgentWatchdog.DeskArgs(Couch.Core.TestInstance.Active, _ipc?.LastStatus?.Live == true);
        string line = string.Join(' ', args);
        string? exe = global::Couch.Shell.Pages.Settings.AgentLocator.Find();
        if (exe is null)
        {
            _log.Warn($"watchdog: {why}: maru-agent.exe was not found beside the shell; the desk cannot be put back from here");
            Frame.ShowToast($"{Couch.Core.Brand.AppName} could not put the desk back. Use Desk mode next to the clock.", Design.Controls.ToastKind.Error);
            return;
        }
        Frame.ShowToast("Exiting to desktop");
        _log.Line($"watchdog: {why}: starting {exe} {line} and waiting for it");
        var (code, problem) = await Task.Run(() =>
        {
            try
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = System.IO.Path.GetDirectoryName(exe)! };
                foreach (var a in args) start.ArgumentList.Add(a);
                using var p = Process.Start(start)!;
                return p.WaitForExit(TimeSpan.FromMinutes(2)) ? ((int?)p.ExitCode, "") : (null, "it did not finish in 2 minutes");
            }
            catch (Exception ex) { return ((int?)null, ex.Message); }
        });
        _log.Line(code is { } c ? $"watchdog: maru-agent {line} ended with exit code {c}" : $"watchdog: maru-agent {line} failed: {problem}");
        if (exit) Exit(0, "back at the desk without the agent");
    }

    /// <summary>
    /// The shell ends when its main window closes, not when the last window does: the quick menu
    /// and the player's overlay are windows of their own that stay open (hidden) once shown. On
    /// 2026-11-19 00:35:27 the quick menu had been opened during a game, so the agent's close
    /// left the process running until it was ended 5 s later, and the leave took 17 s.
    /// </summary>
    public static void EndsWithTheMainWindow(Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop) =>
        desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;

    /// <summary>Ends the shell with this exit code (0: a choice; CrashReport.ShellExitCode: a crash). Logged.</summary>
    private void Exit(int code, string why)
    {
        _log.Line($"shell: closing with exit code {code} ({why})");
        _desktop?.Shutdown(code);
        // Never left half closed: if the lifetime has not ended in 5 s, the process does.
        _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Environment.Exit(code), TaskScheduler.Default);
    }

    private void Stop()
    {
        // Couch mode ended with a web app open (or minimised): its Edge would stay on the desk.
        global::Couch.Shell.Pages.Apps.WebAppsShell.CloseAllAtExit(this);
        ArtMode.Stop();
        _watchdogTimer?.Stop();
        _poll?.Stop();
        _poll = null;
        _reader?.Dispose();
        _reader = null;
        _padTimer?.Dispose();
        _padTimer = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) _gaming?.Dispose();
        if (_ipc is not null) _ = _ipc.DisposeAsync().AsTask();
    }
}

/// <summary>
/// The shell's crash handling. Every exception nothing caught writes
/// a crash report (Core CrashReport) to the logs folder and tells the agent (ShellCrashed):
///   - on the interface thread (Avalonia's Dispatcher): the crash screen, while the shell can
///     still draw; a second one while it is up (or a fourth in all) ends the shell instead;
///   - on a background thread (AppDomain): fatal; the shell ends with CrashReport.ShellExitCode,
///     and the agent's ShellExitRule starts it again or goes back to the desk;
///   - a task nobody waited for (TaskScheduler): logged and reported, the shell carries on.
/// </summary>
public static class ShellCrashHandler
{
    private const string ProgramName = "maru-shell";
    private static int _uiCrashes, _fatal;

    /// <summary>The shell's log once ShellHost has opened it (nothing before).</summary>
    internal static ILogger Log { get; set; } = Serilog.Core.Logger.None;

    private static string Version => typeof(ShellCrashHandler).Assembly.GetName().Version?.ToString(3) ?? "?";

    public static void InstallProcessHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Fatal(ex, "a background thread (AppDomain.UnhandledException)");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            string? file = Report(e.Exception, "a task nobody waited for (TaskScheduler.UnobservedTaskException)", fatal: false);
            Log.Warning(e.Exception, "{Line:l}", $"shell: a background task failed and nobody waited for it; carrying on (report: {file ?? "not written"})");
        };
    }

    /// <summary>Avalonia's Dispatcher.UnhandledException: true when handled (the crash screen is up).</summary>
    public static bool OnUiException(Exception ex)
    {
        var host = ShellHost.Current;
        int n = System.Threading.Interlocked.Increment(ref _uiCrashes);
        if (host is null) { Fatal(ex, "the interface thread, outside the full-screen shell"); return false; }
        if (host.CrashScreenShown || n > 3) { Fatal(ex, "the interface thread, again after the crash screen"); return false; }
        string? file = Report(ex, "the interface thread (Dispatcher.UnhandledException)", fatal: false);
        Log.Error(ex, "{Line:l}", $"shell: crashed on the interface thread; showing the crash screen (report: {file ?? "not written"})");
        try
        {
            host.OnCrash(Summary(ex), file);
            return true;
        }
        catch (Exception again)
        {
            Fatal(again, "the crash screen itself");
            return false;
        }
    }

    /// <summary>Report, tell the agent, end with CrashReport.ShellExitCode. Once.</summary>
    internal static void Fatal(Exception ex, string source)
    {
        if (System.Threading.Interlocked.Exchange(ref _fatal, 1) == 1) return;
        string? file = Report(ex, source, fatal: true);
        try { Log.Fatal(ex, "{Line:l}", $"shell: crashed in {source}; ending with exit code {Couch.Core.Support.CrashReport.ShellExitCode} (report: {file ?? "not written"})"); } catch (Exception) { }
        try { ShellHost.Current?.TellAgentFatal(Summary(ex), file); } catch (Exception) { }
        try { (Log as IDisposable)?.Dispose(); } catch (Exception) { }
        Environment.Exit(Couch.Core.Support.CrashReport.ShellExitCode);
    }

    private static string Summary(Exception ex) => $"{ex.GetType().Name}: {ex.Message}".Replace("\r", " ").Replace("\n", " ");

    private static string LogDirectory() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) ? WindowsAppPaths.Create().LogDirectory : System.IO.Path.GetTempPath();

    private static string? Report(Exception ex, string source, bool fatal)
    {
        try
        {
            string dir = LogDirectory();
            IReadOnlyList<string> context = [];
            try { context = ShellHost.Current?.CrashContext() ?? []; } catch (Exception) { }
            var now = DateTime.Now;
            string text = Couch.Core.Support.CrashReport.Build(now, ProgramName, Version, source, fatal, ex,
                Couch.Core.Support.CrashReport.LastLogLines(dir), context);
            return Couch.Core.Support.CrashReport.Write(dir, now, ProgramName, text);
        }
        catch (Exception) { return null; }
    }

    /// <summary>One line in the shell's log from a start that never opens the shell (a second instance).</summary>
    public static void LogAlone(string line)
    {
        try
        {
            using var log = CouchLog.Create(LogDirectory(), ProgramName);
            log.Line(line);
        }
        catch (Exception) { /* nothing to log to */ }
    }

    /// <summary>MARU_CRASH_TEST=ui|task|thread (scratch data only, Core CrashTest): a failure on purpose, after the delay (3 s by default).</summary>
    internal static void StartCrashTest(ShellHost host)
    {
        if (Couch.Core.Support.CrashTest.Current is not { Kind: "ui" or "task" or "thread" } test) return;
        var delay = test.Delay > TimeSpan.Zero ? test.Delay : TimeSpan.FromSeconds(3);
        host.Log.Warn($"crash test: a {test.Kind} failure in {delay.TotalSeconds:0.#} s ({Couch.Core.Support.CrashTest.Variable})");
        _ = Task.Delay(delay).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            host.Log.Warn($"crash test: throwing now ({test.Kind})");
            var boom = new Couch.Core.Support.CrashTestException($"crash test: {test.Kind} ({Couch.Core.Support.CrashTest.Variable})");
            switch (test.Kind)
            {
                case "ui":
                    throw boom;
                case "thread":
                    new System.Threading.Thread(() => throw boom) { IsBackground = true, Name = "crash test" }.Start();
                    break;
                case "task":
                    _ = Task.Run(() => throw boom);
                    _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => { GC.Collect(); GC.WaitForPendingFinalizers(); }, TaskScheduler.Default);
                    break;
            }
        }, DispatcherPriority.Normal), TaskScheduler.Default);
    }
}
