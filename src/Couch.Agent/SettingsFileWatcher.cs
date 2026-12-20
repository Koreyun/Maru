using System.Runtime.Versioning;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.Settings;

namespace Couch.Agent;

/// <summary>
/// Watches %LOCALAPPDATA%\Maru\settings.json while the agent runs (tray, watch, couch) and
/// hands every save to LiveSettings, which applies what is safe to apply now and logs what
/// needs a restart. Saves come in bursts (the settings screen writes a backup, then the file),
/// so it waits until the file has been quiet for Debounce. Display changes held during couch
/// mode are put in place by a slow check once the desk is back; that check runs only while
/// something is waiting, so at idle this costs nothing but the file watch (A-17).
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class SettingsFileWatcher : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan WaitingCheck = TimeSpan.FromSeconds(5);

    private readonly IAppPaths _paths;
    private readonly AgentHost _host;
    private readonly FileSystemWatcher _watcher;
    private readonly System.Threading.Timer _debounce;
    private readonly System.Threading.Timer _waiting;
    private int _busy;
    private int _tries;

    private SettingsFileWatcher(IAppPaths paths, AgentHost host, CouchSettings startedWith)
    {
        _paths = paths;
        _host = host;
        Live = new LiveSettings(host.Settings, startedWith, () => host.State.Load().Couch, host.Log);
        _debounce = new System.Threading.Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
        // Armed only while a change waits for the desk (Reload), and disarmed once it is applied.
        _waiting = new System.Threading.Timer(_ => Safe(ApplyWaiting), null, Timeout.Infinite, Timeout.Infinite);

        string dir = Path.GetDirectoryName(paths.SettingsFile)!;
        Directory.CreateDirectory(dir);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(paths.SettingsFile))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _watcher.Changed += (_, _) => Poke();
        _watcher.Created += (_, _) => Poke();
        _watcher.Renamed += (_, _) => Poke();
        _watcher.Error += (_, e) => host.Log.Warn("settings: watching settings.json failed: " + e.GetException().Message);
        _watcher.EnableRaisingEvents = true;
        host.Log.Line($"settings: watching {paths.SettingsFile}; applied live: {string.Join(", ", LiveSettings.LiveOnes.Select(d => d.Name))}");
        host.Log.Line($"settings: after a restart only: {string.Join(", ", LiveSettings.RestartOnes.Select(d => d.Name))}");
    }

    public LiveSettings Live { get; }

    /// <summary>Starts watching, or returns null (logged) when the folder cannot be watched.</summary>
    public static SettingsFileWatcher? Start(IAppPaths paths, AgentHost host, CouchSettings startedWith)
    {
        try { return new SettingsFileWatcher(paths, host, startedWith); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            host.Log.Warn("settings: cannot watch settings.json; changes apply after a restart: " + ex.Message);
            return null;
        }
    }

    private void Poke()
    {
        // A file event or a timer callback still in flight while Dispose runs: the timer is
        // gone, and the exception on a pool thread would end the agent as a crash.
        try { _debounce.Change(Debounce, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void Reload() => Safe(() =>
    {
        var load = new SettingsLoader(new PhysicalFileSystem(), _paths).Load();
        if (LiveSettings.ReadAgain(load, _tries))
        {
            if (_tries++ == 0) _host.Log.Warn("settings: settings.json is in use by another program; read again in a moment");
            Poke();
            return;
        }
        _tries = 0;
        Live.Reload(load);
        ArmWaiting();
    });

    private void ApplyWaiting()
    {
        Live.ApplyWaiting();
        ArmWaiting();
    }

    /// <summary>The slow check runs every WaitingCheck while something waits for the desk, and not at all otherwise.</summary>
    private void ArmWaiting()
    {
        var every = Live.Waiting > 0 ? WaitingCheck : Timeout.InfiniteTimeSpan;
        try { _waiting.Change(every, every); }
        catch (ObjectDisposedException) { }
    }

    private void Safe(Action action)
    {
        // Timer callbacks can overlap; one reload at a time.
        if (Interlocked.Exchange(ref _busy, 1) == 1) { Poke(); return; }
        try { action(); }
        catch (Exception ex) { _host.Log.Warn("settings: applying changes failed: " + ex.Message); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _debounce.Dispose();
        _waiting.Dispose();
    }
}
