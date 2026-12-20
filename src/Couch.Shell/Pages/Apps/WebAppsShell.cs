using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;
using Couch.Core.WebApps;
using Couch.Library.Windows;
using Couch.Platform.Windows;
using Couch.Shell.Host;

namespace Couch.Shell.Pages.Apps;

/// <summary>
/// The web apps in the shell, one per window: the list Home's
/// Apps row shows (webapps.json, Core WebAppList), the run the Play controller hands "webapp:" ids
/// to (<see cref="WebAppRun"/>), and the way back: Guide, or the quick menu chord the agent
/// sends while an app has the TV, brings the shell to the front first (so the desk never shows)
/// and then closes or minimises the app (<see cref="TryReturn"/>). A test instance's Edge has no
/// sound (--mute-audio).
/// </summary>
public sealed class WebAppsShell
{
    private static readonly ConditionalWeakTable<ShellHost, WebAppsShell> Shells = new();

    private readonly ShellHost _host;
    private readonly WebAppList? _list;
    private readonly IAppPaths? _paths;

    private WebAppsShell(ShellHost host)
    {
        _host = host;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            _paths = WindowsAppPaths.Create();
            _list = WebAppList.For(new PhysicalFileSystem(), _paths);
            bool tapAlt = Settings().QuickMenuTapAltForFocus;
            Run = new WebAppRun(new WindowsWebAppHost(tapAlt), id => TestApp is { } t && t.Id == id ? t : _list.Find(id), RunSettings, _paths.DataDirectory, host.Log);
            Run.Problem += (app, problem) => Dispatcher.UIThread.Post(() => ShowProblem(app, problem));
        }
    }

    public static WebAppsShell For(ShellHost host) => Shells.GetValue(host, h => new WebAppsShell(h));

    /// <summary>
    /// The shell is closing: no web app's Edge is left behind on the desk. Only
    /// when web apps were used in this shell; at most about 2 s, inside the agent's 5 s close wait.
    /// </summary>
    public static void CloseAllAtExit(ShellHost host)
    {
        if (!Shells.TryGetValue(host, out var shell) || shell.Run is not { } run || shell._list is null) return;
        try { run.CloseAll([.. shell._list.Load()], "the shell is closing", TimeSpan.FromSeconds(1.5)); }
        catch (Exception ex) { host.Log.Warn($"webapps: closing the apps at exit failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>The desk test's own app (a local page, Host/DeskTestWebApp; a test instance only),
    /// found by the run beside the list's.</summary>
    internal WebApp? TestApp { get; set; }

    /// <summary>The run the Play controller uses for web apps; null off Windows.</summary>
    public WebAppRun? Run { get; }

    /// <summary>Home's Apps row: the apps marked for Home, or none when the row is switched off
    /// (WebAppsOnHome).</summary>
    public IReadOnlyList<WebApp> HomeApps()
    {
        if (_list is null || !Settings().WebAppsOnHome) return [];
        var apps = _list.OnHome();
        if (_list.Problem is { } problem) _host.Log.Warn($"webapps: {WebAppList.FileName} could not be read ({problem}); showing Maru's own apps");
        else FetchMissingIcons(apps);
        return apps;
    }

    /// <summary>Raised on the interface thread when apps got their icons by themselves (Home shows
    /// them).</summary>
    public static event Action? IconsChanged;

    /// <summary>Counts the times icons came, for a page that was away when they did.</summary>
    public static int IconsVersion { get; private set; }

    /// <summary>Icons came (on the interface thread).</summary>
    public static void IconsCame()
    {
        IconsVersion++;
        IconsChanged?.Invoke();
    }

    // The apps whose icon was already asked for in this shell: each is asked once a run, found or not.
    private readonly HashSet<string> _iconsAsked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The apps on Home with no picture get their service's own icon by themselves, off the interface
    /// thread, each
    /// once a run. Kept in webapps.json like an icon fetched in the settings window; a picture the
    /// person chose meanwhile is never replaced.
    /// </summary>
    private void FetchMissingIcons(IReadOnlyList<WebApp> apps)
    {
        if (_list is not { } list || _paths is not { } paths || Couch.Core.TestInstance.Active || !Settings().WebAppIconsAuto) return;
        List<WebApp> missing;
        lock (_iconsAsked) missing = [.. apps.Where(a => WebAppRules.WantsIcon(a, System.IO.File.Exists) && _iconsAsked.Add(a.Id))];
        if (missing.Count == 0) return;
        var log = _host.Log;
        log.Line($"webapps: {missing.Count} app(s) on Home have no icon ({string.Join(", ", missing.Select(a => a.Id))}); getting their own (WebAppIconsAuto)");
        _ = Task.Run(async () =>
        {
            try
            {
                var icons = new Couch.Library.WebApps.SiteIcons(IconHttp.Value, log);
                var got = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var app in missing)
                {
                    // One site's trouble never loses the other apps their icons.
                    try { if (await icons.FetchAsync(app, paths.DataDirectory).ConfigureAwait(false) is { } file) got[app.Id] = file; }
                    catch (Exception ex) { log.Warn($"webapps: {app.Name}'s icon could not be fetched: {ex.GetType().Name}: {ex.Message}"); }
                }
                if (got.Count == 0) return;
                lock (_iconsAsked)
                {
                    var now = list.Load();
                    if (list.LastLoadHeld || list.Problem is not null)
                    {
                        log.Line($"webapps: {WebAppList.FileName} could not be read again; the icons stay in the folder and are used next time");
                        return;
                    }
                    list.Save(now.Select(a => got.TryGetValue(a.Id, out var f) && WebAppRules.WantsIcon(a, System.IO.File.Exists) ? a with { IconFile = f } : a));
                }
                log.Line($"webapps: icons kept for {string.Join(", ", got.Keys)}; Home shows them");
                Dispatcher.UIThread.Post(IconsCame);
            }
            catch (Exception ex) { log.Warn($"webapps: getting the apps' icons failed: {ex.GetType().Name}: {ex.Message}"); }
        });
    }

    /// <summary>One client for the services' icons (a short wait, a plain name: never the person's
    /// details).</summary>
    private static readonly Lazy<System.Net.Http.HttpClient> IconHttp = new(() =>
    {
        var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.TryParseAdd($"{Couch.Core.Brand.AppName}/{Couch.Shell.Pages.Settings.AboutInfo.Version()}");
        return http;
    });

    /// <summary>A tile was pressed: the app runs through the same Play controller as a game.</summary>
    public void Open(WebApp app)
    {
        var play = Home.HomeRoutes.For(_host).Play;
        if (play is null || Run is null)
        {
            _host.Log.Line($"webapps: {app.Name} cannot open here (no Play controller)");
            return;
        }
        if (play.IsPlaying)
        {
            _host.Log.Line($"webapps: {app.Name} not opened: {play.Current?.Name} is still running");
            return;
        }
        _host.Log.Line($"webapps: open {app.Name} ({app.Id})");
        _ = play.PlayAsync(WebAppGames.From(app));
    }

    /// <summary>
    /// Guide (or the quick menu chord) while an app has the TV: the shell comes back in front over
    /// it, then the app is closed or minimised. False when no app is running, so the chord does
    /// what it always does (the quick menu).
    /// </summary>
    public bool TryReturn(string why)
    {
        if (Run is not { IsRunning: true } run) return false;
        // Home comes back, not the app's "Starting" page (the run's end would take it away later).
        if (_host.Frame.CurrentPage is Home.GameStartingPage starting && WebAppIds.IsWebApp(starting.Game.Id)) _host.Frame.GoBack();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) ComeForward(run, why);
        else _host.Window.ShowFromAgent();
        // Workaround (setting WebAppReturnSettleMs): a hidden window shown again takes a moment to be
        // full screen and in front; closing Edge at once showed the desk in one picture. The app is
        // closed or minimised once the shell covers the screen.
        int settle = Settings().WebAppReturnSettleMs;
        if (settle <= 0) return run.RequestReturn(why);
        _host.Log.Line($"webapps: {run.Current?.Name} is closed or minimised in {settle} ms, once the shell covers the screen (WebAppReturnSettleMs)");
        DispatcherTimer.RunOnce(() => run.RequestReturn(why), TimeSpan.FromMilliseconds(settle));
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.17763")]
    private void ComeForward(WebAppRun run, string why)
    {
        nint handle = _host.Window.TryGetPlatformHandle()?.Handle ?? 0;
        var fg = new Couch.Platform.Windows.Desktop.WindowsForeground(Settings().QuickMenuTapAltForFocus);
        string before = fg.Describe(fg.Foreground());
        _host.Window.ShowFromAgent();
        bool front = handle != 0 && (fg.Foreground() == handle || fg.BringToFront(handle));
        _host.Log.Line($"webapps: {why}: the shell comes back over {run.Current?.Name}; before: {before}; front {(front ? "taken" : "refused")}; now: {fg.Describe(fg.Foreground())}");
    }

    private StampedSettings? _settings;

    /// <summary>The settings, read again only when settings.json changed (Home's rows ask each time
    /// they are built).</summary>
    private CouchSettings Settings()
    {
        if (_paths is null) return new CouchSettings();
        var paths = _paths;
        _settings ??= StampedSettings.Of(new PhysicalFileSystem(), paths);
        try { return _settings.Get(); }
        catch (Exception ex)
        {
            _host.Log.Warn("webapps: settings could not be read, using defaults: " + ex.Message);
            return new CouchSettings();
        }
    }

    private WebAppRunSettings RunSettings()
    {
        var s = WebAppRunSettings.From(Settings()) with { Muted = Couch.Core.TestInstance.Active };
        // Full screen on the screen the shell is on: only said when that is not the main screen's corner.
        (int X, int Y)? at = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            if (_host.Window.Screens.ScreenFromWindow(_host.Window) is { } screen && (screen.Bounds.X != 0 || screen.Bounds.Y != 0))
                at = (screen.Bounds.X, screen.Bounds.Y);
        });
        return s with { Position = at };
    }

    private void ShowProblem(WebApp? app, WebAppProblem problem)
    {
        string name = app?.Name ?? "The app";
        string text = problem switch
        {
            WebAppProblem.EdgeMissing => $"{name} needs Microsoft Edge, which was not found on this PC.",
            WebAppProblem.NotFound => "That app is no longer in the list.",
            _ => $"{name} did not open. Try again in a moment.",
        };
        _host.Log.Line($"webapps: toast \"{text}\"");
        _host.Frame.ShowToast(text, Design.Controls.ToastKind.Error);
    }
}
