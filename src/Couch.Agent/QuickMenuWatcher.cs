using System.Diagnostics;
using System.Runtime.Versioning;
using Couch.Core.Input;
using Couch.Core.Logging;
using Couch.Core.QuickMenu;
using Couch.Platform.Windows.Input;

namespace Couch.Agent;

/// <summary>
/// Watches the controller for the quick menu's buttons (QuickMenuButtons, see QuickMenuChord) and
/// tells the shell to show its quick menu; and for the buttons that go back to the desk (DeskButtons). It runs in the agent because the shell only reads the
/// pad while its own window is in front, and the quick menu matters most while a game is.
/// Reads the pad (XInput) only in couch mode with a shell connected (QuickMenuPoller): at the
/// desk it reads nothing and looks again twice a second, from a cached couch flag (CouchFlag:
/// state.json is read only when it changed). Couch mode starting wakes it at once.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class QuickMenuWatcher : IDisposable
{
    /// <summary>How often to look again while the chord cannot matter (QuickMenuPoller.IdleInterval).</summary>
    public static readonly TimeSpan IdleInterval = QuickMenuPoller.IdleInterval;

    private readonly AgentHost _host;
    private readonly ShellLink _link;
    private readonly QuickMenuChord _chord, _deskChord;
    private readonly QuickMenuPoller _poller;
    private readonly CouchFlag _couch;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;

    public QuickMenuWatcher(AgentHost host, ShellLink link, IGamepad? pad = null)
    {
        _host = host;
        _link = link;
        var s = host.Settings;
        _chord = new QuickMenuChord(TimeSpan.FromMilliseconds(s.QuickMenuChordHoldMs), () => PadCombo.ForQuickMenu(s));
        _deskChord = new QuickMenuChord(Couch.Core.Session.ControllerWatcher.ChordHold, () => PadCombo.ForDesk(s));
        string state = host.Files.State;
        _couch = new CouchFlag(() =>
        {
            var info = new FileInfo(state);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }, () => host.State.Load().Couch);
        _poller = new QuickMenuPoller(pad ?? host.Controllers(), _chord, () => _link.IsShellConnected, _couch.InCouch,
            _deskChord, () => PadCombo.ForDesk(s) != GamepadButtons.None);
        host.Session.Started += Wake;
        host.Log.Line(s.QuickMenuChord
            ? $"quick menu: watching for {PadCombo.Show(PadCombo.ForQuickMenu(s))} held {_chord.Hold.TotalMilliseconds:0} ms (QuickMenuButtons); the pad is read every {QuickMenuChord.PollInterval.TotalMilliseconds:0} ms in couch mode with a shell connected, not at the desk"
            : "quick menu: its buttons are off (QuickMenuChord = false)");
        _thread = new Thread(Run) { IsBackground = true, Name = "quick menu chord" };
        _thread.Start();
    }

    /// <summary>Couch mode started: read state.json again and start watching without waiting out the idle interval.</summary>
    private void Wake()
    {
        _couch.Invalidate();
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        bool watching = false;
        var waits = new[] { _stop.Token.WaitHandle, _wake };
        while (!_stop.IsCancellationRequested)
        {
            TimeSpan wait = QuickMenuChord.PollInterval;
            try
            {
                var (fired, next) = _poller.Step(clock.Elapsed);
                wait = next;
                if (fired) Fire();
                if (_poller.DeskAsked) _host.AskForDesk($"buttons: {_deskChord.LastTrigger} (DeskButtons)");
            }
            catch (Exception ex) { _host.Log.Warn("quick menu: reading the controller failed: " + ex.Message); }
            if (_poller.Watching != watching)
            {
                watching = _poller.Watching;
                _host.Log.Line(watching
                    ? "quick menu: couch mode with a shell connected; reading the pad for the chord"
                    : "quick menu: not reading the pad (at the desk, or no shell connected)");
            }
            WaitHandle.WaitAny(waits, wait);
        }
    }

    private void Fire()
    {
        bool couch = _host.State.Load().Couch;
        if (!couch)
        {
            _host.Log.Line($"quick menu: {_chord.LastTrigger}, but not in couch mode; ignored");
            return;
        }
        _host.Log.Line($"quick menu: {_chord.LastTrigger}; asking the shell to show it");
        _link.ShowQuickMenu();
    }

    public void Dispose()
    {
        _host.Session.Started -= Wake;
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(1));
        _stop.Dispose();
        _wake.Dispose();
    }
}
