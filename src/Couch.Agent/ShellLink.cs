using System.Reflection;
using System.Runtime.Versioning;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Platform.Windows.Ipc;

namespace Couch.Agent;

/// <summary>
/// The agent's end of the pipe to the Couch shell, hosted by `tray` and `couch`. Messages from
/// the shell go to ShellRequests on a worker thread (Leave takes seconds and must not hold up
/// the pipe). If another agent already owns the pipe, this one runs without it.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class ShellLink : IDisposable
{
    private readonly AgentHost _host;
    private readonly IpcServer _server;
    private QuickMenuWatcher? _quickMenu;
    private MouseModeWatcher? _mouseMode;
    private FpsCounter? _fps;
    private AppKeysWatcher? _appKeys;
    private PhoneRemoteHost? _remote;
    private OndolLinkHost? _ondol;
    private NowPlayingHost? _nowPlaying;

    /// <summary>The phone remote (null until the link is up); Apply after its settings change.</summary>
    public PhoneRemoteHost? Remote => _remote;
    public OndolLinkHost? Ondol => _ondol;

    private AppSoundKeeper? _appSound;

    private ShellLink(AgentHost host, IpcServer server)
    {
        _host = host;
        _server = server;
    }

    /// <summary>Starts listening, or returns null (logged) if the pipe cannot be opened.</summary>
    public static ShellLink? Start(AgentHost host)
    {
        try
        {
            var listener = new NamedPipeListener(CouchPipe.NameForCurrentUser());
            string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";
            var server = new IpcServer(listener, host.Log,
                () => new Status(host.State.Load().Couch, host.Live, host.Settings.Frontend, StartedWith), version);
            var link = new ShellLink(host, server);
            var requests = new ShellRequests(host.Session, host.Log, m => server.SendAsync(m), power: host.Power,
                toggleMouseMode: why => link._mouseMode?.Toggle(why), tvVolume: host.TvVolume,
                toggleFpsCounter: why => link._fps?.Toggle(why),
                updateFromCouch: why => CouchUpdate.Start(host, why));
            // Music follows you, the part with no account:
            // Windows' media sessions; a dry run (not live, desk simulation) only logs.
            Couch.Core.Audio.MusicPause? music = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
                ? new Couch.Core.Audio.MusicPause(new WindowsMediaSessions(), () => host.Settings.PauseMusicForPlay, host.Live && !host.DeskSimulation, host.Log,
                    store: new Couch.Core.Audio.FileMusicPauseStore(new Couch.Core.IO.PhysicalFileSystem(), Path.Combine(host.Files.Directory, Couch.Core.Audio.FileMusicPauseStore.FileName)),
                    sessionTicks: () => host.State.Load().CouchSinceTicks)
                : null;
            if (music is not null)
            {
                // What an agent before this one paused (an update or a crash mid-game), and couch mode's end.
                var now = host.State.Load();
                music.Restore(now.Couch, now.CouchSinceTicks);
                host.Session.Left += music.CouchLeft;
            }
            server.MessageReceived += m =>
            {
                // What the shell says is running (a game, the player) only records a value: handled in
                // the order it came, on the pipe's reader. Each on its own task, a quick open and close
                // could land closed-then-open and leave the player (or a game) counted as running.
                if (m is GameStarted or GameEnded or PlayerChanged)
                {
                    try { requests.Handle(m); }
                    catch (Exception ex) { host.Log.Warn($"shell: {m.GetType().Name} failed: {ex.Message}"); }
                    // Music pauses for a game or a film and plays again after (its work runs on its own chain).
                    try
                    {
                        if (m is GameStarted g)
                        {
                            // A web app told again after a new link: what plays now is the app's own sound.
                            if (!(g.Again && Couch.Core.WebApps.WebAppIds.IsWebApp(g.GameId))) music?.GameStarted(g.GameId);
                        }
                        else if (m is GameEnded e) music?.GameEnded(e.GameId);
                        else if (m is PlayerChanged p) music?.PlayerChanged(p.Open);
                    }
                    catch (Exception ex) { host.Log.Warn($"music: {m.GetType().Name} failed: {ex.Message}"); }
                    return;
                }
                Dispatch(m);
            };
            void Dispatch(IpcMessage m) => Task.Run(() =>
            {
                // The phone remote's pairing dialog goes to the remote; the rest as before.
                if (m is RemotePairingRequest or RemotePairingEnd or RemoteVolumeAvailable) { link._remote?.Handle(m); return; }
                if (m is MusicTaken taken) { music?.TookOverApp(taken.App); return; }
                // Now playing in the quick menu: Windows' media sessions are read here, never on the shell's interface thread.
                if (m is NowPlayingRequest or MediaControl) { if (link._nowPlaying is { } np) _ = np.Handle(m); return; }
                try { requests.Handle(m); }
                catch (Exception ex) { host.Log.Warn($"shell: {m.GetType().Name} failed: {ex.Message}"); }
            });
            // A shell that went cannot say its game ended: no game is counted as running (mouse mode's shortcut).
            server.ShellDisconnected += requests.ShellGone;
            if (music is not null) { server.ShellDisconnected += music.ShellGone; server.ShellConnected += music.ShellConnected; }
            link.Requests = requests;
            server.Start();
            host.Log.Line("ipc: the thread pool keeps " + (AppContext.GetData(ThreadsToKeepAlive)?.ToString() ?? "0 (the default)") +
                $" idle worker threads ({ThreadsToKeepAlive}; Couch.Agent.csproj says why)");
            host.Shell = link;
            link._quickMenu = new QuickMenuWatcher(host, link);
            link._mouseMode = new MouseModeWatcher(host, link); // FEATURE-RESEARCH item 12, off until asked
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            {
                link._fps = new FpsCounter(host, link); // asked for 2026-12-01, off until asked
                // The controller as keys in YouTube's TV screens.
                var mouse = link._mouseMode;
                link._appKeys = new AppKeysWatcher(host, link, () => mouse.On);
                server.ShellConnected += link._fps.TellShell;
                server.ShellDisconnected += link._fps.ShellGone;
            }
            link._remote = new PhoneRemoteHost(host, link); // FEATURE-RESEARCH item 21: listens only with PhoneRemote on
            link._ondol = new OndolLinkHost(host, link); // Ondol, the TV's home screen
            if (host.Live && !host.DeskSimulation && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) link._appSound = new AppSoundKeeper(host);
            // A music button pressed for a session the music pause holds: it is the person's now (MusicPause.TookOver).
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) link._nowPlaying = new NowPlayingHost(host, msg => server.SendAsync(msg), id => music?.TookOver(id));
            return link;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Log.Warn("ipc: could not open the shell pipe (is another maru-agent running?): " + ex.Message);
            return null;
        }
    }

    /// <summary>The runtime option that keeps idle worker threads instead of retiring and re-creating them (the handle climb).</summary>
    public const string ThreadsToKeepAlive = "System.Threading.ThreadPool.ThreadsToKeepAlive";

    /// <summary>The command line this agent was started with (an update starts the tray again with the same one).</summary>
    private static readonly string[] StartedWith = Environment.GetCommandLineArgs().Skip(1).ToArray();

    /// <summary>Tells a connected shell to come to the front. Does nothing if none is connected.</summary>
    public void Show() => _ = Send(new ShowYourself());

    public bool IsShellConnected => _server.IsConnected;

    /// <summary>What the shell asked for, and the game it said is running.</summary>
    public ShellRequests? Requests { get; private set; }

    /// <summary>The quick menu chord was pressed: the shell shows (or closes) its quick menu.</summary>
    public void ShowQuickMenu() => _ = Send(new ShowQuickMenu());

    /// <summary>Tells a connected shell something (mouse mode on or off); nothing when none is connected.</summary>
    public void Tell(IpcMessage m) => _ = Send(m);

    private async Task Send(IpcMessage m)
    {
        if (!await _server.SendAsync(m).ConfigureAwait(false))
            _host.Log.Line($"ipc: no shell connected; {m.GetType().Name} not sent");
    }

    public void Dispose()
    {
        if (ReferenceEquals(_host.Shell, this)) _host.Shell = null;
        _quickMenu?.Dispose();
        _mouseMode?.Dispose();
        _fps?.Dispose();
        _appKeys?.Dispose();
        _remote?.Dispose();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) _appSound?.Dispose();
        _server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
    }
}
