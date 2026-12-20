using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Core.Input;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.QuickMenu;
using Couch.Platform.Windows.Input;

namespace Couch.Agent;

/// <summary>
/// Mouse mode on the controller, in the agent beside the quick menu's
/// watcher: the shell is out of the way while a launcher or web app has the TV. Off by default.
/// In couch mode with a shell connected it reads the pad for the shortcut (View held and a stick
/// clicked) about 30 times a second; while on, about 120 times, and the pointer stick, the other
/// stick, A and B drive the mouse (Core MouseModePoller, Platform.Windows WindowsMouse). Maru's
/// shell coming to the front turns it off; the quick menu's own window does not (it can be switched
/// there, ToggleMouseMode). At the desk it reads nothing. Settings are read on every turn, so a
/// change applies at once. Every change is logged and shown (MouseModeIndicator) and told to the shell.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class MouseModeWatcher : IDisposable
{
    private readonly AgentHost _host;
    private readonly MouseModeState _state;
    private readonly MouseModePoller _poller;
    private readonly MouseMapper _mapper;
    private readonly WindowsMouse _mouse = new();
    private readonly MouseModeIndicator _indicator = new();
    private readonly CouchFlag _couch;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile string? _toggle;
    private long _refusedLogged;

    public MouseModeWatcher(AgentHost host, ShellLink link, IGamepad? pad = null)
    {
        _host = host;
        _state = new MouseModeState(host.Log, _indicator);
        _state.Changed += on => link.Tell(new MouseModeChanged(on));
        _mapper = new MouseMapper(MouseModeOptions.From(host.Settings));
        string stateFile = host.Files.State;
        _couch = new CouchFlag(() =>
        {
            var info = new FileInfo(stateFile);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }, () => host.State.Load().Couch);
        _poller = new MouseModePoller(pad ?? new XInputGamepad(), _state, _mapper, new MouseModeShortcut(), _mouse,
            () => link.IsShellConnected, _couch.InCouch, WindowsFrontOwner.Now, () => link.Requests?.RunningGame is not null);
        host.Session.Started += Wake;
        host.Log.Line($"mouse mode: off; {_mapper.Options}; the pad is read for the shortcut only in couch mode with a shell connected");
        _thread = new Thread(Run) { IsBackground = true, Name = "mouse mode" };
        _thread.Start();
    }

    /// <summary>Mouse mode is on now (the controller as keys stands aside while it is).</summary>
    public bool On => _state.On;

    /// <summary>The quick menu's Mouse mode (ToggleMouseMode from the shell): carried out on the watcher's own thread.</summary>
    public void Toggle(string why)
    {
        _toggle = why;
        Wake();
    }

    private void Wake()
    {
        _couch.Invalidate();
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        var waits = new[] { _stop.Token.WaitHandle, _wake };
        while (!_stop.IsCancellationRequested)
        {
            TimeSpan wait = MouseModePoller.WatchInterval;
            try
            {
                _mapper.Options = MouseModeOptions.From(_host.Settings); // live settings
                _indicator.HintShown = _mapper.Options.Shortcut;
                if (Interlocked.Exchange(ref _toggle, null) is { } why)
                {
                    if (_couch.InCouch()) _state.Toggle(why);
                    else _host.Log.Line($"mouse mode: {why}, but not in couch mode; ignored");
                }
                wait = _poller.Step(clock.Elapsed);
                if (_mouse.Refused > _refusedLogged)
                {
                    _refusedLogged = _mouse.Refused;
                    _host.Log.Warn($"mouse mode: Windows refused {_mouse.Refused} mouse input(s) so far (a program running as administrator has the front?)");
                }
            }
            catch (Exception ex) { _host.Log.Warn("mouse mode: " + ex.Message); }
            WaitHandle.WaitAny(waits, wait);
        }
    }

    public void Dispose()
    {
        _host.Session.Started -= Wake;
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(1));
        try { _mapper.Release(_mouse); } catch (Exception) { /* nothing left to let go */ }
        if (_state.On) _host.Log.Line("mouse mode: on -> off (the agent is stopping)");
        _indicator.Dispose();
        _stop.Dispose();
        _wake.Dispose();
    }
}
