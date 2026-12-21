using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Platform.Windows;
using Couch.Shell.Pages.Settings;
using Serilog;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>
/// The tray's Settings… window: an ordinary desk window (title bar, resizable, mouse and
/// keyboard) on the desk's main screen, holding DeskSettingsView. Not the TV shell: no full
/// screen, no controller, no sounds, no link to the agent. settings.json is read again when the
/// window comes back to the front, in case the TV's settings screen changed it meanwhile.
/// </summary>
public sealed class DeskSettingsWindow : Window
{
    private readonly IAppPaths? _paths;
    private DateTime _seen;

    public DeskSettingsWindow(DeskContext ctx, IAppPaths? paths = null)
    {
        _paths = paths;
        View = new DeskSettingsView(ctx);
        Title = DeskSettingsModel.Title;
        Icon = Host.ShellWindow.LoadIcon();
        Width = D.WindowWidth;
        Height = D.WindowHeight;
        if (Screens.Primary is { } main)
        {
            var fits = FirstSize(main.WorkingArea, main.Scaling);
            Width = fits.Width;
            Height = fits.Height;
        }
        MinWidth = Math.Min(D.WindowMinWidth, Width);
        MinHeight = Math.Min(D.WindowMinHeight, Height);
        Content = View;
        WindowStartupLocation = WindowStartupLocation.Manual;
        PlaceOnMainScreen();
        _seen = SettingsTime();
        Activated += (_, _) =>
        {
            var now = SettingsTime();
            if (now == _seen) return;
            _seen = now;
            ctx.Log.Line("settings window: settings.json changed outside this window; read again");
            View.Reload();
        };
        View.Model.Changed += _ => _seen = SettingsTime();
    }

    public DeskSettingsView View { get; }

    /// <summary>
    /// The first size on a screen with this work area: the designed size, or less where the screen
    /// has less room (a laptop at 150%), with the title bar's height kept free.
    /// </summary>
    public static Size FirstSize(PixelRect area, double scaling)
    {
        double scale = scaling > 0 ? scaling : 1;
        return new Size(Math.Min(D.WindowWidth, Math.Floor(area.Width / scale)),
            Math.Min(D.WindowHeight, Math.Floor(area.Height / scale - D.Gap.Huge)));
    }

    /// <summary>The middle of the main screen's work area (the desk's main monitor; Windows' primary).</summary>
    private void PlaceOnMainScreen()
    {
        if (Screens.Primary is not { } screen) { WindowStartupLocation = WindowStartupLocation.CenterScreen; return; }
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        int w = (int)(Width * scale), h = (int)(Height * scale);
        Position = new PixelPoint(area.X + Math.Max(0, (area.Width - w) / 2), area.Y + Math.Max(0, (area.Height - h) / 2));
    }

    /// <summary>The tray asked again: to the front (on Updates, and check, for Check for updates).</summary>
    public void BringForward(bool updates)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        // Windows sometimes only flashes the taskbar button; a moment on top brings it forward.
        Topmost = true;
        Topmost = false;
        if (updates) _ = View.CheckForUpdates();
    }

    private DateTime SettingsTime()
    {
        try { return _paths is not null && File.Exists(_paths.SettingsFile) ? File.GetLastWriteTimeUtc(_paths.SettingsFile) : default; }
        catch (IOException) { return default; }
    }
}

/// <summary>
/// <c>Maru.exe --settings-window [--updates]</c>, started by the tray's Settings… and Check for
/// updates (maru-agent's Tray). One window at a time (Platform.Windows SettingsWindowSignal): a
/// second start brings the first to the front and closes. Logs to maru-settings-*.log.
/// </summary>
public static class DeskSettingsLauncher
{
    public const string Switch = "--settings-window";
    public const string UpdatesSwitch = "--updates";

    /// <summary>
    /// The Your games section's library (P4): library.db as the shell opens it, the online
    /// pictures and details as the shell's scan asks them (keys through OnlineKeys, never seen
    /// here). Null when the library cannot be opened: the section is left out and the log says why.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static DeskGamesModel? OpenGames(IAppPaths paths, Couch.Core.Settings.CouchSettings settings, ILogger log)
    {
        try
        {
            var library = new Couch.Library.Data.SqliteGameLibrary(Couch.Library.Data.SqliteGameLibrary.DefaultPath(paths), log);
            var state = new Pages.Games.GameLibraryState(library, null, () => DateTime.UtcNow, log);
            state.Reload();
            var http = Pages.Games.EditGameModel.PreviewHttp;
            var online = Couch.Library.Enrichment.OnlineDetails.Create(http, paths,
                new Couch.Library.Enrichment.OnlineKeys(ApiKeyAccess.Store(), ApiKeyAccess.UserSecrets()),
                Couch.Library.Enrichment.EnrichOptions.From(settings), log, System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,
                tokenStore: OperatingSystem.IsWindows()
                    ? Couch.Platform.Windows.Secrets.DpapiProtector.OpenTokenStore(Couch.Library.Enrichment.OnlineDetails.TokenPath(paths)) : null);
            log.Line($"settings window: Your games: {state.Games.Count} games in {library.DatabasePath}");
            return new DeskGamesModel(state, online.Choices,
                Pages.Games.EditGameModel.Keeper(Couch.Library.Artwork.ArtworkCache.DefaultDirectory(paths)),
                async (g, ct) => (await online.Enricher.EnrichGameAsync(g, ct)).Game, log: log);
        }
        catch (Exception ex)
        {
            log.Warn($"settings window: the games library could not be opened ({ex.Message}); Your games is left out");
            return null;
        }
    }

    public static bool TryStart(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var args = desktop.Args ?? [];
        if (!args.Contains(Switch, StringComparer.OrdinalIgnoreCase)) return false;
        bool updates = args.Contains(UpdatesSwitch, StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            Dispatcher.UIThread.Post(() => desktop.Shutdown(2));
            return true;
        }
        Open(desktop, args, updates);
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private static void Open(IClassicDesktopStyleApplicationLifetime desktop, string[] args, bool updates)
    {
        var signal = Couch.Platform.Windows.Desktop.SettingsWindowSignal.Claim();
        if (signal is null)
        {
            // Already open: bring that one forward and leave.
            Couch.Platform.Windows.Desktop.SettingsWindowSignal.TrySignal(updates);
            Dispatcher.UIThread.Post(() => desktop.Shutdown());
            return;
        }

        var paths = WindowsAppPaths.CreateAndMigrate(out var migration);
        ILogger log = CouchLog.Create(paths.LogDirectory, "maru-settings");
        log.Line($"settings window started: args=[{string.Join(' ', args)}], data {paths.DataDirectory}");
        foreach (var line in migration) log.Line(line);
        var store = new FileSettingsStore(new PhysicalFileSystem(), paths);
        var start = store.Load();
        Design.ShellTheme.Apply(Couch.Core.Design.DesignTokens.Themes.Resolve(start.Theme, start.AccentColor));

        var setupCheck = Pages.Settings.SettingsRoutes.FirstRunFor(new PhysicalFileSystem(), paths, new Pages.Setup.WindowsSetupProbe(paths)).Check();
        log.Line("settings window: setup " + (setupCheck.Done ? "done" : "not done yet; the Set up Maru section comes first"));
        // The RTX rows show only with an NVIDIA RTX card (and when the card could not be read).
        try { Couch.Core.Settings.SettingsEnvironment.Current = Couch.Core.Settings.SettingsEnvironment.Current with { HasRtxGpu = Couch.Shell.Host.ShellSound.Gpu(log)?.IsNvidiaRtx }; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { log.Line($"settings window: the graphics card could not be read ({ex.Message}); the RTX settings show"); }
        var ctx = new DeskContext
        {
            Store = store,
            Setup = setupCheck,
            Autostart = Couch.Platform.Windows.Install.WindowsStartupEntries.ForInstalled(log),
            OpenSetup = () =>
            {
                // The shell's own setup, in a window on the desk; this window stays open.
                string? exe = Environment.ProcessPath;
                if (exe is null) { log.Warn("settings window: cannot start setup: this program's path is unknown"); return; }
                try
                {
                    using var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { Couch.Core.Setup.SetupGate.ShellSwitch }, WorkingDirectory = Path.GetDirectoryName(exe)! });
                    log.Line($"settings window: started {exe} {Couch.Core.Setup.SetupGate.ShellSwitch} (pid {p?.Id.ToString() ?? "?"})");
                }
                catch (Exception ex) { log.Warn($"settings window: could not start setup: {ex.Message}"); }
            },
            ScreenNames = Pages.Setup.ProbeScreens.Names(new Pages.Setup.WindowsSetupProbe(paths)),
            Version = AboutInfo.Version(),
            HasKey = AboutInfo.KeysOnThisPc(),
            Updates = async step =>
            {
                log.Line($"update: the settings window asked maru-agent to {step.ToString().ToLowerInvariant()}");
                var report = await AgentUpdates.Run(step, AgentUpdates.FromSettingsWindow);
                log.Line($"update: {report.State}: {report.Message}");
                return report;
            },
            CloseForUpdate = () => desktop.Shutdown(),
            OpenLogs = () =>
            {
                try { Process.Start(new ProcessStartInfo(paths.LogDirectory) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) { log.Warn("settings window: could not open the logs folder: " + ex.Message); }
            },
            ReportProblem = () =>
            {
                try { Process.Start(new ProcessStartInfo(Pages.Settings.ReportProblemSheet.UrlHere()) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) { log.Warn("settings window: could not open the report page: " + ex.Message); }
            },
            Games = OpenGames(paths, start, log),
            // Web apps: the site's icon is asked for only when the person adds an app or presses Get the site's icon.
            WebApps = new DeskWebAppsModel(Couch.Core.WebApps.WebAppList.For(new PhysicalFileSystem(), paths), new PhysicalFileSystem(), paths.DataDirectory,
                app => new Couch.Library.WebApps.SiteIcons(IconHttp.Value, log).FetchAsync(app, paths.DataDirectory), log),
            // Network shares: the sign-ins go to Windows' Credential Manager; mapped shares are only read.
            Shares = (new Couch.Platform.Windows.Shares.WindowsCredentialVault(log), new Couch.Platform.Windows.Shares.WindowsNetworkShares(log)),
            Keys = Pages.Settings.ApiKeyAccess.Store(),
            // Profiles and the PIN: profiles.json beside settings.json, the PIN sealed with DPAPI for this Windows user.
            Profiles = new DeskProfilesModel(new Couch.Core.Profiles.ProfileStore(new PhysicalFileSystem(), Couch.Core.Profiles.ProfileStore.PathIn(paths), log),
                new Couch.Core.Profiles.PinLock(new Couch.Platform.Windows.Secrets.DpapiProtector(), () => DateTime.UtcNow), log),
            Log = log,
        };
        var window = new DeskSettingsWindow(ctx, paths);
        desktop.MainWindow = window;
        FollowPhoneRemote(window.View.Model, new PhoneRemotePermission(log,
            () => log.Warn("settings window: Windows did not allow the phone remote; turning it off and on asks again")));
        signal.Listen(u => Dispatcher.UIThread.Post(() => window.BringForward(u)));
        window.Closed += (_, _) =>
        {
            log.Line("settings window closed");
            signal.Dispose();
            (log as IDisposable)?.Dispose();
        };
        if (updates) window.Opened += (_, _) => _ = window.View.CheckForUpdates();
    }

    /// <summary>The phone remote switched or moved to another port here asks Windows as the TV's settings do.</summary>
    public static void FollowPhoneRemote(DeskSettingsModel model, PhoneRemotePermission permission)
    {
        bool on = model.Settings.PhoneRemote;
        int port = model.Settings.PhoneRemotePort;
        model.Changed += name =>
        {
            var s = model.Settings;
            if (s.PhoneRemote != on) _ = permission.Switched(s.PhoneRemote, s.PhoneRemotePort);
            else if (s.PhoneRemotePort != port && s.PhoneRemote) _ = permission.PortChanged(port, s.PhoneRemotePort);
            (on, port) = (s.PhoneRemote, s.PhoneRemotePort);
        };
        // Changed from the TV meanwhile: Windows was asked there.
        model.Reloaded += () => (on, port) = (model.Settings.PhoneRemote, model.Settings.PhoneRemotePort);
    }

    /// <summary>One client for the sites' icons, made the first time one is asked for (a short wait, a plain name: never the person's details).</summary>
    private static readonly Lazy<System.Net.Http.HttpClient> IconHttp = new(() =>
    {
        var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.TryParseAdd($"{Couch.Core.Brand.AppName}/{AboutInfo.Version()}");
        return http;
    });
}
