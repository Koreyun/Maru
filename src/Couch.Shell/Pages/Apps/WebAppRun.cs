using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Core.WebApps;
using Couch.Library.Games;
using Couch.Library.Launching;
using Couch.Shell.Pages.Games;
using Serilog;

namespace Couch.Shell.Pages.Apps;

/// <summary>What one web app launch reads from the settings (read again at every launch and every Guide, so a change applies at once).</summary>
public sealed record WebAppRunSettings
{
    public WebAppWindow Window { get; init; } = WebAppWindow.App;
    public WebAppReturnMode Return { get; init; } = WebAppReturnMode.Close;
    public string EdgePath { get; init; } = "";
    public bool HideFullScreenBox { get; init; } = true;
    public bool KeepSignedOut { get; init; } = true;
    public bool AwakeUnderMenu { get; init; } = true;
    public bool TvUserAgent { get; init; } = true;
    public bool TvFullPicture { get; init; } = true;
    public bool HideDeviceNotice { get; init; } = true;

    /// <summary>The TV page's sound may go through the surround router, so its picture can be held back to match (SurroundAiSplit; Core TvPage.PictureHoldScript).</summary>
    public bool TvHoldPicture { get; init; }

    /// <summary>The desk test's Edge has no sound (--mute-audio); never set on the couch.</summary>
    public bool Muted { get; init; }

    /// <summary>Where Edge's window opens (the shell's screen) when that is not the main screen's corner.</summary>
    public (int X, int Y)? Position { get; init; }

    public static WebAppRunSettings From(Couch.Core.Settings.CouchSettings s) => new()
    {
        Window = string.Equals(s.WebAppWindow, "kiosk", StringComparison.OrdinalIgnoreCase) ? WebAppWindow.Kiosk : WebAppWindow.App,
        Return = string.Equals(s.WebAppReturn, "minimise", StringComparison.OrdinalIgnoreCase) ? WebAppReturnMode.Minimise : WebAppReturnMode.Close,
        EdgePath = s.EdgePath,
        HideFullScreenBox = s.WebAppHideFullScreenBox,
        KeepSignedOut = s.WebAppKeepsEdgeSignedOut,
        AwakeUnderMenu = s.WebAppAwakeUnderMenu,
        TvUserAgent = s.WebAppTvUserAgent,
        TvFullPicture = s.WebAppTvFullPicture,
        HideDeviceNotice = s.WebAppHideDeviceNotice,
        TvHoldPicture = Couch.Core.Audio.Surround.SurroundAuto.ForYouTube(s) is not null,
    };
}

/// <summary>Why a web app did not open, for the toast.</summary>
public enum WebAppProblem { NotFound, EdgeMissing, DidNotOpen }

/// <summary>
/// Runs a web app as the Play controller runs a game (IGameRun): GamePlayController puts up the
/// loading screen, steps aside once Edge's window has the front (LaunchCover, the curtain) and
/// comes back when the run ends, exactly as for a game. This carries out Core WebAppSession's
/// commands on Edge (IWebAppHost) and reports Starting and Running. Guide (the quick menu chord,
/// <see cref="RequestReturn"/>) ends the run on purpose: the app's windows are closed or minimised
/// (setting WebAppReturn) and, after a close, its processes are ended if they are still there
/// after CloseGraceSeconds. Every step is logged with what was there before and after. Blocking:
/// run off the interface thread, like GameRunner.
/// </summary>
public sealed class WebAppRun : IGameRun
{
    private readonly IWebAppHost _host;
    private readonly Func<string, WebApp?> _find;
    private readonly Func<WebAppRunSettings> _settings;
    private readonly string _dataDirectory;
    private readonly ILogger _log;
    private readonly Func<double> _clock;
    private readonly Action<TimeSpan> _sleep;
    private readonly WebAppSessionOptions _options;
    private readonly Func<TimeSpan, Task> _delay;
    private volatile string? _returnAsked;
    private volatile WebApp? _current;

    // How often each app's profile was opened: the check after a close leaves an app alone that was
    // opened again meanwhile.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _opened = new(StringComparer.OrdinalIgnoreCase);

    private int OpenedTimes(string profile) => _opened.TryGetValue(profile, out int n) ? n : 0;

    /// <summary>The app Guide closed last, while its check still waits.</summary>
    private volatile string? _closing;

    /// <summary>Opened again right after Guide: how long the window that was asked to close may take before it is kept instead.</summary>
    private static readonly TimeSpan CloseBeforeReopen = TimeSpan.FromSeconds(1.5);

    public WebAppRun(IWebAppHost host, Func<string, WebApp?> find, Func<WebAppRunSettings> settings, string dataDirectory, ILogger log,
        Func<double>? clock = null, Action<TimeSpan>? sleep = null, WebAppSessionOptions? options = null, Func<TimeSpan, Task>? delay = null)
    {
        _host = host;
        _find = find;
        _settings = settings;
        _dataDirectory = dataDirectory;
        _log = log;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _clock = clock ?? (() => watch.Elapsed.TotalSeconds);
        _sleep = sleep ?? Thread.Sleep;
        _options = options ?? new WebAppSessionOptions();
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The app running now, or null.</summary>
    public WebApp? Current => _current;

    public bool IsRunning => _current is not null;

    /// <summary>Raised (off the interface thread) when an app did not open, with why.</summary>
    public event Action<WebApp?, WebAppProblem>? Problem;

    /// <summary>The background check after a close by Guide (tests wait for it).</summary>
    public Task AfterClose { get; private set; } = Task.CompletedTask;

    /// <summary>Guide asked for Maru. False when no app is running (then Guide does what it always does).</summary>
    public bool RequestReturn(string why)
    {
        if (_current is not { } app) return false;
        _log.Line($"webapps: {why}: bringing {Couch.Core.Brand.AppName} back from {app.Name}");
        _returnAsked = why;
        return true;
    }

    public GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel)
    {
        DateTime launchedUtc = DateTime.UtcNow;
        var none = new GameRunResult(GameEndReason.NeverStarted, TimeSpan.Zero, launchedUtc, Launched: false);
        if (WebAppIds.AppId(game.Id) is not { } id || _find(id) is not { } app)
        {
            _log.Warn($"webapps: {game.Name} ({game.Id}) is not one of the web apps any more");
            Problem?.Invoke(null, WebAppProblem.NotFound);
            return none;
        }
        var s = _settings();
        if (_host.FindEdge(s.EdgePath) is not { } edge)
        {
            _log.Warn($"webapps: Microsoft Edge was not found (setting EdgePath '{s.EdgePath}', then its usual places); {app.Name} cannot open");
            Problem?.Invoke(app, WebAppProblem.EdgeMissing);
            return none;
        }
        string profile = WebAppRules.ProfileFolder(_dataDirectory, app.Id);
        var session = new WebAppSession(_options);
        _returnAsked = null;
        _current = app;
        try
        {
            _host.EnsureFolder(profile);
            _opened.AddOrUpdate(profile, 1, (_, n) => n + 1);
            if (string.Equals(_closing, profile, StringComparison.OrdinalIgnoreCase) && _host.Processes(profile).Any(p => p.HasWindow))
            {
                // It was just asked to close: a window on its way out is nothing to come back to.
                double until = _clock() + CloseBeforeReopen.TotalSeconds;
                while (_clock() < until && _host.Processes(profile).Any(p => p.HasWindow)) _sleep(TimeSpan.FromMilliseconds(100));
                _log.Line($"webapps: {app.Name} was opened again while it was closing; {(_host.Processes(profile).Any(p => p.HasWindow) ? "it stays open (a question on the page?)" : "it has closed")}");
            }
            if (string.Equals(_closing, profile, StringComparison.OrdinalIgnoreCase)) _closing = null;
            var before = _host.Processes(profile);
            double t0 = _clock();
            // Restore only a window there is (minimised by Guide). Edge processes of the profile with
            // no window (the app closed from inside, Edge kept running in the background) have nothing
            // to restore: that waited 60 s for nothing and said "did not open". Starting Edge again
            // with the same profile opens a window in the running Edge.
            var command = session.Launch(before.Any(p => p.HasWindow), 0);
            _log.Line($"webapps: launch {app.Name} ({app.Id}, {app.Url}) as {(s.Window == WebAppWindow.Kiosk ? "Edge kiosk" : s.HideFullScreenBox ? "an Edge app window without its full screen message (WebAppHideFullScreenBox)" : "an Edge app window")}; profile {profile}; " +
                      $"before: {(before.Count == 0 ? "not running" : $"{before.Count} Edge processes of it already running, {before.Count(p => p.HasWindow)} with a window")}");
            if (command == WebAppCommand.Restore)
            {
                int n = _host.Restore(profile);
                _log.Line($"webapps: {app.Name} was still running (minimised by an earlier Guide): restored {n} window(s) instead of starting it again");
            }
            else
            {
                var tv = TvPage.For(app, s.TvUserAgent, s.TvFullPicture, s.TvHoldPicture, s.HideDeviceNotice);
                if (tv is not null && before.Count > 0)
                {
                    // A start would only hand its address to the Edge still running, which has no link to say it is a TV.
                    int ended = _host.End(profile);
                    _log.Line($"webapps: {app.Name} opens as on a TV, which needs a fresh Edge: ended {ended} windowless process(es) of it left in the background; after: {_host.Processes(profile).Count} left");
                }
                string args = EdgeLaunch.CommandLine(EdgeLaunch.Arguments(app, profile, new EdgeLaunchOptions
                {
                    Window = s.Window,
                    HideFullScreenBox = s.HideFullScreenBox,
                    KeepSignedOut = s.KeepSignedOut,
                    AwakeUnderMenu = s.AwakeUnderMenu,
                    TvUserAgent = s.TvUserAgent,
                    TvPage = tv is not null,
                    Muted = s.Muted,
                    Position = s.Position,
                }));
                try
                {
                    int pid = tv is null ? _host.Start(edge, args)
                        : _host.StartTv(edge, args, tv, line => _log.Line($"webapps: {app.Name}: {line}"));
                    _log.Line($"webapps: started {edge} {args} (pid {pid})" +
                              (tv is null ? "" : $"; then opened {tv.Url} as on a TV (WebAppTvUserAgent), {(s.TvFullPicture ? "up to 4K (WebAppTvFullPicture)" : "its picture limits left as they are")}" +
                               (s.TvHoldPicture ? "; its picture can be held back for surround sound (SurroundAiSplit)" : "") +
                               (s.HideDeviceNotice ? "; its message about old devices is left out (WebAppHideDeviceNotice)" : "")));
                }
                catch (Exception ex)
                {
                    _log.Warn($"webapps: Edge could not start for {app.Name}: {ex.Message}");
                    // An Edge that started but never opened the page would stay on the TV as an empty window.
                    if (tv is not null && _host.End(profile) is > 0 and var left) _log.Line($"webapps: ended {left} process(es) of {app.Name} left by the failed start");
                    Problem?.Invoke(app, WebAppProblem.DidNotOpen);
                    return none;
                }
            }
            stateChanged(GameRunState.Starting);

            var reported = GameRunState.Starting;
            double firstSeen = -1, lastSeen = 0;
            while (true)
            {
                double now = _clock() - t0;
                if (cancel.IsCancellationRequested)
                {
                    _log.Line($"webapps: {app.Name}: following it was cancelled; it is left as it is");
                    break;
                }
                if (Interlocked.Exchange(ref _returnAsked, null) is { } why)
                {
                    Return(app, profile, session, now, why);
                    break;
                }
                var procs = _host.Processes(profile);
                bool window = procs.Any(p => p.HasWindow);
                if (window)
                {
                    if (firstSeen < 0) firstSeen = now;
                    lastSeen = now;
                }
                var next = session.Seen(procs.Count > 0, window, now);
                if (session.Phase == WebAppPhase.Running && reported != GameRunState.Running)
                {
                    reported = GameRunState.Running;
                    _log.Line($"webapps: {app.Name} is up {now:0.0} s after the launch: {procs.Count} Edge process(es), {procs.Count(p => p.HasWindow)} with a window");
                    stateChanged(GameRunState.Running);
                }
                if (next == WebAppCommand.Finish)
                {
                    _log.Line($"webapps: {app.Name} ended: {session.Why}");
                    break;
                }
                _sleep(TimeSpan.FromSeconds(_options.PollSeconds));
            }
            if (!session.Started)
            {
                _log.Warn($"webapps: {app.Name} never showed a window ({session.Why})");
                if (session.ReturnedBy is null) Problem?.Invoke(app, WebAppProblem.DidNotOpen);
            }
            var reason = session.ReturnedBy is not null || cancel.IsCancellationRequested ? GameEndReason.Cancelled
                : session.Started ? GameEndReason.Exited : GameEndReason.NeverStarted;
            var played = firstSeen < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(lastSeen - firstSeen);
            return new GameRunResult(reason, played, launchedUtc, Launched: true);
        }
        finally
        {
            _current = null;
        }
    }

    /// <summary>
    /// The shell is closing (couch mode ended: the sleep timer, Desk mode, the controller put down):
    /// every app's Edge still running, the one on screen and any minimised by an earlier Guide, is
    /// asked to close and then ended, so no full-screen Edge stays playing on the desk. Only Edge
    /// processes of Maru's own app profiles are touched, never the person's own Edge. Blocking for
    /// at most <paramref name="grace"/> plus the end. Returns how many apps were still running.
    /// </summary>
    public int CloseAll(System.Collections.Generic.IEnumerable<WebApp> apps, string why, TimeSpan grace)
    {
        var all = apps.ToList();
        if (_current is { } now && !all.Any(a => string.Equals(a.Id, now.Id, StringComparison.OrdinalIgnoreCase))) all.Add(now);
        if (_current is not null) _returnAsked ??= why;
        int running = 0;
        foreach (var app in all.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase))
        {
            string profile = WebAppRules.ProfileFolder(_dataDirectory, app.Id);
            try
            {
                var before = _host.Processes(profile);
                if (before.Count == 0) continue;
                running++;
                _log.Line($"webapps: {why}: before: {app.Name} has {before.Count} Edge process(es), {before.Count(p => p.HasWindow)} with a window; asking it to close");
                _host.Close(profile);
                double until = _clock() + grace.TotalSeconds;
                var left = _host.Processes(profile);
                while (left.Count > 0 && _clock() < until)
                {
                    _sleep(TimeSpan.FromMilliseconds(100));
                    left = _host.Processes(profile);
                }
                if (left.Count > 0)
                {
                    int ended = _host.End(profile);
                    _log.Warn($"webapps: {why}: {app.Name} was still running after {grace.TotalSeconds:0.#} s; ended {ended} of its processes");
                }
                _log.Line($"webapps: {why}: after: {_host.Processes(profile).Count} Edge process(es) of {app.Name} left");
            }
            catch (Exception ex) { _log.Warn($"webapps: {why}: {app.Name} could not be closed: {ex.GetType().Name}: {ex.Message}"); }
        }
        return running;
    }

    private void Return(WebApp app, string profile, WebAppSession session, double now, string why)
    {
        var mode = _settings().Return;
        var before = _host.Processes(profile);
        var command = session.ReturnRequested(mode, now);
        _log.Line($"webapps: Guide in {app.Name} ({why}); WebAppReturn = {mode}; before: {before.Count} Edge process(es), {before.Count(p => p.HasWindow)} with a window");
        if (command == WebAppCommand.Minimise)
        {
            int n = _host.Minimise(profile);
            var after = _host.Processes(profile);
            _log.Line($"webapps: minimised {n} window(s) of {app.Name}; after: {after.Count} Edge process(es) still running (as meant)");
        }
        else if (command == WebAppCommand.Close)
        {
            int n = _host.Close(profile);
            _log.Line($"webapps: asked {n} window(s) of {app.Name} to close");
            int opened = OpenedTimes(profile);
            _closing = profile;
            AfterClose = Task.Run(async () =>
            {
                await _delay(TimeSpan.FromSeconds(_options.CloseGraceSeconds)).ConfigureAwait(false);
                if (OpenedTimes(profile) != opened)
                {
                    _log.Line($"webapps: {app.Name} was opened again meanwhile; left running");
                    return;
                }
                _closing = null;
                var left = _host.Processes(profile);
                if (session.MustForceClose(left.Count > 0, now + _options.CloseGraceSeconds))
                {
                    int ended = _host.End(profile);
                    _log.Warn($"webapps: {app.Name} was still running {_options.CloseGraceSeconds:0} s after it was asked to close (a question on the page?); ended {ended} of its processes; after: {_host.Processes(profile).Count} left");
                }
                else _log.Line($"webapps: {app.Name} closed; after: {left.Count} Edge process(es) of it left");
            });
        }
        session.Done();
    }
}

/// <summary>
/// The one Play controller runs games and web apps (one thing at a time, the same hand-off): a
/// "webapp:" id goes to the web app run, everything else to the games' run.
/// </summary>
public sealed class GameOrWebAppRun(IGameRun games, IGameRun webApps) : IGameRun
{
    public GameRunResult Run(Game game, Action<GameRunState> stateChanged, CancellationToken cancel) =>
        (WebAppIds.IsWebApp(game.Id) ? webApps : games).Run(game, stateChanged, cancel);
}

/// <summary>A web app as the Play controller knows it: a game with the app's id and name, and nothing a game launcher or quit could ever start or end.</summary>
public static class WebAppGames
{
    public static Game From(WebApp app) => new()
    {
        Id = app.GameId,
        Store = GameStore.Manual,
        StoreId = app.Id,
        Name = app.Name,
        // No folder, executable or launch target: only WebAppRun runs it, and the quick menu's
        // Quit (which ends a game's processes by folder or executable) can never match Edge.
        InstallDirectory = null,
        Executable = null,
        Launch = new LaunchTarget(),
    };
}
