using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Core.Input;
using Couch.Core.Logging;
using Couch.Core.QuickMenu;
using Couch.Core.WebApps;
using Couch.Platform.Windows.Input;

namespace Couch.Agent;

/// <summary>
/// The controller in keyboard-only web apps (YouTube's TV screens; Core AppKeys), in the agent
/// beside mouse mode: while such an app started from Maru runs in couch mode and Edge has the
/// front, the stick and D-pad are the arrows, A is Enter, B is Escape and X is Space (Core AppKeysPoller,
/// Platform.Windows WindowsKeyboard). Otherwise it reads nothing. Guide is untouched (the quick
/// menu's watcher brings Maru back). Settings are read on every turn, so a change applies at once.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class AppKeysWatcher : IDisposable
{
    private const string Edge = "msedge";

    private readonly AgentHost _host;
    private readonly AppKeysPoller _poller;
    private readonly WindowsKeyboard _keys = new();
    private readonly CouchFlag _couch;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private long _refusedLogged;

    public AppKeysWatcher(AgentHost host, ShellLink link, Func<bool> mouseModeOn, IGamepad? pad = null)
    {
        _host = host;
        string stateFile = host.Files.State;
        _couch = new CouchFlag(() =>
        {
            var info = new FileInfo(stateFile);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }, () => host.State.Load().Couch);
        _poller = new AppKeysPoller(pad ?? new XInputGamepad(), new AppKeysMapper(), _keys, host.Log, () =>
        {
            // Only Maru's own keyboard-only apps (WebApp.ControllerKeys); a person's own app never.
            string? id = link.Requests?.RunningWebApp;
            string? app = id is not null && WebAppCatalog.BuiltIn(id) is { ControllerKeys: true } ? id : null;
            bool front = app is not null && string.Equals(WindowsKeyboard.FrontProcess(), Edge, StringComparison.OrdinalIgnoreCase);
            return new AppKeysConditions(host.Settings.WebAppControllerKeys, _couch.InCouch(), link.IsShellConnected, app, front, mouseModeOn());
        });
        host.Session.Started += _couch.Invalidate;
        _thread = new Thread(Run) { IsBackground = true, Name = "app keys" };
        _thread.Start();
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            TimeSpan wait = AppKeysPoller.IdleInterval;
            try
            {
                wait = _poller.Step(clock.Elapsed);
                if (_keys.Refused > _refusedLogged)
                {
                    _refusedLogged = _keys.Refused;
                    _host.Log.Warn($"app keys: Windows refused {_keys.Refused} key tap(s) so far (a program running as administrator has the front?)");
                }
            }
            catch (Exception ex) { _host.Log.Warn("app keys: " + ex.Message); }
            _stop.Token.WaitHandle.WaitOne(wait);
        }
    }

    public void Dispose()
    {
        _host.Session.Started -= _couch.Invalidate;
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(1));
        if (_poller.On) _host.Log.Line("app keys: on -> off (the agent is stopping)");
        _stop.Dispose();
    }
}
